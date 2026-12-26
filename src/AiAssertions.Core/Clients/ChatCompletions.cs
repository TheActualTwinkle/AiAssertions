using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using AiAssertions.Core.Models;

namespace AiAssertions.Core.Clients;

internal sealed class ChatCompletions(
    HttpClient http,
    Uri uri,
    AiModelRequestMetadata metadata,
    string apiKey,
    string? referer = null,
    string? title = null)
{
    private void ConfigureHeaders(HttpRequestMessage request)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        if (!string.IsNullOrWhiteSpace(referer))
            request.Headers.Add("HTTP-Referer", referer);

        if (!string.IsNullOrWhiteSpace(title))
            request.Headers.Add("X-Title", title);
    }

    internal async Task<AiModelResponse> SendAsync(AiModelRequest request, CancellationToken cancellationToken)
    {
        var tools = new JsonArray();

        foreach (var tool in request.Tools)
            tools.Add(new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["parameters"] = JsonNode.Parse(tool.ParametersJsonSchema)
                }
            });

        var body = new JsonObject
        {
            ["model"] = metadata.RequestedModel,
            ["temperature"] = metadata.Temperature,
            ["messages"] = CreateMessages(request.Messages),
            ["stream"] = false
        };

        if (tools.Count > 0)
        {
            body["tools"] = tools;
            body["tool_choice"] = "auto";
        }

        var json = await ProviderHttp
            .SendAsync(http, uri, body, ConfigureHeaders, cancellationToken)
            .ConfigureAwait(false);

        var message = json["choices"]?[0]?["message"];
        var content = message?["content"]?.GetValue<string>();
        var calls = new List<AiToolCall>();

        if (message?["tool_calls"] is JsonArray toolCalls)
            foreach (var call in toolCalls)
            {
                var id = call?["id"]?.GetValue<string>() ?? Guid.NewGuid().ToString("N");
                var function = call?["function"];
                var name = function?["name"]?.GetValue<string>();
                var arguments = function?["arguments"]?.GetValue<string>() ?? "{}";

                if (!string.IsNullOrWhiteSpace(name))
                    calls.Add(new AiToolCall
                    {
                        Id = id,
                        Name = name,
                        ArgumentsJson = arguments
                    });
            }

        ModelContinuation? continuation = null;

        if (metadata.Provider == "DeepSeek" && calls.Count > 0 &&
            message?["reasoning_content"]?.GetValue<string>() is { } reasoning)
            continuation = new ModelContinuation { ReasoningContent = reasoning };

        return new AiModelResponse
        {
            Content = content,
            ToolCalls = calls,
            Continuation = continuation,
            Metadata = CreateResponseMetadata(json)
        };
    }

    private AiModelResponseMetadata CreateResponseMetadata(JsonNode json)
    {
        var usage = json["usage"];

        return new AiModelResponseMetadata
        {
            Provider = metadata.Provider,
            RequestedModel = metadata.RequestedModel,
            ResponseModel = json["model"]?.GetValue<string>(),
            Temperature = metadata.Temperature,
            FinishReason = json["choices"]?[0]?["finish_reason"]?.GetValue<string>(),
            Usage = usage is null ?
                null :
                new AiTokenUsage
                {
                    PromptTokens = GetTokenCount(usage["prompt_tokens"]),
                    CompletionTokens = GetTokenCount(usage["completion_tokens"]),
                    TotalTokens = GetTokenCount(usage["total_tokens"]),
                    CachedTokens = GetTokenCount(usage["prompt_cache_hit_tokens"])
                        ?? GetTokenCount(usage["prompt_tokens_details"]?["cached_tokens"]),
                    ReasoningTokens = GetTokenCount(usage["completion_tokens_details"]?["reasoning_tokens"])
                }
        };
    }

    private static long? GetTokenCount(JsonNode? value) =>
        value?.GetValue<long>();

    private JsonArray CreateMessages(IReadOnlyList<AiChatMessage> messages)
    {
        var array = new JsonArray();

        foreach (var message in messages)
        {
            var item = new JsonObject
            {
                ["role"] = message.Role
            };

            if (message.Role == "assistant" &&
                message.ToolCalls is { Count: > 0 } &&
                string.IsNullOrEmpty(message.Content))
                item["content"] = null;
            else
                item["content"] = message.Content;

            if (!string.IsNullOrWhiteSpace(message.Name) && message.Role != "tool")
                item["name"] = message.Name;

            if (!string.IsNullOrWhiteSpace(message.ToolCallId))
                item["tool_call_id"] = message.ToolCallId;

            if (message.ToolCalls is { Count: > 0 })
            {
                if (metadata.Provider == "DeepSeek" && message.Continuation?.ReasoningContent is { } reasoning)
                    item["reasoning_content"] = reasoning;

                var calls = new JsonArray();

                foreach (var call in message.ToolCalls)
                    calls.Add(new JsonObject
                    {
                        ["id"] = call.Id,
                        ["type"] = "function",
                        ["function"] = new JsonObject
                        {
                            ["name"] = call.Name,
                            ["arguments"] = call.ArgumentsJson
                        }
                    });

                item["tool_calls"] = calls;
            }

            array.Add(item);
        }

        return array;
    }
}
