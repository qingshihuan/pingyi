using System.Formats.Tar;
using ICSharpCode.SharpZipLib.BZip2;
using PingYi.Core;

namespace PingYi.Infrastructure;

internal sealed record SpeechAsset(string Url, string MirrorUrl, long Size, string Hash, string? FileName = null);

internal sealed record SpeechPackage(string Id, SpeechAsset[] Assets, string[] Files)
{
    private const string Ms = "https://modelscope.cn/models/";
    private const string Hf = "https://huggingface.co/";
    private const string XAsrFile = "sherpa-onnx-x-asr-480ms-streaming-zipformer-transducer-zh-en-punct-int8-2026-06-05.tar.bz2";
    private const string MeloFile = "vits-melo-tts-zh_en.tar.bz2";
    internal const string AsrModelFile = "model.gguf";
    internal const string AsrProjectorFile = "mmproj.gguf";
    private const string AsrMs = Ms + "wen14778591/Qwen3-ASR-0.6B-GGUF/resolve/";
    private const string AsrHf = Hf + "hunter87/Qwen3-ASR-0.6B-GGUF/resolve/0290a84b18cb77b31b818eae86f53f906053e301/";
    private const string OnnxAsrMs = Ms + "bujidc/sherpa-onnx-qwen3-asr-0.6B-int8-2026-03-25/resolve/c0ceb543a0460b6404d2e1bf678535a6d0530008/";
    private const string OnnxAsrHf = Hf + "csukuangfj2/sherpa-onnx-qwen3-asr-0.6B-int8-2026-03-25/resolve/68818b2313fe77bd06f6a7c5068ff3ef59d02b8a/";
    private const string TtsMs = Ms + "tardigrade4ai/Qwen3-TTS-GGUF/resolve/ef827021b75965cb2f07ae51fa54b1c5160fec8f/";
    private const string TtsHf = Hf + "Serveurperso/Qwen3-TTS-GGUF/resolve/b7ee2e8c7459c3bea99da23e3d178125a7d1713c/";

    private static SpeechAsset Asr(string name, string msRevision, long size, string hash, string target) =>
        new(AsrMs + msRevision + "/" + name, AsrHf + name, size, hash, target);
    private static SpeechAsset OnnxAsr(string path, long size, string hash) =>
        new(OnnxAsrMs + path, OnnxAsrHf + path, size, hash, path);
    private static SpeechAsset Tts(string name, long size, string hash, string target) =>
        new(TtsMs + name, TtsHf + name, size, hash, target);

    // Only for unfinished downloads from v0.11.0/1. The mirrors share the six
    // extracted files, but Hugging Face does not carry this exact archive.
    internal const string LegacyAsrUrl = Ms + "adaada88/sherpa-onnx-qwen3-asr-0.6b-int8/resolve/cc0b240685c44b3db740712d48cd7a0e475d154f/sherpa-onnx-qwen3-asr-0.6B-int8-2026-03-25.tar.bz2";
    internal const long LegacyAsrSize = 878702423;
    internal const string LegacyAsrHash = "393f8a14e2f5fb96746aaab342997a40641001fbd5bf9592a080a8329178ee96";

    internal static SpeechPackage Get(SpeechPack pack) => pack switch
    {
        SpeechPack.XAsr => new("xasr-480-20260605",
            [new(Ms + "adaada88/sherpa-onnx-x-asr-480ms-streaming-zipformer-transducer-zh-en-punct-int8/resolve/5955c8562e813e3b2ea81d74d50d2d6255d35de0/" + XAsrFile,
                Hf + "lujihong/sherpa-onnx-asr/resolve/54ed0d6ad33a3a0de32e0245c4fe8a06359c144b/" + XAsrFile,
                133895136, "fa5f63d618e5a01526e275a358bb7772e403f84808a4769fba52cffd8160bf74")],
            ["encoder.int8.onnx", "decoder.onnx", "joiner.int8.onnx", "tokens.txt"]),
        // The Q4_K_M decoder and Q8_0 audio projector are a tested pair. Keep the
        // ONNX directory and its resumable downloads independent across upgrades.
        SpeechPack.QwenAsr => new("qwen-asr-0.6b-q4-72b8b21",
            [Asr("Qwen3-ASR-0.6B-Q4_K_M.gguf", "e9221ee2fc1a104fb0a6e9e4b92fc8192df5aee8", 484215744,
                "72b8b217cf784f51b997866fc83aefbe235458eb85e3bb7ccfabc74d330fa7a1", AsrModelFile),
             Asr("mmproj-Qwen3-ASR-0.6B-Q8_0.gguf", "92b410345e0581676b7c439e18a8b99c6ca8c930", 214392480,
                "41a342b5e4c514e968cb756de6cd1b7be39eff43c44c57a2ef5fc6522e36603d", AsrProjectorFile)],
            [AsrModelFile, AsrProjectorFile]),
        SpeechPack.QwenAsrOnnx => new("qwen-asr-20260325",
            [OnnxAsr("decoder.int8.onnx", 755914231, "4f6885be5959ae26af3089d38ee7972c5fafbeeb1cf8d5e76eab6d8b61ca5771"),
             OnnxAsr("encoder.int8.onnx", 182491662, "60748d3e6744a57c9c91e1b17424a6c2990567e8adceb0783940c03ed98fa9d9"),
             OnnxAsr("conv_frontend.onnx", 44148281, "d22dc4423e0940e49884e903d2ea2f7e5567c14fc1aed97e4e26d6b8f208ef9e"),
             OnnxAsr("tokenizer/vocab.json", 2776833, "ca10d7e9fb3ed18575dd1e277a2579c16d108e32f27439684afa0e10b1440910"),
             OnnxAsr("tokenizer/merges.txt", 1671853, "8831e4f1a044471340f7c0a83d7bd71306a5b867e95fd870f74d0c5308a904d5"),
             OnnxAsr("tokenizer/tokenizer_config.json", 12487, "4942d005604266809309cabc9f4e9cb89ce855d59b14681fdc0e1cc62ea26c4c")],
            ["conv_frontend.onnx", "encoder.int8.onnx", "decoder.int8.onnx", "tokenizer/vocab.json",
             "tokenizer/tokenizer_config.json", "tokenizer/merges.txt"]),
        SpeechPack.Melo => new("melo-zh-en-1",
            [new(Ms + "OllmOne/sherpa-tts/resolve/c2bce262d88a55de8af94d18e222d06d48dacf43/" + MeloFile,
                Hf + "OllmOne/sherpa-tts/resolve/01a1dc67b14606d6848d0f46a8d1117c27223f45/" + MeloFile,
                167006755, "e58351ed7149f290a54534538badd4077cdbe6fddc964b24d0bee870415d1514")],
            ["model.onnx", "tokens.txt", "lexicon.txt", "date.fst", "phone.fst", "number.fst", "LICENSE"]),
        SpeechPack.QwenTts => new("qwen-tts-q4-b7ee2e8",
            [Tts("qwen-talker-0.6b-customvoice-Q4_K_M.gguf", 604878080,
                "b3a7e6613d80f8a703c06267fc1e94d48ce91932ab82ab6e31c50f4ca4868e1e", "talker.gguf"),
             Tts("qwen-tokenizer-12hz-Q4_K_M.gguf", 254974752,
                "cf3788b4d50aaa665fb6e57c170396aae03a3555fea52d2b5d0cda902d658039", "codec.gguf")],
            ["talker.gguf", "codec.gguf"]),
        _ => throw new ArgumentOutOfRangeException(nameof(pack))
    };

    internal bool Complete(string path)
    {
        // The archive itself was verified during installation. A passive check should
        // also notice a truncated recognizer without hashing the weights every two seconds.
        if (Id == "xasr-480-20260605")
            return HasSize("encoder.int8.onnx", 155278641) && HasSize("decoder.onnx", 11309084)
                && HasSize("joiner.int8.onnx", 2581422) && HasSize("tokens.txt", 58806);
        if (Assets[0].FileName != null) return Assets.All(asset => HasSize(asset.FileName!, asset.Size));
        return Files.All(name => new FileInfo(Path.Combine(path, name)) is { Exists: true, Length: > 0 });

        bool HasSize(string name, long size) =>
            new FileInfo(Path.Combine(path, name)) is { Exists: true } file && file.Length == size;
    }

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

internal sealed class SpeechPackages(string root, HttpClient? downloadClient = null)
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = true, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(20),
        MaxAutomaticRedirections = 6
    }) { Timeout = Timeout.InfiniteTimeSpan };

    static SpeechPackages() => Client.DefaultRequestHeaders.UserAgent.ParseAdd("PingYi-Speech/1.0");

    internal string Folder(SpeechPack pack) => Path.Combine(root, SpeechPackage.Get(pack).Id);
    internal bool Installed(SpeechPack pack)
    {
        try { return SpeechPackage.Get(pack).Complete(Folder(pack)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string PartialPath(string folder, SpeechAsset asset) => folder + "." + asset.Hash[..12] + ".part";

    private static string? LegacyPart(SpeechPack pack, SpeechPackage package, string folder)
    {
        if (pack != SpeechPack.QwenAsrOnnx) return null;
        var path = folder + "." + SpeechPackage.LegacyAsrHash[..12] + ".part";
        var file = new FileInfo(path);
        if (!file.Exists || file.Length is <= 0 or > SpeechPackage.LegacyAsrSize) return null;
        return file.Length == SpeechPackage.LegacyAsrSize ||
            !package.Assets.Any(a => new FileInfo(PartialPath(folder, a)) is { Exists: true, Length: > 0 })
            ? path : null;
    }

    internal SpeechPackInfo Inspect(SpeechPack pack)
    {
        var package = SpeechPackage.Get(pack);
        var folder = Folder(pack);
        var total = package.Assets.Sum(a => a.Size);
        long remaining = total;
        try
        {
            if (package.Complete(folder)) return new(true, total, 0);
            if (LegacyPart(pack, package, folder) is { } old)
                return new(false, SpeechPackage.LegacyAsrSize, SpeechPackage.LegacyAsrSize - new FileInfo(old).Length);
            foreach (var asset in package.Assets)
            {
                var part = new FileInfo(PartialPath(folder, asset));
                if (part.Exists && part.Length <= asset.Size) remaining -= part.Length;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return new(false, total, remaining);
    }

    internal async Task InstallAsync(SpeechPack pack, IProgress<double> progress, CancellationToken token,
        Action<bool>? sourceChanged = null)
    {
        if (Installed(pack)) return;
        var package = SpeechPackage.Get(pack);
        var folder = Folder(pack);
        Directory.CreateDirectory(root);
        var stage = Directory.CreateDirectory(Path.Combine(root, ".install-" + Guid.NewGuid().ToString("N")));
        long done = 0, total = package.Assets.Sum(a => a.Size);
        var parts = package.Assets.Select(asset => PartialPath(folder, asset)).ToList();
        var downloader = new ModelFileDownloader(downloadClient ?? Client);
        try
        {
            var restored = false;
            if (LegacyPart(pack, package, folder) is { } old)
            {
                try
                {
                    await downloader.DownloadAsync(new Uri(SpeechPackage.LegacyAsrUrl), null, old,
                        SpeechPackage.LegacyAsrSize, SpeechPackage.LegacyAsrHash,
                        (bytes, _) => progress.Report(bytes * .95 / SpeechPackage.LegacyAsrSize), null, token);
                    restored = true;
                }
                catch (Exception error) when (!token.IsCancellationRequested && ModelFileDownloader.SourceFailed(error))
                {
                    // Archive offsets are unrelated to the individual files. Only resume matching hashes.
                }
                if (restored)
                {
                    using var input = new BZip2InputStream(File.OpenRead(old));
                    package.Extract(input, stage.FullName, token);
                }
            }
            for (var i = 0; !restored && i < package.Assets.Length; ++i)
            {
                var asset = package.Assets[i];
                var part = parts[i];
                long lastReport = 0;
                bool? lastSource = null;
                await downloader.DownloadAsync(new Uri(asset.Url), new Uri(asset.MirrorUrl), part, asset.Size, asset.Hash,
                    (n, mirror) =>
                    {
                        if (mirror == lastSource && n < asset.Size && n - lastReport < 1048576) return;
                        if (mirror != lastSource) sourceChanged?.Invoke(mirror);
                        lastSource = mirror;
                        lastReport = n;
                        progress.Report((done + n) * .95 / total);
                    }, null, token);
                done += asset.Size;
                token.ThrowIfCancellationRequested();
                if (done == total) progress.Report(.95);
                if (asset.FileName != null)
                {
                    await using var source = File.OpenRead(part);
                    var target = Path.Combine(stage.FullName, asset.FileName);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await using var destination = File.Create(target);
                    await source.CopyToAsync(destination, token);
                }
                else
                {
                    using var input = new BZip2InputStream(File.OpenRead(part));
                    package.Extract(input, stage.FullName, token);
                }
            }
            if (pack == SpeechPack.QwenAsrOnnx) parts.Add(folder + "." + SpeechPackage.LegacyAsrHash[..12] + ".part");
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
}
