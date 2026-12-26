using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PingYi.Core;
using PingYi.Infrastructure;
using Xunit;

namespace PingYi.App.Tests;

public sealed class FirstRunSpeechTests
{
    private static readonly SpeechHardware Light = new(4, 2900, true, TranslationLoad.Cpu);
    private static readonly SpeechHardware Fast = new(16, 17408, true, TranslationLoad.DedicatedGpu);

    private sealed class FakeSpeech : ISpeechProvider
    {
        public SpeechOptions Options { get; set; } = new();
        public bool HasSavedOptions { get; set; }
        public bool Busy => false;
        public event EventHandler? DictationStatusChanged { add { } remove { } }
        public SpeechPack? InstallingPack { get; set; }
        public DictationActivity? ActiveDictation { get; set; }
        public HashSet<SpeechPack> InstalledPacks { get; } = [];
        public List<SpeechPack> Downloads { get; } = [];
        public int Saves;
        public SpeechPack? Failure;
        public bool Stall;
        public bool Cancelled;
        public bool Installed(SpeechPack pack) => InstalledPacks.Contains(pack);
        public SpeechPackInfo Inspect(SpeechPack pack)
        {
            var size = SpeechPackage.Get(pack).Assets.Sum(a => a.Size);
            return new(Installed(pack), size, Installed(pack) ? 0 : size);
        }
        public async Task InstallAsync(SpeechPack pack, IProgress<double> progress, CancellationToken token)
        {
            Downloads.Add(pack);
            progress.Report(.42);
            if (Stall)
            {
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                catch (OperationCanceledException) { Cancelled = true; throw; }
            }
            if (Failure == pack) throw new IOException("Synthetic download failure");
            InstalledPacks.Add(pack);
        }

        public void Save(SpeechOptions options) { Saves++; Options = options; }
        public ISpeechSession Dictate() => throw new InvalidOperationException();
        public ISpeechSession Speak(string text, string targetLanguage) => throw new InvalidOperationException();
        public ISpeechSession Preview(SpeechOptions options, bool english) => throw new InvalidOperationException();
    }

    [Fact]
    public void Dictation_does_not_mistake_tts_downloads_for_dictation_and_exposes_no_transcripts()
    {
        var service = new FakeSpeech { InstallingPack = SpeechPack.Melo };
        service.InstalledPacks.Add(SpeechPack.Melo);
        Assert.Equal("dictation-missing", DictationStatus.Inspect(service).Readiness.Reason);
        service.InstallingPack = SpeechPack.QwenAsr;
        Assert.Equal("dictation-installing", DictationStatus.Inspect(service).Readiness.Reason);
        Assert.Equal(SpeechPack.QwenAsr, DictationStatus.Inspect(service).Pack);
        service.InstallingPack = null;
        foreach (var (phase, reason) in new[] { (SpeechPhase.Loading, "dictation-loading"),
            (SpeechPhase.Listening, "dictation-listening"), (SpeechPhase.Recognizing, "dictation-recognizing") })
        {
            service.ActiveDictation = new(SpeechPack.XAsr, phase);
            var status = DictationStatus.Inspect(service);
            Assert.Equal(ModeReadinessState.InProgress, status.Readiness.State);
            Assert.Equal(reason, status.Readiness.Reason);
        }
        service.ActiveDictation = null;
        service.InstalledPacks.Add(SpeechPack.XAsr);
        Assert.True(DictationStatus.Inspect(service).Readiness.IsReady);
    }

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void Within(Window owner, Control child)
    {
        Assert.True(child.IsEffectivelyVisible && child.IsEffectivelyEnabled);
        var point = child.TranslatePoint(default, owner)!.Value;
        Assert.InRange(point.Y, 0, owner.ClientSize.Height - child.Bounds.Height + 1);
        Assert.InRange(point.X, 0, owner.ClientSize.Width - child.Bounds.Width + 1);
        Assert.True(child.Bounds.Height > 0 && child.Bounds.Width > 0);
    }

    private static void Render(Window view, string name)
    {
        Dispatcher.UIThread.RunJobs();
        view.UpdateLayout();
        var directory = Environment.GetEnvironmentVariable("PINGYI_UI_ARTIFACTS");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        using var frame = view.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(Path.Combine(directory, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    [AvaloniaTheory]
    [InlineData("zh-CN", 576, 465, false)]
    [InlineData("en-US", 440, 360, true)]
    [InlineData("zh-CN", 440, 360, false)]
    [InlineData("zh-CN", 576, 465, true)]
    [InlineData("en-US", 576, 465, false)]
    public async Task Skip_stays_available_during_install_and_does_not_change_preferences(
        string language, int width, int height, bool dark)
    {
        UiText.Configure(language);
        var speech = new FakeSpeech { Stall = true };
        var window = new FirstRunSpeechWindow(speech, Light)
        {
            Width = width, Height = height, RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light
        };
        var owner = new Window();
        try
        {
            owner.Show();
            var shown = window.ShowDialog(owner);
            var name = $"speech-setup-{language}-{width}" + (dark ? "-dark" : "");
            Render(window, name);
            var skip = window.FindControl<Button>("SkipButton")!;
            var apply = window.FindControl<Button>("ApplyButton")!;
            Within(window, skip);
            Within(window, apply);
            Assert.Contains("287 MiB", apply.Content!.ToString()!);
            Assert.Empty(speech.Downloads);
            if (height == 465)
                Assert.True(window.FindControl<ScrollViewer>("OptionsScroll")!.ScrollBarMaximum.Y < 1);
            Click(apply);
            Render(window, name + "-busy");
            Assert.False(apply.IsEnabled);
            Within(window, skip);
            Assert.True(window.FindControl<ProgressBar>("InstallProgress")!.IsVisible);
            Click(apply);
            Click(skip);
            await shown;
            await window.OperationTask;
            Assert.True(speech.Cancelled);
            Assert.Equal([SpeechPack.XAsr], speech.Downloads);
            Assert.Equal(0, speech.Saves);
        }
        finally { window.Close(); owner.Close(); }
    }

    [AvaloniaFact]
    public void Recommendation_respects_saved_choices_and_escape_skips_without_installing()
    {
        UiText.Configure("zh-CN");
        var speech = new FakeSpeech { HasSavedOptions = true };
        var window = new FirstRunSpeechWindow(speech, Fast);
        try
        {
            window.Show();
            Render(window, "speech-setup-saved");
            var apply = window.FindControl<Button>("ApplyButton")!;
            Assert.Contains("287 MiB", apply.Content!.ToString()!);
            Click(window.FindControl<Button>("ApplyRecommendation")!);
            Render(window, "speech-setup-fast");
            Assert.Contains("1761 MiB", apply.Content!.ToString()!);
            window.KeyPress(Key.Escape, RawInputModifiers.None, default, null);
            Assert.False(window.IsVisible);
            Assert.Empty(speech.Downloads);
            Assert.Equal(0, speech.Saves);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Only_opted_in_models_are_downloaded_and_voice_and_speed_are_preserved(bool listen, bool speak)
    {
        UiText.Configure("zh-CN");
        var speech = new FakeSpeech { Options = new(Speaker: "Serena", Speed: 125), HasSavedOptions = true };
        var window = new FirstRunSpeechWindow(speech, Fast);
        try
        {
            window.Show();
            window.FindControl<ToggleButton>("EnableDictation")!.IsChecked = listen;
            window.FindControl<ToggleButton>("EnableReading")!.IsChecked = speak;
            var apply = window.FindControl<Button>("ApplyButton")!;
            var expected = listen ? "128 MiB" : speak ? "159 MiB" : "保存并开始使用";
            Assert.Contains(expected, apply.Content!.ToString()!);
            Assert.Empty(speech.Downloads);
            Click(apply);
            await window.OperationTask;
            Assert.Equal(1, speech.Saves);
            Assert.Equal(listen, speech.Options.DictationEnabled);
            Assert.Equal(speak, speech.Options.ReadingEnabled);
            Assert.Equal("Serena", speech.Options.Speaker);
            Assert.Equal(125, speech.Options.Speed);
            Assert.Equal(SpeechSetup.Selected(speech.Options), speech.Downloads);
            Assert.False(window.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Retry_only_downloads_missing_pack_and_persists_after_both_pass()
    {
        UiText.Configure("zh-CN");
        var speech = new FakeSpeech { Failure = SpeechPack.Melo };
        var window = new FirstRunSpeechWindow(speech, Light);
        try
        {
            window.Show();
            var apply = window.FindControl<Button>("ApplyButton")!;
            Click(apply);
            await window.OperationTask;
            Render(window, "speech-setup-retry");
            Assert.True(window.IsVisible);
            Assert.Equal(0, speech.Saves);
            Within(window, window.FindControl<Button>("SkipButton")!);
            Assert.Contains("失败", window.FindControl<TextBlock>("Hint")!.Text);
            Assert.Contains("159 MiB", apply.Content!.ToString()!);
            speech.Failure = null;
            Click(apply);
            await window.OperationTask;
            Assert.Equal([SpeechPack.XAsr, SpeechPack.Melo, SpeechPack.Melo], speech.Downloads);
            Assert.Equal(1, speech.Saves);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Downloaded_parts_install_offline_and_are_reused_when_test_packs_are_provided()
    {
        if (Environment.GetEnvironmentVariable("PINGYI_SETUP_TEST_SPEECH") is not { Length: > 0 } source) return;
        UiText.Configure("zh-CN");
        var root = Directory.CreateTempSubdirectory("pingyi-voice-install-");
        try
        {
            var provider = new SpeechProvider(root.FullName, root.FullName);
            var packages = new SpeechPackages(root.CreateSubdirectory("speech").FullName);
            foreach (var pack in new[] { SpeechPack.XAsr, SpeechPack.Melo })
            {
                var asset = Assert.Single(SpeechPackage.Get(pack).Assets);
                var name = pack == SpeechPack.XAsr ? "x.tar.bz2" : Path.GetFileName(asset.Url);
                var archive = Path.Combine(source, name);
                Assert.Equal(asset.Size, new FileInfo(archive).Length);
                File.Copy(archive, packages.Folder(pack) + "." + asset.Hash[..12] + ".part");
            }
            var window = new FirstRunSpeechWindow(provider, Light);
            try
            {
                window.Show();
                var apply = window.FindControl<Button>("ApplyButton")!;
                Assert.Equal("校验并启用", apply.Content);
                Click(apply);
                await window.OperationTask.WaitAsync(TimeSpan.FromMinutes(3));
                Assert.False(window.IsVisible);
                Assert.True(provider.HasSavedOptions);
                Assert.True(provider.Installed(SpeechPack.XAsr));
                Assert.True(provider.Installed(SpeechPack.Melo));
            }
            finally { window.Close(); }
            var reopened = new FirstRunSpeechWindow(new SpeechProvider(root.FullName, root.FullName), Fast);
            try
            {
                reopened.Show();
                Render(reopened, "speech-setup-installed");
                Assert.Equal("保存并开始使用", reopened.FindControl<Button>("ApplyButton")!.Content);
            }
            finally { reopened.Close(); }
        }
        finally { root.Delete(true); }
    }

    [AvaloniaFact]
    public void Reopening_general_voice_options_allows_enabling_a_previously_disabled_pack()
    {
        var speech = new FakeSpeech { Options = new() { ReadingEnabled = false } };
        var window = new SpeechOptionsWindow(speech);
        try
        {
            window.Show();
            Render(window, "speech-options");
            var control = window.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "ReadingEnabled");
            Assert.False(control.IsChecked);
            control.IsChecked = true;
            Click(window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SaveSpeechOptions"));
            Assert.True(speech.Options.ReadingEnabled);
            Assert.Empty(speech.Downloads);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task No_avx2_uses_existing_melo_and_never_offers_qwen_voice()
    {
        UiText.Configure("en-US");
        var speech = new FakeSpeech();
        speech.InstalledPacks.Add(SpeechPack.Melo);
        speech.InstalledPacks.Add(SpeechPack.XAsr);
        var window = new FirstRunSpeechWindow(speech, Fast with { SupportsAvx2 = false }) { Width = 440 };
        try
        {
            window.Show();
            Assert.Equal(1, window.FindControl<ComboBox>("ReadingPack")!.ItemCount);
            var asr = window.FindControl<ComboBox>("DictationPack")!;
            var apply = window.FindControl<Button>("ApplyButton")!;
            Assert.Equal("Save and start", apply.Content);
            asr.SelectedIndex = 1;
            Render(window, "speech-setup-english-no-avx");
            Assert.Contains("941 MiB", apply.Content!.ToString()!);
            Click(apply);
            await window.OperationTask;
            Assert.Equal([SpeechPack.QwenAsr], speech.Downloads);
            Assert.Equal(SpeechPack.Melo, speech.Options.Reading);
        }
        finally { window.Close(); }
    }
}
