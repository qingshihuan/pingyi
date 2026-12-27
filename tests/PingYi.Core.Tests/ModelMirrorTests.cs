using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using PingYi.Core;
using PingYi.Infrastructure;

namespace PingYi.Core.Tests;

public sealed class ModelMirrorTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("pingyi-mirrors-");
    private readonly List<(string Host, long Offset)> _requests = [];
    private static readonly byte[] Bytes = Enumerable.Range(0, 256).Select(x => (byte)x).ToArray();
    private static readonly ManagedModelFile FileSpec = new("test.bin", Bytes.Length,
        Convert.ToHexString(SHA256.HashData(Bytes)));
    private const string Primary = "modelscope.cn", Mirror = "huggingface.co";
    private string Target => Path.Combine(_root.FullName, "test.bin");
    public void Dispose() => _root.Delete(true);

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            send(request, token);
    }
    private HttpClient Client(Func<string, int, CancellationToken, Task<HttpResponseMessage>> send) =>
        new(new Handler((request, token) =>
        {
            var host = request.RequestUri!.Host;
            var offset = (int)(request.Headers.Range?.Ranges.Single().From ?? 0);
            _requests.Add((host, offset));
            return send(host, offset, token);
        }));

    private static HttpResponseMessage Reply(int offset = 0, Stream? source = null)
    {
        var result = new HttpResponseMessage(offset == 0 ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
            { Content = new StreamContent(source ?? new MemoryStream(Bytes[offset..])) };
        if (offset > 0) result.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, Bytes.Length - 1, Bytes.Length);
        return result;
    }

    private Task Download(ModelFileDownloader downloader, CancellationToken token = default) =>
        ManagedModelService.DownloadFileAsync(downloader, new Uri($"https://{Primary}/test"),
            new Uri($"https://{Mirror}/test"), Target, FileSpec, 0, Bytes.Length, null, token);

    private sealed class Clock : TimeProvider
    {
        public override long TimestampFrequency => 1;
        public long Seconds;
        public override long GetTimestamp() => Seconds;
    }

    private sealed class Chunked(Clock clock, int seconds, bool stall = false) : MemoryStream(Bytes)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (stall && Position > 0) await Task.Delay(Timeout.Infinite, token);
            clock.Seconds += seconds;
            return await base.ReadAsync(buffer[..Math.Min(buffer.Length, 64)], token);
        }
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(10, 128)]
    public async Task Only_sustained_slow_speed_switches_and_the_next_component_reuses_the_mirror(int delay, int resume)
    {
        var clock = new Clock();
        using var client = Client((host, offset, _) => Task.FromResult(host == Primary
            ? Reply(source: new Chunked(clock, delay)) : Reply(offset)));
        var downloader = new ModelFileDownloader(client, clock);
        await Download(downloader);
        Assert.Equal(Bytes, File.ReadAllBytes(Target));
        Assert.Equal((Primary, 0L), _requests[0]);
        if (resume > 0) Assert.Equal((Mirror, (long)resume), _requests[1]);
        Assert.Equal(resume > 0 ? 2 : 1, _requests.Count);
        await Download(downloader);
        Assert.Equal((resume > 0 ? Mirror : Primary, 0L), _requests[^1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Header_and_body_timeouts_fall_back_with_the_correct_offset(bool headers)
    {
        using var client = Client(async (host, offset, token) =>
        {
            if (host == Mirror) return Reply(offset);
            if (headers) await Task.Delay(Timeout.Infinite, token);
            return Reply(source: new Chunked(new Clock(), 1, stall: true));
        });
        await Download(new ModelFileDownloader(client, timeout: TimeSpan.FromMilliseconds(100)));
        Assert.Equal([(Primary, 0L), (Mirror, headers ? 0L : 64L)], _requests);
        Assert.Equal(Bytes, File.ReadAllBytes(Target));
    }

    [Fact]
    public async Task Cancel_is_final_and_preserves_the_partial_file()
    {
        using var stop = new CancellationTokenSource();
        File.WriteAllBytes(Target + ".partial", Bytes[..41]);
        using var client = Client((_, _, token) =>
        {
            stop.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(token);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Download(new ModelFileDownloader(client), stop.Token));
        Assert.Equal([(Primary, 41L)], _requests);
        Assert.Equal(Bytes[..41], File.ReadAllBytes(Target + ".partial"));
        Assert.False(File.Exists(Target));
    }

    [Fact]
    public async Task Failed_mirror_returns_to_slow_primary_once_without_discarding_bytes()
    {
        var clock = new Clock();
        using var client = Client((host, offset, _) =>
        {
            if (host == Mirror) throw new HttpRequestException();
            return Task.FromResult(offset == 0 ? Reply(source: new Chunked(clock, 10)) : Reply(offset));
        });
        await Download(new ModelFileDownloader(client, clock));
        Assert.Equal([(Primary, 0L), (Mirror, 128L), (Primary, 128L)], _requests);
        Assert.Equal(Bytes, File.ReadAllBytes(Target));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Invalid_digest_forces_a_clean_copy_and_never_publishes_corrupt_data(bool validMirror)
    {
        using var client = Client((host, _, _) => Task.FromResult(host == Mirror && validMirror
            ? Reply() : Reply(source: new MemoryStream(new byte[Bytes.Length]))));
        var operation = Download(new ModelFileDownloader(client));
        if (validMirror)
        {
            await operation;
            Assert.Equal(Bytes, File.ReadAllBytes(Target));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => operation);
            Assert.False(File.Exists(Target));
            Assert.Equal(0, new FileInfo(Target + ".partial").Length);
        }
        Assert.Equal(validMirror ? 2 : 3, _requests.Count);
        Assert.Equal((Mirror, 0L), _requests[1]);
    }

    [Fact]
    public void All_speech_assets_pin_both_hosts_and_the_same_file()
    {
        foreach (var pack in Enum.GetValues<SpeechPack>())
        foreach (var asset in SpeechPackage.Get(pack).Assets)
        {
            Assert.Matches(@"^https://modelscope\.cn/models/.+/resolve/[a-f0-9]{40}/", asset.Url);
            Assert.Matches(@"^https://huggingface\.co/.+/resolve/[a-f0-9]{40}/", asset.MirrorUrl);
            Assert.Equal(asset.Url.Split("/resolve/")[1][40..], asset.MirrorUrl.Split("/resolve/")[1][40..]);
            Assert.Matches("^[0-9a-f]{64}$", asset.Hash);
            Assert.True(asset.Size > 0);
        }
    }

    [Theory]
    [InlineData(SpeechPack.XAsr)]
    [InlineData(SpeechPack.Melo)]
    [InlineData(SpeechPack.QwenAsr)]
    [InlineData(SpeechPack.QwenAsrOnnx)]
    [InlineData(SpeechPack.QwenTts)]
    public async Task Speech_sources_resume_the_same_partial_and_stop_after_bounded_retries(SpeechPack pack)
    {
        using var client = Client((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        var packages = new SpeechPackages(_root.FullName, client);
        var asset = SpeechPackage.Get(pack).Assets[0];
        var part = packages.Folder(pack) + "." + asset.Hash[..12] + ".part";
        File.WriteAllBytes(part, Bytes);
        await Assert.ThrowsAsync<HttpRequestException>(() => packages.InstallAsync(pack, new Progress<double>(), default));
        Assert.Equal([(Primary, 256L), (Mirror, 256L), (Primary, 256L)], _requests);
        Assert.Equal(Bytes, File.ReadAllBytes(part));
        Assert.False(packages.Installed(pack));
        Assert.Empty(_root.GetDirectories(".install-*"));
    }

    [Fact]
    public async Task Real_onnx_files_and_prior_archive_install_offline_when_available()
    {
        if (Environment.GetEnvironmentVariable("PINGYI_SETUP_TEST_SPEECH") is not { Length: > 0 } assets) return;
        const SpeechPack pack = SpeechPack.QwenAsrOnnx;
        var package = SpeechPackage.Get(pack);
        var original = Path.Combine(assets, "models", "speech", package.Id);
        if (!Directory.Exists(original)) return;
        using var client = Client((_, _, _) => throw new InvalidOperationException("Unexpected network request"));
        foreach (var legacy in new[] { false, true })
        {
            var folder = _root.CreateSubdirectory(legacy ? "legacy" : "split");
            var packs = new SpeechPackages(folder.FullName, client);
            var path = packs.Folder(pack);
            if (legacy)
                File.Copy(Path.Combine(assets, "qwen-asr.tar.bz2"), path + "." + SpeechPackage.LegacyAsrHash[..12] + ".part");
            else
                foreach (var file in package.Assets)
                    File.Copy(Path.Combine(original, file.FileName!), path + "." + file.Hash[..12] + ".part");
            Assert.Equal(0, packs.Inspect(pack).RemainingBytes);
            await packs.InstallAsync(pack, new Progress<double>(), default);
            Assert.True(packs.Installed(pack));
            Assert.Empty(folder.GetFiles("*.part"));
            foreach (var file in package.Assets)
            {
                await using var installed = File.OpenRead(Path.Combine(path, file.FileName!));
                Assert.Equal(file.Hash, Convert.ToHexStringLower(await SHA256.HashDataAsync(installed)));
            }
        }
    }

    [Fact]
    public async Task Old_qwen_archive_resumes_on_modelscope_then_uses_unrelated_file_offsets_on_hugging_face()
    {
        using var client = Client((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
        var packages = new SpeechPackages(_root.FullName, client);
        const SpeechPack pack = SpeechPack.QwenAsrOnnx;
        var part = packages.Folder(pack) + "." + SpeechPackage.LegacyAsrHash[..12] + ".part";
        File.WriteAllBytes(part, Bytes);
        Assert.Equal(SpeechPackage.LegacyAsrSize - 256, packages.Inspect(pack).RemainingBytes);
        await Assert.ThrowsAsync<HttpRequestException>(() => packages.InstallAsync(pack, new Progress<double>(), default));
        Assert.Equal([(Primary, 256L), (Mirror, 0L), (Primary, 0L)], _requests);
        Assert.Equal(Bytes, File.ReadAllBytes(part));
    }

    [Fact]
    public async Task Qwen_gguf_and_legacy_onnx_have_independent_installation_and_resume_state()
    {
        const SpeechPack gguf = SpeechPack.QwenAsr, onnx = SpeechPack.QwenAsrOnnx;
        using var client = Client((_, _, _) => throw new InvalidOperationException("Unexpected network request"));
        var packs = new SpeechPackages(_root.FullName, client);
        var package = SpeechPackage.Get(gguf);
        Assert.Equal("qwen-asr-20260325", Path.GetFileName(packs.Folder(onnx)));
        Assert.NotEqual(packs.Folder(gguf), packs.Folder(onnx));
        Assert.Equal(["model.gguf", "mmproj.gguf"], package.Files);
        Assert.Equal(package.Files, package.Assets.Select(a => a.FileName));
        Assert.EndsWith("-Q4_K_M.gguf", package.Assets[0].Url);
        Assert.EndsWith("-Q8_0.gguf", package.Assets[1].Url);
        Assert.Equal(698608224L, package.Assets.Sum(a => a.Size));

        var archive = packs.Folder(onnx) + "." + SpeechPackage.LegacyAsrHash[..12] + ".part";
        File.WriteAllBytes(archive, Bytes);
        Assert.Equal(SpeechPackage.LegacyAsrSize - Bytes.Length, packs.Inspect(onnx).RemainingBytes);
        Assert.Equal(package.Assets.Sum(a => a.Size), packs.Inspect(gguf).RemainingBytes);

        // Passive status checks use lengths only. Avoid downloading or allocating model buffers.
        static void SizeFile(string path, long size)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var file = File.Create(path);
            file.SetLength(size);
        }
        foreach (var file in SpeechPackage.Get(onnx).Assets)
            SizeFile(Path.Combine(packs.Folder(onnx), file.FileName!), file.Size);
        Assert.True(packs.Installed(onnx));
        Assert.False(packs.Installed(gguf));
        await packs.InstallAsync(onnx, new Progress<double>(), default);

        var model = Path.Combine(packs.Folder(gguf), SpeechPackage.AsrModelFile);
        var projector = Path.Combine(packs.Folder(gguf), SpeechPackage.AsrProjectorFile);
        SizeFile(model, package.Assets[0].Size);
        Assert.False(packs.Installed(gguf));
        SizeFile(projector, package.Assets[1].Size - 1);
        Assert.False(packs.Inspect(gguf).Installed);
        SizeFile(projector, package.Assets[1].Size);
        Assert.True(packs.Installed(gguf));
        Assert.Equal(0, packs.Inspect(gguf).RemainingBytes);
        await packs.InstallAsync(gguf, new Progress<double>(), default);
        Assert.True(packs.Installed(onnx));
        Assert.Equal(Bytes, File.ReadAllBytes(archive));
        Assert.Empty(_requests);
    }

    [Fact]
    public async Task Real_qwen_gguf_pair_installs_offline_and_preserves_prior_download_when_available()
    {
        if (Environment.GetEnvironmentVariable("PINGYI_SETUP_TEST_ASR_GGUF") is not { Length: > 0 } assets) return;
        const SpeechPack pack = SpeechPack.QwenAsr;
        using var client = Client((_, _, _) => throw new InvalidOperationException("Unexpected network request"));
        var packs = new SpeechPackages(_root.FullName, client);
        var legacy = packs.Folder(SpeechPack.QwenAsrOnnx) + "." + SpeechPackage.LegacyAsrHash[..12] + ".part";
        File.WriteAllBytes(legacy, Bytes);
        var package = SpeechPackage.Get(pack);
        foreach (var file in package.Assets)
        {
            var name = Path.GetFileName(new Uri(file.Url).AbsolutePath);
            File.Copy(Path.Combine(assets, name), packs.Folder(pack) + "." + file.Hash[..12] + ".part");
        }
        Assert.Equal(0, packs.Inspect(pack).RemainingBytes);
        Assert.False(packs.Installed(pack));
        await packs.InstallAsync(pack, new Progress<double>(), default);
        Assert.True(packs.Installed(pack));
        Assert.Empty(_root.GetDirectories(".install-*"));
        Assert.Equal(legacy, Assert.Single(_root.GetFiles("*.part")).FullName);
        Assert.Equal(Bytes, File.ReadAllBytes(legacy));
        foreach (var file in package.Assets)
        {
            await using var installed = File.OpenRead(Path.Combine(packs.Folder(pack), file.FileName!));
            Assert.Equal(file.Hash, Convert.ToHexStringLower(await SHA256.HashDataAsync(installed)));
        }
        Assert.Empty(_requests);
    }
}
