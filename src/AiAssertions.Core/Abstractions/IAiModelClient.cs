using AiAssertions.Core.Models;

namespace AiAssertions.Core.Abstractions;

/// <summary>
/// Represents a provider-neutral client capable of producing text responses from chat messages.
/// </summary>
public interface IAiModelClient
{
    /// <summary>
    /// Gets model configuration metadata that can be recorded before a request is sent.
    /// </summary>
    /// <remarks>
    /// Custom clients may leave this property unimplemented when request metadata is unavailable.
    /// </remarks>
    AiModelRequestMetadata? RequestMetadata => null;

    /// <summary>
    /// Gets the limits advertised for the configured model, or null when unavailable.
    /// </summary>
    /// <param name="cancellationToken">A token used to cancel discovery.</param>
    /// <returns>The model's advertised token limits.</returns>
    Task<AiModelContextLimits?> GetContextLimitsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<AiModelContextLimits?>(null);

    /// <summary>
    /// Counts a text request's input tokens, or returns null when unsupported.
    /// </summary>
    /// <param name="request">The request to count.</param>
    /// <param name="cancellationToken">A token used to cancel counting.</param>
    /// <returns>The input token count and its accuracy.</returns>
    Task<AiRequestTokenCount?> CountTokensAsync(AiTextRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult<AiRequestTokenCount?>(null);

    /// <summary>
    /// Sends a text request to the model and returns the generated response.
    /// </summary>
    /// <param name="request">The text request to send.</param>
    /// <param name="cancellationToken">A token used to cancel the request.</param>
    /// <returns>The model text response.</returns>
    Task<AiTextResponse> GetResponseAsync(AiTextRequest request, CancellationToken cancellationToken = default);
}
