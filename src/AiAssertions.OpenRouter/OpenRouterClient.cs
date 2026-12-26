using AiAssertions.Core.Abstractions;
using AiAssertions.Core.Clients;
using AiAssertions.Core.Models;

namespace AiAssertions.OpenRouter;

/// <summary>
/// Provides access to OpenRouter models.
/// </summary>
public sealed class OpenRouterClient : IAiModelClient, IProviderConfiguration
{
    internal HttpClient Http { get; init; } = ProviderHttp.Shared;

    /// <inheritdoc />
    public required int ContextWindowTokens { get; init; }

    /// <inheritdoc />
    public int? MaxInputTokens { get; init; }

    /// <summary>
    /// Gets the API key used for bearer authentication.
    /// </summary>
    public required string ApiKey { get; init; }

    /// <summary>
    /// Gets the routed model ID sent directly in text and tool-calling requests.
    /// </summary>
    public required string Model { get; init; }

    /// <summary>
    /// Gets the optional HTTP-Referer header value sent to OpenRouter.
    /// </summary>
    public string? HttpReferer { get; init; } = "https://github.com/aiassert/aiassertions";

    /// <summary>
    /// Gets the optional X-Title header value sent to OpenRouter.
    /// </summary>
    public string? Title { get; init; } = "AiAssertions Sample";

    /// <summary>
    /// Gets the sampling temperature sent to the routed model.
    /// </summary>
    public double Temperature { get; init; }

    /// <summary>
    /// Gets the base API endpoint.
    /// </summary>
    public Uri Endpoint { get; init; } = new("https://openrouter.ai/api/v1/");

    /// <summary>
    /// Gets the chat completions path.
    /// </summary>
    public string ChatCompletionsPath { get; init; } = "chat/completions";

    /// <inheritdoc />
    public AiModelRequestMetadata RequestMetadata => new()
    {
        Provider = "OpenRouter",
        RequestedModel = Model,
        Temperature = Temperature
    };

    void IProviderConfiguration.Validate() =>
        ProviderHttp.Validate(Model, ApiKey, Endpoint, ChatCompletionsPath);

    /// <inheritdoc />
    public Task<AiModelResponse> GetResponseAsync(
        AiModelRequest request,
        CancellationToken cancellationToken = default)
    {
        var client = new ChatCompletions(
            Http,
            new Uri(Endpoint, ChatCompletionsPath),
            RequestMetadata,
            ApiKey,
            HttpReferer,
            Title);

        return client.SendAsync(request, cancellationToken);
    }
}
