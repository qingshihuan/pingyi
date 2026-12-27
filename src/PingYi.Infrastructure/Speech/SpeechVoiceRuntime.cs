using System.Collections.Concurrent;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using PingYi.Core;

namespace PingYi.Infrastructure;

internal static class SpeechVoiceRuntime
{
    private static readonly SpeechVoiceStore Store = new(AppContext.BaseDirectory, AppDataPaths.ResolveDirectories().Data);
    internal static bool Installed => Inspect().Installed;
    internal static SpeechPackInfo Inspect() => Store.Inspect();
    internal static bool VulkanAvailable => Installed && Store.VulkanAvailable;
    internal static Task InstallAsync(IProgress<double> progress, CancellationToken token) =>
        Store.InstallAsync(progress, token);
    internal static nint Load(bool vulkan) => Store.Load(vulkan);
}

internal sealed record SpeechVoiceFile(string Name, long Size, string Sha256);
internal sealed record SpeechVoiceManifest(int SchemaVersion, string Version, string Runtime, string Asset, long Size,
    string Sha256, SpeechVoiceFile[] Files)
{
    internal const string FileName = "qwen-tts-runtime.json";
    internal static string Rid => OperatingSystem.IsWindows() ? "win-x64" : "linux-x64";
    internal static string Cpu => OperatingSystem.IsWindows() ? "pingyi-voice.dll" : "libpingyi-voice.so";
    internal static string Vulkan => OperatingSystem.IsWindows() ? "pingyi-voice-vulkan.dll" : "libpingyi-voice-vulkan.so";
    internal Uri DownloadUri => new($"https://github.com/qingshihuan/pingyi/releases/download/v{Version}/{Asset}");

    // Package versions and ZIP metadata may change while the actual components stay identical.
    internal string DirectoryId => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(
        string.Join('|', Files.OrderBy(f => f.Name, StringComparer.Ordinal).Select(f => f.Sha256)))));

    internal void Validate()
    {
        static bool Valid(long size, string? hash) => size is > 0 and <= 256 * 1024 * 1024 &&
            hash is { Length: 64 } && hash.All(char.IsAsciiHexDigitLower);
        HashSet<string> allowed = [Cpu, Vulkan, "LICENSE-PingYi.txt", "LICENSE-ggml.txt", "LICENSE-qwentts.txt"];
        if (SchemaVersion != 1 || Runtime != Rid || Version is not { Length: > 0 and <= 64 } ||
            !Regex.IsMatch(Version, @"\A[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?\z") ||
            Asset != $"PingYi-QwenTTS-{Version}-{Rid}.zip" || !Valid(Size, Sha256) ||
            Files is null || Files.Length != allowed.Count ||
            Files.Any(file => file is null || !allowed.Remove(file.Name) || !Valid(file.Size, file.Sha256)) ||
            Files.Sum(f => f.Size) > 512L * 1024 * 1024)
            throw new InvalidDataException("Invalid Qwen3-TTS runtime manifest.");
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(SpeechVoiceManifest))]
internal partial class SpeechVoiceJsonContext : JsonSerializerContext;

// The app ships a trusted manifest. Only an explicit install can reach the network.
// Cached files live outside both the model directory and the hot-update directory.
internal sealed class SpeechVoiceStore(string appDirectory, string dataDirectory, HttpClient? client = null)
{
    private readonly string _root = Path.Combine(dataDirectory, "speech-runtime");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, (long Ticks, string Hash)> _checked = new();
    private static readonly HttpClient GitHub = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(15)
    }) { Timeout = Timeout.InfiniteTimeSpan, DefaultRequestHeaders = { { "User-Agent", "PingYi-Speech/1.0" } } };

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Linked voice component paths are not supported.");
    }

    private SpeechVoiceManifest? ReadManifest()
    {
        var path = Path.Combine(appDirectory, SpeechVoiceManifest.FileName);
        // Old releases and local native builds place the library next to the application.
        if (!File.Exists(path)) return null;
        RejectLink(path);
        using var input = File.OpenRead(path);
        if (input.Length is <= 0 or > 16384) throw new InvalidDataException();
        var manifest = JsonSerializer.Deserialize(input, SpeechVoiceJsonContext.Default.SpeechVoiceManifest)
            ?? throw new InvalidDataException();
        manifest.Validate();
        return manifest;
    }

    private string? OfflineArchive(SpeechVoiceManifest package)
    {
        foreach (var dir in new[] { appDirectory, _root })
        {
            var file = Path.Combine(dir, package.Asset);
            if (File.Exists(file)) return file;
        }
        // A pre-positioned ZIP can outlive the app that named it. Reuse only
        // byte-identical assets from the dedicated per-user component folder.
        if (Directory.Exists(_root))
        {
            RejectLink(_root);
            foreach (var file in Directory.EnumerateFiles(_root, $"PingYi-QwenTTS-*-{package.Runtime}.zip"))
                if (Matches(_root, new(Path.GetFileName(file), package.Size, package.Sha256))) return file;
        }
        return null;
    }

    private string Cache(SpeechVoiceManifest package) => Path.Combine(_root, package.Runtime, package.DirectoryId);

    private bool Matches(string directory, SpeechVoiceFile file)
    {
        var info = new FileInfo(Path.Combine(directory, file.Name));
        if (!info.Exists || info.Length != file.Size || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        var stamp = (info.LastWriteTimeUtc.Ticks, file.Sha256);
        if (_checked.TryGetValue(info.FullName, out var old) && old == stamp) return true;
        using var input = info.OpenRead();
        if (Convert.ToHexStringLower(SHA256.HashData(input)) != file.Sha256) return false;
        _checked[info.FullName] = stamp;
        return true;
    }

    private string? Resolve(SpeechVoiceManifest? package)
    {
        if (package is null)
        {
            var cpu = new FileInfo(Path.Combine(appDirectory, SpeechVoiceManifest.Cpu));
            return cpu.Exists && cpu.Length > 0 && !cpu.Attributes.HasFlag(FileAttributes.ReparsePoint)
                ? appDirectory : null;
        }
        // Reuse an in-place upgrade's native files only when both exactly match the new release.
        if (package.Files.Where(f => f.Name == SpeechVoiceManifest.Cpu || f.Name == SpeechVoiceManifest.Vulkan)
                .All(f => Matches(appDirectory, f))) return appDirectory;
        var target = Cache(package);
        if (!Directory.Exists(target)) return null;
        RejectLink(_root);
        RejectLink(Path.GetDirectoryName(target)!);
        RejectLink(target);
        return package.Files.All(f => Matches(target, f)) ? target : null;
    }

    internal bool VulkanAvailable => File.Exists(Path.Combine(appDirectory, SpeechVoiceManifest.FileName)) ||
        File.Exists(Path.Combine(appDirectory, SpeechVoiceManifest.Vulkan));

    internal SpeechPackInfo Inspect()
    {
        try
        {
            var package = ReadManifest();
            var ready = Resolve(package) != null;
            var bytes = package?.Size ?? 0;
            var local = ready || package == null || OfflineArchive(package) != null;
            return new(ready, bytes, local ? 0 : bytes, ready || package != null);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException)
        { return new(false, 0, 0, false); }
    }

    internal nint Load(bool vulkan)
    {
        var package = ReadManifest();
        var directory = Resolve(package) ?? throw new DllNotFoundException();
        var name = vulkan ? SpeechVoiceManifest.Vulkan : SpeechVoiceManifest.Cpu;
        var path = Path.Combine(directory, name);
        RejectLink(path);
        using var stream = File.OpenRead(path);
        // Never rely on the passive UI's file-stamp cache to authorize execution.
        if (package != null && Convert.ToHexStringLower(SHA256.HashData(stream)) !=
            package.Files.Single(f => f.Name == name).Sha256) throw new InvalidDataException();
        return NativeLibrary.Load(path, typeof(SpeechVoice).Assembly, DllImportSearchPath.System32);
    }

    private sealed class TransferProgress(IProgress<double> progress) : IProgress<double>
    {
        public void Report(double percent) => progress.Report(percent * .0095);
    }

    internal async Task InstallAsync(IProgress<double> progress, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var package = ReadManifest();
            _checked.Clear();
            if (Resolve(package) != null) { progress.Report(1); return; }
            if (package == null) throw new InvalidDataException("Qwen3-TTS runtime manifest missing.");
            var target = Cache(package);
            var parent = Path.GetDirectoryName(target)!;
            Directory.CreateDirectory(_root);
            RejectLink(_root);
            Directory.CreateDirectory(parent);
            RejectLink(parent);
            await using var installLock = new FileStream(Path.Combine(parent, "install.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            if (Resolve(package) != null) { progress.Report(1); return; }
            var stage = Path.Combine(parent, ".install-" + Guid.NewGuid().ToString("N"));
            var download = stage + ".zip";
            try
            {
                var archive = OfflineArchive(package);
                if (archive == null)
                {
                    await GitHubReleaseUpdateService.DownloadAssetAsync(client ?? GitHub, package.DownloadUri, package.Size,
                        package.Sha256, download, new TransferProgress(progress), token).ConfigureAwait(false);
                    archive = download;
                }
                else progress.Report(.95);
                token.ThrowIfCancellationRequested();
                RejectLink(archive);
                Directory.CreateDirectory(stage);
                RejectLink(stage);
                await ExtractAsync(package, archive, stage, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (Directory.Exists(target))
                {
                    RejectLink(target);
                    Directory.Move(target, target + ".incomplete-" + Guid.NewGuid().ToString("N"));
                }
                Directory.Move(stage, target);
                _checked.Clear();
                progress.Report(1);
            }
            finally
            {
                if (File.Exists(download)) File.Delete(download);
                if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
            }
        }
        finally { _gate.Release(); }
    }

    private static async Task ExtractAsync(SpeechVoiceManifest package, string archive, string stage,
        CancellationToken token)
    {
        await using var file = File.OpenRead(archive);
        if (file.Length != package.Size ||
            Convert.ToHexStringLower(await SHA256.HashDataAsync(file, token)) != package.Sha256)
            throw new InvalidDataException("Qwen3-TTS runtime archive checksum mismatch.");
        file.Position = 0;
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        var expected = package.Files.ToDictionary(f => f.Name, StringComparer.Ordinal);
        if (zip.Entries.Count != expected.Count) throw new InvalidDataException();
        var buffer = new byte[131072];
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!expected.Remove(entry.FullName, out var item) || entry.Length != item.Size ||
                ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000)
                throw new InvalidDataException("Unexpected Qwen3-TTS runtime archive member.");
            await using var input = entry.Open();
            await using var output = new FileStream(Path.Combine(stage, item.Name), FileMode.CreateNew, FileAccess.Write,
                FileShare.None, buffer.Length, FileOptions.Asynchronous);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long written = 0;
            int n;
            while ((n = await input.ReadAsync(buffer, token)) > 0)
            {
                if ((written += n) > item.Size) throw new InvalidDataException();
                digest.AppendData(buffer, 0, n);
                await output.WriteAsync(buffer.AsMemory(0, n), token);
            }
            if (written != item.Size || Convert.ToHexStringLower(digest.GetHashAndReset()) != item.Sha256)
                throw new InvalidDataException("Qwen3-TTS runtime component checksum mismatch.");
        }
    }
}
