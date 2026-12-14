namespace AiAssertions.Core.Models;

/// <summary>
/// Describes input tokens for one request, rather than cumulative usage.
/// </summary>
public sealed record AiRequestTokenCount
{
    /// <summary>
    /// Gets the number of input tokens, including tool definitions when present.
    /// </summary>
    public required long TotalTokens { get; init; }

    /// <summary>
    /// Gets whether the count is estimate. Defaults to true.
    /// </summary>
    public bool IsEstimate { get; init; } = true;
}
