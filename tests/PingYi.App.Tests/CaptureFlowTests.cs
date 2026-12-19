using System.Net;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using PingYi.Core;
using PingYi.Infrastructure;
using Xunit;

namespace PingYi.App.Tests;

public sealed class CaptureFlowTests
{
    private static AppSettings Configuration(bool remote = true, bool responses = false)
    {
        var service = new ModelServiceProfile("test", "Test service",
            remote ? "https://example.invalid/v1" : "http://127.0.0.1:19888/v1",
            protocol: responses ? ModelApiProtocols.Responses : ModelApiProtocols.ChatCompletions,
            defaultModel: "fixture", models: [new("fixture", true, true)]);
        var settings = new AppSettings { InitialSetupCompleted = true, ModelConfiguration = new()
        {
            Services = remote ? [service] : [], LocalServices = remote ? [] : [service],
            CurrentModel = new(service.Id, "fixture")
        }};
        return remote ? RemoteCaptureConsent.Remember(settings) : settings;
    }

    private sealed class Capture : IInteractiveScreenCaptureService, IQrCodeDecoder
    {
        public int Decodes;
        public string Probe = "empty";
        public ImageFrame Frame = new([1, 2, 3], 1, 1, new(0, 0, 1, 1));
        public Task<ImageFrame?> CaptureSelectionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<ImageFrame?>(Frame);
        public Task<ImageFrame> CaptureDesktopAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException();
        public Task<IReadOnlyList<QrCodeResult>> DecodeAsync(ImageFrame image, CancellationToken cancellationToken = default)
        {
            Decodes++;
            if (Probe == "actual") return new ZxingQrCodeDecoder().DecodeAsync(image, cancellationToken);
            IReadOnlyList<QrCodeResult> results = Probe switch
            {
                "error" => throw new ProviderException("qr_image_invalid", "synthetic error"),
                "timeout" => throw new OperationCanceledException(),
                "found" => [new QrCodeResult("synthetic"), new QrCodeResult("second")],
                _ => []
            };
            return Task.FromResult(results);
        }
    }

    private sealed class Backend : HttpMessageHandler
    {
        public int Posts, Gets, TruncateAt;
        public bool WithImage;
        public HttpStatusCode ListStatus = HttpStatusCode.OK;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method == HttpMethod.Get)
            {
                Gets++;
                return Task.FromResult(new HttpResponseMessage(ListStatus)
                    { Content = new StringContent("{\"data\":[{\"id\":\"fixture\"}]}") });
            }
            WithImage |= request.Content?.ReadAsStringAsync(token).GetAwaiter().GetResult().Contains("image_url") == true;
            var cut = ++Posts == TruncateAt;
            var message = request.RequestUri!.AbsolutePath.EndsWith("/responses", StringComparison.Ordinal)
                ? cut ? """{"incomplete_details":{"reason":"max_output_tokens"},"output_text":"sample"}"""
                      : """{"output_text":"sample"}"""
                : cut ? """{"choices":[{"finish_reason":"length","message":{"content":"sample"}}]}"""
                      : """{"choices":[{"finish_reason":"stop","message":{"content":"sample"}}]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(message) });
        }
    }

    private sealed class Stub : IGlobalHotkeyService, ISettingsStore, ISecretStore
    {
        public event EventHandler? Pressed { add { } remove { } }
        public Task StartAsync(string shortcut, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) => throw new InvalidOperationException();
        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
        public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task SetAsync(string key, string value, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
        public Task DeleteAsync(string key, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Input_only_never_captures_and_does_not_reuse_remote_screenshot_grants(bool remote, bool approve)
    {
        var config = Environment.GetEnvironmentVariable("PINGYI_CONFIG_DIR");
        var models = Environment.GetEnvironmentVariable("PINGYI_MODEL_DIR");
        var root = Directory.CreateTempSubdirectory("pingyi-input-");
        try
        {
            Environment.SetEnvironmentVariable("PINGYI_CONFIG_DIR", root.FullName);
            Environment.SetEnvironmentVariable("PINGYI_MODEL_DIR", Path.Combine(root.FullName, "models"));
            var stub = new Stub();
            var backend = new Backend();
            var capture = new Capture();
            await using var services = new AppServices(new AppDataPaths(), stub, stub, Configuration(remote), stub, capture,
                new SkiaImageCropper(), new HttpClient(), capture, backend);
            await using var coordinator = new CaptureCoordinator(services);
            coordinator.OpenInput(null);
            var window = Assert.IsType<ResultWindow>(coordinator.CurrentInput);
            var original = window.FindControl<TextBox>("SourceTextBox")!;
            original.Text = "input test";
            Assert.True(coordinator.HasPendingInput);
            window.FindControl<Button>("TranslateInputButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (remote)
            {
                Assert.Equal(0, backend.Posts);
                var dialog = Assert.Single(window.OwnedWindows.OfType<AutomaticConsentWindow>());
                Assert.False(dialog.RememberButton.IsVisible);
                (approve ? dialog.ConfirmButton : dialog.CancelButton).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            for (int i = 0; i < 100 && coordinator.HasActiveOperation; i++) await Task.Delay(10);
            Assert.False(coordinator.HasActiveOperation);
            Assert.Equal(0, capture.Decodes);
            Assert.False(backend.WithImage);
            Assert.Equal(remote && !approve ? 0 : 1, backend.Posts);
            Assert.Equal("input test", original.Text);
            if (!remote || approve) Assert.Equal("sample", window.FindControl<TextBox>("TranslationTextBox")!.Text);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PINGYI_CONFIG_DIR", config);
            Environment.SetEnvironmentVariable("PINGYI_MODEL_DIR", models);
            root.Delete(true);
        }
    }

    private static async Task Run(AppSettings settings, Capture capture, Backend backend, Action<ResultWindow, List<string>> check)
    {
        UiText.Configure("zh-CN");
        var previous = Environment.GetEnvironmentVariable("PINGYI_CONFIG_DIR");
        var previousModels = Environment.GetEnvironmentVariable("PINGYI_MODEL_DIR");
        var root = Directory.CreateTempSubdirectory("pingyi-flow-");
        try
        {
            Environment.SetEnvironmentVariable("PINGYI_CONFIG_DIR", root.FullName);
            Environment.SetEnvironmentVariable("PINGYI_MODEL_DIR", Path.Combine(root.FullName, "models"));
            var stub = new Stub();
            await using var services = new AppServices(new AppDataPaths(), stub, stub, settings, stub, capture,
                new SkiaImageCropper(), new HttpClient(), capture, backend);
            await using var coordinator = new CaptureCoordinator(services);
            var timing = new CaptureTiming();
            var stages = new List<string>();
            timing.Sampled += sample => stages.Add(sample.Stage);
            await coordinator.StartCaptureAsync(null, timing: timing).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var window = Assert.IsType<ResultWindow>(coordinator.CurrentResult);
            Assert.False(window.FindControl<ProgressBar>("ProcessingProgress")!.IsVisible);
            Assert.True(window.FindControl<Button>("RetryButton")!.IsEnabled);
            Assert.Contains("selection_to_result", stages);
            Assert.Contains("qr_decode", stages);
            check(window, stages);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PINGYI_CONFIG_DIR", previous);
            Environment.SetEnvironmentVariable("PINGYI_MODEL_DIR", previousModels);
            root.Delete(true);
        }
    }

    [AvaloniaTheory]
    [InlineData("timeout", true)]
    [InlineData("error", true)]
    [InlineData("error", false)]
    public async Task Probe_failure_waits_for_user_even_with_remembered_approval(string probe, bool remembered)
    {
        var backend = new Backend();
        var settings = Configuration();
        if (!remembered) settings = settings with { RemoteCaptureApprovals = "" };
        await Run(settings, new() { Probe = probe }, backend, (window, _) =>
        {
            Assert.Equal(CapturePurpose.Auto, window.Purpose);
            Assert.Contains("未发送", window.FindControl<TextBlock>("StatusText")!.Text);
            Assert.Equal(0, backend.Posts + backend.Gets);
            var button = window.FindControl<Button>("TranslateResultButton")!;
            Assert.True(button.IsVisible);
            if (remembered)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(CapturePurpose.TranslateText, window.Purpose);
                Assert.Equal(2, backend.Posts);
            }
        });
    }

    [AvaloniaFact]
    public async Task Real_decoder_pixel_limit_never_triggers_automatic_remote_ocr()
    {
        // Small compressed body, large pixel count. No real capture or external service.
        using var image = new SkiaSharp.SKBitmap(4097, 4096, SkiaSharp.SKColorType.Gray8, SkiaSharp.SKAlphaType.Opaque);
        image.Erase(SkiaSharp.SKColors.White);
        using var png = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        var capture = new Capture { Probe = "actual", Frame = new(png.ToArray(), 4097, 4096, new(0, 0, 4097, 4096)) };
        var backend = new Backend();
        await Run(Configuration(), capture, backend, (window, stages) =>
        {
            Assert.Equal(1, capture.Decodes);
            Assert.Equal(0, backend.Gets + backend.Posts);
            Assert.DoesNotContain("ocr", stages);
            Assert.Contains("未发送", window.FindControl<TextBlock>("StatusText")!.Text);
        });
    }

    [AvaloniaFact]
    public async Task Qr_results_are_reused_and_remain_offline_without_a_model()
    {
        var capture = new Capture { Probe = "found" };
        var backend = new Backend();
        await Run(new() { InitialSetupCompleted = true }, capture, backend, (window, _) =>
        {
            Assert.Equal(1, capture.Decodes);
            Assert.Equal(0, backend.Posts + backend.Gets);
            Assert.Equal(CapturePurpose.DecodeQrCode, window.Purpose);
            Assert.Equal(CapturePurpose.Auto, window.RequestedPurpose);
            Assert.Equal(2, window.FindControl<ComboBox>("QrSelectionCombo")!.Items.Count);
        });
    }

    [AvaloniaFact]
    public async Task Missing_model_stops_spinner_and_offers_settings_on_first_capture()
    {
        await Run(new() { InitialSetupCompleted = true }, new(), new(), (window, _) =>
        {
            Assert.True(window.FindControl<Button>("RepairButton")!.IsVisible);
            Assert.Contains("选择已验证的模型", window.FindControl<TextBlock>("StatusText")!.Text);
        });
    }

    [AvaloniaTheory]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public async Task Truncation_is_visible_and_partial_ocr_is_never_translated(bool responses, int step)
    {
        var backend = new Backend { TruncateAt = step };
        await Run(Configuration(responses: responses), new(), backend, (window, stages) =>
        {
            Assert.Equal(step, backend.Posts);
            Assert.Contains("ocr", stages);
            Assert.Equal(step == 2, stages.Contains("translation"));
            Assert.Contains(step == 1 ? "识字结果不完整" : "译文不完整", window.FindControl<TextBlock>("StatusText")!.Text);
            Assert.Equal("sample", window.FindControl<TextBox>("SourceTextBox")!.Text);
            Assert.Equal(step == 1 ? "" : "sample", window.FindControl<TextBox>("TranslationTextBox")!.Text);
            Assert.DoesNotContain("不完整", window.BuildCopyText());
        });
    }

    [AvaloniaTheory]
    [InlineData(404, 2)]
    [InlineData(405, 2)]
    [InlineData(200, 2)]
    [InlineData(401, 0)]
    [InlineData(403, 0)]
    [InlineData(500, 0)]
    public async Task Only_missing_discovery_is_optional_for_verified_custom_local_models(int status, int posts)
    {
        var backend = new Backend { ListStatus = (HttpStatusCode)status };
        await Run(Configuration(remote: false), new(), backend, (window, _) =>
        {
            Assert.Equal(1, backend.Gets);
            Assert.Equal(posts, backend.Posts);
            Assert.Equal(posts == 0, window.FindControl<Button>("RepairButton")!.IsVisible);
        });
    }
}
