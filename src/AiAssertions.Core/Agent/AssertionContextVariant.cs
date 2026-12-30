namespace AiAssertions.Core.Agent;

/// <summary>
/// One representation of additional evidence. The individual limit applies only to the content.
/// The request budget includes the header, instructions, requirement and tools as well.
/// </summary>
internal sealed record AssertionContextVariant(string Content, int MaxTokens)
{
    internal string Header { get; init; } = string.Empty;

    internal int EstimatedTokens { get; } = RequestTokenEstimator.EstimateText(Content);
}
