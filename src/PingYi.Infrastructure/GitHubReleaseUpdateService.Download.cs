using System.Net;
using System.Security.Cryptography;

namespace PingYi.Infrastructure;

public sealed partial class GitHubReleaseUpdateService
{
    // The application's shared handler disables automatic redirects and never sends model credentials.
    internal async Task DownloadPackageAsync(ReleasePackage package, string destination,
        IProgress<double>? progress, CancellationToken token)
    {
        if (!package.Valid) throw new InvalidDataException("Invalid update package.");
        await DownloadAssetAsync(httpClient, package.DownloadUri, package.Bytes, package.Sha256, destination, progress, token);
    }

    // Only application-owned GitHub releases. Expected size and hash come from the
    // validated release metadata or the component manifest shipped with the app.
    internal static async Task DownloadAssetAsync(HttpClient client, Uri uri, long bytes, string sha256,
        string destination, IProgress<double>? progress, CancellationToken token)
    {
        if (uri is not { IsAbsoluteUri: true, Scheme: "https", Host: "github.com", IsDefaultPort: true,
                UserInfo: "", Query: "", Fragment: "" } ||
            !uri.AbsolutePath.StartsWith("/qingshihuan/pingyi/releases/download/", StringComparison.Ordinal) ||
            bytes <= 0 || sha256.Length != 64 || !sha256.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Invalid GitHub asset.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(30));
        for (var redirect = 0; redirect < 5; redirect++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.RequestMessage?.RequestUri is { } effective && effective != uri)
                throw new InvalidDataException("Unexpected automatic redirect.");
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                var next = response.Headers.Location;
                if (next is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo: "", Fragment: "" } ||
                    next.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com"))
                    throw new InvalidDataException("Unexpected GitHub asset host.");
                uri = next;
                continue;
            }
            if (response.StatusCode != HttpStatusCode.OK ||
                (response.Content.Headers.ContentLength is { } size && size != bytes))
                throw new InvalidDataException("Unexpected package size or status.");

            await using var input = await response.Content.ReadAsStreamAsync(deadline.Token);
            await using var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            var buffer = new byte[131072];
            long total = 0;
            var lastPercent = -1;
            while (true)
            {
                idle.CancelAfter(TimeSpan.FromSeconds(45));
                var count = await input.ReadAsync(buffer, idle.Token);
                if (count == 0) break;
                if ((total += count) > bytes) throw new InvalidDataException("Excess update data.");
                digest.AppendData(buffer, 0, count);
                await file.WriteAsync(buffer.AsMemory(0, count), idle.Token);
                var percent = (int)(total * 100 / bytes);
                if (lastPercent != percent) progress?.Report(lastPercent = percent);
            }
            if (total != bytes ||
                !Convert.ToHexString(digest.GetHashAndReset()).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Update package integrity check failed.");
            return;
        }
        throw new InvalidDataException("Too many redirects.");
    }
}
