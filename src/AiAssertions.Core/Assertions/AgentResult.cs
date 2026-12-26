using System.Text.Json.Serialization;

namespace AiAssertions.Core.Assertions;

internal sealed record AgentResult
{
    [JsonPropertyName("passed")]
    public bool Passed { get; init; }

    [JsonPropertyName("confidence")]
    public double Confidence { get; init; }

    [JsonPropertyName("reason")]
    public string Reason { get; init; } = string.Empty;

    [JsonPropertyName("evidence")]
    public IReadOnlyList<AgentEvidence> Evidence { get; init; } = [];

    [JsonPropertyName("missing_evidence")]
    public IReadOnlyList<AgentMissingEvidence> MissingEvidence { get; init; } = [];

    [JsonPropertyName("is_conclusive")]
    public bool IsConclusive { get; init; } = true;

    [JsonIgnore]
    internal AgentExecutionTrace? ExecutionTrace { get; init; }

    [JsonIgnore]
    internal string? ParsingError { get; init; }
}
