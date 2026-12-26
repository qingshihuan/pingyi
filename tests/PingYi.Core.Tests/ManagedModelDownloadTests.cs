using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using PingYi.Core;
using PingYi.Infrastructure;

namespace PingYi.Core.Tests;

public sealed class ManagedModelDownloadTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("pingyi-download-").FullName;
    private string Destination => Path.Combine(_directory, "model.bin");
    private string Partial => Destination + ".partial";
    private static readonly byte[] Payload = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
    private static readonly ManagedModelFile Expected = new("model.bin", Payload.Length,
        Convert.ToHexString(SHA256.HashData(Payload)));

    public void Dispose() => Directory.Delete(_directory, true);

    private sealed class Handler(Func<long?, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(send(request.Headers.Range?.Ranges.Single().From));
    }

    private async Task Download(Func<long?, HttpResponseMessage> send)
    {
        using var client = new HttpClient(new Handler(send));
        await ManagedModelService.DownloadFileAsync(new ModelFileDownloader(client), new Uri("https://example.invalid/model"), null, Destination,
            Expected, 0, Payload.Length, null, CancellationToken.None);
    }

    private static HttpResponseMessage Data(int from = 0)
    {
        var response = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
            { Content = new ByteArrayContent(Payload[from..]) };
        if (from > 0) response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, Payload.Length - 1, Payload.Length);
        return response;
    }

    [Fact]
    public async Task Complete_partial_is_verified_and_promoted_without_a_request()
    {
        File.WriteAllBytes(Partial, Payload);
        await Download(_ => throw new InvalidOperationException("Unexpected request"));
        Assert.Equal(Payload, File.ReadAllBytes(Destination));
        Assert.False(File.Exists(Partial));
    }

    [Fact]
    public async Task Equal_length_wrong_digest_is_replaced_with_verified_bytes()
    {
        File.WriteAllBytes(Partial, new byte[Payload.Length]);
        await Download(from => { Assert.Null(from); return Data(); });
        Assert.Equal(Payload, File.ReadAllBytes(Destination));
    }

    [Theory]
    [InlineData(200, 1)]
    [InlineData(206, 1)]
    [InlineData(416, 2)]
    [InlineData(999, 2)]
    public async Task Resume_checks_range_and_restarts_only_once(int response, int expectedCalls)
    {
        File.WriteAllBytes(Partial, Payload[..40]);
        var calls = 0;
        await Download(from =>
        {
            if (++calls == 1)
            {
                Assert.Equal(40L, from);
                return response switch
                {
                    200 => Data(),
                    206 => Data(40),
                    416 => new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable),
                    _ => Data(41)
                };
            }
            Assert.Null(from);
            return Data();
        });
        Assert.Equal(expectedCalls, calls);
        Assert.Equal(Payload, File.ReadAllBytes(Destination));
    }

    [Fact]
    public async Task Invalid_ranges_cannot_destroy_resumable_bytes_or_loop()
    {
        File.WriteAllBytes(Partial, Payload[..18]);
        var calls = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => Download(_ =>
        {
            Assert.True(++calls <= 2);
            return Data(19);
        }));
        Assert.Equal(2, calls);
        Assert.Equal(Payload[..18], File.ReadAllBytes(Partial));
        Assert.False(File.Exists(Destination));
    }

    [Fact]
    public async Task Oversized_body_is_never_published()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Download(_ => new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new ByteArrayContent(new byte[Payload.Length + 1]) }));
        Assert.False(File.Exists(Destination));
    }
}
