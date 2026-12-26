namespace AiAssertions.Core.Models;

/// <summary>
/// Represents a text or tool-aware request sent to an AI model.
/// </summary>
public sealed record AiModelRequest
{
    /// <summary>
    /// Gets the chat messages included in the request.
    /// </summary>
    public required IReadOnlyList<AiChatMessage> Messages { get; init; }

    /// <summary>
    /// Gets the tools available to the model. Empty for text-only requests.
    /// </summary>
    public IReadOnlyList<AiToolDefinition> Tools { get; init; } = [];
}
