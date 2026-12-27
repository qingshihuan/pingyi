using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PingYi.Infrastructure;

/// <summary>One short-lived instance of the selected translation runtime per dictation.
/// A separate process lets us unload the audio encoder without touching the translator.</summary>
internal sealed class LlamaAsrSession : IAsyncDisposable
{
    private readonly OwnedProcessScope _owner;
    private readonly Task _discard;
    private readonly Uri _endpoint;
    private readonly string _alias;
    private readonly string _key;
    private readonly CancellationTokenSource _lifetime = new();

    internal LlamaAsrSession(OwnedProcessScope owner, int port, string alias, string key)
    {
        _owner = owner;
        _endpoint = new Uri($"http://127.0.0.1:{port}/");
        _alias = alias;
        _key = key;
        _discard = Task.WhenAll(owner.Process.StandardOutput.BaseStream.CopyToAsync(Stream.Null),
            owner.Process.StandardError.BaseStream.CopyToAsync(Stream.Null));
    }

    internal static async Task<LlamaAsrSession> StartAsync(string serverPath, string modelFolder, string? deviceId,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(serverPath) || !File.Exists(serverPath) ||
            !Path.IsPathFullyQualified(modelFolder) || !File.Exists(Path.Combine(modelFolder, SpeechPackage.AsrModelFile)) ||
            !File.Exists(Path.Combine(modelFolder, SpeechPackage.AsrProjectorFile))) throw new InvalidOperationException();

        var alias = "asr-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var port = AllocatePort();
        var info = CreateStartInfo(serverPath, modelFolder, deviceId, port, alias, key);
        OwnedProcessScope? owner = null;
        LlamaAsrSession? session = null;
        try
        {
            owner = OwnedProcessScope.Start(info);
            session = new LlamaAsrSession(owner, port, alias, key);
            using var client = session.CreateClient(singleConnection: false);
            await ManagedRuntimeReadiness.WaitAsync(client, new Uri(session._endpoint, "health"),
                new Uri(session._endpoint, "v1/models"), alias, session.ExitCode,
                TimeSpan.FromSeconds(60), token, pollInterval: TimeSpan.FromMilliseconds(60))
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return session;
        }
        catch (Exception error)
        {
            if (session != null) await session.DisposeAsync().ConfigureAwait(false);
            else if (owner != null) await owner.DisposeAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (error is TimeoutException) throw;
            throw new InvalidOperationException("Unable to start local dictation.");
        }
    }

    private int? ExitCode() => _owner.Process.HasExited ? _owner.Process.ExitCode : null;

    private static int AllocatePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    internal static ProcessStartInfo CreateStartInfo(string serverPath, string modelFolder, string? deviceId,
        int port, string alias, string key)
    {
        if (deviceId != null && !Regex.IsMatch(deviceId, @"\A(?:CUDA|ROCm|Vulkan|HIP)[0-9]{1,3}\z"))
            throw new InvalidOperationException();
        var info = new ProcessStartInfo(serverPath)
        {
            WorkingDirectory = Path.GetDirectoryName(serverPath)!,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            ArgumentList =
            {
                "-m", Path.Combine(modelFolder, SpeechPackage.AsrModelFile),
                "--mmproj", Path.Combine(modelFolder, SpeechPackage.AsrProjectorFile),
                "--host", "127.0.0.1", "--port", port.ToString(CultureInfo.InvariantCulture),
                "--ctx-size", "2048", "--parallel", "1", "--threads", "4", "--threads-batch", "4",
                "--n-gpu-layers", deviceId == null ? "0" : "99", "--device", deviceId ?? "none",
                "--split-mode", "none", "--no-webui", "--offline", "--no-warmup",
                "--cache-ram", "0", "--log-disable"
            }
        };
        if (deviceId == null) info.ArgumentList.Add("--no-mmproj-offload");
        RuntimeProcessProbe.ConfigureEnvironment(info);
        // Do not inherit user-supplied llama.cpp aliases, logging, file paths or remote endpoints.
        foreach (var name in info.Environment.Keys.Where(n => n.StartsWith("LLAMA_", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("HF_", StringComparison.OrdinalIgnoreCase)).ToArray())
            info.Environment.Remove(name);
        // Neither per-process value is exposed on the command line or read from user settings.
        info.Environment["LLAMA_ARG_ALIAS"] = alias;
        info.Environment["LLAMA_API_KEY"] = key;
        return info;
    }

    private HttpClient CreateClient(bool singleConnection)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(2), MaxConnectionsPerServer = 1
        };
        if (singleConnection)
        {
            var used = 0;
            handler.ConnectCallback = async (_, token) =>
            {
                // Never reconnect with PCM in flight if the checked server exits and the port is reused.
                if (Interlocked.Exchange(ref used, 1) != 0) throw new IOException();
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(IPAddress.Loopback, _endpoint.Port, token).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            };
        }
        return new HttpClient(handler)
        {
            BaseAddress = _endpoint,
            DefaultRequestHeaders = { Authorization = new AuthenticationHeaderValue("Bearer", _key) },
            MaxResponseContentBufferSize = 64 * 1024, Timeout = Timeout.InfiniteTimeSpan
        };
    }

    internal async Task<string> TranscribeAsync(float[] samples, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_lifetime.IsCancellationRequested, this);
        if (samples.Length == 0) return "";
        if (samples.Length > LlamaAsrProtocol.MaxSamples) throw new InvalidDataException();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            using var client = CreateClient(singleConnection: true);
            // The readiness probe authenticates the child before opening the microphone.
            // Check its unpredictable alias again on the actual connection used for each segment.
            if (ExitCode() != null) throw new InvalidOperationException();
            using var models = await client.GetAsync("v1/models", deadline.Token).ConfigureAwait(false);
            if (models.StatusCode != HttpStatusCode.OK ||
                !LlamaAsrProtocol.HasAlias(await models.Content.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(false), _alias)
                || ExitCode() != null) throw new InvalidOperationException();
            var request = LlamaAsrProtocol.Request(samples, _alias);
            try
            {
                using var content = new ByteArrayContent(request) { Headers = { ContentType = new("application/json") } };
                using var response = await client.PostAsync("v1/chat/completions", content, deadline.Token).ConfigureAwait(false);
                if (response.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException();
                var body = await response.Content.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(false);
                try
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    return LlamaAsrProtocol.Transcript(body);
                }
                finally { Array.Clear(body); }
            }
            finally { Array.Clear(request); }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && !_lifetime.IsCancellationRequested)
        {
            throw new TimeoutException();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            deadline.Token.ThrowIfCancellationRequested();
            // Neither native errors nor malformed JSON may expose audio or transcript fragments.
            throw new InvalidOperationException("Local dictation failed.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_lifetime.IsCancellationRequested) await _lifetime.CancelAsync().ConfigureAwait(false);
        await _owner.DisposeAsync().ConfigureAwait(false);
        try { await _discard.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or ObjectDisposedException or TimeoutException) { }
        _lifetime.Dispose();
    }
}
