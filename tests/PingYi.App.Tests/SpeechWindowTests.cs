using Avalonia;
using Avalonia.Automation;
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
using Xunit;

namespace PingYi.App.Tests;

public sealed class SpeechWindowTests
{
    private sealed class SyntheticSession(SpeechPhase initial = SpeechPhase.Listening) : ISpeechSession
    {
        public bool Disposed, Paused;
        private readonly TaskCompletionSource _done = new();
        private IProgress<SpeechProgress>? _progress;
        public Task RunAsync(IProgress<SpeechProgress> progress, CancellationToken token)
        { _progress = progress; progress.Report(new(initial)); return _done.Task; }
        public void StopDictation()
        {
            _progress!.Report(new(SpeechPhase.Finished, "dictation"));
            _done.TrySetResult();
        }
        public void StartReading() => _progress!.Report(new(SpeechPhase.Speaking));
        public void FinishReading() => _done.TrySetResult();
        public void FailReading() => _done.TrySetException(new InvalidOperationException("private error"));
        public void Pause(bool paused) => Paused = paused;
        public void Dispose() { Disposed = true; _done.TrySetCanceled(); }
    }

    private sealed class SyntheticSpeech : ISpeechProvider
    {
        public SyntheticSession Recent = new();
        public SpeechOptions Options { get; set; } = new();
        public bool HasSavedOptions { get; set; }
        public List<(string Text, string Language)> Readings { get; } = [];
        public bool Ready { get; set; } = true;
        public SpeechPackInfo Inspect(SpeechPack pack) => new(Ready, 1, Ready ? 0 : 1);
        public bool Busy { get; set; }
        public event EventHandler? DictationStatusChanged { add { } remove { } }
        public bool Installed(SpeechPack pack) => Ready;
        public Task InstallAsync(SpeechPack pack, IProgress<double> progress, CancellationToken token) =>
            throw new InvalidOperationException();
        public void Save(SpeechOptions options) => throw new InvalidOperationException();
        public ISpeechSession Dictate() => Recent = new();
        public ISpeechSession Speak(string text, string targetLanguage)
        {
            Readings.Add((text, targetLanguage));
            return Recent = new(SpeechPhase.Loading);
        }
        public ISpeechSession Preview(SpeechOptions options, bool english) => Recent = new();
    }

    private static void Click(Window window, string name)
    {
        var button = window.FindControl<Button>(name)!;
        Assert.True(button.IsEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Preview_is_explicit_and_ends_with_settings()
    {
        var voice = new SyntheticSpeech();
        var window = new SpeechOptionsWindow(voice);
        try
        {
            var before = voice.Recent;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var preview = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PreviewSpeechButton");
            Assert.Same(before, voice.Recent);
            Assert.True(preview.IsEnabled);
            preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.NotSame(before, voice.Recent);
            window.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.True(voice.Recent.Disposed);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Dictation_replaces_selection_only_on_finish_and_never_auto_submits()
    {
        var voice = new SyntheticSpeech();
        var window = new ResultWindow { Speech = voice };
        string? submission = null;
        window.InputRequested += value => { submission = value; return Task.CompletedTask; };
        try
        {
            window.ShowInput();
            var original = window.FindControl<TextBox>("SourceTextBox")!;
            var settings = window.FindControl<Button>("VoiceSettingsButton")!;
            var cancel = window.FindControl<Button>("CancelDictationButton")!;
            Assert.False(cancel.IsVisible);
            Assert.False(window.FindControl<Button>("RetryButton")!.IsVisible);
            original.Text = "a word here";
            original.SelectionStart = 2;
            original.SelectionEnd = 6;
            Click(window, "DictateButton");
            Assert.True(original.IsReadOnly);
            Assert.True(cancel.IsEffectivelyVisible);
            Assert.False(settings.IsEnabled);
            Assert.Same(window.FindControl<Button>("DictateButton")!.Parent, cancel.Parent);
            Assert.False(window.FindControl<Button>("ReadSourceButton")!.IsEnabled);
            Click(window, "DictateButton");
            Assert.False(cancel.IsVisible);
            Assert.True(settings.IsEnabled);
            Assert.Equal("a dictation here", original.Text);
            Assert.Null(submission);
            Assert.False(original.IsReadOnly);
            Click(window, "ReadSourceButton");
            Assert.Equal(("a dictation here", "en"), Assert.Single(voice.Readings));
            Assert.Null(submission);
            var reading = voice.Recent;
            Click(window, "DictateButton");
            Assert.True(reading.Disposed);
            Click(window, "CancelDictationButton");
            Assert.True(voice.Recent.Disposed);
            Assert.True(settings.IsEnabled);
            Assert.False(cancel.IsVisible);
            Assert.Empty(window.OwnedWindows);
            Assert.Equal("a dictation here", original.Text);
            original.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.Control, default, null);
            Assert.Equal("a dictation here", submission);
            Assert.Equal(original.Text, submission);
        }
        finally { window.ClosePermanently(); }
    }

    [AvaloniaTheory]
    [InlineData("zh-CN", 660, false)]
    [InlineData("zh-CN", 460, true)]
    [InlineData("en-US", 460, true)]
    public void Voice_settings_open_from_the_header_before_pin_only_in_text_mode(string language, int width, bool pinned)
    {
        UiText.Configure(language);
        var window = new ResultWindow { Speech = new SyntheticSpeech(), Width = width,
            Height = width == 460 ? 440 : 580, RequestedThemeVariant = pinned ? ThemeVariant.Dark : ThemeVariant.Light };
        try
        {
            window.Show();
            window.SetSource(new([], "Would you like a cup of tea?", "en"), "OCR");
            window.SetTranslation(new("想喝杯茶吗？", "en", "zh"), "Qwen3.5");
            var settings = window.FindControl<Button>("VoiceSettingsButton")!;
            var pin = window.FindControl<ToggleButton>("PinButton")!;
            if (pinned)
            {
                pin.IsChecked = true;
                pin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var position = settings.TranslatePoint(default, window)!.Value;
            var pinPosition = pin.TranslatePoint(default, window)!.Value;
            var card = window.FindControl<Border>("SourceCard")!;
            Assert.True(settings.IsEffectivelyVisible);
            Assert.Same(pin.Parent, settings.Parent);
            Assert.Equal(pinPosition.Y, position.Y);
            Assert.True(position.X + settings.Bounds.Width <= pinPosition.X);
            Assert.True(position.Y + settings.Bounds.Height <= card.TranslatePoint(default, window)!.Value.Y);
            Assert.Equal(language == "zh-CN" ? "语音设置" : "Voice settings", AutomationProperties.GetName(settings));
            SavePreview(window, $"voice-header-{language}-{width}");
            Click(window, "VoiceSettingsButton");
            Assert.Single(window.OwnedWindows.OfType<SpeechOptionsWindow>()).Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Would you like a cup of tea?", window.FindControl<TextBox>("SourceTextBox")!.Text);
            foreach (var mode in new[] { CapturePurpose.DescribeImage, CapturePurpose.ReconstructPrompt, CapturePurpose.DecodeQrCode })
            {
                window.SetPurpose(mode);
                Assert.False(settings.IsVisible);
            }
            window.SetPurpose(CapturePurpose.TranslateText);
            Assert.True(settings.IsVisible);
        }
        finally { window.ClosePermanently(); }
    }

    [AvaloniaTheory]
    [InlineData("zh-CN", false, 660, 580)]
    [InlineData("zh-CN", true, 460, 440)]
    [InlineData("en-US", false, 460, 440)]
    public void Manual_reading_uses_the_source_or_selection_and_fits_the_toolbar(
        string language, bool dark, int width, int height)
    {
        UiText.Configure(language);
        var voice = new SyntheticSpeech { HasSavedOptions = true, Options = new(Reading: SpeechPack.QwenTts) };
        var window = new ResultWindow { Speech = voice, Width = width, Height = height,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
        var submitted = false;
        window.InputRequested += _ => { submitted = true; return Task.CompletedTask; };
        try
        {
            window.ShowInput();
            var source = window.FindControl<TextBox>("SourceTextBox")!;
            Assert.Same(window.FindControl<ToggleButton>("PinButton")!.Parent,
                window.FindControl<Button>("VoiceSettingsButton")!.Parent);
            var read = window.FindControl<Button>("ReadSourceButton")!;
            var output = window.FindControl<Button>("ReadAloudButton")!;
            source.Text = "   ";
            Assert.False(read.IsEnabled);
            source.Text = "Bonjour tout le monde.";
            Assert.Empty(voice.Readings);
            Assert.False(output.IsEnabled);
            Assert.NotEqual(AutomationProperties.GetName(read), AutomationProperties.GetName(output));
            source.SelectionStart = 8;
            source.SelectionEnd = 12;
            read.Focus();
            Click(window, "ReadSourceButton");
            Assert.Equal(("tout", "fr"), Assert.Single(voice.Readings));
            Assert.False(read.IsEnabled);
            voice.Recent.StartReading();
            Dispatcher.UIThread.RunJobs();
            Click(window, "ReadSourceButton");
            Assert.True(voice.Recent.Paused);
            Assert.False(window.FindControl<Button>("StopReadingButton")!.IsVisible);
            window.UpdateLayout();
            var card = window.FindControl<Border>("SourceCard")!;
            var right = 0d;
            foreach (var name in new[] { "SourceHeading", "DictateButton",
                "ReadSourceButton", "StopSourceReadingButton", "CopySourceButton" })
            {
                var child = window.FindControl<Control>(name)!;
                var x = child.TranslatePoint(default, card)!.Value.X;
                Assert.True(child.IsEffectivelyVisible && child.Bounds.Width > 0);
                Assert.InRange(x, right - 1, card.Bounds.Width - child.Bounds.Width + 1);
                right = x + child.Bounds.Width;
            }
            SavePreview(window, $"reading-{language}-{width}");
            Click(window, "ReadSourceButton");
            Assert.False(voice.Recent.Paused);
            Click(window, "StopSourceReadingButton");
            Assert.True(voice.Recent.Disposed);
            source.ClearSelection();
            Click(window, "ReadSourceButton");
            Assert.Equal(("Bonjour tout le monde.", "fr"), voice.Readings.Last());
            source.Text = "こんにちは";
            Assert.True(voice.Recent.Disposed);
            Click(window, "ReadSourceButton");
            Assert.Equal(("こんにちは", "ja"), voice.Readings.Last());
            window.KeyPress(Key.Escape, RawInputModifiers.None, default, null);
            Assert.True(voice.Recent.Disposed);
            Assert.True(window.IsVisible);
            Assert.False(submitted);
        }
        finally { window.ClosePermanently(); }
    }

    private static void SavePreview(Window window, string name)
    {
        var directory = Environment.GetEnvironmentVariable("PINGYI_UI_ARTIFACTS");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(Path.Combine(directory, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    [AvaloniaFact]
    public void Configured_reading_plays_only_the_translation_and_switches_between_sides()
    {
        UiText.Configure("zh-CN");
        var voice = new SyntheticSpeech { HasSavedOptions = true, Options = new(Reading: SpeechPack.QwenTts) };
        var window = new ResultWindow { Speech = voice };
        try
        {
            window.Show();
            window.SetSource(new([], "明日", "ja"), "OCR");
            Assert.Empty(voice.Readings);
            window.SetTranslation(new("明天", "auto", "zh"), "test");
            Assert.Equal(("明天", "zh"), Assert.Single(voice.Readings));
            Assert.True(window.FindControl<Button>("StopReadingButton")!.IsVisible);
            var translation = voice.Recent;
            Click(window, "ReadSourceButton");
            Assert.True(translation.Disposed);
            Assert.Equal(("明日", "ja"), voice.Readings.Last());
            translation.StartReading();
            Dispatcher.UIThread.RunJobs();
            Assert.False(window.FindControl<Button>("ReadSourceButton")!.IsEnabled);
            var original = voice.Recent;
            Click(window, "ReadAloudButton");
            Assert.True(original.Disposed);
            Assert.Equal(("明天", "zh"), voice.Readings.Last());
            voice.Recent.StartReading();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            SavePreview(window, "translation-playing");
            Click(window, "StopReadingButton");
            Assert.True(voice.Recent.Disposed);
            Assert.Equal(3, voice.Readings.Count);
            window.FindControl<TextBox>("SourceTextBox")!.Text = "Hello!";
            Click(window, "ReadSourceButton");
            Assert.Equal(("Hello!", "en"), voice.Readings.Last());
        }
        finally { window.ClosePermanently(); }
    }

    [AvaloniaTheory]
    [InlineData("natural")]
    [InlineData("stop")]
    [InlineData("hide")]
    [InlineData("edit")]
    [InlineData("failure")]
    [InlineData("disabled")]
    public void Automatic_reading_waits_for_manual_source_completion_and_drops_stale_audio(string finish)
    {
        var voice = new SyntheticSpeech { HasSavedOptions = true };
        var window = new ResultWindow { Speech = voice };
        try
        {
            window.ShowInput();
            var input = window.FindControl<TextBox>("SourceTextBox")!;
            input.Text = "Good morning.";
            Click(window, "ReadSourceButton");
            var source = voice.Recent;
            source.StartReading();
            Dispatcher.UIThread.RunJobs();
            window.BeginInputTranslation();
            Click(window, "ReadSourceButton");
            Assert.True(source.Paused);
            window.SetTranslation(new("早上好。", "en", "zh"), "test");
            Assert.Single(voice.Readings);
            Assert.True(source.Paused);
            Assert.False(source.Disposed);
            Click(window, "ReadSourceButton");
            switch (finish)
            {
                case "stop": Click(window, "StopSourceReadingButton"); break;
                case "hide": window.Hide(); break;
                case "edit": input.Text = "New text"; break;
                case "failure": source.FailReading(); break;
                case "disabled": voice.Options = voice.Options with { AutoReadTranslation = false }; break;
            }
            source.FinishReading();
            Dispatcher.UIThread.RunJobs();
            Assert.True(source.Disposed);
            if (finish == "natural")
            {
                Assert.Equal(2, voice.Readings.Count);
                Assert.Equal(("早上好。", "zh"), voice.Readings.Last());
                voice.Recent.FinishReading();
                Dispatcher.UIThread.RunJobs();
                Assert.False(window.FindControl<Button>("StopReadingButton")!.IsVisible);
                Assert.Equal(2, voice.Readings.Count);
            }
            else Assert.Single(voice.Readings);
        }
        finally { window.ClosePermanently(); }
    }

    [AvaloniaFact]
    public void Failed_or_incomplete_translations_leave_source_readable_and_preserve_status()
    {
        var voice = new SyntheticSpeech { HasSavedOptions = true };
        var window = new ResultWindow { Speech = voice };
        try
        {
            window.Show();
            window.SetSource(new([], "Good evening.", "en"), "test");
            var status = window.FindControl<TextBlock>("StatusText")!;
            var progress = status.Text;
            Click(window, "ReadSourceButton");
            Assert.Equal(progress, status.Text);
            window.SetError("Unavailable", keepSource: true);
            var failure = status.Text;
            Assert.False(voice.Recent.Disposed);
            Click(window, "StopSourceReadingButton");
            Assert.Equal(failure, status.Text);
            Assert.False(window.FindControl<Button>("ReadAloudButton")!.IsEnabled);
            window.SetSource(new([], "Good evening.", "en") { IsTruncated = true }, "test");
            Click(window, "ReadSourceButton");
            window.SetTranslation(new("晚上", "en", "zh") { IsTruncated = true }, "test");
            var warning = status.Text;
            voice.Recent.FinishReading();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(warning, status.Text);
            Assert.False(window.FindControl<Button>("ReadAloudButton")!.IsEnabled);
            Assert.Equal(2, voice.Readings.Count);
            Assert.All(voice.Readings, r => Assert.Equal(("Good evening.", "en"), r));
            window.SetPurpose(CapturePurpose.DecodeQrCode);
            Assert.False(window.FindControl<Button>("ReadSourceButton")!.IsVisible);
        }
        finally { window.ClosePermanently(); }
    }

    [AvaloniaTheory]
    [InlineData("opt-out")]
    [InlineData("disabled")]
    [InlineData("unsaved")]
    [InlineData("missing")]
    [InlineData("busy")]
    [InlineData("language")]
    [InlineData("hidden")]
    [InlineData("minimized")]
    [InlineData("blank")]
    public void Automatic_reading_skips_unavailable_or_unwanted_audio_without_showing_dialogs(string reason)
    {
        var voice = new SyntheticSpeech
        {
            HasSavedOptions = reason != "unsaved", Busy = reason == "busy", Ready = reason != "missing",
            Options = new() { ReadingEnabled = reason != "disabled", AutoReadTranslation = reason != "opt-out" }
        };
        var window = new ResultWindow { Speech = voice };
        try
        {
            window.ShowInput();
            window.FindControl<TextBox>("SourceTextBox")!.Text = "Hello";
            if (reason == "hidden") window.Hide();
            if (reason == "minimized") window.WindowState = WindowState.Minimized;
            window.SetTranslation(new(reason == "blank" ? "  " : "你好", "en", reason == "language" ? "ja" : "zh"), "test");
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(voice.Readings);
            Assert.Empty(window.OwnedWindows);
            Assert.False(window.FindControl<TextBlock>("SpeechStatusText")!.IsVisible);
            if (reason == "opt-out")
            {
                Click(window, "ReadAloudButton");
                Assert.Equal(("你好", "zh"), Assert.Single(voice.Readings));
                voice.Recent.FailReading();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("你好", window.FindControl<TextBox>("TranslationTextBox")!.Text);
                Assert.DoesNotContain("private error", window.FindControl<TextBlock>("SpeechStatusText")!.Text);
                Click(window, "ReadSourceButton");
                Assert.Equal(("Hello", "en"), voice.Readings.Last());
            }
        }
        finally { window.ClosePermanently(); }
    }

    [AvaloniaFact]
    public void Editing_stops_audio_removes_stale_translation_and_cancels_pending_requests()
    {
        var voice = new SyntheticSpeech();
        var window = new ResultWindow { Speech = voice };
        var cancelled = false;
        window.CancelRequested += () => cancelled = true;
        try
        {
            window.ShowInput();
            var original = window.FindControl<TextBox>("SourceTextBox")!;
            var read = window.FindControl<Button>("ReadAloudButton")!;
            original.Text = "source";
            window.SetTranslation(new("翻译", "en", "zh"), "test");
            Click(window, "ReadAloudButton");
            voice.Recent.StartReading();
            Dispatcher.UIThread.RunJobs();
            Click(window, "ReadAloudButton");
            Assert.True(voice.Recent.Paused);
            Click(window, "ReadAloudButton");
            Assert.False(voice.Recent.Paused);
            original.Text = "changed";
            Assert.True(voice.Recent.Disposed);
            Assert.False(read.IsEnabled);
            Assert.Empty(window.FindControl<TextBox>("TranslationTextBox")!.Text!);
            Assert.False(window.FindControl<Button>("CopyOutputButton")!.IsEnabled);
            window.BeginInputTranslation();
            original.Text = "next";
            Assert.True(cancelled);
            window.SetTranslation(new("partial", "en", "zh") { IsTruncated = true }, "test");
            Assert.False(read.IsEnabled);
            window.SetPurpose(CapturePurpose.DescribeImage);
            Assert.False(read.IsVisible);
        }
        finally { window.ClosePermanently(); }
    }
}
