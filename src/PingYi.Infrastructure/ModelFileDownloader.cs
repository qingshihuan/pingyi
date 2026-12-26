using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace PingYi.Infrastructure;

/// <summary>One download operation, including all components of the selected package.</summary>
internal sealed class ModelFileDownloader(HttpClient client, TimeProvider? timeProvider = null,
    TimeSpan? timeout = null)
{
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(15);
    private const int MinimumBytesPerSecond = 256 * 1024;
    private static readonly TimeSpan SpeedWindow = TimeSpan.FromSeconds(20);

    private bool _usingFallback;

    // A disk error or user cancellation must never cause network retries.
    internal static bool SourceFailed(Exception error) =>
        error is HttpRequestException or InvalidDataException or EndOfStreamException or TimeoutException;

    internal async Task DownloadAsync(Uri primary, Uri? fallback, string path, long size, string sha256,
        Action<long, bool> progress, Action? verifying, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await using var part = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read,
            131072, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (part.Length == size && await MatchesAsync(part, sha256, token))
        {
            verifying?.Invoke();
            return;
        }
        if (part.Length >= size) part.SetLength(0);

        // Stay on the working mirror for subsequent files in this package.
        // If both fail, give a slow but reachable primary one last chance.
        var useMirror = fallback != null && _usingFallback;
        var checkSpeed = !useMirror;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            progress(part.Length, useMirror);
            try
            {
                await TransferAsync(useMirror ? fallback! : primary, part, size, checkSpeed,
                    count => progress(count, useMirror), token);
                verifying?.Invoke();
                if (await MatchesAsync(part, sha256, token))
                {
                    _usingFallback = useMirror;
                    return;
                }
                part.SetLength(0);
                throw new InvalidDataException("模型文件 SHA-256 校验失败。 / Model file SHA-256 mismatch.");
            }
            catch (Exception error) when (!token.IsCancellationRequested && SourceFailed(error) && (useMirror || checkSpeed))
            {
                if (part.Length >= size) part.SetLength(0);
                if (fallback == null)
                {
                    // The legacy ASR archive has no matching mirror. Start the unpacked files there instead.
                    _usingFallback = true;
                    throw;
                }
                useMirror = !useMirror;
                checkSpeed = false;
            }
        }
    }

    private static async Task<bool> MatchesAsync(FileStream part, string hash, CancellationToken token)
    {
        part.Position = 0;
        var actual = await SHA256.HashDataAsync(part, token);
        return string.Equals(Convert.ToHexString(actual), hash, StringComparison.OrdinalIgnoreCase);
    }

    private async Task TransferAsync(Uri source, FileStream part, long size, bool checkSpeed,
        Action<long> report, CancellationToken token)
    {
        using var response = await OpenAsync(source, part.Length, size, token);
        part.Position = response.StatusCode == HttpStatusCode.PartialContent
            ? response.Content.Headers.ContentRange!.From!.Value : 0;
        await using var input = await response.Content.ReadAsStreamAsync(token);
        var buffer = new byte[131072];
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        var start = _clock.GetTimestamp();
        long bytes = 0;
        while (true)
        {
            int count;
            idle.CancelAfter(_timeout);
            try { count = await input.ReadAsync(buffer, idle.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            { throw new TimeoutException("模型下载停滞。 / Model download stalled."); }
            catch (IOException error) { throw new HttpRequestException("模型下载中断。 / Download interrupted.", error); }
            finally { idle.CancelAfter(Timeout.InfiniteTimeSpan); }
            token.ThrowIfCancellationRequested();
            if (count == 0)
            {
                if (part.Position != size)
                    throw new EndOfStreamException("模型下载不完整，可继续下载。 / Incomplete download. Retry to resume.");
                return;
            }
            if (count > size - part.Position)
                throw new InvalidDataException("模型文件超出预期大小。 / Model download exceeds the expected size.");

            // Restart in place if Range was ignored, retaining resumable bytes if interrupted.
            await part.WriteAsync(buffer.AsMemory(0, count), token);
            report(part.Length);
            if (part.Position == size && response.Content.Headers.ContentLength.HasValue) return;
            bytes += count;
            if (!checkSpeed || part.Position == size) continue;
            var elapsed = _clock.GetElapsedTime(start);
            if (elapsed < SpeedWindow) continue;
            if (bytes / elapsed.TotalSeconds < MinimumBytesPerSecond)
                throw new TimeoutException("魔搭下载速度过低。 / ModelScope download is too slow.");
            start = _clock.GetTimestamp();
            bytes = 0;
        }
    }

    private async Task<HttpResponseMessage> OpenAsync(Uri source, long offset, long size, CancellationToken token)
    {
        // A rejected or incorrect range gets only one full request on this source.
        while (true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, source);
            if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(_timeout);
            HttpResponseMessage response;
            try { response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            { throw new TimeoutException("模型下载连接超时。 / Model download connection timed out."); }

            var status = response.StatusCode;
            var range = response.Content.Headers.ContentRange;
            var length = response.Content.Headers.ContentLength;
            if (status == HttpStatusCode.OK && (length is null || length == size)) return response;
            if (status == HttpStatusCode.PartialContent && range?.Unit == "bytes" &&
                range.From == offset && range.To == size - 1 && range.Length == size &&
                (length is null || length == size - offset)) return response;
            response.Dispose();
            if (offset > 0 && status is HttpStatusCode.RequestedRangeNotSatisfiable or HttpStatusCode.PartialContent)
            {
                offset = 0;
                continue;
            }
            if (status is HttpStatusCode.PartialContent or HttpStatusCode.OK)
                throw new InvalidDataException("模型下载长度或范围无效。 / Invalid model download range.");
            throw new HttpRequestException($"模型下载返回 HTTP {(int)status}。 / HTTP {(int)status}", null, status);
        }
    }
}
