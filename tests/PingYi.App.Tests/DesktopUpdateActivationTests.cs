using PingYi.Infrastructure;
using Xunit;

namespace PingYi.App.Tests;

public sealed class DesktopUpdateActivationTests
{
    [Fact]
    public void Staged_app_only_becomes_active_after_it_confirms_its_own_directory()
    {
        using var root = new TemporaryDirectory();
        var app = typeof(App).Assembly;
        var version = Version.Parse(app.GetName().Version!.ToString(3));
        var current = new DesktopUpdates(root.Path, version);
        var installed = new DesktopUpdates(root.Path, new(0, 0, 0));
        var executable = OperatingSystem.IsWindows() ? "PingYi.App.exe" : "PingYi.App";
        var server = OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server";
        var id = $"{version}-{Guid.NewGuid():N}";
        var directory = Path.Combine(root.Path, id);
        var active = Path.Combine(root.Path, "active");
        var previous = Path.Combine(root.Path, "previous");
        var old = $"0.0.0-{Guid.NewGuid():N}";
        File.WriteAllText(active, old);
        foreach (var relative in new[] { executable, "PingYi.App.deps.json", "PingYi.App.runtimeconfig.json",
                     "PingYi.Core.dll", "PingYi.Infrastructure.dll", $"llama-runtime/cpu/{server}", $"llama-runtime/vulkan/{server}" })
        {
            var path = Path.Combine(directory, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "test");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }
        File.WriteAllText(Path.Combine(directory, "pingyi-complete.edition"), "PingYi Complete");
        File.Copy(app.Location, Path.Combine(directory, "PingYi.App.dll"));

        Assert.Equal(Path.Combine(directory, executable), installed.Resolve(id));
        Assert.Null(current.Resolve(id));
        Assert.False(current.Activate(id, root.Path));
        Assert.Equal(old, File.ReadAllText(active));
        Assert.True(current.Activate(id, directory));
        Assert.Equal(id, File.ReadAllText(active));
        Assert.Equal(old, File.ReadAllText(previous));
        installed.DiscardUnlaunched(id);
        Assert.True(Directory.Exists(directory));
        var newer = $"99.0.0-{Guid.NewGuid():N}";
        File.WriteAllText(active, newer);
        Assert.False(current.Activate(id, directory));
        Assert.Equal(newer, File.ReadAllText(active));
        installed.DiscardUnlaunched(id);
        Assert.False(Directory.Exists(directory));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("pingyi-update-test-");
        public string Path => _folder.FullName;
        public void Dispose() => _folder.Delete(recursive: true);
    }
}
