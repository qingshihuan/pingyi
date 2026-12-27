using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using PingYi.Infrastructure;

namespace PingYi.Core.Tests;

public sealed class SpeechVoiceRuntimeTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("pingyi-voice-");
    private string App => _root.CreateSubdirectory("app").FullName;
    private string Data => _root.CreateSubdirectory("data").FullName;
    private string Cache => Path.Combine(Data, "speech-runtime");
    private string Manifest => Path.Combine(App, SpeechVoiceManifest.FileName);
    private const string Version = "0.11.3-local.2";
    private static string Name(string version) => $"PingYi-QwenTTS-{version}-{SpeechVoiceManifest.Rid}.zip";
    private static readonly string[] Names = [SpeechVoiceManifest.Cpu, SpeechVoiceManifest.Vulkan,
        "LICENSE-PingYi.txt", "LICENSE-ggml.txt", "LICENSE-qwentts.txt"];

    private sealed class Feed(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Null(request.Headers.Authorization);
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(send(request));
        }
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static (SpeechVoiceManifest Manifest, byte[] Bytes) Fixture(string change = "")
    {
        using var file = new MemoryStream();
        var files = new List<SpeechVoiceFile>();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (int i = 0; i < Names.Length; ++i)
            {
                var name = Names[i];
                byte[] content = [(byte)(i + 1), 2, 3, 4];
                files.Add(new(name, content.Length, Hash(content)));
                var entry = zip.CreateEntry(i != 0 ? name : change switch
                {
                    "traversal" => "../outside",
                    "duplicate" => Names[1],
                    _ => name
                });
                if (i == 0 && change == "link") entry.ExternalAttributes = unchecked((int)0xa0000000);
                if (i == 0 && change == "content") content[1]++;
                using var output = entry.Open();
                output.Write(content);
            }
        }
        var bytes = file.ToArray();
        if (change == "archive") bytes[0]++;
        return (new(1, Version, SpeechVoiceManifest.Rid, Name(Version), bytes.Length,
            change == "archive" ? Hash([0]) : Hash(bytes), files.ToArray()), bytes);
    }

    private void Write(SpeechVoiceManifest package) =>
        File.WriteAllText(Manifest, JsonSerializer.Serialize(package, SpeechVoiceJsonContext.Default.SpeechVoiceManifest));

    private sealed class Meter : IProgress<double>
    {
        public readonly List<double> Values = [];
        public void Report(double value) => Values.Add(value);
    }

    [Fact]
    public async Task Only_explicit_install_downloads_a_pinned_GitHub_asset_and_hot_updates_reuse_matching_files()
    {
        var (manifest, bytes) = Fixture();
        Write(manifest);
        int requests = 0;
        using var client = new HttpClient(new Feed(request =>
        {
            requests++;
            Assert.Equal($"https://github.com/qingshihuan/pingyi/releases/download/v{Version}/{Name(Version)}",
                request.RequestUri!.AbsoluteUri);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        }));
        var store = new SpeechVoiceStore(App, Data, client);
        Assert.Equal(new SpeechPackInfo(false, bytes.Length, bytes.Length), store.Inspect());
        Assert.Throws<DllNotFoundException>(() => store.Load(false));
        Assert.Equal(0, requests);
        Assert.False(Directory.Exists(Cache));
        var progress = new Meter();
        await Task.WhenAll(store.InstallAsync(progress, default), store.InstallAsync(progress, default));
        Assert.Equal(1, requests);
        Assert.Equal(1, progress.Values.Last());
        Assert.All(progress.Values, value => Assert.InRange(value, 0, 1));
        Assert.Equal(new SpeechPackInfo(true, bytes.Length, 0), store.Inspect());
        const string next = "0.11.4";
        Write(manifest with { Asset = Name(next), Version = next, Sha256 = Hash([2]) });
        var updated = new SpeechVoiceStore(App, Data, client);
        Assert.True(updated.Inspect().Installed);
        await updated.InstallAsync(progress, default);
        Assert.Equal(1, requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Offline_install_repairs_corrupt_local_files_and_never_writes_the_app_directory(bool nextToApp)
    {
        var (package, bytes) = Fixture();
        Write(package);
        Directory.CreateDirectory(Cache);
        var zip = Path.Combine(nextToApp ? App : Cache, package.Asset);
        File.WriteAllBytes(zip, bytes);
        using var client = new HttpClient(new Feed(_ => throw new InvalidOperationException()));
        var store = new SpeechVoiceStore(App, Data, client);
        Assert.Equal(new SpeechPackInfo(false, bytes.Length, 0), store.Inspect());
        await store.InstallAsync(new Meter(), default);
        Assert.True(store.Inspect().Installed);
        var cpu = Path.Combine(Cache, package.Runtime, package.DirectoryId, SpeechVoiceManifest.Cpu);
        Assert.True(File.Exists(cpu));
        Assert.False(File.Exists(Path.Combine(App, SpeechVoiceManifest.Cpu)));
        var stamp = File.GetLastWriteTimeUtc(cpu);
        File.WriteAllBytes(cpu, [0, 0, 0, 0]);
        File.SetLastWriteTimeUtc(cpu, stamp);
        // Even a replaced library with identical size and timestamps fails before the native loader runs.
        Assert.Throws<InvalidDataException>(() => store.Load(false));
        Assert.False(new SpeechVoiceStore(App, Data, client).Inspect().Installed);
        await store.InstallAsync(new Meter(), default);
        Assert.Equal(package.Files[0].Sha256, Hash(File.ReadAllBytes(cpu)));
        Assert.Equal(bytes, File.ReadAllBytes(zip));
    }

    [Fact]
    public async Task Identical_offline_asset_from_an_older_release_is_reused_without_network()
    {
        var (manifest, bytes) = Fixture();
        Write(manifest);
        Directory.CreateDirectory(Cache);
        using var client = new HttpClient(new Feed(_ => throw new InvalidOperationException()));
        File.WriteAllBytes(Path.Combine(Cache, Name("0.9.0")), new byte[bytes.Length]);
        var store = new SpeechVoiceStore(App, Data, client);
        Assert.Equal(bytes.Length, store.Inspect().RemainingBytes);
        File.WriteAllBytes(Path.Combine(Cache, Name("0.10.1")), bytes);
        Assert.Equal(0, store.Inspect().RemainingBytes);
        await store.InstallAsync(new Meter(), default);
        Assert.True(store.Inspect().Installed);
    }

    [Fact]
    public async Task Old_bundled_libraries_work_offline_and_a_manifest_requires_both_to_match()
    {
        var (package, _) = Fixture();
        using var client = new HttpClient(new Feed(_ => throw new InvalidOperationException()));
        var store = new SpeechVoiceStore(App, Data, client);
        Assert.False(store.Inspect().Supported);
        File.WriteAllBytes(Path.Combine(App, SpeechVoiceManifest.Cpu), [1, 2, 3, 4]);
        Assert.True(store.Inspect().Installed);
        Assert.False(store.VulkanAvailable);
        Write(package);
        Assert.False(store.Inspect().Installed);
        File.WriteAllBytes(Path.Combine(App, SpeechVoiceManifest.Vulkan), [1, 2, 3, 4]);
        Assert.False(store.Inspect().Installed);
        File.WriteAllBytes(Path.Combine(App, SpeechVoiceManifest.Vulkan), [2, 2, 3, 4]);
        await store.InstallAsync(new Meter(), default);
        Assert.True(store.Inspect().Installed);
        Assert.False(Directory.Exists(Cache));
    }

    [Theory]
    [InlineData("traversal")]
    [InlineData("duplicate")]
    [InlineData("link")]
    [InlineData("content")]
    [InlineData("archive")]
    public async Task Rejects_wrong_archive_or_members_and_removes_staging(string change)
    {
        var (package, bytes) = Fixture(change);
        Write(package);
        File.WriteAllBytes(Path.Combine(App, package.Asset), bytes);
        var store = new SpeechVoiceStore(App, Data);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.InstallAsync(new Meter(), default));
        Assert.False(store.Inspect().Installed);
        Assert.Empty(Directory.GetDirectories(Path.Combine(Cache, package.Runtime)));
        Assert.Empty(_root.EnumerateFiles("outside", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Rejects_untrusted_manifest_fields_before_any_network_or_loading()
    {
        var (package, _) = Fixture();
        using var client = new HttpClient(new Feed(_ => throw new InvalidOperationException()));
        var store = new SpeechVoiceStore(App, Data, client);
        foreach (var bad in new[] { package with { Runtime = "wrong" }, package with { SchemaVersion = 2 },
            package with { Version = "../app", Asset = Name("../app") }, package with { Asset = "../" + package.Asset },
            package with { Size = 0 }, package with { Sha256 = "invalid" }, package with { Files = [.. package.Files, package.Files[0]] },
            package with { Files = [package.Files[0] with { Name = "../outside" }, .. package.Files.Skip(1)] } })
        {
            Write(bad);
            Assert.False(store.Inspect().Supported);
            await Assert.ThrowsAsync<InvalidDataException>(() => store.InstallAsync(new Meter(), default));
        }
        Assert.False(Directory.Exists(Cache));
    }

    [Fact]
    public async Task Failed_or_cancelled_install_never_activates_the_component()
    {
        var (package, bytes) = Fixture();
        Write(package);
        using var client = new HttpClient(new Feed(_ =>
            new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[bytes.Length]) }));
        var store = new SpeechVoiceStore(App, Data, client);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.InstallAsync(new Meter(), new(true)));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.InstallAsync(new Meter(), default));
        Assert.False(store.Inspect().Installed);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Cache, ".install-*", SearchOption.AllDirectories));
    }

    public void Dispose() => _root.Delete(recursive: true);
}
