using System.Reflection;
using System.Text.Json;
using PingYi.Core;
using PingYi.Infrastructure;

namespace PingYi.Core.Tests;

public sealed class JsonSettingsStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "PingYi-settings-" + Guid.NewGuid().ToString("N"));
    private string SettingsFile => Path.Combine(_directory, "settings.json");

    [Theory]
    [InlineData("qwen35-2b-q8")]
    [InlineData("qwen35-9b-q4")]
    [InlineData("gemma4-e2b-q4")]
    public async Task Retired_local_models_do_not_prevent_startup_or_replace_the_current_model(string id)
    {
        Directory.CreateDirectory(_directory);
        var original = $$"""
            {"schemaVersion":16,"managedRuntimeEnabled":true,"managedRuntimeBackend":"vulkan",
             "managedModelPackageId":"{{id}}","modelConfiguration":{
               "verifiedManagedModelId":"{{id}}","currentModel":{"serviceId":"$managed","modelId":"{{id}}"},
               "pendingModel":{"serviceId":"$managed","modelId":"{{id}}"}
             }
            }
            """;
        await File.WriteAllTextAsync(SettingsFile, original);
        var settings = await new JsonSettingsStore(SettingsFile).LoadAsync();
        Assert.False(settings.ManagedRuntimeEnabled);
        Assert.Empty(settings.ManagedModelPackageId);
        Assert.Equal("vulkan", settings.ManagedRuntimeBackend);
        Assert.Null(settings.ModelConfiguration!.CurrentModel);
        Assert.Null(settings.ModelConfiguration.PendingModel);
        Assert.Empty(settings.ModelConfiguration.VerifiedManagedModelId);
        Assert.NotEmpty(settings.ModelConfiguration.MigrationNotice);
        Assert.Equal(original, await File.ReadAllTextAsync(SettingsFile));
    }

    [Fact]
    public void Retiring_local_weights_does_not_touch_a_matching_external_model()
    {
        const string id = "qwen35-9b-q4";
        var configuration = new ModelConfiguration
        {
            VerifiedManagedModelId = id,
            LocalServices = [new() { Id = "my-server", Name = "Local", Endpoint = "http://localhost:1234/v1",
                DefaultModel = id, Models = [new(id, true, true)] }],
            CurrentModel = new("my-server", id)
        };
        var migrated = ConfigurationMigration.Upgrade(new() { ModelConfiguration = configuration }).Normalize();
        migrated.ModelConfiguration!.Validate();
        Assert.Equal(configuration with { VerifiedManagedModelId = "" }, migrated.ModelConfiguration);
    }

    [Fact]
    public async Task MissingSettings_ReturnDefaultsWithoutCreatingFiles()
    {
        var settings = await new JsonSettingsStore(SettingsFile).LoadAsync();

        Assert.Equal(new AppSettings().Hotkey, settings.Hotkey);
        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public async Task SaveAndLoad_RoundTripUnicodeSettings()
    {
        var store = new JsonSettingsStore(SettingsFile);
        await store.SaveAsync(new AppSettings { Hotkey = "本地模型-v1" });

        Assert.Equal("本地模型-v1", (await store.LoadAsync()).Hotkey);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public async Task ConcurrentSaves_UseCompleteIndependentReplacements()
    {
        var store = new JsonSettingsStore(SettingsFile);
        var saves = Enumerable.Range(0, 32).Select(index => Task.Run(async () =>
        {
            await store.SaveAsync(new AppSettings { Hotkey = "model-" + index });
        }));
        await Task.WhenAll(saves).WaitAsync(TimeSpan.FromSeconds(15));

        Assert.StartsWith("model-", (await store.LoadAsync()).Hotkey);
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(SettingsFile));
        Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public async Task IndependentStores_CanReadWhileReplacingSettings()
    {
        await new JsonSettingsStore(SettingsFile).SaveAsync(new AppSettings { Hotkey = "model-initial" });
        var start = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var workers = Enumerable.Range(0, 12).Select(index => Task.Run(async () =>
        {
            var store = new JsonSettingsStore(SettingsFile);
            await start.Task;
            for (var attempt = 0; attempt < 4; attempt++)
            {
                await store.SaveAsync(new AppSettings { Hotkey = $"model-{index}-{attempt}" });
                Assert.StartsWith("model-", (await store.LoadAsync()).Hotkey);
            }
        })).ToArray();
        start.SetResult(true);
        await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public async Task PreCanceledSave_PreservesExistingSettings()
    {
        var store = new JsonSettingsStore(SettingsFile);
        await store.SaveAsync(new AppSettings { Hotkey = "original" });
        var original = await File.ReadAllTextAsync(SettingsFile);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.SaveAsync(new AppSettings { Hotkey = "replacement" }, cancellation.Token));

        Assert.Equal(original, await File.ReadAllTextAsync(SettingsFile));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public async Task CanceledQueuedSave_DoesNotPublishOrBlockLaterSaves()
    {
        var store = new JsonSettingsStore(SettingsFile);
        await store.SaveAsync(new AppSettings { Hotkey = "original" });
        var gate = Assert.IsType<SemaphoreSlim>(typeof(JsonSettingsStore)
            .GetField("_gate", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(store));
        await gate.WaitAsync();
        using var cancellation = new CancellationTokenSource();
        try
        {
            var pending = store.SaveAsync(new AppSettings { Hotkey = "canceled" }, cancellation.Token);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        }
        finally
        {
            gate.Release();
        }

        Assert.Equal("original", (await store.LoadAsync()).Hotkey);
        await store.SaveAsync(new AppSettings { Hotkey = "next" });
        Assert.Equal("next", (await store.LoadAsync()).Hotkey);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public async Task PreCanceledLoad_DoesNotSilentlyReturnDefaults()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new JsonSettingsStore(SettingsFile).LoadAsync(cancellation.Token));
    }

    [Fact]
    public async Task FailedReplacement_CleansTemporaryFile()
    {
        Directory.CreateDirectory(SettingsFile);
        var exception = await Record.ExceptionAsync(() =>
            new JsonSettingsStore(SettingsFile).SaveAsync(new AppSettings()));

        Assert.True(exception is IOException or UnauthorizedAccessException);
        Assert.True(Directory.Exists(SettingsFile));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public async Task MalformedSettings_AreNeverSilentlyReplaced()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(SettingsFile, "{invalid json");
        var store = new JsonSettingsStore(SettingsFile);

        await Assert.ThrowsAsync<ProviderException>(() => store.LoadAsync());
        await Assert.ThrowsAsync<ProviderException>(() => store.SaveAsync(new AppSettings()));
        Assert.Equal("{invalid json", await File.ReadAllTextAsync(SettingsFile));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
