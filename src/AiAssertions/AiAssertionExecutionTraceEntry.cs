using System.Text.Json.Serialization;

namespace AiAssertions;

/// <summary>
/// Represents one chronologically ordered execution-trace entry.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(AiAssertionModelExchangeTraceEntry), "modelExchange")]
[JsonDerivedType(typeof(AiAssertionCompactionModelExchangeTraceEntry), "conversationCompactionModelExchange")]
[JsonDerivedType(typeof(AiAssertionConversationCompactionTraceEntry), "conversationCompaction")]
[JsonDerivedType(typeof(AiAssertionToolExecutionTraceEntry), "toolExecution")]
[JsonDerivedType(typeof(AiAssertionModelVerdictReceivedTraceEntry), "modelVerdictReceived")]
[JsonDerivedType(typeof(AiAssertionFinalVerdictTraceEntry), "finalVerdict")]
public abstract record AiAssertionExecutionTraceEntry
{
    /// <summary>
    /// Gets the one-based chronological position of the entry in the trace.
    /// </summary>
    public required int Sequence { get; init; }

    /// <summary>
    /// Gets the UTC time at which the operation started.
    /// </summary>
    public required DateTimeOffset StartedAtUtc { get; init; }

    /// <summary>
    /// Gets the elapsed duration of the operation.
    /// </summary>
    public required TimeSpan Duration { get; init; }
}
