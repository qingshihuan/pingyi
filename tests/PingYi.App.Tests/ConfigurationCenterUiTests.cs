using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Avalonia.Threading;
using PingYi.Core;
using Xunit;

namespace PingYi.App.Tests;

public sealed class ConfigurationCenterUiTests
{
    private static ModelServiceProfile A => new() { Id = "test-local", Name = "本机视觉 / Local vision",
        Endpoint = "https://vision.example/v1/chat/completions", DefaultModel = "local-vision",
        Models = [new("local-vision", true, true)] };
    private static ModelServiceProfile B => new() { Id = "test-api", Name = "示例 API / Example API",
        Endpoint = "https://example.test/v1/chat/completions", Protocol = ModelApiProtocols.Responses,
        DefaultModel = "example-text", Models = [new("example-text"), new("example-vision")] };
    private static AppSettings Sample => new() { ModelConfiguration = new() { Services = [A, B], CurrentModel = new(A.Id, "local-vision") } };
    private static void Flush(Window window) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    // A TabControl can expose the same control through Items and selected content. Count instances, not traversal paths.
    private static IEnumerable<T> Controls<T>(Control view) where T : Control => view.GetLogicalDescendants().OfType<T>().Distinct();
    private static Button FindButton(Control view, string content) => Controls<Button>(view).Single(b => Equals(b.Content, content));

    [AvaloniaFact]
    public void Unverified_local_models_are_counted_across_language_changes_without_saving_the_key()
    {
        UiText.Configure("zh-CN");
        var window = new SettingsWindow();
        try
        {
            var local = A with { Id = "on-device", Endpoint = "http://127.0.0.1:11434/v1",
                Models = [new("local-vision", true, false)] };
            window.LoadSettings(new AppSettings { ModelConfiguration = new() { LocalServices = [local] } });
            Assert.Contains("1 个已配置的 API 模型", window.CurrentModelHintMessage);
            window.ConfigurationCenter.KeyEditor.Text = "draft";
            UiText.Configure("en-US");
            Assert.Contains("1 configured API model", window.CurrentModelHintMessage);
            Assert.Equal("draft", window.ConfigurationCenter.KeyEditor.Text);
        }
        finally { window.Close(); UiText.Configure("zh-CN"); }
    }

    [AvaloniaFact]
    public void Current_selector_excludes_text_only_and_unverified_models_and_shares_one_selection()
    {
        UiText.Configure("zh-CN");
        var window = new SettingsWindow();
        try
        {
            var local = A with { Id = "on-device", Endpoint = "http://127.0.0.1:11434/v1/chat/completions" };
            var firstCloud = B with { Id = "test-api-one", Name = "Example API", DefaultModel = "example-vision",
                Models = [new("example-vision", true, true)] };
            var secondCloud = B with { Id = "test-api-two", Name = "Second API",
                Endpoint = "https://second.example/v1/chat/completions", DefaultModel = "second-vision",
                Models = [new("second-vision", true, true)] };
            var textOnly = B with { Id = "test-api-text-only", Name = "Text-only API",
                Endpoint = "https://text-only.example/v1/chat/completions",
                Models = [new("example-text", true, false), new("unknown")] };
            window.LoadSettings(new() { ModelConfiguration = new() { Services = [firstCloud, secondCloud, textOnly],
                LocalServices = [local], CurrentModel = new(firstCloud.Id, "example-vision") } });
            var combo = window.FindControl<ComboBox>("CurrentModelCombo")!;
            Assert.Equal(4, combo.Items.Count); // No selection + two verified cloud models + one verified local API model.
            Assert.Contains(combo.Items, item => item!.ToString()!.Contains("Example API · example-vision"));
            Assert.Contains(combo.Items, item => item!.ToString()!.Contains("Second API · second-vision"));
            Assert.DoesNotContain(combo.Items, item => item!.ToString()!.Contains("example-text"));
            Assert.DoesNotContain(combo.Items, item => item!.ToString()!.Contains("unknown"));
            Assert.Contains("2 个已配置的 API 模型", window.CurrentModelHintMessage);
            combo.SelectedIndex = 3;
            var config = window.BuildModelConfiguration();
            Assert.Equal(local.Id, config.CurrentModel!.ServiceId);
            var settings = new AppSettings { ModelConfiguration = config };
            Assert.Single(ModelTasks.All.Select(task => ConfigurationRouting.Fingerprint(settings, task)).Distinct());
            Assert.Equal(4, window.ConfigurationCenter.ProfileSelector.Items.Count);
            Assert.Equal(local.CredentialRef, Assert.Single(config.LocalServices).CredentialRef);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Api_page_combines_services_and_preserves_scoped_key_drafts_while_local_page_only_manages_deployment()
    {
        UiText.Configure("zh-CN");
        var window = new SettingsWindow();
        try
        {
            var local = A with { Id = "existing-local", Endpoint = "http://127.0.0.1:11434/v1" };
            window.LoadSettings(new() { ModelConfiguration = new() { Services = [A], LocalServices = [local] } });
            var view = window.ConfigurationCenter;
            Assert.Equal("API 模型管理", window.FindControl<TabItem>("ApiSettingsTab")!.Header);
            Assert.Empty(Controls<ConfigurationCenterView>(window.FindControl<TabItem>("LocalSettingsTab")!));
            Assert.NotNull(window.FindControl<Expander>("ManagedModelExpander"));
            var preset = Controls<ComboBox>(view).Single(c => c.Name == "ProfilePreset");
            Assert.Contains(preset.Items, item => item is LocalLlmPreset);
            Assert.Contains(preset.Items, item => item is ThirdPartyApiPreset);
            Assert.True(view.BuildDraft().LocalServices[0].Models[0].VisionVerified);
            view.KeyEditor.Text = "cloud-draft-key";
            view.ProfileSelector.SelectedItem = view.ProfileSelector.Items.Cast<ModelServiceProfile>().Single(p => p.Id == local.Id);
            view.KeyEditor.Text = "local-draft-key";
            var draft = view.BuildDraft();
            Assert.Equal(A.CredentialRef, Assert.Single(draft.Services).CredentialRef);
            Assert.Equal(local.CredentialRef, Assert.Single(draft.LocalServices).CredentialRef);
            Assert.Equal("cloud-draft-key", view.PendingKeys[A.CredentialRef]);
            Assert.Equal("local-draft-key", view.PendingKeys[local.CredentialRef]);
            view.EndpointEditor.Text = "https://new.example/v1";
            draft = view.BuildDraft();
            Assert.Empty(draft.LocalServices);
            Assert.Equal(2, draft.Services.Length);
            Assert.False(view.PendingKeys.ContainsKey(local.CredentialRef));
            Assert.Equal("cloud-draft-key", view.PendingKeys[A.CredentialRef]);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Google_gemini_endpoint_preset_uses_the_official_openai_compatible_endpoint()
    {
        UiText.Configure("zh-CN");
        var view = new ConfigurationCenterView();
        view.Load(new AppSettings());
        var preset = Controls<ComboBox>(view).Single(c => c.Name == "ProfilePreset");
        var google = preset.Items.OfType<ThirdPartyApiPreset>().Single(p => p.Id == "google-gemini");
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/openai/chat/completions", google.ChatCompletionsEndpoint);
        Assert.Equal(ModelApiProtocols.ChatCompletions, google.DefaultProtocol);
        preset.SelectedItem = google;
        Click(FindButton(view, "填入预设"));
        Assert.Equal(google.ChatCompletionsEndpoint, view.EndpointEditor.Text);
    }

    [AvaloniaFact]
    public void Loading_navigating_and_changing_language_never_send_requests_or_discard_drafts()
    {
        UiText.Configure("zh-CN");
        var window = new SettingsWindow();
        try
        {
            var view = window.ConfigurationCenter; view.Load(Sample);
            view.Discover = (_, _, _) => throw new InvalidOperationException("No network allowed");
            view.Verify = (_, _, _, _, _) => throw new InvalidOperationException("No inference allowed");
            window.FindControl<TabControl>("SettingsTabs")!.SelectedIndex = 1;
            window.Show(); Flush(window);
            view.ModelEditor.Text = "unsaved-模型";
            view.KeyEditor.Text = "synthetic-key";
            UiText.Configure("en-US"); Flush(window);
            window.FindControl<TabControl>("SettingsTabs")!.SelectedIndex = 4; Flush(window);
            window.FindControl<TabControl>("SettingsTabs")!.SelectedIndex = 1; Flush(window);
            Assert.Equal("synthetic-key", view.KeyEditor.Text);
            Assert.Equal('●', view.KeyEditor.PasswordChar);
            var draft = view.BuildDraft();
            Assert.Equal("unsaved-模型", draft.Services[0].DefaultModel);
            Assert.Equal("synthetic-key", view.PendingKeys[A.CredentialRef]);
            Assert.Equal("local-vision", Sample.ModelConfiguration!.Services[0].DefaultModel);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Editing_destination_clears_draft_credentials_and_stale_model_choices()
    {
        UiText.Configure("zh-CN"); var window = new SettingsWindow();
        try
        {
            var view = window.ConfigurationCenter; view.Load(Sample);
            window.FindControl<TabControl>("SettingsTabs")!.SelectedIndex = 1;
            window.Show(); Flush(window);
            view.KeyEditor.Text = "old-endpoint-test-key";
            view.BuildDraft(); Assert.NotEmpty(view.PendingKeys);
            view.EndpointEditor.Text = "https://new.example/v1"; Flush(window);
            Assert.True(string.IsNullOrEmpty(view.KeyEditor.Text)); Assert.Empty(view.PendingKeys);
            Assert.Empty(view.ModelEditor.Items);
            var draft = view.BuildDraft();
            Assert.Empty(draft.Services[0].Models);
            Assert.NotEqual(A.CredentialRef, draft.Services[0].CredentialRef);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Discovery_uses_current_draft_key_without_saving_settings_or_inventing_vision_support()
    {
        UiText.Configure("zh-CN"); var window = new SettingsWindow();
        try
        {
            var view = window.ConfigurationCenter; view.Load(Sample);
            var calls = 0;
            view.Discover = (profile, key, _) =>
            {
                calls++; Assert.Equal(A.Id, profile.Id); Assert.Equal("new-test-key", key);
                return Task.FromResult<IReadOnlyList<string>>(["new-model", "another-model"]);
            };
            window.FindControl<TabControl>("SettingsTabs")!.SelectedIndex = 1;
            window.Show(); Flush(window);
            view.KeyEditor.Text = "new-test-key";
            Click(FindButton(view, "获取模型列表")); await view.OperationTask; Flush(window);
            Assert.Equal(1, calls);
            var draft = view.BuildDraft();
            Assert.Equal(3, draft.Services[0].Models.Length);
            Assert.All(draft.Services[0].Models, m => { Assert.False(m.TextVerified); Assert.False(m.VisionVerified); });
            Assert.Equal("local-vision", view.ModelEditor.Text);
            Assert.Single(Sample.ModelConfiguration!.Services[0].Models);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Closing_cancels_discovery_and_clears_unsaved_keys()
    {
        UiText.Configure("zh-CN"); var window = new SettingsWindow();
        var view = window.ConfigurationCenter; view.Load(Sample);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = false;
        view.Discover = async (_, _, token) =>
        {
            started.SetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { cancelled = true; throw; }
            return [];
        };
        window.FindControl<TabControl>("SettingsTabs")!.SelectedIndex = 1;
        window.Show(); Flush(window); view.KeyEditor.Text = "never-persist";
        Click(FindButton(view, "获取模型列表")); await started.Task;
        window.Close(); await view.OperationTask;
        Assert.True(cancelled); Assert.Empty(view.PendingKeys); Assert.True(string.IsNullOrEmpty(view.KeyEditor.Text));
    }

    [AvaloniaFact]
    public void Current_profile_cannot_be_deleted_until_another_model_is_selected_and_saved()
    {
        UiText.Configure("zh-CN"); var view = new ConfigurationCenterView(); view.Load(Sample);
        Click(FindButton(view, "删除服务")); Click(FindButton(view, "删除服务"));
        Assert.Equal(2, view.BuildDraft().Services.Length);
    }

    [AvaloniaTheory]
    [InlineData(1040, "zh-CN", false)] [InlineData(1040, "en-US", true)]
    [InlineData(800, "zh-CN", true)] [InlineData(800, "en-US", false)]
    public void Configuration_center_renders_real_service_and_route_controls_without_hiding_save(int width, string language, bool dark)
    {
        UiText.Configure(language);
        var window = new SettingsWindow { Width = width, Height = 760,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
        try
        {
            window.ConfigurationCenter.Load(Sample);
            window.FindControl<TabControl>("SettingsTabs")!.SelectedIndex = 1;
            window.Show(); Flush(window);
            var save = window.FindControl<Button>("SaveSettingsButton")!;
            var point = save.TranslatePoint(default, window);
            Assert.NotNull(point); Assert.True(point.Value.Y >= 0 && point.Value.Y + save.Bounds.Height <= window.ClientSize.Height + 1);
            var directory = Environment.GetEnvironmentVariable("PINGYI_UI_ARTIFACTS");
            var tabs = window.FindControl<TabControl>("SettingsTabs")!;
            for (var page = 0; page < 5; page++)
            {
                tabs.SelectedIndex = page; Flush(window);
                Assert.True(window.ConfigurationCenter.Bounds.Width > 100);
                if (string.IsNullOrEmpty(directory)) continue;
                Directory.CreateDirectory(directory);
                using var frame = window.CaptureRenderedFrame(); Assert.NotNull(frame);
                frame.Save(Path.Combine(directory, $"configuration-{page}-{width}-{language}-{dark}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
        }
        finally { window.Close(); }
    }
}
