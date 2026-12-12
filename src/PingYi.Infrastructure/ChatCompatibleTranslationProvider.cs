using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PingYi.Core;

namespace PingYi.Infrastructure;

public sealed class ChatCompatibleTranslationProvider(
    HttpClient httpClient,
    ISecretStore secretStore,
    Func<AppSettings> settingsAccessor,
    bool verifiedCustomModel = false) : ITranslationProvider
{
    public ProviderMetadata Metadata { get; } = new(
        "custom-chat",
        "本地 / 自定义大模型",
        ProviderExecutionLocation.Configurable,
        UploadsImage: false,
        RequiresSecret: false,
        LanguageCatalog.Codes);

    public async ValueTask<ProviderAvailability> GetAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        var settings = settingsAccessor();
        Uri endpoint;
        try
        {
            endpoint = ResolveEndpoint(settings);
        }
        catch (ProviderException exception)
        {
            return new ProviderAvailability(false, exception.Message);
        }

        if (string.IsNullOrWhiteSpace(settings.CustomTranslationModel))
        {
            return new ProviderAvailability(false, "请填写 OpenAI 兼容接口地址和模型名。");
        }

        if (!endpoint.IsLoopback)
        {
            return ProviderAvailability.Available;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            var modelIds = await QueryAvailableModelsAsync(endpoint, timeout.Token, allowMissingList: verifiedCustomModel);
            if (modelIds.Length > 0 && !modelIds.Contains(settings.CustomTranslationModel, StringComparer.OrdinalIgnoreCase))
            {
                return new ProviderAvailability(
                    false,
                    $"服务已连接，但模型名“{settings.CustomTranslationModel}”不存在；当前可用：{string.Join("、", modelIds.Take(3))}。");
            }

            return ProviderAvailability.Available;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ProviderAvailability(false, "连接本地大模型超时；请确认所选服务已启动。");
        }
        catch (HttpRequestException)
        {
            return new ProviderAvailability(false, "无法连接本地大模型；请确认 llama.cpp、Ollama、LM Studio 或兼容服务已启动，并检查端口。");
        }
        catch (JsonException)
        {
            return new ProviderAvailability(false, "本地模型列表响应格式不正确；请确认服务兼容 OpenAI API。");
        }
    }

    public async Task<IReadOnlyList<string>> GetAvailableModelsAsync(
        CancellationToken cancellationToken = default)
    {
        var settings = settingsAccessor();
        var endpoint = ResolveEndpoint(settings);

        return await QueryAvailableModelsAsync(endpoint, cancellationToken);
    }

    public async Task<TranslationResult> TranslateAsync(
        TranslationRequest request,
        CancellationToken cancellationToken = default)
    {
        var settings = settingsAccessor();
        var endpoint = ResolveEndpoint(settings);
        if (string.IsNullOrWhiteSpace(settings.CustomTranslationModel))
        {
            throw new ProviderException("custom_endpoint_invalid", "自定义翻译接口配置不完整。");
        }

        var useResponses = ModelApiProtocols.Normalize(settings.CustomTranslationApiProtocol) == ModelApiProtocols.Responses;
        if (useResponses && endpoint.IsLoopback)
            throw new ProviderException("custom_protocol_unsupported_local", "本机 llama.cpp / Ollama / LM Studio 预设使用 Chat Completions；Responses API 仅用于支持该协议的远程服务。");

        using var message = new HttpRequestMessage(
            HttpMethod.Post,
            OpenAiResponsesApi.ResolveEndpoint(endpoint, settings.CustomTranslationApiProtocol));
        var apiKey = await secretStore.GetAsync(SecretKeys.CustomTranslationApiKey, cancellationToken);
        if (!string.IsNullOrWhiteSpace(apiKey))
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        if (!LanguageCatalog.IsKnown(request.TargetLanguage))
        {
            throw new ProviderException(
                "custom_target_language_unsupported",
                $"尚未配置有效的目标语言：{request.TargetLanguage}。");
        }

        var sourceInstruction = request.SourceLanguage == LanguageCatalog.Auto
            ? "自动识别输入语言"
            : $"识别输入为{LanguageCatalog.GetPromptName(request.SourceLanguage)}";
        var targetName = LanguageCatalog.GetPromptName(request.TargetLanguage);
        var instruction = $"你是专业翻译引擎。{sourceInstruction}，翻译为{targetName}。已经是目标语言的内容保持原样，混合语言只翻译其他部分。保留原意、专有名词、数字、段落和换行，只输出译文，不解释。";
        JsonObject payload;
        if (useResponses)
        {
            payload = new JsonObject
            {
                ["model"] = settings.CustomTranslationModel,
                ["instructions"] = instruction,
                ["input"] = request.Text,
                ["store"] = false
            };
        }
        else
        {
            var messages = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = instruction },
                new JsonObject { ["role"] = "user", ["content"] = request.Text }
            );
            payload = new JsonObject
            {
                ["model"] = settings.CustomTranslationModel,
                ["temperature"] = 0,
                ["messages"] = messages
            };
        }
        message.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");

        using var response = await httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new ProviderException("custom_translate_http", $"自定义翻译接口返回 HTTP {(int)response.StatusCode}。");
        }

        try
        {
            var responsePayload = await RuntimeDownloader.ReadBoundedAsync(response.Content, 1_048_576, cancellationToken);
            using var document = JsonDocument.Parse(responsePayload);
            var root = document.RootElement;
            var text = useResponses
                ? OpenAiResponsesApi.ReadOutputText(root).Trim()
                : ReadChatCompletionText(root).Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                // An empty successful response must not bypass offline fallback.
                throw new ProviderException("custom_translate_empty", "自定义翻译接口未返回有效译文。");
            }

            return new TranslationResult(text, request.SourceLanguage, request.TargetLanguage)
                { IsTruncated = ModelResponse.ReachedOutputLimit(root, useResponses) };
        }
        catch (Exception error) when (error is JsonException or InvalidDataException)
        {
            // Do not retain an untrusted response body in exception diagnostics.
            throw new ProviderException("custom_translate_schema", "自定义接口响应不符合兼容格式。");
        }
    }

    private static string ReadChatCompletionText(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() == 0 ||
            choices[0].ValueKind != JsonValueKind.Object ||
            !choices[0].TryGetProperty("message", out var reply) ||
            reply.ValueKind != JsonValueKind.Object ||
            !reply.TryGetProperty("content", out var content) ||
            content.ValueKind != JsonValueKind.String)
            throw new JsonException("Chat Completions response has no message content.");
        return content.GetString()!;
    }

    private static Uri BuildModelsEndpoint(Uri chatEndpoint)
    {
        var path = chatEndpoint.AbsolutePath.TrimEnd('/');
        const string chatSuffix = "/chat/completions";
        if (path.EndsWith(chatSuffix, StringComparison.OrdinalIgnoreCase))
        {
            path = path[..^chatSuffix.Length] + "/models";
        }
        else
        {
            path = "/v1/models";
        }

        return new UriBuilder(chatEndpoint)
        {
            Path = path,
            Query = string.Empty,
            Fragment = string.Empty
        }.Uri;
    }

    private static Uri ResolveEndpoint(AppSettings settings)
    {
        if (!AppSettings.TryParseChatCompletionsEndpoint(settings.CustomTranslationEndpoint, out var endpoint))
        {
            throw new ProviderException("custom_endpoint_invalid", "OpenAI 兼容接口地址无效。");
        }
        if (!AppSettings.IsChatCompletionsTransportAllowed(endpoint))
        {
            throw new ProviderException(
                "custom_endpoint_insecure_transport",
                "远程自定义服务必须使用 HTTPS；只有本机回环地址可以使用 HTTP。");
        }

        return endpoint;
    }

    private async Task<string[]> QueryAvailableModelsAsync(
        Uri chatEndpoint,
        CancellationToken cancellationToken,
        bool allowMissingList = false)
    {
        var modelsEndpoint = BuildModelsEndpoint(chatEndpoint);
        var apiKey = await secretStore.GetAsync(SecretKeys.CustomTranslationApiKey, cancellationToken);
        var modelIds = new List<string>();
        string? after = null;

        // OpenAI-style list endpoints may expose cursor pagination. Providers without
        // pagination simply return one complete data array and omit has_more.
        for (var page = 0; page < 20; page++)
        {
            var pageEndpoint = modelsEndpoint;
            if (!string.IsNullOrWhiteSpace(after))
            {
                var builder = new UriBuilder(modelsEndpoint)
                {
                    Query = $"limit=100&after={Uri.EscapeDataString(after)}"
                };
                pageEndpoint = builder.Uri;
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, pageEndpoint);
            if (!string.IsNullOrWhiteSpace(apiKey))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            // Model discovery is optional only for a previously verified custom loopback service.
            if (page == 0 && allowMissingList && chatEndpoint.IsLoopback &&
                response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed)
                return [];
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(
                    $"模型列表接口返回 HTTP {(int)response.StatusCode}；请检查 API 地址、密钥及服务商模型列表权限。",
                    null,
                    response.StatusCode);
            }

            byte[] payload;
            try { payload = await RuntimeDownloader.ReadBoundedAsync(response.Content, 1_048_576, cancellationToken); }
            catch (InvalidDataException) { throw new JsonException("模型列表响应超过 1 MiB 限制。"); }

            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("data", out var data) ||
                data.ValueKind != JsonValueKind.Array)
                throw new JsonException("模型列表响应格式不正确；需要包含 data 数组的 OpenAI 兼容响应。");

            var addedOnPage = 0;
            string? lastId = null;
            foreach (var item in data.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("id", out var id) ||
                    id.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(id.GetString()))
                    throw new JsonException("模型列表中包含无效的模型 ID。");

                lastId = id.GetString()!;
                if (!modelIds.Contains(lastId, StringComparer.Ordinal))
                {
                    modelIds.Add(lastId);
                    addedOnPage++;
                }

                if (modelIds.Count > 5000)
                    throw new JsonException("模型列表超过 5000 项安全上限。");
            }

            var hasMore = root.TryGetProperty("has_more", out var hasMoreElement) &&
                          hasMoreElement.ValueKind == JsonValueKind.True;
            if (!hasMore)
                break;
            if (string.IsNullOrWhiteSpace(lastId) || addedOnPage == 0)
                throw new JsonException("模型列表分页游标无效或未返回新模型。");
            if (page == 19)
                throw new JsonException("模型列表超过 20 页安全上限，未能完整获取。");

            after = root.TryGetProperty("last_id", out var lastIdElement) &&
                    lastIdElement.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(lastIdElement.GetString())
                ? lastIdElement.GetString()
                : lastId;
        }

        return modelIds.ToArray();
    }
}
