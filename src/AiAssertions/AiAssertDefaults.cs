using AiAssertions.Core.Models;
using AiAssertions.Core.Tools.Abstractions;

namespace AiAssertions;

internal sealed record AiAssertDefaults
{
    internal IReadOnlyList<IAiTool> AdditionalTools { get; init; } = [];

    internal TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(2);

    internal int MaxToolIterations { get; init; } = 300;

    internal int? MaxToolCallsPerResponse { get; init; }

    internal string? SystemPrompt { get; init; }

    internal string? AdditionalSystemPrompt { get; init; }

    internal int? MaxRequestTokens { get; init; }

    internal Func<IReadOnlyList<AiChatMessage>, int>? RequestTokenEstimator { get; init; }

    internal bool ConversationCompactionEnabled { get; init; } = true;

    internal int RecentToolCallTurns { get; init; } = 2;

    internal int MaxCompactedToolResultChars { get; init; } = 3000;

    internal int MaxCompactedStateChars { get; init; } = 16_000;

    internal double MinimumTrueConfidence { get; init; }

    internal double MinimumFalseConfidence { get; init; }

    internal bool ExecutionTraceEnabled { get; init; }
}
