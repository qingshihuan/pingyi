using PingYi.Core;
using static PingYi.App.CaptureUiText;

namespace PingYi.App;

public partial class SettingsWindow
{
    private bool _inSetup;

    internal void BeginApiSetup()
    {
        _inSetup = true;
        SelectApiSettings();
        SetGlobalStatus(Pick("验证 API 后，请在“当前模型”中选择并保存，再设置语音。",
            "After testing the API, choose and save a current model to continue to speech."), false);
    }

    private async Task ContinueSetupAsync(AppSettings saved, bool local = false)
    {
        if (!_inSetup || _settingsClosed || _services is not { IsShuttingDown: false } services) return;
        if (saved.ModelConfiguration?.CurrentModel is not { } current ||
            (!local && current.ServiceId == ModelConfiguration.Managed))
        {
            SetGlobalStatus(Pick("设置已保存。请在“当前模型”中选用已验证的 API 模型，再继续。",
                "Saved. Select a verified API under Current model to continue."), false);
            SettingsTabs.SelectedItem = CurrentModelSettingsTab;
            return;
        }

        _inSetup = false;
        var active = services.IsInitialSetupActive;
        services.IsInitialSetupActive = true;
        try
        {
            var speech = new FirstRunSpeechWindow(services.Speech, services.ManagedModels.GetSpeechHardware(saved));
            await speech.ShowDialog(this);
        }
        finally { services.IsInitialSetupActive = active; }
        // Leave a settings window open only when it contains an uncommitted draft.
        if (!_settingsClosed && !HasUnsavedChanges(services.Settings)) Close();
    }
}
