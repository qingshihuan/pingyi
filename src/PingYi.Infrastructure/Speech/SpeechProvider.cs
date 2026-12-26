using System.Diagnostics;
using System.Text;
using PingYi.Core;

namespace PingYi.Infrastructure;

public sealed class SpeechProvider : ISpeechProvider
{
    private readonly SpeechPackages _packages;
    private readonly string _preferences;
    private const int Idle = -1;
    private int _installing = Idle;
    private volatile bool _usingHuggingFace;
    private volatile DictationActivity? _activeDictation;
    public DictationActivity? ActiveDictation => _activeDictation;
    public bool UsingHuggingFace => _usingHuggingFace;
    public SpeechPack? InstallingPack => Volatile.Read(ref _installing) switch
    {
        Idle => null,
        var value => (SpeechPack)value
    };
    public event EventHandler? DictationStatusChanged;
    private readonly SemaphoreSlim _audio = new(1, 1);
    public bool Busy => InstallingPack != null || _audio.CurrentCount == 0;
    public bool HasSavedOptions { get; private set; }
    public SpeechOptions Options { get; private set; } = new();

    public SpeechProvider(AppDataPaths paths) : this(paths.ConfigDirectory, paths.ModelDirectory) { }

    internal SpeechProvider(string configDirectory, string modelDirectory)
    {
        _packages = new(Path.Combine(modelDirectory, "speech"));
        _preferences = Path.Combine(configDirectory, "speech-options.txt");
        try
        {
            if (File.Exists(_preferences) && File.ReadAllLines(_preferences) is [var asr, var tts, var voice, var speed, .. var enabled]
                && Enum.TryParse<SpeechPack>(asr, out var a) && Enum.TryParse<SpeechPack>(tts, out var t)
                && int.TryParse(speed, out var s))
            {
                // Four-line v0.11.0 preferences have both actions available.
                Options = new SpeechOptions(a, t, voice, s)
                {
                    DictationEnabled = enabled is not ["0", _],
                    ReadingEnabled = enabled is not [_, "0"]
                }.Normalize();
                HasSavedOptions = true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Save(SpeechOptions options)
    {
        var next = options.Normalize();
        var temp = _preferences + ".tmp";
        var lines = new List<string> { next.Dictation.ToString(), next.Reading.ToString(), next.Speaker, next.Speed.ToString() };
        if (!next.DictationEnabled || !next.ReadingEnabled)
            lines.AddRange([next.DictationEnabled ? "1" : "0", next.ReadingEnabled ? "1" : "0"]);
        File.WriteAllLines(temp, lines);
        File.Move(temp, _preferences, true);
        Options = next;
        HasSavedOptions = true;
        DictationStatusChanged?.Invoke(this, EventArgs.Empty);
    }
    public bool Installed(SpeechPack pack) => _packages.Installed(pack);
    public SpeechPackInfo Inspect(SpeechPack pack) => _packages.Inspect(pack) with
    { Supported = pack != SpeechPack.QwenTts || System.Runtime.Intrinsics.X86.Avx2.IsSupported };

    public async Task InstallAsync(SpeechPack pack, IProgress<double> progress, CancellationToken token)
    {
        if (Interlocked.CompareExchange(ref _installing, (int)pack, Idle) != Idle) throw new InvalidOperationException();
        var dictation = pack is SpeechPack.XAsr or SpeechPack.QwenAsr;
        try
        {
            if (dictation) DictationStatusChanged?.Invoke(this, EventArgs.Empty);
            await Task.Run(() => _packages.InstallAsync(pack, progress, token, mirror => _usingHuggingFace = mirror), token);
        }
        finally
        {
            _usingHuggingFace = false;
            Volatile.Write(ref _installing, Idle);
            if (dictation) DictationStatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public ISpeechSession Dictate()
    {
        var options = Options;
        return new SpeechSession(_audio, options.Dictation, options, "", "", phase =>
        {
            if (_activeDictation?.Phase == phase) return;
            _activeDictation = phase is { } value ? new(options.Dictation, value) : null;
            DictationStatusChanged?.Invoke(this, EventArgs.Empty);
        });
    }
    public ISpeechSession Speak(string text, string targetLanguage) =>
        new SpeechSession(_audio, Options.Reading, Options, text, targetLanguage);
    public ISpeechSession Preview(SpeechOptions options, bool english)
    {
        options = options.Normalize();
        return new SpeechSession(_audio, options.Reading, options,
            english ? "You can pick up your luggage near the exit." : "请收好随身物品，下一站是杭州东站。",
            english ? "en" : "zh");
    }
}

// Use inherited pipes, no sockets, files or command-line content. Native errors
// can include words from the source. Never relay them to logs or error dialogs.
internal sealed class SpeechSession(SemaphoreSlim audio, SpeechPack pack, SpeechOptions settings,
    string text, string target, Action<SpeechPhase?>? dictationPhase = null) : ISpeechSession
{
    private readonly CancellationTokenSource _stop = new();
    private Stream? _commands;
    private readonly object _sync = new();
    private void Command(byte value)
    {
        lock (_sync)
        {
            try { _commands?.WriteByte(value); _commands?.Flush(); }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { _stop.Cancel(); }
        }
    }
    public void StopDictation() => Command(1);
    public void Pause(bool paused) => Command(paused ? (byte)2 : (byte)3);
    public void Dispose() => _stop.Cancel();

    public Task RunAsync(IProgress<SpeechProgress> progress, CancellationToken token) =>
        Task.Run(() => Run(progress, token), token);

    private async Task Run(IProgress<SpeechProgress> progress, CancellationToken token)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
        if (!await audio.WaitAsync(TimeSpan.FromSeconds(2), cancel.Token)) throw new InvalidOperationException();
        try
        {
            dictationPhase?.Invoke(SpeechPhase.Loading);
            await RunWorker(progress, cancel);
        }
        finally
        {
            try { dictationPhase?.Invoke(null); }
            finally { audio.Release(); }
        }
    }

    private async Task RunWorker(IProgress<SpeechProgress> progress, CancellationTokenSource cancel)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            WorkingDirectory = AppContext.BaseDirectory
        };
        if (Path.GetFileNameWithoutExtension(info.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "PingYi.App.dll"));
        info.ArgumentList.Add(SpeechWorker.Switch);
        cancel.Token.ThrowIfCancellationRequested();
        await using var child = OwnedProcessScope.Start(info);
        var p = child.Process;
        using var registration = cancel.Token.Register(() => _ = child.StopAsync());
        var discard = p.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            using var writer = new BinaryWriter(p.StandardInput.BaseStream, Encoding.UTF8, true);
            writer.Write((int)pack);
            writer.Write(settings.Speaker);
            writer.Write(settings.Speed);
            writer.Write(target);
            writer.Write(text);
            writer.Flush();
            lock (_sync) _commands = writer.BaseStream;
            using var reader = new BinaryReader(p.StandardOutput.BaseStream, Encoding.UTF8, true);
            while (true)
            {
                var state = (SpeechPhase)reader.ReadByte();
                if (!Enum.IsDefined(state)) throw new InvalidDataException();
                var update = new SpeechProgress(state, reader.ReadString(), reader.ReadInt32());
                cancel.Token.ThrowIfCancellationRequested();
                if (state is SpeechPhase.Listening or SpeechPhase.Recognizing) dictationPhase?.Invoke(state);
                progress.Report(update);
                if (state == SpeechPhase.Finished) break;
            }
            await p.WaitForExitAsync(cancel.Token);
            await discard;
            if (p.ExitCode != 0) throw new InvalidOperationException();
        }
        catch (Exception) when (cancel.IsCancellationRequested) { throw new OperationCanceledException(cancel.Token); }
        finally { lock (_sync) _commands = null; }
    }
}
