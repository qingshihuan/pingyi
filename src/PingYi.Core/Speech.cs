using System.Text;

namespace PingYi.Core;

// Keep the original values stable for the worker protocol.
public enum SpeechPack { XAsr, QwenAsr, Melo, QwenTts, QwenAsrOnnx }
public sealed record SpeechOptions(SpeechPack Dictation = SpeechPack.XAsr,
    SpeechPack Reading = SpeechPack.Melo, string Speaker = "auto", int Speed = 100)
{
    public bool DictationEnabled { get; init; } = true;
    public bool ReadingEnabled { get; init; } = true;
    public bool AutoReadTranslation { get; init; } = true;
    public string DictationDevice { get; init; } = "auto";
    public string ReadingDevice { get; init; } = "auto";
    public static readonly string[] Speakers = ["auto", "Vivian", "Serena", "Uncle_Fu", "Dylan",
        "Eric", "Ryan", "Aiden", "Ono_Anna", "Sohee"];
    public SpeechOptions Normalize() => this with
    {
        Dictation = Dictation is SpeechPack.QwenAsr or SpeechPack.QwenAsrOnnx ? Dictation : SpeechPack.XAsr,
        Reading = Reading == SpeechPack.QwenTts ? Reading : SpeechPack.Melo,
        DictationDevice = SpeechComputeDevice.Normalize(DictationDevice, Dictation),
        ReadingDevice = SpeechComputeDevice.Normalize(ReadingDevice, Reading),
        Speaker = Speakers.Contains(Speaker) ? Speaker : "auto",
        Speed = Speed is 75 or 100 or 125 or 150 ? Speed : 100
    };

    public static string? Language(SpeechPack pack, string target) => target switch
    {
        "zh" or "zh-Hant" => "chinese", "en" => "english",
        _ when pack != SpeechPack.QwenTts => null,
        "ja" => "japanese", "ko" => "korean", "de" => "german", "fr" => "french",
        "ru" => "russian", "es" => "spanish", "it" => "italian", "pt" => "portuguese",
        _ => null
    };
    public string Voice(string lang) => Speaker != "auto" ? Speaker.ToLowerInvariant() : lang switch
    {
        "chinese" => "vivian", "japanese" => "ono_anna", "korean" => "sohee", _ => "ryan"
    };

    public static IEnumerable<string> Sentences(string text)
    {
        var part = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value == 0) continue;
            part.Append(rune);
            if (rune.Value is '。' or '！' or '？' or '!' or '?' or '\n'
                || (rune.Value == ' ' && part.Length > 1 && part[^2] == '.')
                || (part.Length >= 84 && (Rune.IsWhiteSpace(rune) || Rune.IsPunctuation(rune) || rune.Value > 0x2fff))
                || part.Length >= 145)
            {
                var item = part.ToString().Trim();
                if (item.Length > 0) yield return item;
                part.Clear();
            }
        }
        if (part.ToString().Trim() is { Length: > 0 } last) yield return last;
    }
}

public enum SpeechPhase { Loading, Listening, Recognizing, Speaking, Paused, Finished, Ready }
public sealed record SpeechProgress(SpeechPhase Phase, string Text = "", int Seconds = 0, string Device = "");
public sealed record DictationActivity(SpeechPack Pack, SpeechPhase Phase);

public interface ISpeechSession : IDisposable
{
    Task RunAsync(IProgress<SpeechProgress> progress, CancellationToken token);
    void StopDictation();
    void Pause(bool paused);
}

public interface ISpeechProvider
{
    SpeechOptions Options { get; }
    bool HasSavedOptions { get; }
    bool Busy { get; }
    Task<IReadOnlyList<SpeechComputeDevice>> DetectDevicesAsync(CancellationToken token) =>
        Task.FromResult<IReadOnlyList<SpeechComputeDevice>>([]);
    SpeechPack? InstallingPack => null;
    bool UsingHuggingFace => false;
    bool InstallingVoiceRuntime => false;
    DictationActivity? ActiveDictation => null;
    event EventHandler? DictationStatusChanged;
    SpeechPackInfo Inspect(SpeechPack pack);
    bool Installed(SpeechPack pack);
    Task InstallAsync(SpeechPack pack, IProgress<double> progress, CancellationToken token);
    void Save(SpeechOptions options);
    ISpeechSession Dictate();
    ISpeechSession Speak(string text, string targetLanguage);
    ISpeechSession Preview(SpeechOptions options, bool english);
}
