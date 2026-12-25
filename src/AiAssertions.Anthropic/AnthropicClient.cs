using System.Text;
using System.Text.Json.Nodes;
using AiAssertions.Core.Abstractions;
using AiAssertions.Core.Clients;
using AiAssertions.Core.Models;

namespace AiAssertions.Anthropic;

/// <summary>
/// Provides access to Anthropic models.
/// </summary>
public sealed class AnthropicClient : IAiModelClient, IProviderConfiguration
{
    internal HttpClient Http { get; init; } = ProviderHttp.Shared;

    /// <inheritdoc />
    public required int ContextWindowTokens { get; init; }

    /// <inheritdoc />
    public int? MaxInputTokens { get; init; }

    /// <summary>
    /// Gets the base endpoint for the Anthropic API.
    /// </summary>
    public Uri Endpoint { get; init; } = new("https://api.anthropic.com/v1/");

    /// <summary>
    /// Gets the relative messages path.
    /// </summary>
    public string MessagesPath { get; init; } = "messages";

    /// <summary>
    /// Gets the provider model ID sent directly in text and tool-calling requests.
    /// </summary>
    public required string Model { get; init; }

    /// <summary>
    /// Gets the API key used for Anthropic authentication.
    /// </summary>
    public required string ApiKey { get; init; }

    /// <summary>
    /// Gets the Anthropic API version header value.
    /// </summary>
    public string ApiVersion { get; init; } = "2023-06-01";

    /// <summary>
    /// Gets the maximum number of output tokens.
    /// </summary>
    public int MaxTokens { get; init; } = 4096;

    /// <summary>
    /// Gets the sampling temperature sent to the model.
    /// </summary>
    public double Temperature { get; init; }

    /// <inheritdoc />
    public AiModelRequestMetadata RequestMetadata => new()
    {
        Provider = "Anthropic",
        RequestedModel = Model,
        Temperature = Temperature
    };

    void IProviderConfiguration.Validate()
    {
        ProviderHttp.Validate(Model, ApiKey, Endpoint, MessagesPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(ApiVersion);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxTokens);
    }

    private void ConfigureHeaders(HttpRequestMessage request)
    {
        request.Headers.Add("x-api-key", ApiKey);
        request.Headers.Add("anthropic-version", ApiVersion);
    }

    /// <inheritdoc />
    public Task<AiRequestTokenCount?> CountTokensAsync(
        AiModelRequest request,
        CancellationToken cancellationToken = default)
    {
        var messages = new Uri(Endpoint, MessagesPath);
        var counter = new UriBuilder(messages) { Path = messages.AbsolutePath.TrimEnd('/') + "/count_tokens" };

        var body = CreateRequestBody(request);
        body.Remove("max_tokens");
        body.Remove("temperature");

        return ProviderHttp.CountAsync(
            Http,
            counter.Uri,
            body,
            ConfigureHeaders,
            "input_tokens",
            isEstimate: true,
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
                new Uri(Endpoint, MessagesPath),
                CreateRequestBody(request),
                ConfigureHeaders,
                cancellationToken)
            .ConfigureAwait(false);

        var calls = ExtractToolCalls(json);

        return new AiModelResponse
        {
            Content = calls.Count == 0 ? ExtractText(json) : null,
            ToolCalls = calls,
            Metadata = CreateResponseMetadata(json)
        };
    }

    private AiModelResponseMetadata CreateResponseMetadata(JsonNode json)
    {
        var requestMetadata = RequestMetadata;
        var usage = json["usage"];
        var cacheCreationTokens = GetTokenCount(usage?["cache_creation_input_tokens"]);
        var cacheReadTokens = GetTokenCount(usage?["cache_read_input_tokens"]);

        var promptTokens = SumTokenCounts(
            GetTokenCount(usage?["input_tokens"]),
            cacheCreationTokens,
            cacheReadTokens);

        var completionTokens = GetTokenCount(usage?["output_tokens"]);

        return new AiModelResponseMetadata
        {
            Provider = requestMetadata.Provider,
            RequestedModel = requestMetadata.RequestedModel,
            ResponseModel = json["model"]?.GetValue<string>(),
            Temperature = requestMetadata.Temperature,
            FinishReason = json["stop_reason"]?.GetValue<string>(),
            Usage = usage is null ?
                null :
                new AiTokenUsage
                {
                    PromptTokens = promptTokens,
                    CompletionTokens = completionTokens,
                    TotalTokens = SumTokenCounts(promptTokens, completionTokens),
                    CachedTokens = cacheReadTokens
                }
        };
    }

    private static long? GetTokenCount(JsonNode? value) =>
        value?.GetValue<long>();

    private static long? SumTokenCounts(params long?[] values) =>
        values.Any(value => value.HasValue) ?
            values.Sum(value => value.GetValueOrDefault()) :
            null;

    private JsonObject CreateRequestBody(AiModelRequest request)
    {
        var messages = request.Messages;
        var tools = request.Tools.Count == 0 ? null : CreateTools(request.Tools);

        var body = new JsonObject
        {
            ["model"] = Model,
            ["max_tokens"] = MaxTokens,
            ["temperature"] = Temperature,
            ["messages"] = CreateMessages(messages)
        };

        var system = CreateSystem(messages);

        if (!string.IsNullOrWhiteSpace(system))
            body["system"] = system;

        if (tools is not null)
        {
            body["tools"] = tools;

            body["tool_choice"] = new JsonObject
            {
                ["type"] = "auto"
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

    private static JsonArray CreateMessages(IReadOnlyList<AiChatMessage> messages)
    {
        var array = new JsonArray();

        for (var index = 0; index < messages.Count; index++)
        {
            var message = messages[index];

            if (message.Role.Equals("system", StringComparison.Ordinal))
                continue;

            if (message.Role.Equals("tool", StringComparison.Ordinal))
            {
                var toolResults = new JsonArray();

                while (index < messages.Count && messages[index].Role.Equals("tool", StringComparison.Ordinal))
                {
                    toolResults.Add(new JsonObject
                    {
                        ["type"] = "tool_result",
                        ["tool_use_id"] = messages[index].ToolCallId,
                        ["content"] = messages[index].Content
                    });

                    index++;
                }

                index--;

                array.Add(new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = toolResults
                });

                continue;
            }

            array.Add(new JsonObject
            {
                ["role"] = message.Role.Equals("assistant", StringComparison.Ordinal) ? "assistant" : "user",
                ["content"] = CreateContent(message)
            });
        }

        return array;
    }

    private static JsonNode CreateContent(AiChatMessage message)
    {
        if (message.ToolCalls is not { Count: > 0 })
            return JsonValue.Create(message.Content);

        var content = new JsonArray();

        if (!string.IsNullOrWhiteSpace(message.Content))
            content.Add(new JsonObject
            {
                ["type"] = "text",
                ["text"] = message.Content
            });

        foreach (var call in message.ToolCalls)
            content.Add(new JsonObject
            {
                ["type"] = "tool_use",
                ["id"] = call.Id,
                ["name"] = call.Name,
                ["input"] = JsonNode.Parse(call.ArgumentsJson) ?? new JsonObject()
            });

        return content;
    }

    private static JsonArray CreateTools(IReadOnlyList<AiToolDefinition> tools)
    {
        var array = new JsonArray();

        foreach (var tool in tools)
            array.Add(new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["input_schema"] = JsonNode.Parse(tool.ParametersJsonSchema)
            });

        return array;
    }

    private static string ExtractText(JsonNode json)
    {
        var builder = new StringBuilder();

        if (json["content"] is not JsonArray content)
            return string.Empty;

        foreach (var block in content)
            if (block?["type"]?.GetValue<string>() == "text")
                builder.Append(block["text"]?.GetValue<string>());

        return builder.ToString();
    }

    private static IReadOnlyList<AiToolCall> ExtractToolCalls(JsonNode json)
    {
        var calls = new List<AiToolCall>();

        if (json["content"] is not JsonArray content)
            return calls;

        foreach (var block in content)
        {
            if (block?["type"]?.GetValue<string>() != "tool_use")
                continue;

            var id = block["id"]?.GetValue<string>() ?? Guid.NewGuid().ToString("N");
            var name = block["name"]?.GetValue<string>();
            var input = block["input"]?.ToJsonString() ?? "{}";

            if (!string.IsNullOrWhiteSpace(name))
                calls.Add(new AiToolCall
                {
                    Id = id,
                    Name = name,
                    ArgumentsJson = input
                });
        }

        return calls;
    }
}
