namespace AiAssertions.Core.Models;

/// <summary>
/// Describes advertised token limits; null values mean unknown, not unlimited.
/// </summary>
public sealed record AiModelContextLimits
{
    /// <summary>
    /// Gets the maximum input tokens accepted by the model.
    /// </summary>
    public long? MaxInputTokens { get; init; }

    /// <summary>
    /// Gets the maximum output tokens supported by the model.
    /// </summary>
    public long? MaxOutputTokens { get; init; }

    /// <summary>
    /// Gets the shared input and output context window, when advertised separately.
    /// </summary>
    public long? ContextWindowTokens { get; init; }
}
