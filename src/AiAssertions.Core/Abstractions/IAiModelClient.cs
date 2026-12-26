using AiAssertions.Core.Models;

namespace AiAssertions.Core.Abstractions;

/// <summary>
/// Provides text and tool-aware generation for one configured model.
/// </summary>
public interface IAiModelClient
{
    /// <summary>
    /// Gets the combined input and output token window.
    /// </summary>
    int ContextWindowTokens { get; }

    /// <summary>
    /// Gets the optional per-request input cap.
    /// </summary>
    int? MaxInputTokens => null;

    /// <summary>
    /// Gets model configuration for execution traces.
    /// </summary>
    AiModelRequestMetadata? RequestMetadata => null;

    /// <summary>
    /// Generates a response. An empty tool list requests plain text.
    /// </summary>
    /// <exception cref="ContextWindowExceededException">The provider rejected the request due to context size.</exception>
    Task<AiModelResponse> GetResponseAsync(
        AiModelRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts input tokens including tools, or returns null when unavailable.
    /// </summary>
    Task<AiRequestTokenCount?> CountTokensAsync(
        AiModelRequest request,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<AiRequestTokenCount?>(null);
}
