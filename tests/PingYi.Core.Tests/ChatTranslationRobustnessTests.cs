using System.Net;
using System.Text;
using PingYi.Core;
using PingYi.Infrastructure;

namespace PingYi.Core.Tests;

public sealed class ChatTranslationRobustnessTests
{
    [Theory]
    [InlineData(404)]
    [InlineData(405)]
    public async Task Missing_list_remains_an_error_for_unverified_probes_and_explicit_discovery(int code)
    {
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage((HttpStatusCode)code)));
        var unverified = CreateProvider(client);
        Assert.False((await unverified.GetAvailabilityAsync()).IsAvailable);
        var verified = new ChatCompatibleTranslationProvider(client, new StubSecretStore(),
            () => new AppSettings { CustomTranslationModel = "test-model" }, verifiedCustomModel: true);
        await Assert.ThrowsAsync<HttpRequestException>(() => verified.GetAvailableModelsAsync());
    }

    [Fact]
    public async Task Oversized_provider_responses_are_rejected()
    {
        using var client = new HttpClient(new StubHandler(_ => Json(new string(' ', 1_048_577) +
            "{\"choices\":[{\"message\":{\"content\":\"sample\"}}]}")));
        var provider = CreateProvider(client);
        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            provider.TranslateAsync(new TranslationRequest("sample", "en", "zh")));
        Assert.Equal("custom_translate_schema", error.Code);
        Assert.False((await provider.GetAvailabilityAsync()).IsAvailable);
    }

    [Theory]
    [InlineData("not-json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"choices\":null}")]
    [InlineData("{\"choices\":[]}")]
    [InlineData("{\"choices\":[null]}")]
    [InlineData("{\"choices\":[{\"message\":null}]}")]
    [InlineData("{\"choices\":[{\"message\":{\"content\":null}}]}")]
    [InlineData("{\"choices\":[{\"message\":{\"content\":42}}]}")]
    public async Task MalformedTranslation_ReportsStableSchemaError(string response)
    {
        using var client = new HttpClient(new StubHandler(_ => Json(response)));
        var provider = CreateProvider(client);

        var exception = await Assert.ThrowsAsync<ProviderException>(() =>
            provider.TranslateAsync(new TranslationRequest("Hello", "en", "zh")));

        Assert.Equal("custom_translate_schema", exception.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\\n\\t")]
    public async Task EmptyTranslation_IsNotSuccessful(string text)
    {
        using var client = new HttpClient(new StubHandler(_ =>
            Json("{\"choices\":[{\"message\":{\"content\":\"" + text + "\"}}]}")));
        var provider = CreateProvider(client);

        var exception = await Assert.ThrowsAsync<ProviderException>(() =>
            provider.TranslateAsync(new TranslationRequest("Hello", "en", "zh")));

        Assert.Equal("custom_translate_empty", exception.Code);
    }

    [Theory]
    [InlineData("not-json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":{}}")]
    [InlineData("{\"data\":[null]}")]
    [InlineData("{\"data\":[{}]}")]
    [InlineData("{\"data\":[{\"id\":123}]}")]
    [InlineData("{\"data\":[{\"id\":\" \"}]}")]
    public async Task MalformedModelList_ReturnsUnavailableInsteadOfThrowing(string response)
    {
        using var client = new HttpClient(new StubHandler(_ => Json(response)));

        var availability = await CreateProvider(client).GetAvailabilityAsync();

        Assert.False(availability.IsAvailable);
        Assert.Contains("格式", availability.Message);
    }

    [Fact]
    public async Task ModelList_RemovesDuplicateIds()
    {
        using var client = new HttpClient(new StubHandler(_ =>
            Json("{\"data\":[{\"id\":\"test-model\"},{\"id\":\"test-model\"}]}")));

        var models = await CreateProvider(client).GetAvailableModelsAsync();

        Assert.Equal("test-model", Assert.Single(models));
    }

    [Fact]
    public async Task ValidTranslation_PreservesInternalParagraphs()
    {
        using var client = new HttpClient(new StubHandler(_ =>
            Json("{\"choices\":[{\"message\":{\"content\":\"  第一段\\n\\n第二段  \"}}]}")));

        var result = await CreateProvider(client).TranslateAsync(new TranslationRequest("Hello", "en", "zh"));

        Assert.Equal("第一段\n\n第二段", result.Text);
    }

    [Fact]
    public async Task MalformedResponse_DoesNotLeakResponseBodyThroughException()
    {
        const string privateMarker = "PRIVATE_OCR_AND_API_KEY";
        using var client = new HttpClient(new StubHandler(_ => Json(privateMarker)));

        var exception = await Assert.ThrowsAsync<ProviderException>(() =>
            CreateProvider(client).TranslateAsync(new TranslationRequest("Hello", "en", "zh")));

        Assert.DoesNotContain(privateMarker, exception.ToString());
        Assert.Null(exception.InnerException);
    }

    private static ChatCompatibleTranslationProvider CreateProvider(HttpClient client) => new(
        client, new StubSecretStore(), () => new AppSettings { CustomTranslationModel = "test-model" });

    private static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(text, Encoding.UTF8, "application/json")
    };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> factory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(factory(request));
    }

    private sealed class StubSecretStore : ISecretStore
    {
        public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task SetAsync(string key, string value, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(string key, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

}
