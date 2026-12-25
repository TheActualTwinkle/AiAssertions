namespace AiAssertions.Core.Models;

// Transport data belongs to one assistant turn and stays out of serialized traces.
internal sealed record ModelContinuation
{
    internal string? ReasoningContent { get; init; }

    internal string? GeminiPartsJson { get; init; }
}
