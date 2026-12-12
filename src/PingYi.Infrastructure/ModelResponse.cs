using System.Text.Json;

namespace PingYi.Infrastructure;

internal static class ModelResponse
{
    public static bool ReachedOutputLimit(JsonElement root, bool responses)
    {
        if (responses)
            return root.TryGetProperty("incomplete_details", out var details) &&
                details.ValueKind == JsonValueKind.Object &&
                details.TryGetProperty("reason", out var reason) &&
                reason.ValueKind == JsonValueKind.String && reason.GetString() == "max_output_tokens";

        return root.GetProperty("choices")[0].TryGetProperty("finish_reason", out var finish) &&
            finish.ValueKind == JsonValueKind.String && finish.GetString() == "length";
    }
}
