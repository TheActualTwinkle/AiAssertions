using AiAssertions.Core.Assertions;

namespace AiAssertions.Core.Agent;

internal sealed record CodebaseAssertionOptions
{
    public string? AdditionalInstructions { get; init; }

    public string? WorkingDirectory { get; init; }

    public string? CodebaseRoot { get; init; }

    public int MaxIterations { get; init; } = 300;

    public int MaxToolCallsPerIteration { get; init; } = 4;

    public int RecentToolCallTurns { get; init; } = 2;

    public int MaxCompactedToolResultChars { get; init; } = 3000;

    public int MaxCompactedStateChars { get; init; } = 16_000;

    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(2);

    public double MinimumPassedConfidence { get; init; }

    public double MinimumFailedConfidence { get; init; }

    public bool ExecutionTraceEnabled { get; init; }

    public IReadOnlyList<string> IncludedPaths { get; init; } = [];

    public Func<string, CancellationToken, bool>? SourceFilter { get; init; }

    internal string SystemPrompt { get; private init; } = DefaultSystemPrompt.Text;

    internal AgentResult? PrecomputedResult { get; init; }

    internal IReadOnlyList<AssertionContextVariant> ContextVariants { get; init; } = [];

    internal (string Root, string? DiscoveredRoot)? ResolvedRoot { get; init; }

    internal CodebaseAssertionOptions WithSystemPrompt(string prompt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);

        return this with { SystemPrompt = prompt };
    }
}
