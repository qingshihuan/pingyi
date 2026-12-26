using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using PingYi.Core;
using Xunit;

namespace PingYi.App.Tests;

public sealed class RuntimeStatusUiTests
{
    internal static RuntimeStatusSnapshot SyntheticSnapshot() => RuntimeStatusSnapshot.Unknown with
    {
        Current = new(ModeReadinessState.Unconfigured, "current-unconfigured"),
        Basic = new(ModeReadinessState.Unconfigured, "basic-unconfigured"),
        Api = new(ModeReadinessState.Unconfigured, "api-unconfigured"),
        Dictation = new(SpeechPack.XAsr, new(ModeReadinessState.Inactive, "dictation-missing")),
        CheckedAt = DateTimeOffset.UtcNow
    };
    [AvaloniaTheory]
    [InlineData(1040, "zh-CN", false)]
    [InlineData(1040, "en-US", true)]
    [InlineData(800, "zh-CN", true)]
    [InlineData(800, "en-US", false)]
    public void Home_renders_four_real_controls_with_non_overlapping_badges(int width, string language, bool dark)
    {
        UiText.Configure(language);
        var home = new MainWindow { Width = width, Height = 800,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
        try
        {
            home.Show(); home.RenderRuntimeStatus(SyntheticSnapshot());
            home.FindControl<TextBlock>("LiveStatusDetailText")!.Text = WorkspaceText.Preview;
            home.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            var cards = home.FindControl<ModeStatusCards>("ModeCards")!.Cards;
            Assert.Equal(new[] { "current", "basic", "api", "dictation" }, cards.Select(c => c.ModeId));
            Assert.Equal(ModeReadinessState.Unconfigured, cards[0].State.State);
            Assert.All(cards.Take(3), card => Assert.Equal(ModeReadinessState.Unconfigured, card.State.State));
            Assert.All(cards.Take(3), card => Assert.Equal(Color.Parse("#D74750"), ((ISolidColorBrush)card.Indicator.Background!).Color));
            Assert.Equal(ModeReadinessState.Inactive, cards[3].State.State);
            Assert.Equal(language == "zh-CN" ? "未下载" : "Missing", cards[3].BadgeText.Text);
            Assert.Contains("X-ASR", AutomationProperties.GetName(cards[3]));
            Assert.NotEqual(Color.Parse("#D74750"), ((ISolidColorBrush)cards[3].Indicator.Background!).Color);
            foreach (var card in cards)
            {
                Assert.Contains(card.TitleText.Text!, AutomationProperties.GetName(card));
                AssertInside(card.TitleText, card); AssertInside(card.BadgeText, card);
                Assert.True(card.Bounds.Width > 0);
            }
            Save(home, $"status-home-{width}-{language}-{dark}");
            UiText.Configure(language == "zh-CN" ? "en-US" : "zh-CN");
            Assert.Equal(language == "zh-CN" ? "API models" : "API 模型", cards[2].TitleText.Text);
            Assert.Equal(ModeReadinessState.Unconfigured, cards[2].State.State);
            Assert.Equal(language == "zh-CN" ? "Dictation" : "语音听写", cards[3].TitleText.Text);
            Assert.Equal(language == "zh-CN" ? "Missing" : "未下载", cards[3].BadgeText.Text);
        }
        finally { home.Close(); }
    }
    [AvaloniaFact]
    public async Task Only_dictation_changes_preserve_pipeline_messages_and_render_the_active_pack()
    {
        UiText.Configure("zh-CN");
        var ready = new ModeReadiness(ModeReadinessState.Available, "basic-running");
        var snapshot = SyntheticSnapshot() with
        {
            Current = ready, Basic = ready, Api = new(ModeReadinessState.Verified, "api-tested")
        };
        var home = new MainWindow { Width = 1040, Height = 720 };
        home.InitializeStatusUpdates(() => snapshot.Settings, (_, _) => Task.FromResult(snapshot), () => false);
        try
        {
            home.Show();
            await home.RefreshDashboardAsync(true);
            home.FindControl<TextBlock>("ModeSummaryText")!.Text = "当前多模态模型";
            home.FindControl<TextBlock>("OcrSummaryText")!.Text = "Qwen3.5 2B · Q4 平衡版";
            home.FindControl<TextBlock>("TranslationSummaryText")!.Text = "Qwen3.5 2B · Q4 平衡版 · → 简体中文";
            home.SetGlobalStatus(WorkspaceText.Preview, false);
            var cards = home.FindControl<ModeStatusCards>("ModeCards")!.Cards;
            var speech = cards[3];
            foreach (var (state, reason, label) in new[] {
                (ModeReadinessState.Available, "dictation-ready", "可用"),
                (ModeReadinessState.InProgress, "dictation-listening", "听写中"),
                (ModeReadinessState.InProgress, "dictation-recognizing", "识别中"),
                (ModeReadinessState.Inactive, "dictation-disabled", "未启用") })
            {
                snapshot = snapshot with { Dictation = new(SpeechPack.QwenAsr, new(state, reason)) };
                await home.RefreshDashboardAsync();
                Assert.Equal(label, speech.BadgeText.Text);
                Assert.Contains("Qwen3-ASR", AutomationProperties.GetName(speech));
                Assert.Equal(WorkspaceText.Preview, home.FindControl<TextBlock>("LiveStatusDetailText")!.Text);
                Assert.Equal(ready, cards[0].State);
                Save(home, "status-" + reason);
                if (Environment.GetEnvironmentVariable("PINGYI_UI_ARTIFACTS") is { Length: > 0 } directory)
                {
                    var panel = home.FindControl<Border>("ModeStatusBorder")!;
                    using var image = new Avalonia.Media.Imaging.RenderTargetBitmap(
                        PixelSize.FromSize(panel.Bounds.Size, 1));
                    image.Render(panel);
                    image.Save(Path.Combine(directory, reason + "-panel.png"),
                        new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                }
            }
        }
        finally { home.Close(); }
    }

    [AvaloniaFact]
    public void New_windows_never_show_a_fake_green_status_before_a_probe()
    {
        var home = new MainWindow();
        try { Assert.All(home.FindControl<ModeStatusCards>("ModeCards")!.Cards, card => Assert.False(card.State.IsReady)); }
        finally { home.Close(); }
    }
    private static void AssertInside(Control child, Control parent)
    {
        var point = child.TranslatePoint(default, parent);
        Assert.True(point.HasValue);
        Assert.True(point.Value.X >= 0 && point.Value.Y >= 0);
        Assert.True(point.Value.X + child.Bounds.Width <= parent.Bounds.Width + 1,
            $"{child.GetType().Name}: x={point.Value.X}, width={child.Bounds.Width}, parent={parent.Bounds.Width}");
    }
    private static void Save(Window window, string name)
    {
        window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var directory = Environment.GetEnvironmentVariable("PINGYI_UI_ARTIFACTS");
        if (string.IsNullOrEmpty(directory)) return;
        Directory.CreateDirectory(directory);
        using var frame = window.CaptureRenderedFrame(); Assert.NotNull(frame);
        frame.Save(Path.Combine(directory, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }
}
