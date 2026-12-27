using System.Runtime.InteropServices;

namespace PingYi.Infrastructure;

// A bounded binary frame for 16 kHz mono PCM, interleaved with progress events.
internal static class SpeechAudioPipe
{
    internal const byte Segment = 0x80;

    internal static void Write(BinaryWriter writer, ReadOnlySpan<float> samples)
    {
        if (samples.Length is < 1 or > LlamaAsrProtocol.MaxSamples) throw new InvalidDataException();
        writer.Write(Segment);
        writer.Write(samples.Length);
        writer.Write(MemoryMarshal.AsBytes(samples));
        writer.Flush();
    }

    internal static float[] Read(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        if (count is < 1 or > LlamaAsrProtocol.MaxSamples) throw new InvalidDataException();
        var pcm = new float[count];
        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(pcm.AsSpan()));
        return pcm;
    }
}
