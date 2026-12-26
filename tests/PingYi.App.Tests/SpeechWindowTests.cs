using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PingYi.Core;
using Xunit;

namespace PingYi.App.Tests;

public sealed class SpeechWindowTests
{
    private sealed class SyntheticSession : ISpeechSession
    {
        public bool Disposed, Paused;
        private readonly TaskCompletionSource _done = new();
        private IProgress<SpeechProgress>? _progress;
        public Task RunAsync(IProgress<SpeechProgress> progress, CancellationToken token)
        { _progress = progress; progress.Report(new(SpeechPhase.Listening)); return _done.Task; }
        public void StopDictation()
        {
            _progress!.Report(new(SpeechPhase.Finished, "dictation"));
            _done.TrySetResult();
        }
        public void StartReading() => _progress!.Report(new(SpeechPhase.Speaking));
        public void Pause(bool paused) => Paused = paused;
        public void Dispose() { Disposed = true; _done.TrySetCanceled(); }
    }

    private sealed class SyntheticSpeech : ISpeechProvider
    {
        public SyntheticSession Recent = new();
        public SpeechOptions Options => new();
        public bool HasSavedOptions => false;
        public SpeechPackInfo Inspect(SpeechPack pack) => new(true, 1, 0);
        public bool Busy => false;
        public event EventHandler? DictationStatusChanged { add { } remove { } }
        public bool Installed(SpeechPack pack) => true;
        public Task InstallAsync(SpeechPack pack, IProgress<double> progress, CancellationToken token) =>
            throw new InvalidOperationException();
        public void Save(SpeechOptions options) => throw new InvalidOperationException();
        public ISpeechSession Dictate() => Recent = new();
        public ISpeechSession Speak(string text, string targetLanguage) => Recent = new();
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
            Assert.False(window.FindControl<Button>("RetryButton")!.IsVisible);
            original.Text = "a word here";
            original.SelectionStart = 2;
            original.SelectionEnd = 6;
            Click(window, "DictateButton");
            Assert.True(original.IsReadOnly);
            Click(window, "DictateButton");
            Assert.Equal("a dictation here", original.Text);
            Assert.Null(submission);
            Assert.False(original.IsReadOnly);
            Click(window, "DictateButton");
            Click(window, "VoiceSettingsButton");
            Assert.True(voice.Recent.Disposed);
            Assert.Equal("a dictation here", original.Text);
            original.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.Control, default, null);
            Assert.Equal("a dictation here", submission);
            Assert.Equal(original.Text, submission);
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
