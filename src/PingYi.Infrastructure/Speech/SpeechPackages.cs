using System.Formats.Tar;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using ICSharpCode.SharpZipLib.BZip2;
using PingYi.Core;

namespace PingYi.Infrastructure;

internal sealed record SpeechAsset(string Url, long Size, string Hash, string? FileName = null);

internal sealed record SpeechPackage(string Id, SpeechAsset[] Assets, string[] Files)
{
    private const string GitHub = "https://github.com/k2-fsa/sherpa-onnx/releases/download/";
    private const string Qwen = "https://huggingface.co/Serveurperso/Qwen3-TTS-GGUF/resolve/b7ee2e8c7459c3bea99da23e3d178125a7d1713c/";
    internal static SpeechPackage Get(SpeechPack pack) => pack switch
    {
        SpeechPack.XAsr => new("xasr-480-20260605",
            [new(GitHub + "asr-models/sherpa-onnx-x-asr-480ms-streaming-zipformer-transducer-zh-en-punct-int8-2026-06-05.tar.bz2",
                133895136, "fa5f63d618e5a01526e275a358bb7772e403f84808a4769fba52cffd8160bf74")],
            ["encoder.int8.onnx", "decoder.onnx", "joiner.int8.onnx", "tokens.txt"]),
        SpeechPack.QwenAsr => new("qwen-asr-20260325",
            [new(GitHub + "asr-models/sherpa-onnx-qwen3-asr-0.6B-int8-2026-03-25.tar.bz2",
                878702423, "393f8a14e2f5fb96746aaab342997a40641001fbd5bf9592a080a8329178ee96")],
            ["conv_frontend.onnx", "encoder.int8.onnx", "decoder.int8.onnx", "tokenizer/vocab.json",
             "tokenizer/tokenizer_config.json", "tokenizer/merges.txt"]),
        SpeechPack.Melo => new("melo-zh-en-1",
            [new(GitHub + "tts-models/vits-melo-tts-zh_en.tar.bz2",
                167006755, "e58351ed7149f290a54534538badd4077cdbe6fddc964b24d0bee870415d1514")],
            ["model.onnx", "tokens.txt", "lexicon.txt", "date.fst", "phone.fst", "number.fst", "LICENSE"]),
        SpeechPack.QwenTts => new("qwen-tts-q4-b7ee2e8",
            [new(Qwen + "qwen-talker-0.6b-customvoice-Q4_K_M.gguf", 604878080,
                "b3a7e6613d80f8a703c06267fc1e94d48ce91932ab82ab6e31c50f4ca4868e1e", "talker.gguf"),
             new(Qwen + "qwen-tokenizer-12hz-Q4_K_M.gguf", 254974752,
                "cf3788b4d50aaa665fb6e57c170396aae03a3555fea52d2b5d0cda902d658039", "codec.gguf")],
            ["talker.gguf", "codec.gguf"]),
        _ => throw new ArgumentOutOfRangeException(nameof(pack))
    };

    internal bool Complete(string path) =>
        Files.All(name => new FileInfo(Path.Combine(path, name)) is { Exists: true, Length: > 0 })
        && Assets.All(asset => asset.FileName == null ||
            new FileInfo(Path.Combine(path, asset.FileName)).Length == asset.Size);

    // Only exact, fixed relative names from our manifest become output paths.
    internal void Extract(Stream input, string directory, CancellationToken token)
    {
        using var tar = new TarReader(input, leaveOpen: true);
        long total = 0;
        while (tar.GetNextEntry() is { } entry)
        {
            token.ThrowIfCancellationRequested();
            var split = entry.Name.IndexOf('/');
            if (split < 1 || entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;
            var relative = entry.Name[(split + 1)..];
            if (!Files.Contains(relative, StringComparer.Ordinal)) continue;
            if (entry.Length <= 0 || entry.Length > 1200000000 - total || entry.DataStream is null)
                throw new InvalidDataException();
            total += entry.Length;
            var path = Path.Combine(directory, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var output = new FileStream(path, FileMode.CreateNew);
            byte[] buffer = new byte[131072];
            int count;
            while ((count = entry.DataStream.Read(buffer)) > 0)
            {
                token.ThrowIfCancellationRequested();
                output.Write(buffer, 0, count);
            }
            if (output.Length != entry.Length) throw new InvalidDataException();
        }
    }
}

internal sealed class SpeechPackages(string root)
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = true, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(20),
        MaxAutomaticRedirections = 6
    }) { Timeout = TimeSpan.FromMinutes(5) };

    internal string Folder(SpeechPack pack) => Path.Combine(root, SpeechPackage.Get(pack).Id);
    internal bool Installed(SpeechPack pack)
    {
        try { return SpeechPackage.Get(pack).Complete(Folder(pack)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string PartialPath(string folder, SpeechAsset asset) => folder + "." + asset.Hash[..12] + ".part";

    internal SpeechPackInfo Inspect(SpeechPack pack)
    {
        var package = SpeechPackage.Get(pack);
        var folder = Folder(pack);
        var total = package.Assets.Sum(a => a.Size);
        long remaining = total;
        try
        {
            if (package.Complete(folder)) return new(true, total, 0);
            foreach (var asset in package.Assets)
            {
                var part = new FileInfo(PartialPath(folder, asset));
                if (part.Exists && part.Length <= asset.Size) remaining -= part.Length;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return new(false, total, remaining);
    }

    internal async Task InstallAsync(SpeechPack pack, IProgress<double> progress, CancellationToken token)
    {
        if (Installed(pack)) return;
        var package = SpeechPackage.Get(pack);
        var folder = Folder(pack);
        Directory.CreateDirectory(root);
        var stage = Directory.CreateDirectory(Path.Combine(root, ".install-" + Guid.NewGuid().ToString("N")));
        long done = 0, total = package.Assets.Sum(a => a.Size);
        var parts = new List<string>();
        try
        {
            foreach (var asset in package.Assets)
            {
                var part = PartialPath(folder, asset);
                parts.Add(part);
                // Limit UI work on fast connections so the user can skip even a large download.
                long lastReport = 0;
                await DownloadAsync(asset, part, n =>
                {
                    if (n < asset.Size && n - lastReport < 1048576) return;
                    lastReport = n;
                    progress.Report((done + n) * .95 / total);
                }, token);
                done += asset.Size;
                token.ThrowIfCancellationRequested();
                if (done == total) progress.Report(.95);
                if (asset.FileName != null)
                {
                    await using var source = File.OpenRead(part);
                    await using var destination = File.Create(Path.Combine(stage.FullName, asset.FileName));
                    await source.CopyToAsync(destination, token);
                }
                else
                {
                    using var input = new BZip2InputStream(File.OpenRead(part));
                    package.Extract(input, stage.FullName, token);
                }
            }
            if (!package.Complete(stage.FullName)) throw new InvalidDataException();
            token.ThrowIfCancellationRequested();
            if (Directory.Exists(folder))
                Directory.Move(folder, folder + ".incomplete-" + Guid.NewGuid().ToString("N"));
            Directory.Move(stage.FullName, folder);
            progress.Report(1);
            foreach (var part in parts) File.Delete(part);
        }
        finally { if (Directory.Exists(stage.FullName)) stage.Delete(true); }
    }

    private static async Task DownloadAsync(SpeechAsset asset, string path, Action<long> report, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(45));
        for (int attempt = 0; ; attempt++)
        {
            deadline.Token.ThrowIfCancellationRequested();
            try
            {
                await using var part = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                    131072, FileOptions.Asynchronous | FileOptions.SequentialScan);
                if (part.Length > asset.Size) part.SetLength(0);
                if (part.Length < asset.Size)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, asset.Url);
                    request.Headers.UserAgent.ParseAdd("PingYi-Speech/1.0");
                    if (part.Length > 0) request.Headers.Range = new RangeHeaderValue(part.Length, null);
                    using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                    response.EnsureSuccessStatusCode();
                    if (response.StatusCode == HttpStatusCode.PartialContent)
                    {
                        if (response.Content.Headers.ContentRange?.From != part.Length) throw new InvalidDataException();
                    }
                    else part.SetLength(0);
                    part.Position = part.Length;
                    await using var input = await response.Content.ReadAsStreamAsync(deadline.Token);
                    var buffer = new byte[131072];
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
                    while (part.Length < asset.Size)
                    {
                        idle.CancelAfter(TimeSpan.FromSeconds(90));
                        int read = await input.ReadAsync(buffer, idle.Token);
                        if (read == 0) throw new EndOfStreamException();
                        if (read > asset.Size - part.Length) throw new InvalidDataException();
                        await part.WriteAsync(buffer.AsMemory(0, read), deadline.Token);
                        report(part.Length);
                    }
                }
                part.Position = 0;
                if (Convert.ToHexString(await SHA256.HashDataAsync(part, deadline.Token)).Equals(asset.Hash,
                    StringComparison.OrdinalIgnoreCase)) return;
                part.SetLength(0);
                throw new InvalidDataException("speech_digest");
            }
            catch (Exception error) when (attempt < 5 && !deadline.IsCancellationRequested &&
                error is IOException or HttpRequestException or OperationCanceledException)
            { await Task.Delay(TimeSpan.FromSeconds(1 + attempt), deadline.Token); }
        }
    }
}
