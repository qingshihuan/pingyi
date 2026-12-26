using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using PingYi.Infrastructure;

namespace PingYi.Core.Tests;

public sealed class DesktopUpdateTests : IDisposable
{
    private static readonly Version Next = new(99, 4, 2);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PingYi-updates-" + Guid.NewGuid().ToString("N"));

    private sealed class Feed(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Null(request.Headers.Authorization);
            return Task.FromResult(handler(request));
        }
    }

    private static ReleasePackage Package(byte[] bytes) =>
        new(Next, ReleasePackage.FileFor(Next), bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));

    private static HttpResponseMessage Release(ReleasePackage package, string? url = null, bool preview = false) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                tag_name = "v99.4.2", html_url = "https://github.com/qingshihuan/pingyi/releases/tag/v99.4.2",
                draft = false, prerelease = preview, assets = new[]
                {
                    new { name = package.FileName, size = package.Bytes, digest = "sha256:" + package.Sha256,
                        browser_download_url = url ?? package.DownloadUri.AbsoluteUri }
                }
            }))
        };

    [Fact]
    public async Task Check_selects_only_the_matching_official_package_without_downloading()
    {
        var package = Package([4, 5, 6]);
        var calls = 0;
        using var client = new HttpClient(new Feed(request =>
        {
            calls++;
            Assert.Equal("api.github.com", request.RequestUri!.Host);
            return Release(package);
        }));
        var update = await new GitHubReleaseUpdateService(client).CheckAsync();
        Assert.Equal(package, update.Package);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("http://github.com/qingshihuan/pingyi/releases/download/v99.4.2/test.zip")]
    [InlineData("https://github.com/other/repo/releases/download/v99.4.2/test.zip")]
    [InlineData("https://example.invalid/archive.zip")]
    public async Task Wrong_package_source_only_allows_viewing_the_release(string url)
    {
        using var client = new HttpClient(new Feed(_ => Release(Package([1]), url)));
        Assert.Null((await new GitHubReleaseUpdateService(client).CheckAsync()).Package);
    }

    [Fact]
    public async Task No_automatic_update_of_prereleases_or_unknown_digests()
    {
        using var preview = new HttpClient(new Feed(_ => Release(Package([1]), preview: true)));
        await Assert.ThrowsAsync<InvalidDataException>(() => new GitHubReleaseUpdateService(preview).CheckAsync());
        using var invalid = new HttpClient(new Feed(_ => Release(Package([1]) with { Sha256 = "unused" })));
        Assert.Null((await new GitHubReleaseUpdateService(invalid).CheckAsync()).Package);
    }

    [Theory]
    [InlineData("https://attacker.invalid/")]
    [InlineData("http://release-assets.githubusercontent.com/file")]
    [InlineData("https://user@release-assets.githubusercontent.com/file")]
    public async Task Unexpected_redirect_is_not_followed(string location)
    {
        var calls = 0;
        using var client = new HttpClient(new Feed(_ =>
        {
            calls++;
            return new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(location) } };
        }));
        var updates = new DesktopUpdates(_root, new(0, 1, 0));
        await Assert.ThrowsAsync<InvalidDataException>(() => updates.PrepareAsync(
            new(client), Package([1]), null, default));
        Assert.Equal(1, calls);
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Failed_download_preserves_the_active_version_and_deletes_the_stage(int count)
    {
        Directory.CreateDirectory(_root);
        var pointer = Path.Combine(_root, "active");
        await File.WriteAllTextAsync(pointer, "previous");
        using var client = new HttpClient(new Feed(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[count]) }));
        var updates = new DesktopUpdates(_root, new(1, 0, 0));
        await Assert.ThrowsAsync<InvalidDataException>(() => updates.PrepareAsync(new(client), Package([1, 2, 3]), null, default));
        Assert.Equal("previous", await File.ReadAllTextAsync(pointer));
        Assert.Equal(pointer, Assert.Single(Directory.GetFileSystemEntries(_root)));
    }

    [Fact]
    public async Task Official_cdn_transfer_checks_the_full_hash_and_size()
    {
        Directory.CreateDirectory(_root);
        byte[] bytes = [1, 2, 3];
        var source = Package(bytes);
        var path = Path.Combine(_root, "package");
        using var client = new HttpClient(new Feed(request => request.RequestUri == source.DownloadUri
            ? new(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://release-assets.githubusercontent.com/demo") } }
            : new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }));
        await new GitHubReleaseUpdateService(client).DownloadPackageAsync(source, path, null, default);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task Downgrades_cancel_and_invalid_pointers_never_start_a_package()
    {
        using var client = new HttpClient(new Feed(_ => throw new InvalidOperationException("Unexpected download")));
        var updates = new DesktopUpdates(_root, Next);
        await Assert.ThrowsAsync<InvalidDataException>(() => updates.PrepareAsync(new(client), Package([1]), null, default));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new DesktopUpdates(_root, new(0, 1, 0)).PrepareAsync(new(client), Package([1]), null, cancelled.Token));
        Assert.Null(updates.Resolve("../PingYi.App"));
        Assert.Null(updates.Resolve($"99.4.2-{Guid.NewGuid():N}"));
        Assert.False(updates.Activate($"99.4.2-{Guid.NewGuid():N}", _root));
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task A_different_assembly_with_a_matching_version_cannot_be_activated()
    {
        // The folder looks complete but contains the infrastructure assembly in place of the app.
        var bytes = await File.ReadAllBytesAsync(typeof(DesktopUpdates).Assembly.Location);
        var version = typeof(DesktopUpdates).Assembly.GetName().Version!.ToString(3);
        var server = OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server";
        var app = OperatingSystem.IsWindows() ? "PingYi.App.exe" : "PingYi.App";
        var id = $"{version}-{Guid.NewGuid():N}";
        var directory = Path.Combine(_root, id);
        Directory.CreateDirectory(directory);
        foreach (var relative in new[] { app, "PingYi.App.deps.json", "PingYi.App.runtimeconfig.json",
                     "PingYi.Core.dll", "PingYi.Infrastructure.dll", $"llama-runtime/cpu/{server}", $"llama-runtime/vulkan/{server}" })
        {
            var path = Path.Combine(directory, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, "test");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }
        await File.WriteAllTextAsync(Path.Combine(directory, "pingyi-complete.edition"), "PingYi Complete");
        await File.WriteAllBytesAsync(Path.Combine(directory, "PingYi.App.dll"), bytes);
        var updates = new DesktopUpdates(_root, Version.Parse(version));
        Assert.Throws<InvalidDataException>(() => updates.Activate(id, directory));
        Assert.False(File.Exists(Path.Combine(_root, "active")));
    }

    [Fact]
    public async Task Published_linux_package_activates_after_startup()
    {
        // Run only in the release job, after building the real tarball and starting a private X11 display.
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("PINGYI_TEST_LINUX_VERSION") is not { } tag)
            return;
        var version = Version.Parse(tag);
        var name = ReleasePackage.FileFor(version);
        var archive = Path.Combine(Environment.GetEnvironmentVariable("GITHUB_WORKSPACE")!, "artifacts", name);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var token = deadline.Token;
        await using var file = File.OpenRead(archive);
        var digest = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
        var package = new ReleasePackage(version, name, file.Length, digest);
        using var client = new HttpClient(new Feed(_ => new(HttpStatusCode.OK) { Content = new StreamContent(File.OpenRead(archive)) }));
        var config = Path.Combine(_root, "config", "pingyi-complete");
        var data = Path.Combine(_root, "data", "pingyi-complete");
        var builds = Path.Combine(data, "app-updates", "linux-x64");
        var pointer = Path.Combine(builds, "active");
        Directory.CreateDirectory(config);
        Directory.CreateDirectory(Path.Combine(data, "models"));
        var settings = Path.Combine(config, "settings.json");
        var speech = Path.Combine(config, "speech-options.txt");
        const string previousVoice = "XAsr\nMelo\nSerena\n125\n";
        var marker = Path.Combine(data, "models", "test-marker");
        const string initial = """{"schemaVersion":16,"initialSetupCompleted":true,"uiLanguage":"en-US","checkForUpdates":false}""";
        await File.WriteAllTextAsync(settings, initial, token);
        await File.WriteAllTextAsync(speech, previousVoice, token);
        await File.WriteAllTextAsync(marker, "keep", token);

        var launcher = new DesktopUpdates(builds, new(0, 0, 0));
        var id = await launcher.PrepareAsync(new(client), package, null, token);
        Assert.False(File.Exists(pointer));
        var start = new ProcessStartInfo(launcher.Resolve(id)!) { UseShellExecute = false };
        start.Environment.Remove("PINGYI_CONFIG_DIR");
        start.Environment.Remove("PINGYI_MODEL_DIR");
        start.Environment["XDG_CONFIG_HOME"] = Path.Combine(_root, "config");
        start.Environment["XDG_DATA_HOME"] = Path.Combine(_root, "data");
        start.ArgumentList.Add(DesktopUpdates.ActivationPrefix + id);
        start.ArgumentList.Add("--settings");
        using var app = Process.Start(start)!;
        try
        {
            while (!app.HasExited && !File.Exists(pointer)) await Task.Delay(100, token);
            Assert.False(app.HasExited);
            Assert.Equal(id, await File.ReadAllTextAsync(pointer, token));
            Assert.Equal(initial, await File.ReadAllTextAsync(settings, token));
            Assert.Equal(previousVoice, await File.ReadAllTextAsync(speech, token));
            Assert.False(Directory.Exists(Path.Combine(data, "models", "speech")));
            Assert.Equal("keep", await File.ReadAllTextAsync(marker, token));
        }
        finally
        {
            if (!app.HasExited) app.Kill(entireProcessTree: true);
            await app.WaitForExitAsync();
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
