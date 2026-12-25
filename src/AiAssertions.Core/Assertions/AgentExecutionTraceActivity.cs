namespace AiAssertions.Core.Assertions;

internal readonly record struct AgentExecutionTraceActivity(
    int Sequence,
    DateTimeOffset StartedAtUtc,
    long StartedTimestamp);
