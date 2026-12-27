using System.Diagnostics;
using System.Text;
using System.Text.Json;
using PingYi.Infrastructure;

namespace PingYi.Core.Tests;

public sealed class LlamaAsrTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("Vulkan1")]
    [InlineData("CUDA0")]
    [InlineData("ROCm2")]
    public void Uses_selected_runtime_with_private_offline_options(string? device)
    {
        var server = Path.GetFullPath("llama-server");
        var folder = Path.GetFullPath("测试 模型");
        var info = LlamaAsrSession.CreateStartInfo(server, folder, device, 45201, "session-alias", "ephemeral");
        var args = info.ArgumentList;
        string Value(string key) { Assert.Contains(key, args); return args[args.IndexOf(key) + 1]; }
        Assert.False(info.UseShellExecute);
        Assert.True(info.RedirectStandardOutput && info.RedirectStandardError);
        Assert.Equal(server, info.FileName);
        Assert.Equal(Path.Combine(folder, "model.gguf"), Value("-m"));
        Assert.Equal(Path.Combine(folder, "mmproj.gguf"), Value("--mmproj"));
        Assert.Equal("127.0.0.1", Value("--host"));
        Assert.Equal("45201", Value("--port"));
        Assert.Equal("0", Value("--cache-ram"));
        Assert.Equal("none", Value("--split-mode"));
        Assert.Equal(device ?? "none", Value("--device"));
        Assert.Equal(device == null ? "0" : "99", Value("--n-gpu-layers"));
        Assert.Equal(device == null, args.Contains("--no-mmproj-offload"));
        Assert.Contains("--offline", args);
        Assert.Contains("--log-disable", args);
        Assert.Contains("--no-webui", args);
        Assert.DoesNotContain("session-alias", args);
        Assert.DoesNotContain("ephemeral", args);
        Assert.Equal("session-alias", info.Environment["LLAMA_ARG_ALIAS"]);
        Assert.Equal("ephemeral", info.Environment["LLAMA_API_KEY"]);
        Assert.DoesNotContain("LLAMA_ARG_API_KEY_FILE", info.Environment.Keys);
    }

    [Fact]
    public void Rejects_ambiguous_multi_gpu_selections() =>
        Assert.Throws<InvalidOperationException>(() => LlamaAsrSession.CreateStartInfo(
            Path.GetFullPath("llama-server"), Path.GetFullPath("model"), "Vulkan0,Vulkan1", 45201, "model", "key"));

    [Fact]
    public void Sends_mono_pcm16_with_saturating_conversion_and_disables_cache()
    {
        using var doc = JsonDocument.Parse(LlamaAsrProtocol.Request([-2, -1, -0.5f, 0, 0.5f, 1, 2], "test"));
        var root = doc.RootElement;
        Assert.False(root.GetProperty("cache_prompt").GetBoolean());
        Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.Equal("test", root.GetProperty("model").GetString());
        Assert.Equal(0, root.GetProperty("temperature").GetInt32());
        Assert.Equal(42, root.GetProperty("seed").GetInt32());
        Assert.Equal(256, root.GetProperty("max_tokens").GetInt32());
        var message = Assert.Single(root.GetProperty("messages").EnumerateArray());
        Assert.Equal("user", message.GetProperty("role").GetString());
        var part = Assert.Single(message.GetProperty("content").EnumerateArray());
        Assert.Equal("input_audio", part.GetProperty("type").GetString());
        var audio = part.GetProperty("input_audio");
        Assert.Equal("wav", audio.GetProperty("format").GetString());
        using var reader = new BinaryReader(new MemoryStream(audio.GetProperty("data").GetBytesFromBase64()));
        Assert.Equal("RIFF", Encoding.ASCII.GetString(reader.ReadBytes(4)));
        Assert.Equal(36 + 14, reader.ReadInt32());
        Assert.Equal("WAVEfmt ", Encoding.ASCII.GetString(reader.ReadBytes(8)));
        Assert.Equal(16, reader.ReadInt32());
        Assert.Equal(1, reader.ReadInt16());
        Assert.Equal(1, reader.ReadInt16());
        Assert.Equal(16000, reader.ReadInt32());
        Assert.Equal(32000, reader.ReadInt32());
        Assert.Equal(2, reader.ReadInt16());
        Assert.Equal(16, reader.ReadInt16());
        Assert.Equal("data", Encoding.ASCII.GetString(reader.ReadBytes(4)));
        Assert.Equal(14, reader.ReadInt32());
        Assert.Equal(new short[] { -32768, -32768, -16384, 0, 16384, 32767, 32767 },
            Enumerable.Range(0, 7).Select(_ => reader.ReadInt16()));
        Assert.Equal(reader.BaseStream.Length, reader.BaseStream.Position);
    }

    [Fact]
    public void Audio_segment_must_be_finite_and_at_most_fifteen_seconds()
    {
        Assert.NotEmpty(LlamaAsrProtocol.Request(new float[240000], "test"));
        Assert.Throws<InvalidDataException>(() => LlamaAsrProtocol.Request(new float[240001], "test"));
        Assert.Throws<InvalidDataException>(() => LlamaAsrProtocol.Request([], "test"));
        Assert.Throws<InvalidDataException>(() => LlamaAsrProtocol.Request([float.NaN], "test"));
        Assert.Throws<InvalidDataException>(() => LlamaAsrProtocol.Request([float.PositiveInfinity], "test"));
    }

    [Theory]
    [InlineData("language Chinese<asr_text> 甲乙 ", "甲乙")]
    [InlineData("language English<asr_text>Hello.", "Hello.")]
    [InlineData("language None<asr_text>", "")]
    [InlineData("<asr_text>結果", "結果")]
    [InlineData(" A word <asr_text> in context ", "A word <asr_text> in context")]
    [InlineData("language study", "language study")]
    [InlineData(null, "")]
    [InlineData("  ", "")]
    public void Accepts_both_server_templates_and_does_not_copy_reasoning(string? content, string expected)
    {
        var message = new { content, reasoning_content = "language Chinese" };
        var response = new { choices = new[] { new { finish_reason = "stop", message } } };
        Assert.Equal(expected, LlamaAsrProtocol.Transcript(JsonSerializer.SerializeToUtf8Bytes(response)));
    }

    [Theory]
    [InlineData("""{"choices":[]}""")]
    [InlineData("""{"choices":[{"finish_reason":"length","message":{"content":"partial"}}]}""")]
    [InlineData("""{"choices":[{"finish_reason":"stop","message":{"reasoning_content":"metadata"}}]}""")]
    public void Does_not_return_truncated_or_malformed_transcripts(string payload) =>
        Assert.Throws<InvalidDataException>(() => LlamaAsrProtocol.Transcript(Encoding.UTF8.GetBytes(payload)));

    [Fact]
    public async Task Cancellation_precedes_process_start() =>
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            LlamaAsrSession.StartAsync("", "", null, new CancellationToken(true)));

    // A small loopback fixture exercises the actual HTTP stack without weights or a microphone.
    private const string Server = """
        import http.server, json, os, time
        mode = os.environ["TEST_MODE"]
        class Handler(http.server.BaseHTTPRequestHandler):
            protocol_version = "HTTP/1.1"
            checked = False
            def log_message(self, *args): pass
            def reply(self, status, payload):
                data = json.dumps(payload).encode()
                self.send_response(status)
                self.send_header("Content-Length", str(len(data)))
                if status == 302: self.send_header("Location", "/v1/models")
                if mode == "close" and self.command == "GET":
                    self.send_header("Connection", "close")
                    self.close_connection = True
                self.end_headers()
                self.wfile.write(data)
            def do_GET(self):
                if self.headers.get("Authorization") != "Bearer ephemeral": return self.reply(401, {})
                if mode == "pending": time.sleep(20)
                if mode == "redirect" and not self.checked:
                    self.checked = True
                    return self.reply(302, {})
                self.checked = True
                self.reply(200, {"data":[{"id": "unexpected" if mode == "other" else "session"}]})
            def do_POST(self):
                if not self.checked and mode != "close": return self.reply(400, {})
                body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
                if body["model"] != "session" or self.path != "/v1/chat/completions": return self.reply(400, {})
                if mode == "error": return self.reply(500, {"detail":"private-error-marker"})
                if mode == "oversized": return self.reply(200, {"content": "x" * 70000})
                if mode == "recognizing": time.sleep(20)
                msg = {"content":"language English<asr_text>ok"}
                self.reply(200, {"choices":[{"finish_reason":"stop","message":msg}]})
        server = http.server.ThreadingHTTPServer(("127.0.0.1",0),Handler)
        print(server.server_port, flush=True)
        server.serve_forever()
        """;

    private static async Task<LlamaAsrSession> Fixture(string mode)
    {
        var info = new ProcessStartInfo(OperatingSystem.IsWindows() ? "python" : "python3")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardError = true, RedirectStandardOutput = true,
            ArgumentList = { "-u", "-c", Server }
        };
        info.Environment["TEST_MODE"] = mode;
        var owner = OwnedProcessScope.Start(info);
        try
        {
            var port = await owner.Process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
            return new LlamaAsrSession(owner, int.Parse(port!), "session", "ephemeral");
        }
        catch { await owner.DisposeAsync(); throw; }
    }

    [Fact]
    public async Task Multiple_segments_reuse_the_same_server_and_check_each_connection()
    {
        await using var session = await Fixture("ok");
        Assert.Empty(await session.TranscribeAsync([], default));
        Assert.Equal("ok", await session.TranscribeAsync([0.25f], default));
        Assert.Equal("ok", await session.TranscribeAsync([0.5f], default));
        await session.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.TranscribeAsync([0], default));
    }

    [Theory]
    [InlineData("other")]
    [InlineData("redirect")]
    [InlineData("close")]
    [InlineData("error")]
    [InlineData("oversized")]
    public async Task Foreign_alias_redirect_disconnection_or_server_error_fails_closed(string mode)
    {
        await using var session = await Fixture(mode);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.TranscribeAsync([0.25f], default));
        Assert.DoesNotContain("private-error-marker", error.ToString());
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("recognizing")]
    public async Task Cancellation_stops_waiting_for_a_stalled_probe_or_transcription(string mode)
    {
        await using var session = await Fixture(mode);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            session.TranscribeAsync([0.5f], cancellation.Token).WaitAsync(TimeSpan.FromSeconds(5)));
    }
}
