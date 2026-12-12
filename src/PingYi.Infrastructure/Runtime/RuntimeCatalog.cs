using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using PingYi.Core;

namespace PingYi.Infrastructure;

public sealed record RuntimeAsset(string Tag, string Name, long Size, string Sha256, long AssetId = 0)
{
    public Uri OfficialUri => new($"https://github.com/ggml-org/llama.cpp/releases/download/{Tag}/{Name}");
    public void Validate()
    {
        if (!Regex.IsMatch(Tag, "^b[0-9]{4,9}$") || !Regex.IsMatch(Name, "^[a-zA-Z0-9._-]+\\.(zip|tar\\.gz)$") ||
            !Regex.IsMatch(Sha256, "^[a-fA-F0-9]{64}$") || Size is <= 0 or > 4_294_967_296)
            throw new InvalidDataException("Runtime asset metadata is invalid.");
    }
}

public sealed record RuntimeBundle(string Backend, string Tag, RuntimeAsset[] Assets, bool IsPinnedFallback = false)
{
    public long DownloadBytes => Assets.Sum(a => a.Size);
}

/// <summary>Trust GitHub's official release API for new digests; never take executable hashes from a relay.</summary>
public sealed class RuntimeCatalog(HttpClient client)
{
    public async Task<RuntimeBundle> ResolveAsync(string backend, bool windows, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var release = await GetJsonAsync("https://api.github.com/repos/ggml-org/llama.cpp/releases/latest", deadline.Token);
            var root = release.RootElement;
            var tag = root.GetProperty("tag_name").GetString() ?? "";
            if (!Regex.IsMatch(tag, "^b[0-9]{4,9}$"))
            {
                var body = root.GetProperty("body").GetString() ?? "";
                var matches = Regex.Matches(body, @"https://github\.com/ggml-org/llama\.cpp/releases/tag/(b[0-9]{4,9})\b");
                var tags = matches.Select(m => m.Groups[1].Value).Distinct().ToArray();
                if (tags.Length != 1) throw new InvalidDataException("Stable release did not identify one binary build.");
                tag = tags[0];
                using var binaries = await GetJsonAsync("https://api.github.com/repos/ggml-org/llama.cpp/releases/tags/" + tag, deadline.Token);
                if (binaries.RootElement.GetProperty("tag_name").GetString() != tag)
                    throw new InvalidDataException("Binary build does not match the release.");
                return ParseOfficialRelease(binaries.RootElement, backend, windows);
            }
            return ParseOfficialRelease(root, backend, windows);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException or KeyNotFoundException or InvalidOperationException)
        {
            return Pinned(backend, windows) with { IsPinnedFallback = true };
        }
    }

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("ScreenInsight-RuntimeManager/1.0");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await RuntimeDownloader.ReadBoundedAsync(response.Content, 2 * 1024 * 1024, token));
    }

    internal static RuntimeBundle ParseOfficialRelease(JsonElement root, string backend, bool windows)
    {
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Regex.IsMatch(tag, "^b[0-9]{4,9}$") || root.GetProperty("draft").GetBoolean())
            throw new InvalidDataException("Invalid binary release.");
        var platform = windows ? "win" : "ubuntu";
        var suffix = windows ? "x64.zip" : "x64.tar.gz";
        var kind = backend switch
        {
            "cuda12" => @"cuda-12\.[0-9]+", "cuda13" => @"cuda-13\.[0-9]+", "rocm" => @"rocm-[0-9]+\.[0-9]+",
            "vulkan" => "vulkan", "cpu" => windows ? "cpu" : "", _ => throw new InvalidDataException("Unknown backend.")
        };
        var pattern = "^llama-" + tag + "-bin-" + platform + "-" + (kind.Length == 0 ? "" : kind + "-") + Regex.Escape(suffix) + "$";
        var all = root.GetProperty("assets").EnumerateArray().ToArray();
        var servers = all.Where(a => Regex.IsMatch(a.GetProperty("name").GetString() ?? "", pattern)).ToArray();
        if (servers.Length != 1) throw new InvalidDataException("No unambiguous compatible server asset.");
        var serverName = servers[0].GetProperty("name").GetString()!;
        var selected = new List<JsonElement> { servers[0] };
        if (backend is "cuda12" or "cuda13")
        {
            var cuda = Regex.Match(serverName, @"cuda-[0-9]+\.[0-9]+").Value;
            var runtimePattern = "^cudart-llama-(?:" + tag + "-)?bin-" + platform + "-" + Regex.Escape(cuda + "-" + suffix) + "$";
            var dependencies = all.Where(a => Regex.IsMatch(a.GetProperty("name").GetString() ?? "", runtimePattern)).ToArray();
            if (dependencies.Length != 1) throw new InvalidDataException("CUDA runtime dependencies are missing or ambiguous.");
            selected.Add(dependencies[0]);
        }
        var assets = selected.Select(a =>
        {
            var name = a.GetProperty("name").GetString()!;
            var digest = a.GetProperty("digest").GetString() ?? "";
            if (!digest.StartsWith("sha256:", StringComparison.Ordinal)) throw new InvalidDataException("Missing upstream SHA-256.");
            var result = new RuntimeAsset(tag, name, a.GetProperty("size").GetInt64(), digest[7..], a.GetProperty("id").GetInt64());
            result.Validate();
            if (a.GetProperty("browser_download_url").GetString() != result.OfficialUri.AbsoluteUri ||
                a.GetProperty("state").GetString() != "uploaded") throw new InvalidDataException("Unexpected runtime source.");
            return result;
        }).ToArray();
        return new RuntimeBundle(backend, tag, assets);
    }

    public static RuntimeBundle Pinned(string backend, bool windows)
    {
        // Packaging and offline recovery must use the same verified release metadata.
        using var manifest = typeof(RuntimeCatalog).Assembly.GetManifestResourceStream("PingYi.llama-runtime.json")
            ?? throw new InvalidDataException("Bundled runtime catalog missing.");
        using var document = JsonDocument.Parse(manifest);
        return ParseOfficialRelease(document.RootElement, backend, windows);
    }
}
