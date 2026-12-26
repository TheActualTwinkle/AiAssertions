using AiAssertions.Core.Abstractions;
using AiAssertions.Core.Clients;
using AiAssertions.Core.Models;

namespace AiAssertions.OpenAi;

/// <summary>
/// Provides access to OpenAI models.
/// </summary>
public sealed class OpenAiClient : IAiModelClient, IProviderConfiguration
{
    internal HttpClient Http { get; init; } = ProviderHttp.Shared;

    /// <inheritdoc />
    public required int ContextWindowTokens { get; init; }

    /// <inheritdoc />
    public int? MaxInputTokens { get; init; }

    /// <summary>
    /// Gets the base endpoint for the OpenAI API.
    /// </summary>
    public Uri Endpoint { get; init; } = new("https://api.openai.com/v1/");

    /// <summary>
    /// Gets the relative chat completions path.
    /// </summary>
    public string ChatCompletionsPath { get; init; } = "chat/completions";

    /// <summary>
    /// Gets the provider model ID sent directly in text and tool-calling requests.
    /// </summary>
    public required string Model { get; init; }

    /// <summary>
    /// Gets the API key used for bearer authentication.
    /// </summary>
    public required string ApiKey { get; init; }

    /// <summary>
    /// Gets the sampling temperature sent to the model.
    /// </summary>
    public double Temperature { get; init; }

    /// <summary>
    /// Gets the optional HTTP referer header value for compatible gateways.
    /// </summary>
    public string? HttpReferer { get; init; }

    /// <summary>
    /// Gets the optional title header value for compatible gateways.
    /// </summary>
    public string? Title { get; init; }

    /// <inheritdoc />
    public AiModelRequestMetadata RequestMetadata => new()
    {
        Provider = "OpenAI",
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
