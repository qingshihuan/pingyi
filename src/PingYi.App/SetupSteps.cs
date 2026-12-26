using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using static PingYi.App.CaptureUiText;
using Symbol = Avalonia.Controls.Shapes.Path;

namespace PingYi.App;

internal sealed class SetupSteps : StackPanel
{
    internal SetupSteps(bool speech)
    {
        Orientation = Orientation.Horizontal;
        Spacing = 8;
        var model = Pick("翻译模型", "Translation");
        var voice = Pick("语音设置", "Speech");
        AutomationProperties.SetName(this, speech ? Pick("第 2 步，共 2 步", "Step 2 of 2")
            : Pick("第 1 步，共 2 步", "Step 1 of 2"));
        AddStep("1", model, !speech, speech);
        var line = new Border { Width = 38, Height = 1.5, VerticalAlignment = VerticalAlignment.Center };
        ThemeResources.Use(line, Border.BackgroundProperty, "BorderBrush");
        Children.Add(line);
        AddStep("2", voice, speech, false);
    }

    private void AddStep(string number, string label, bool active, bool completed)
    {
        var circle = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10),
            VerticalAlignment = VerticalAlignment.Center };
        ThemeResources.Use(circle, Border.BackgroundProperty, active || completed ? "ActionFillBrush" : "DividerBrush");
        if (completed)
            circle.Child = new Symbol { Data = Geometry.Parse("M1 5L4 8L10 1"), Width = 12, Height = 10,
                Stroke = Brushes.White, StrokeThickness = 1.8, StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center };
        else
        {
            var index = new TextBlock { Text = number, FontSize = 13, FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            if (active) index.Foreground = Brushes.White;
            else ThemeResources.Use(index, TextBlock.ForegroundProperty, "SecondaryTextBrush");
            circle.Child = index;
        }
        var text = new TextBlock { Text = label, FontSize = 14, FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center };
        ThemeResources.Use(text, TextBlock.ForegroundProperty, active ? "BrandBrush" : "SecondaryTextBrush");
        Children.Add(circle);
        Children.Add(text);
    }
}
