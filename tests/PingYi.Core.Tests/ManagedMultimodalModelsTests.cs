using PingYi.Core;

namespace PingYi.Core.Tests;

public sealed class ManagedMultimodalModelsTests
{
    [Fact]
    public void Catalog_UsesPinnedModelScopeFilesWithCompleteIntegrityMetadata()
    {
        Assert.Equal(
            ManagedMultimodalModels.All.Count,
            ManagedMultimodalModels.All.Select(model => model.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        foreach (var model in ManagedMultimodalModels.All)
        {
            Assert.StartsWith("2026-", model.ReleaseDate, StringComparison.Ordinal);
            Assert.Matches("^[0-9a-f]{40}$", model.Revision);
            Assert.Equal("modelscope.cn", model.BuildDownloadUri(model.ModelFile).Host);
            Assert.Equal("https", model.BuildDownloadUri(model.ModelFile).Scheme);
            Assert.Matches("^[0-9a-f]{40}$", model.HuggingFaceRevision);
            foreach (var file in new[] { model.ModelFile, model.ProjectorFile })
            {
                var mirror = model.BuildFallbackUri(file);
                Assert.Equal("huggingface.co", mirror.Host);
                Assert.Equal("https", mirror.Scheme);
                Assert.EndsWith("/resolve/" + model.HuggingFaceRevision + "/" + file.FileName, mirror.AbsolutePath);
            }
            if (model.Id == "qwen35-08b-q4")
            {
                Assert.Equal(532_517_120, model.ModelFile.Size);
                Assert.Equal(204_987_232, model.ProjectorFile.Size);
            }
            else
            {
                Assert.True(model.ModelFile.Size > 1_000_000_000);
                Assert.True(model.ProjectorFile.Size > 400_000_000);
            }
            Assert.Matches("^[0-9a-f]{64}$", model.ModelFile.Sha256);
            Assert.Matches("^[0-9a-f]{64}$", model.ProjectorFile.Sha256);
            Assert.Equal("Apache-2.0", model.License);
        }
    }

    [Fact]
    public void RecommendedModel_IsNewQwen35AndFitsLightweightTarget()
    {
        var model = ManagedMultimodalModels.Recommended;
        Assert.Single(ManagedMultimodalModels.All, entry => entry.IsRecommended);
        Assert.True(ManagedMultimodalModels.TryGet("qwen35-08b-q4", out var light));
        Assert.Equal(["qwen35-2b-q4", "qwen35-08b-q4"], ManagedMultimodalModels.All.Select(entry => entry.Id));
        Assert.True(light.TotalSize < model.TotalSize);
        Assert.All(ManagedMultimodalModels.All, entry => Assert.StartsWith("Q4_K_M", entry.Quantization));

        Assert.Equal("qwen35-2b-q4", model.Id);
        Assert.Contains("Qwen3.5", model.DisplayName, StringComparison.Ordinal);
        Assert.True(model.TotalSize < 2L * 1024 * 1024 * 1024);
        Assert.Contains("Q4", model.Quantization, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("auto", "auto")]
    [InlineData("VULKAN", "vulkan")]
    [InlineData("cpu", "cpu")]
    [InlineData("cuda", "auto")]
    public void RuntimeBackend_NormalizesSupportedChoices(string value, string expected)
    {
        Assert.Equal(expected, ManagedRuntimeBackends.Normalize(value));
    }

    [Fact]
    public void Settings_PreserveLocalRuntimeIndependentlyOfCloudSelection()
    {
        var configured = new AppSettings
        {
            ManagedModelPackageId = ManagedMultimodalModels.Recommended.Id,
            ManagedRuntimeBackend = ManagedRuntimeBackends.Cpu.Id,
            ManagedRuntimeEnabled = true,
            CustomTranslationEndpoint = AppSettings.ManagedModelEndpoint,
            CustomTranslationModel = ManagedMultimodalModels.Recommended.ModelAlias
        }.Normalize();

        Assert.True(configured.ManagedRuntimeEnabled);
        Assert.Equal("cpu", configured.ManagedRuntimeBackend);

        var external = configured with
        {
            CustomTranslationEndpoint = "http://127.0.0.1:8080/v1/chat/completions"
        };
        Assert.True(external.Normalize().ManagedRuntimeEnabled);
        Assert.False(RuntimePolicy.UsesManagedRuntime(external));
    }
}
