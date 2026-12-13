using System.Reflection;
using System.Text.Json;

namespace PingYi.Infrastructure;

public sealed record ReleaseUpdateInfo(
    Version CurrentVersion,
    Version LatestVersion,
    Uri ReleasePage,
    bool IsUpdateAvailable,
    ReleasePackage? Package = null);

public sealed record ReleasePackage(Version Version, string FileName, long Bytes, string Sha256)
{
    public Uri DownloadUri => new($"https://github.com/qingshihuan/pingyi/releases/download/v{Version}/{FileName}");
    internal static string FileFor(Version version) => $"PingYi-Complete-{version}-" +
        (OperatingSystem.IsWindows() ? "win-x64.zip" : "linux-x64.tar.gz");

    internal bool Valid => Version.Build >= 0 && Version.Revision == -1 && FileName == FileFor(Version)
        && Bytes is > 0 and <= 536870912 && Sha256.Length == 64 && Sha256.All(char.IsAsciiHexDigit);
}

/// <summary>
/// Checks the official release feed on request or at opt-in startup.
/// Preparing a portable package is a separate, explicit user action.
/// </summary>
public sealed partial class GitHubReleaseUpdateService(HttpClient httpClient)
{
    private static readonly Uri LatestReleaseEndpoint =
        new("https://api.github.com/repos/qingshihuan/pingyi/releases/latest");

    public async Task<ReleaseUpdateInfo> CheckAsync(CancellationToken cancellationToken = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(40));
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseEndpoint);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        using var response = await httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            deadline.Token);
        response.EnsureSuccessStatusCode();

        var content = await RuntimeDownloader.ReadBoundedAsync(response.Content, 2_097_152, deadline.Token);
        using var document = JsonDocument.Parse(content);
        var root = document.RootElement;
        var tag = root.GetProperty("tag_name").GetString();
        var pageValue = root.GetProperty("html_url").GetString();
        if (!TryParseVersion(tag, out var latest) ||
            !Uri.TryCreate(pageValue, UriKind.Absolute, out var releasePage) ||
            latest.Build < 0 || latest.Revision != -1 || tag != $"v{latest}" ||
            pageValue != $"https://github.com/qingshihuan/pingyi/releases/tag/{tag}" ||
            (root.TryGetProperty("draft", out var draft) && draft.ValueKind != JsonValueKind.False) ||
            (root.TryGetProperty("prerelease", out var preview) && preview.ValueKind != JsonValueKind.False))
        {
            throw new InvalidDataException("The GitHub release response is incomplete.");
        }

        var current = GetCurrentVersion();
        ReleasePackage? package = null;
        if (latest > current && root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = ReleasePackage.FileFor(latest);
                if (!asset.TryGetProperty("name", out var file) || file.GetString() != name) continue;
                if (package is not null) throw new InvalidDataException("Duplicate update package.");
                if (!asset.TryGetProperty("digest", out var digest) ||
                    digest.GetString() is not { } hash || !hash.StartsWith("sha256:", StringComparison.Ordinal) ||
                    !asset.TryGetProperty("size", out var size) || !size.TryGetInt64(out var bytes)) continue;
                var candidate = new ReleasePackage(latest, name, bytes, hash[7..]);
                if (candidate.Valid && asset.TryGetProperty("browser_download_url", out var url) &&
                    url.GetString() == candidate.DownloadUri.AbsoluteUri) package = candidate;
            }
        }
        return new ReleaseUpdateInfo(current, latest, releasePage, latest > current, package);
    }

    public static Version GetCurrentVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(GitHubReleaseUpdateService).Assembly;
        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        if (TryParseVersion(informational, out var parsed))
        {
            return parsed;
        }

        return assembly.GetName().Version ?? new Version(0, 0, 0);
    }

    public static bool TryParseVersion(string? value, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var normalized = value.Trim().TrimStart('v', 'V');
        var metadata = normalized.IndexOfAny(['-', '+']);
        if (metadata >= 0)
        {
            normalized = normalized[..metadata];
        }

        return Version.TryParse(normalized, out version!);
    }
}
