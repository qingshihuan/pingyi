using System.Diagnostics;
using System.Text;
using PingYi.Core;

namespace PingYi.Infrastructure;

public sealed class SpeechProvider : ISpeechProvider
{
    private readonly SpeechPackages _packages;
    private readonly string _preferences;
    private int _installing;
    private readonly SemaphoreSlim _audio = new(1, 1);
    public bool Busy => Volatile.Read(ref _installing) != 0 || _audio.CurrentCount == 0;
    public SpeechOptions Options { get; private set; } = new();

    public SpeechProvider(AppDataPaths paths)
    {
        _packages = new(Path.Combine(paths.ModelDirectory, "speech"));
        _preferences = Path.Combine(paths.ConfigDirectory, "speech-options.txt");
        try
        {
            if (File.Exists(_preferences) && File.ReadAllLines(_preferences) is [var asr, var tts, var voice, var speed]
                && Enum.TryParse<SpeechPack>(asr, out var a) && Enum.TryParse<SpeechPack>(tts, out var t)
                && int.TryParse(speed, out var s))
                Options = new SpeechOptions(a, t, voice, s).Normalize();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Save(SpeechOptions options)
    {
        var next = options.Normalize();
        var temp = _preferences + ".tmp";
        File.WriteAllLines(temp, [next.Dictation.ToString(), next.Reading.ToString(), next.Speaker, next.Speed.ToString()]);
        File.Move(temp, _preferences, true);
        Options = next;
    }
    public bool Installed(SpeechPack pack) => _packages.Installed(pack);

    public async Task InstallAsync(SpeechPack pack, IProgress<double> progress, CancellationToken token)
    {
        if (Interlocked.Exchange(ref _installing, 1) != 0) throw new InvalidOperationException();
        try { await Task.Run(() => _packages.InstallAsync(pack, progress, token), token); }
        finally { Volatile.Write(ref _installing, 0); }
    }

    public ISpeechSession Dictate() => new SpeechSession(_audio, Options.Dictation, Options, "", "");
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
    string text, string target) : ISpeechSession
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
        try { await RunWorker(progress, cancel); }
        finally { audio.Release(); }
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
