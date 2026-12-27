using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using PingYi.Core;
using SherpaOnnx;

namespace PingYi.Infrastructure;

public sealed class SpeechWorker
{
    public const string Switch = "--speech-worker";
    private volatile bool _finish, _paused;
    private readonly BinaryWriter _events = new(Console.OpenStandardOutput(), Encoding.UTF8, true);
    private readonly object _eventGate = new();

    private void Send(SpeechPhase phase, string text = "", int seconds = 0)
    {
        lock (_eventGate)
        {
            _events.Write((byte)phase);
            _events.Write(text);
            _events.Write(seconds);
            _events.Flush();
        }
    }

    public static int MainLoop()
    {
        try
        {
            if (!Console.IsInputRedirected || !Console.IsOutputRedirected || !Console.IsErrorRedirected) return 2;
            var worker = new SpeechWorker();
            using var reader = new BinaryReader(Console.OpenStandardInput(), Encoding.UTF8, true);
            var pack = (SpeechPack)reader.ReadInt32();
            var options = new SpeechOptions(pack, pack, reader.ReadString(), reader.ReadInt32()).Normalize();
            var choice = reader.ReadString();
            var target = reader.ReadString();
            var text = reader.ReadString();
            var root = new SpeechPackages(Path.Combine(new AppDataPaths().ModelDirectory, "speech"));
            if (!root.Installed(pack)) return 3;
            var device = "cpu";
            if (pack == SpeechPack.QwenAsr && choice != "cpu") return 3; // Capture only. The parent owns llama.cpp.
            if (choice != "cpu")
            {
                var inventory = NativeSpeechCompute.Enumerate(SpeechComputeDevice.BackendFor(pack));
                var selected = SpeechComputeDevice.Resolve(pack, choice, inventory);
                if (selected == null) return 6;
                worker.Send(SpeechPhase.Loading, selected.Label);
                device = NativeSpeechCompute.Activate(selected);
            }
            else worker.Send(SpeechPhase.Loading, "CPU");
            // A few native readers use narrow Windows paths. The isolated worker
            // can use ASCII-relative names even when the profile contains CJK.
            Environment.CurrentDirectory = root.Folder(pack);
            const string dir = ".";
            // EOF means the desktop exited. Do not leave a microphone behind.
            new Thread(() =>
            {
                try
                {
                    while (true)
                    {
                        var command = reader.ReadByte();
                        if (command == 1) worker._finish = true;
                        else if (command is 2 or 3) worker._paused = command == 2;
                    }
                }
                catch { Environment.Exit(0); }
            }) { IsBackground = true }.Start();

            var transcript = "";
            if (pack is SpeechPack.XAsr or SpeechPack.QwenAsr or SpeechPack.QwenAsrOnnx)
                transcript = worker.Listen(pack, dir, device);
            else
            {
                var language = SpeechOptions.Language(pack, target);
                if (language == null || string.IsNullOrWhiteSpace(text)) return 4;
                worker.ReadAloud(dir, options, text, language, device);
            }
            worker.Send(SpeechPhase.Finished, transcript);
            return 0;
        }
        catch { return 5; }
    }

    private void Ready(string device)
    {
        NativeSpeechCompute.Verify(device);
        Send(SpeechPhase.Ready);
    }

    private string Listen(SpeechPack pack, string dir, string device)
    {
        using var recognizer = pack == SpeechPack.QwenAsr ? null : new DictationDecoder(pack, dir, device);
        Ready(device);
        if (_finish) return "";
        using var microphone = new SpeechDevice(true, 16000);
        var frame = new float[320];
        var sentence = new List<float>();
        var complete = new StringBuilder();
        int voice = 0, quiet = 0, ticks = 0;
        string previous = "";
        var time = Stopwatch.StartNew();
        int remaining = -1;
        Send(SpeechPhase.Listening);
        while (time.Elapsed < TimeSpan.FromSeconds(60))
        {
            // Drain only frames already captured when Finish was pressed.
            if (_finish && remaining < 0) remaining = microphone.Pending() / frame.Length;
            if (remaining == 0) break;
            if (!microphone.Read(frame))
            {
                if (_finish) break;
                Thread.Sleep(5);
                continue;
            }
            ticks++;
            if (remaining > 0) remaining--;
            double energy = 0;
            foreach (float sample in frame) energy += sample * sample;
            if (energy / frame.Length >= 0.000009) { quiet = 0; voice++; } else quiet++;
            if (quiet >= 400 && voice < 4) break;
            sentence.AddRange(frame);
            if (voice == 0 && sentence.Count > 8000) sentence.RemoveRange(0, frame.Length);
            var partial = recognizer?.Feed(frame) ?? "";
            if ((voice >= 4 && quiet >= 40) || sentence.Count >= LlamaAsrProtocol.MaxSamples)
            {
                if (voice >= 3) FinishSegment();
                sentence.Clear();
                partial = "";
                voice = quiet = 0;
            }
            if (partial != previous || ticks % 25 == 0)
            {
                previous = partial;
                var current = new StringBuilder(complete.ToString());
                if (voice >= 4) Append(current, partial);
                Send(SpeechPhase.Listening, current.ToString(), (int)time.Elapsed.TotalSeconds);
            }
        }
        microphone.Dispose();
        Send(SpeechPhase.Recognizing);
        if (voice >= 3) FinishSegment();
        return complete.ToString();

        void FinishSegment()
        {
            if (recognizer != null) Append(complete, recognizer.Finish(sentence));
            else
            {
                lock (_eventGate) SpeechAudioPipe.Write(_events, CollectionsMarshal.AsSpan(sentence));
            }
        }
    }

    internal static void Append(StringBuilder result, string next)
    {
        next = next.Trim();
        if (next.Length == 0) return;
        if (result.Length > 0 && result[^1] <= 127 && next[0] <= 127) result.Append(' ');
        result.Append(next);
    }

    private void ReadAloud(string dir, SpeechOptions options, string text, string language, string device)
    {
        using var voice = new SpeechVoice(dir, options, language, device);
        var sampleRate = voice.SampleRate;
        if (sampleRate <= 0) throw new InvalidDataException();
        Ready(device);
        using var player = new SpeechDevice(false, sampleRate);
        var started = false;
        foreach (var part in SpeechOptions.Sentences(text))
        {
            voice.Generate(part, samples =>
            {
                if (!started) { Send(SpeechPhase.Speaking); started = true; }
                player.Write(samples, () => _paused);
            });
        }
        if (!started) throw new InvalidOperationException();
        player.Drain();
    }
}

internal sealed class DictationDecoder : IDisposable
{
    private readonly OnlineRecognizer? _online;
    private OnlineStream? _stream;
    private readonly OfflineRecognizer? _offline;
    private string _partial = "";
    public DictationDecoder(SpeechPack pack, string dir, string provider = "cpu")
    {
        if (pack is not (SpeechPack.XAsr or SpeechPack.QwenAsrOnnx)) throw new ArgumentOutOfRangeException(nameof(pack));
        string File(string name) => Path.Combine(dir, name);
        if (pack == SpeechPack.XAsr)
        {
            var c = new OnlineRecognizerConfig();
            c.ModelConfig.NumThreads = 2;
            c.ModelConfig.Provider = provider;
            c.ModelConfig.Debug = 0;
            c.ModelConfig.Transducer.Encoder = File("encoder.int8.onnx");
            c.ModelConfig.Transducer.Decoder = File("decoder.onnx");
            c.ModelConfig.Transducer.Joiner = File("joiner.int8.onnx");
            c.ModelConfig.Tokens = File("tokens.txt");
            c.FeatConfig.SampleRate = 16000;
            c.FeatConfig.FeatureDim = 80;
            c.DecodingMethod = "greedy_search";
            c.EnableEndpoint = 0;
            _online = new OnlineRecognizer(c);
            _stream = _online.CreateStream();
            if (_stream.Handle == IntPtr.Zero) throw new InvalidDataException();
        }
        else
        {
            var c = new OfflineRecognizerConfig();
            c.ModelConfig.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
            c.ModelConfig.Provider = provider;
            c.ModelConfig.Debug = 0;
            c.FeatConfig.SampleRate = 16000;
            c.FeatConfig.FeatureDim = 128;
            c.ModelConfig.Qwen3Asr.ConvFrontend = File("conv_frontend.onnx");
            c.ModelConfig.Qwen3Asr.Encoder = File("encoder.int8.onnx");
            c.ModelConfig.Qwen3Asr.Decoder = File("decoder.int8.onnx");
            c.ModelConfig.Qwen3Asr.Tokenizer = File("tokenizer");
            c.ModelConfig.Qwen3Asr.MaxNewTokens = 256;
            c.ModelConfig.Qwen3Asr.MaxTotalLen = 768;
            _offline = new OfflineRecognizer(c);
            // sherpa's .NET wrapper can hold a null native recognizer after a
            // failed session load. Detect this before opening the microphone.
            using var probe = _offline.CreateStream();
            if (probe.Handle == IntPtr.Zero) throw new InvalidDataException();
        }
    }

    public string Feed(float[] frame)
    {
        if (_online == null) return "";
        _stream!.AcceptWaveform(16000, frame);
        while (_online.IsReady(_stream))
        {
            _online.Decode(_stream);
            _partial = _online.GetResult(_stream).Text;
        }
        return _partial;
    }

    public string Finish(List<float> sentence)
    {
        if (_online == null)
        {
            using var stream = _offline!.CreateStream();
            stream.AcceptWaveform(16000, sentence.ToArray());
            _offline.Decode(stream);
            return stream.Result.Text;
        }
        _stream!.AcceptWaveform(16000, new float[16000]);
        _stream.InputFinished();
        while (_online.IsReady(_stream)) _online.Decode(_stream);
        var text = _online.GetResult(_stream).Text;
        _stream.Dispose();
        _stream = _online.CreateStream();
        _partial = "";
        return text;
    }

    public void Dispose() { _stream?.Dispose(); _online?.Dispose(); _offline?.Dispose(); }
}

internal sealed class SpeechDevice : IDisposable
{
    private IntPtr _handle;
    public SpeechDevice(bool capture, int sampleRate)
    {
        _handle = py_open(capture ? 1 : 0, sampleRate);
        if (_handle == IntPtr.Zero) throw new IOException();
    }
    public bool Read(float[] data)
    {
        if (Pending() < data.Length) return false;
        if (py_transfer(_handle, data, data.Length, 0) != data.Length) throw new IOException();
        return true;
    }
    internal int Pending()
    {
        var n = py_pending(_handle);
        return n >= 0 ? n : throw new IOException();
    }
    public unsafe void Write(float[] samples, Func<bool> paused)
    {
        int offset = 0;
        var timer = Stopwatch.StartNew();
        while (offset < samples.Length)
        {
            if (paused()) { Thread.Sleep(25); timer.Restart(); continue; }
            int n;
            fixed (float* address = samples)
                n = WriteSamples(_handle, address + offset, samples.Length - offset, 1);
            if (n < 0 || timer.Elapsed > TimeSpan.FromSeconds(5)) throw new IOException();
            if (n == 0) Thread.Sleep(8);
            else { offset += n; timer.Restart(); }
        }
    }
    public void Drain()
    {
        var timer = Stopwatch.StartNew();
        while (Pending() > 0 && timer.Elapsed < TimeSpan.FromSeconds(3)) Thread.Sleep(10);
        Thread.Sleep(130);
    }
    public void Dispose()
    {
        var old = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (old != IntPtr.Zero) py_close(old);
    }
    [DllImport("pingyi-audio")] private static extern IntPtr py_open(int capture, int hz);
    [DllImport("pingyi-audio")] private static extern int py_pending(IntPtr handle);
    [DllImport("pingyi-audio")] private static extern void py_close(IntPtr handle);
    [DllImport("pingyi-audio")] private static extern int py_transfer(IntPtr handle, [Out] float[] samples, int count, int write);
    [DllImport("pingyi-audio", EntryPoint = "py_transfer")] private static extern unsafe int WriteSamples(IntPtr handle, float* samples, int count, int write);
}
