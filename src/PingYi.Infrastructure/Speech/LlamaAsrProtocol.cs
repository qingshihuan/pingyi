using System.Buffers;
using System.Text;
using System.Text.Json;

namespace PingYi.Infrastructure;

internal static class LlamaAsrProtocol
{
    internal const int SampleRate = 16000;
    internal const int MaxSamples = 15 * SampleRate;

    internal static byte[] Request(float[] samples, string alias)
    {
        if (samples.Length is 0 or > MaxSamples) throw new InvalidDataException();
        var bytes = samples.Length * sizeof(short);
        var wav = new byte[44 + bytes];
        try
        {
            using var buffer = new MemoryStream(wav);
            using var audio = new BinaryWriter(buffer, Encoding.UTF8);
            audio.Write("RIFF"u8);
            audio.Write(36 + bytes);
            audio.Write("WAVEfmt "u8);
            audio.Write(16);
            audio.Write((short)1);  // PCM
            audio.Write((short)1);  // mono
            audio.Write(SampleRate);
            audio.Write(SampleRate * sizeof(short));
            audio.Write((short)sizeof(short));
            audio.Write((short)16);
            audio.Write("data"u8);
            audio.Write(bytes);
            foreach (var sample in samples)
            {
                if (!float.IsFinite(sample)) throw new InvalidDataException();
                audio.Write((short)Math.Clamp(MathF.Round(sample * 32768), short.MinValue, short.MaxValue));
            }

            return WriteRequest(wav, alias);
        }
        finally { Array.Clear(wav); }
    }

    // Trimmed builds disable reflection. Write the short, fixed protocol directly,
    // encoding the WAV to base64 without ever creating an audio string.
    private static byte[] WriteRequest(byte[] wav, string alias)
    {
        var data = new ArrayBufferWriter<byte>(((wav.Length + 2) / 3) * 4 + 512);
        try
        {
            using var json = new Utf8JsonWriter(data);
            json.WriteStartObject();
            json.WriteString("model", alias);
            json.WriteStartArray("messages");
            json.WriteStartObject();
            json.WriteString("role", "user");
            json.WriteStartArray("content");
            json.WriteStartObject();
            json.WriteString("type", "input_audio");
            json.WriteStartObject("input_audio");
            json.WriteBase64String("data", wav);
            json.WriteString("format", "wav");
            json.WriteEndObject();
            json.WriteEndObject();
            json.WriteEndArray();
            json.WriteEndObject();
            json.WriteEndArray();
            json.WriteNumber("temperature", 0);
            json.WriteNumber("seed", 42);
            json.WriteNumber("max_tokens", 256);
            json.WriteBoolean("cache_prompt", false);
            json.WriteBoolean("stream", false);
            json.WriteEndObject();
            json.Flush();
            return data.WrittenSpan.ToArray();
        }
        finally { data.Clear(); }
    }

    internal static bool HasAlias(byte[] payload, string alias)
    {
        using var doc = JsonDocument.Parse(payload);
        return doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array &&
            data.EnumerateArray().Any(entry => entry.TryGetProperty("id", out var id)
                && id.ValueKind == JsonValueKind.String && id.ValueEquals(alias));
    }

    internal static string Transcript(byte[] payload)
    {
        using var doc = JsonDocument.Parse(payload);
        if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() != 1 || !choices[0].TryGetProperty("finish_reason", out var reason) ||
            !reason.ValueEquals("stop") || !choices[0].TryGetProperty("message", out var message) ||
            !message.TryGetProperty("content", out var value)) throw new InvalidDataException();
        // llama.cpp can move the language prefix into reasoning_content or leave it in content.
        // No speech yields an empty transcript. Never show reasoning or a language tag as text.
        var text = value.GetString()?.Trim() ?? "";
        const string marker = "<asr_text>";
        var index = text.IndexOf(marker, StringComparison.Ordinal);
        if (index == 0 || (index > 0 && text.StartsWith("language ", StringComparison.OrdinalIgnoreCase)))
            text = text[(index + marker.Length)..].Trim();
        return text;
    }
}
