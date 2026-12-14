using AiAssertions.Core.Models;

namespace AiAssertions.Core.Abstractions;

/// <summary>
/// Represents a model client that supports native tool or function calling.
/// </summary>
public interface IToolCallingClient : IAiModelClient
{
    /// <summary>
    /// Counts input tokens including tool definitions, or returns null when unsupported.
    /// </summary>
    /// <param name="request">The complete tool-aware request to count.</param>
    /// <param name="cancellationToken">A token used to cancel counting.</param>
    /// <returns>The input token count and its accuracy.</returns>
    Task<AiRequestTokenCount?> CountTokensAsync(AiToolRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult<AiRequestTokenCount?>(null);

    /// <summary>
    /// Sends a tool-aware request to the model and returns either tool calls or final content.
    /// </summary>
    /// <param name="request">The tool-aware request to send.</param>
    /// <param name="cancellationToken">A token used to cancel the request.</param>
    /// <returns>The model response containing tool calls or final content.</returns>
    Task<AiToolResponse> GetToolResponseAsync(AiToolRequest request, CancellationToken cancellationToken = default);
}
