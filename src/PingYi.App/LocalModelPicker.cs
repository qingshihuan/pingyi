using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PingYi.Core;
using PingYi.Infrastructure;
using static PingYi.App.CaptureUiText;

namespace PingYi.App;

internal sealed record LocalSetupSelection(ManagedMultimodalModel Model, string Backend, string Device,
    bool AllowMirrors, string MirrorPrefixes);

internal delegate Task<AppSettings> ConfigureLocalModel(LocalSetupSelection selection,
    IProgress<ManagedModelProgress> progress, CancellationToken token);

/// <summary>Two native radio buttons share the same selection and file information in both windows.</summary>
public sealed class LocalModelPicker : Grid
{
    private readonly List<(ManagedMultimodalModel Model, RadioButton Option, TextBlock Hint, TextBlock Size)> _options = [];
    private Func<ManagedMultimodalModel, (bool FilesPresent, bool Partial)>? _inspect;
    public ManagedMultimodalModel SelectedModel { get; private set; } = ManagedMultimodalModels.Recommended;
    internal event Action? SelectionChanged;
    internal bool FilesPresent { get; private set; }
    internal bool Partial { get; private set; }
    internal static string ShortName(ManagedMultimodalModel model) => model.DisplayName.Split('·', 2)[0].Trim();

    public LocalModelPicker()
    {
        ColumnDefinitions = new ColumnDefinitions("*,*");
        ColumnSpacing = 12;
        var group = Guid.NewGuid().ToString("N");
        foreach (var model in ManagedMultimodalModels.All)
        {
            var title = new TextBlock { Text = ShortName(model),
                FontSize = 17, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 20, 0) };
            var hint = new TextBlock { Classes = { "workspace-help" }, LineHeight = 19, FontSize = 12.5 };
            var size = new TextBlock { Classes = { "workspace-label" }, FontSize = 12 };
            var option = new RadioButton
            {
                GroupName = group, Name = model.IsRecommended ? "BalancedOption" : "LightweightOption",
                Classes = { "model-option" }, Tag = model,
                Content = new StackPanel { Spacing = 6, Children = { title, hint, size } }
            };
            AutomationProperties.SetAutomationId(option, option.Name);
            option.IsCheckedChanged += (_, _) =>
            {
                if (option.IsChecked != true) return;
                SelectedModel = model;
                // A checked notification can arrive before the previous radio has been unchecked.
                foreach (var other in _options.Where(other => other.Model != model)) other.Option.IsChecked = false;
                Refresh();
                SelectionChanged?.Invoke();
            };
            SetColumn(option, _options.Count);
            _options.Add((model, option, hint, size));
            Children.Add(option);
        }
        Select(ManagedMultimodalModels.Recommended.Id);
    }

    internal void SetInspector(Func<ManagedMultimodalModel, (bool, bool)> inspect)
    {
        _inspect = inspect;
        Refresh();
        SelectionChanged?.Invoke();
    }

    internal void Select(string? id)
    {
        if (!ManagedMultimodalModels.TryGet(id, out var model)) model = ManagedMultimodalModels.Recommended;
        _options.First(o => o.Model == model).Option.IsChecked = true;
        Refresh();
    }

    internal void Refresh()
    {
        foreach (var (model, button, hint, size) in _options)
        {
            var state = (FilesPresent: false, Partial: false);
            try { if (_inspect is not null) state = _inspect(model); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            if (model == SelectedModel) (FilesPresent, Partial) = state;
            hint.Text = model.IsRecommended
                ? Pick("平衡版 · 日常识字与翻译", "Balanced · Everyday use")
                : Pick("轻量版 · CPU 或小显存", "Light · CPU / low VRAM");
            var badge = state.FilesPresent ? Pick("已下载", "On disk") : state.Partial ? Pick("可续传", "Resume")
                : model.IsRecommended ? Pick("推荐", "Default") : "";
            size.Text = FormattableString.Invariant($"Q4  ·  {model.TotalSize / 1073741824d:0.00} GiB")
                + (badge.Length == 0 ? "" : "  ·  " + badge);
            AutomationProperties.SetName(button, $"{model.LocalizedDisplayName}  {hint.Text}  {size.Text}");
        }
    }

    internal string ActionLabel => FilesPresent ? Pick("验证并使用", "Verify and use")
        : Partial ? Pick("继续下载并使用", "Resume and use") : Pick("下载并使用", "Download and use");

    internal string ActionHint => FilesPresent
        ? Pick("校验本地文件，验证通过后设为当前模型。", "Verify local files and tests before switching.")
        : Pick("只下载缺失文件。识字与翻译验证通过后自动启用。", "Download missing files and switch after OCR and translation tests pass.");

    internal static string Message(ManagedModelProgress value)
    {
        var message = value.Message;
        var divider = message.IndexOf(" / ", StringComparison.Ordinal);
        if (divider > 0 && message[..divider].Any(c => c >= 0x4e00 && c <= 0x9fff))
            message = UiText.IsEnglish ? message[(divider + 3)..] : message[..divider];
        var size = value.TotalBytes > 0 && !value.IsIndeterminate
            ? $"  {value.BytesCompleted / 1048576d:0} / {value.TotalBytes / 1048576d:0} MiB" : "";
        return UiText.T(message) + size;
    }
}
