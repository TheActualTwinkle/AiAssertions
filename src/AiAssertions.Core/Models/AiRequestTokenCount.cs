namespace AiAssertions.Core.Models;

/// <summary>
/// Describes input tokens for a single request.
/// </summary>
public sealed record AiRequestTokenCount
{
    /// <summary>
    /// Gets the number of input tokens, including tool definitions when present.
    /// </summary>
    public required long TotalTokens { get; init; }

    /// <summary>
    /// Gets whether the count is an estimate. Defaults to true.
    /// </summary>
    public bool IsEstimate { get; init; } = true;
}
