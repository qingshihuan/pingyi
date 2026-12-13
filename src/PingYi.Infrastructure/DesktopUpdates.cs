using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace PingYi.Infrastructure;

/// <summary>Per-user Complete builds. The installed executable remains the stable entry point.</summary>
public sealed class DesktopUpdates
{
    private readonly string _root;
    private readonly Version _current;
    private string ActiveFile => Path.Combine(_root, "active");
    private static string Executable => OperatingSystem.IsWindows() ? "PingYi.App.exe" : "PingYi.App";

    internal DesktopUpdates(string root, Version current)
    {
        _root = Path.GetFullPath(root);
        _current = current;
    }

    public static DesktopUpdates? ForPublishedApp()
    {
        // Do not delegate elevated processes, debug builds, or dotnet hosts to a user-writable application.
        if (Environment.IsPrivilegedProcess || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            !(OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) ||
            Path.GetFileName(Environment.ProcessPath) != Executable ||
            !File.Exists(Path.Combine(AppContext.BaseDirectory, "pingyi-complete.edition"))) return null;
        var root = Path.Combine(AppDataPaths.ResolveDirectories().Data, "app-updates",
            OperatingSystem.IsWindows() ? "win-x64" : "linux-x64");
        return new DesktopUpdates(root, GitHubReleaseUpdateService.GetCurrentVersion());
    }

    public async Task<string> PrepareAsync(GitHubReleaseUpdateService service, ReleasePackage package,
        IProgress<double>? progress, CancellationToken token)
    {
        if (!package.Valid || package.Version <= _current) throw new InvalidDataException("Invalid update version.");
        Directory.CreateDirectory(_root);
        RejectLink(_root);
        var id = $"{package.Version}-{Guid.NewGuid():N}";
        var archive = Path.Combine(_root, id + ".download");
        var folder = Path.Combine(_root, id);
        if (Directory.Exists(folder)) throw new IOException("Update folder is already in use.");
        try
        {
            await service.DownloadPackageAsync(package, archive, progress, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            await SafeRuntimeArchive.ExtractAsync(archive, package.FileName, folder, token).ConfigureAwait(false);
            ValidateFolder(folder, package.Version);
            token.ThrowIfCancellationRequested();
            return id;
        }
        catch
        {
            RemoveBuild(id);
            throw;
        }
        finally { try { File.Delete(archive); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    private static bool ParseId(string? id, out Version version)
    {
        version = new Version();
        if (id is null || id.Length is < 38 or > 72) return false;
        var parts = id.Split('-');
        return parts.Length == 2 && Guid.TryParseExact(parts[1], "N", out _) &&
            Version.TryParse(parts[0], out version!) && version.Build >= 0 && version.Revision == -1 &&
            parts[0] == version.ToString();
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Linked update paths are not supported.");
    }

    internal static void ValidateFolder(string folder, Version expected)
    {
        RejectLink(folder);
        var server = OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server";
        foreach (var relative in new[] { Executable, "PingYi.App.dll", "PingYi.App.deps.json", "PingYi.App.runtimeconfig.json",
                     "PingYi.Core.dll", "PingYi.Infrastructure.dll", "pingyi-complete.edition",
                     $"llama-runtime/cpu/{server}", $"llama-runtime/vulkan/{server}" })
        {
            var path = Path.Combine(folder, relative);
            if (!File.Exists(path) || new FileInfo(path).Length == 0) throw new InvalidDataException("Incomplete application package.");
            RejectLink(path);
            if (!OperatingSystem.IsWindows() && (relative == Executable || relative.EndsWith(server, StringComparison.Ordinal))
                && !File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserExecute))
                throw new InvalidDataException("Missing executable permissions.");
        }
        var assembly = AssemblyName.GetAssemblyName(Path.Combine(folder, "PingYi.App.dll"));
        if (assembly.Name != "PingYi.App" || assembly.Version?.ToString(3) != expected.ToString() ||
            File.ReadAllText(Path.Combine(folder, "pingyi-complete.edition")).Trim() != "PingYi Complete")
            throw new InvalidDataException("Unexpected application version or edition.");
    }

    private string? ReadPointer(string path)
    {
        if (!File.Exists(path) || new FileInfo(path).Length > 96) return null;
        RejectLink(path);
        var id = File.ReadAllText(path).Trim();
        return ParseId(id, out _) ? id : null;
    }

    private void WritePointer(string path, string id)
    {
        var temporary = Path.Combine(_root, $"{Guid.NewGuid():N}.tmp");
        File.WriteAllText(temporary, id);
        File.Move(temporary, path, true);
    }

    internal string? Resolve(string id)
    {
        if (!ParseId(id, out var version) || version <= _current) return null;
        RejectLink(_root);
        var folder = Path.Combine(_root, id);
        ValidateFolder(folder, version);
        return Path.Combine(folder, Executable);
    }

    internal bool Activate(string id, string baseDirectory)
    {
        if (!ParseId(id, out var version) || version != _current ||
            !Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory)).Equals(Path.Combine(_root, id),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return false;
        RejectLink(_root);
        ValidateFolder(baseDirectory, version);
        var previousFile = Path.Combine(_root, "previous");
        var previous = ReadPointer(previousFile);
        var old = ReadPointer(ActiveFile);
        if (old == id) return true;
        if (ParseId(old, out var activeVersion) && activeVersion > version) return false;
        if (old is not null) WritePointer(previousFile, old);
        WritePointer(ActiveFile, id);
        if (previous is not null && previous != old && previous != id) RemoveBuild(previous);
        return true;
    }

    private void RemoveBuild(string id)
    {
        if (!ParseId(id, out _)) return;
        try
        {
            var folder = Path.Combine(_root, id);
            if (!Directory.Exists(folder)) return;
            RejectLink(_root);
            RejectLink(folder);
            // Only generated version folders immediately beneath the application's own root are eligible.
            if (Path.GetDirectoryName(folder) == _root) Directory.Delete(folder, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    public void DiscardUnlaunched(string id)
    {
        if (!ParseId(id, out var version) || version <= _current) return;
        try
        {
            if (ReadPointer(ActiveFile) != id && ReadPointer(Path.Combine(_root, "previous")) != id)
                RemoveBuild(id);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    // A desktop shortcut created after an update should still point to the installed Linux launcher.
    public static string? LauncherPath
    {
        get
        {
            var original = Environment.GetEnvironmentVariable("PINGYI_LAUNCHER_PATH");
            return OperatingSystem.IsLinux() && original is not null && Path.IsPathFullyQualified(original)
                && Path.GetFileName(original) == Executable && File.Exists(original) ? original : Environment.ProcessPath;
        }
    }

    private static Process Start(string path, IEnumerable<string> args)
    {
        var info = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)! };
        if (OperatingSystem.IsLinux()) info.Environment["PINGYI_LAUNCHER_PATH"] = LauncherPath;
        foreach (var argument in args) info.ArgumentList.Add(argument);
        return Process.Start(info) ?? throw new IOException("Could not start the update.");
    }

    public bool TryForward(string[] args)
    {
        foreach (var pointer in new[] { ActiveFile, Path.Combine(_root, "previous") })
        {
            try
            {
                var id = ReadPointer(pointer);
                if (id is null) continue;
                if (Resolve(id) is not { } path) return false;
                using var process = Start(path, args);
                return true;
            }
            catch (Exception) { /* A damaged or missing copy must not prevent launching the installed app. */ }
        }
        return false;
    }

    public const string ActivationPrefix = "--activate-pingyi=";

    public bool ConfirmLaunch(string[] args)
    {
        var argument = args.FirstOrDefault(a => a.StartsWith(ActivationPrefix, StringComparison.Ordinal));
        if (argument is null) return true;
        try { return Activate(argument[ActivationPrefix.Length..], AppContext.BaseDirectory); }
        catch (Exception) { return false; }
    }

    // Called only after the former UI has exited and released its single-instance mutex and backend.
    public void Restart(string id)
    {
        try
        {
            var path = Resolve(id) ?? throw new InvalidDataException();
            using var successor = Start(path, [ActivationPrefix + id]);
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromSeconds(45))
            {
                if (ReadPointer(ActiveFile) == id) return;
                if (successor.WaitForExit(200)) break;
            }
            // Never kill a slow startup. Until acknowledgement, the old entry remains active.
            if (!successor.HasExited || ReadPointer(ActiveFile) == id) return;
        }
        catch (Exception) { /* Launch failed. Re-open this build without forwarding. */ }
        DiscardUnlaunched(id);
        using var fallback = Start(Environment.ProcessPath!, ["--update-failed"]);
    }
}
