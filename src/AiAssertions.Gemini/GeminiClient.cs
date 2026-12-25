using System.Text;
using System.Text.Json.Nodes;
using AiAssertions.Core.Abstractions;
using AiAssertions.Core.Clients;
using AiAssertions.Core.Models;

namespace AiAssertions.Gemini;

/// <summary>
/// Provides access to Google Gemini models.
/// </summary>
public sealed class GeminiClient : IAiModelClient, IProviderConfiguration
{
    internal HttpClient Http { get; init; } = ProviderHttp.Shared;

    /// <inheritdoc />
    public required int ContextWindowTokens { get; init; }

    /// <inheritdoc />
    public int? MaxInputTokens { get; init; }

    /// <summary>
    /// Gets the base endpoint for the Gemini API.
    /// </summary>
    public Uri Endpoint { get; init; } = new("https://generativelanguage.googleapis.com/v1beta/");

    /// <summary>
    /// Gets the provider model ID sent directly in text and tool-calling requests.
    /// </summary>
    public required string Model { get; init; }

    /// <summary>
    /// Gets the API key used for Gemini authentication.
    /// </summary>
    public required string ApiKey { get; init; }

    /// <summary>
    /// Gets the sampling temperature sent to the model.
    /// </summary>
    public double Temperature { get; init; }

    /// <inheritdoc />
    public AiModelRequestMetadata RequestMetadata => new()
    {
        Provider = "Google Gemini",
        RequestedModel = Model,
        Temperature = Temperature
    };

    void IProviderConfiguration.Validate() =>
        ProviderHttp.Validate(Model, ApiKey, Endpoint);

    private void ConfigureHeaders(HttpRequestMessage request) =>
        request.Headers.Add("x-goog-api-key", ApiKey);

    private Uri ModelEndpoint(string operation) =>
        new(Endpoint, $"models/{Uri.EscapeDataString(Model)}:{operation}");

    /// <inheritdoc />
    public Task<AiRequestTokenCount?> CountTokensAsync(
        AiModelRequest request,
        CancellationToken cancellationToken = default)
    {
        var generation = CreateRequestBody(request);
        generation["model"] = $"models/{Model}";

        var body = new JsonObject { ["generateContentRequest"] = generation };

        return ProviderHttp.CountAsync(
            Http,
            ModelEndpoint("countTokens"),
            body,
            ConfigureHeaders,
            "totalTokens",
            isEstimate: false,
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<AiModelResponse> GetResponseAsync(
        AiModelRequest request,
        CancellationToken cancellationToken = default)
    {
        var json = await ProviderHttp
            .SendAsync(
                Http,
                ModelEndpoint("generateContent"),
                CreateRequestBody(request),
                ConfigureHeaders,
                cancellationToken)
            .ConfigureAwait(false);

        var calls = ExtractToolCalls(json);

        ModelContinuation? continuation = null;

        if (calls.Count > 0 && json["candidates"]?[0]?["content"]?["parts"] is JsonArray parts)
            continuation = new ModelContinuation { GeminiPartsJson = parts.ToJsonString() };

        return new AiModelResponse
        {
            Content = calls.Count == 0 ? ExtractText(json) : null,
            ToolCalls = calls,
            Continuation = continuation,
            Metadata = CreateResponseMetadata(json)
        };
    }

    private AiModelResponseMetadata CreateResponseMetadata(JsonNode json)
    {
        var requestMetadata = RequestMetadata;
        var usage = json["usageMetadata"];

        return new AiModelResponseMetadata
        {
            Provider = requestMetadata.Provider,
            RequestedModel = requestMetadata.RequestedModel,
            ResponseModel = json["modelVersion"]?.GetValue<string>(),
            Temperature = requestMetadata.Temperature,
            FinishReason = json["candidates"]?[0]?["finishReason"]?.GetValue<string>(),
            Usage = usage is null ?
                null :
                new AiTokenUsage
                {
                    PromptTokens = GetTokenCount(usage["promptTokenCount"]),
                    CompletionTokens = GetTokenCount(usage["candidatesTokenCount"]),
                    TotalTokens = GetTokenCount(usage["totalTokenCount"]),
                    CachedTokens = GetTokenCount(usage["cachedContentTokenCount"]),
                    ReasoningTokens = GetTokenCount(usage["thoughtsTokenCount"])
                }
        };
    }

    private static long? GetTokenCount(JsonNode? value) =>
        value?.GetValue<long>();

    private JsonObject CreateRequestBody(AiModelRequest request)
    {
        var messages = request.Messages;
        var tools = request.Tools.Count == 0 ? null : CreateTools(request.Tools);

        var body = new JsonObject
        {
            ["contents"] = CreateContents(messages),
            ["generationConfig"] = new JsonObject
            {
                ["temperature"] = Temperature
            }
        };

        var system = CreateSystem(messages);

        if (!string.IsNullOrWhiteSpace(system))
            body["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["text"] = system
                    }
                }
            };

        if (tools is not null)
        {
            body["tools"] = tools;

            body["toolConfig"] = new JsonObject
            {
                ["functionCallingConfig"] = new JsonObject
                {
                    ["mode"] = "AUTO"
                }
            };
        }

        return body;
    }

    private static string CreateSystem(IReadOnlyList<AiChatMessage> messages) =>
        string.Join(
            Environment.NewLine,
            messages
                .Where(message => message.Role.Equals("system", StringComparison.Ordinal))
                .Select(message => message.Content)
                .Where(content => !string.IsNullOrWhiteSpace(content)));

    private static JsonArray CreateContents(IReadOnlyList<AiChatMessage> messages)
    {
        var array = new JsonArray();

        for (var index = 0; index < messages.Count; index++)
        {
            var message = messages[index];

            if (message.Role.Equals("system", StringComparison.Ordinal))
                continue;

            if (message.Role.Equals("tool", StringComparison.Ordinal))
            {
                var parts = new JsonArray();

                while (index < messages.Count && messages[index].Role.Equals("tool", StringComparison.Ordinal))
                {
                    parts.Add(new JsonObject
                    {
                        ["functionResponse"] = new JsonObject
                        {
                            ["name"] = messages[index].Name,
                            ["response"] = CreateFunctionResponse(messages[index].Content)
                        }
                    });

                    index++;
                }

                index--;

                array.Add(new JsonObject
                {
                    ["role"] = "user",
                    ["parts"] = parts
                });

                continue;
            }

            array.Add(new JsonObject
            {
                ["role"] = message.Role.Equals("assistant", StringComparison.Ordinal) ? "model" : "user",
                ["parts"] = CreateParts(message)
            });
        }

        return array;
    }

    private static JsonArray CreateParts(AiChatMessage message)
    {
        if (message.Continuation?.GeminiPartsJson is { } original)
            return JsonNode.Parse(original)!.AsArray();

        var parts = new JsonArray();

        if (!string.IsNullOrWhiteSpace(message.Content))
            parts.Add(new JsonObject
            {
                ["text"] = message.Content
            });

        if (message.ToolCalls is { Count: > 0 })
            foreach (var call in message.ToolCalls)
                parts.Add(new JsonObject
                {
                    ["functionCall"] = new JsonObject
                    {
                        ["name"] = call.Name,
                        ["args"] = JsonNode.Parse(call.ArgumentsJson) ?? new JsonObject()
                    }
                });

        if (parts.Count == 0)
            parts.Add(new JsonObject
            {
                ["text"] = string.Empty
            });

        return parts;
    }

    private static JsonObject CreateFunctionResponse(string content)
    {
        try
        {
            if (JsonNode.Parse(content) is JsonObject parsed)
                return parsed;
        }
        catch
        {
            // Tool output is best-effort JSON for Gemini function responses.
        }

        return new JsonObject
        {
            ["content"] = content
        };
    }

    private static JsonArray CreateTools(IReadOnlyList<AiToolDefinition> tools)
    {
        var declarations = new JsonArray();

        foreach (var tool in tools)
            declarations.Add(new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["parameters"] = JsonNode.Parse(tool.ParametersJsonSchema)
            });

        return
        [
            new JsonObject
            {
                ["functionDeclarations"] = declarations
            }
        ];
    }

    private static string ExtractText(JsonNode json)
    {
        var builder = new StringBuilder();
        var parts = json["candidates"]?[0]?["content"]?["parts"] as JsonArray;

        if (parts is null)
            return string.Empty;

        foreach (var part in parts)
            if (part?["thought"]?.GetValue<bool>() != true)
                builder.Append(part?["text"]?.GetValue<string>());

        return builder.ToString();
    }

    private static IReadOnlyList<AiToolCall> ExtractToolCalls(JsonNode json)
    {
        var calls = new List<AiToolCall>();
        var parts = json["candidates"]?[0]?["content"]?["parts"] as JsonArray;

        if (parts is null)
            return calls;

        foreach (var part in parts)
        {
            var call = part?["functionCall"];
            var name = call?["name"]?.GetValue<string>();

            if (!string.IsNullOrWhiteSpace(name))
                calls.Add(new AiToolCall
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Name = name,
                    ArgumentsJson = call?["args"]?.ToJsonString() ?? "{}"
                });
        }

        return calls;
    }
}
