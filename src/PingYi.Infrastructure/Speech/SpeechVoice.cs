using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using PingYi.Core;
using SherpaOnnx;

namespace PingYi.Infrastructure;

internal sealed partial class SpeechVoice : IDisposable
{
    private readonly OfflineTts? _melo;
    private readonly IntPtr _qwen;
    private readonly string _language, _speaker;
    private readonly float _speed;
    public int SampleRate => _melo?.SampleRate ?? 24000;

    public SpeechVoice(string dir, SpeechOptions options, string language, string device = "cpu")
    {
        _language = language;
        _speaker = options.Voice(language);
        _speed = options.Speed / 100f;
        string File(string name) => Path.Combine(dir, name);
        if (options.Reading == SpeechPack.Melo)
        {
            var c = new OfflineTtsConfig();
            c.Model.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
            c.Model.Provider = device;
            c.Model.Debug = 0;
            c.Model.Vits.Model = File("model.onnx");
            c.Model.Vits.Lexicon = File("lexicon.txt");
            c.Model.Vits.Tokens = File("tokens.txt");
            c.RuleFsts = string.Join(",", File("date.fst"), File("number.fst"), File("phone.fst"));
            _melo = new OfflineTts(c);
        }
        else
        {
            if (!System.Runtime.Intrinsics.X86.Avx2.IsSupported) throw new PlatformNotSupportedException();
            NativeSpeechCompute.BindVoice(device != "cpu");
            _qwen = device == "cpu" ? py_voice_open(File("talker.gguf"), File("codec.gguf"))
                : py_voice_open_device(File("talker.gguf"), File("codec.gguf"), device);
            if (_qwen == IntPtr.Zero) throw new InvalidDataException();
        }
    }

    [GeneratedRegex(@"(?<![A-Za-z])[A-Z]{2,6}(?![A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex Acronym();

    public void Generate(string text, Action<float[]> emit)
    {
        if (_melo != null)
        {
            var audio = _melo.Generate(Acronym().Replace(text, m => string.Join(" ", m.Value.ToCharArray())), _speed, 0);
            try { if (audio.NumSamples > 0) emit(audio.Samples); }
            finally { audio.Dispose(); }
            return;
        }
        bool Chunk(IntPtr data, int size, IntPtr _)
        {
            try
            {
                if (size <= 0 || size > 24000 * 64) return false;
                var pcm = new float[size];
                Marshal.Copy(data, pcm, 0, size);
                if (_speed == 1) emit(pcm);
                else
                {
                    var adjusted = new float[(int)(size / _speed)];
                    for (int i = 0; i < adjusted.Length; i++)
                    {
                        float x = i * _speed;
                        int start = (int)x;
                        adjusted[i] = pcm[start] + (pcm[Math.Min(size - 1, start + 1)] - pcm[start]) * (x - start);
                    }
                    emit(adjusted);
                }
                return true;
            }
            catch { return false; } // Never unwind into the native generation thread.
        }
        if (py_voice_speak(_qwen, text, _language, _speaker, Chunk) != 0) throw new InvalidDataException();
    }

    public void Dispose()
    {
        if (_qwen != IntPtr.Zero) py_voice_close(_qwen);
        _melo?.Dispose();
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool Emitter(IntPtr pcm, int size, IntPtr userData);

    [DllImport("pingyi-voice")] private static extern IntPtr py_voice_open(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string model, [MarshalAs(UnmanagedType.LPUTF8Str)] string codec);
    [DllImport("pingyi-voice")] private static extern IntPtr py_voice_open_device(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string model, [MarshalAs(UnmanagedType.LPUTF8Str)] string codec,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string device);
    [DllImport("pingyi-voice")] private static extern void py_voice_close(IntPtr context);
    [DllImport("pingyi-voice")] private static extern int py_voice_speak(IntPtr context,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string text, [MarshalAs(UnmanagedType.LPUTF8Str)] string language,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string speaker, Emitter emit);
}
