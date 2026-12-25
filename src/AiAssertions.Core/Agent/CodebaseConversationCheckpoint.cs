using AiAssertions.Core.Models;

namespace AiAssertions.Core.Agent;

internal sealed class CodebaseConversationCheckpoint
{
    internal int CompactedThroughMessageIndex { get; set; } = 2;

    internal string SemanticSummary { get; set; } = string.Empty;

    internal int Revision { get; set; }

    internal List<CompactedToolCoverage> Coverage { get; private set; } = [];

    internal Dictionary<string, int> CoverageIndexes { get; private set; } = new(StringComparer.Ordinal);

    internal AiChatMessage? RetainedMessage { get; private set; }

    internal CodebaseConversationCheckpoint CreateCandidate(int throughIndex) =>
        new()
        {
            Revision = Revision + 1,
            CompactedThroughMessageIndex = throughIndex,
            SemanticSummary = SemanticSummary,
            Coverage = Coverage.Select(item => item with { }).ToList(),
            CoverageIndexes = new Dictionary<string, int>(CoverageIndexes, StringComparer.Ordinal)
        };

    internal void Accept(CodebaseConversationCheckpoint candidate, AiChatMessage retainedMessage)
    {
        Revision = candidate.Revision;
        CompactedThroughMessageIndex = candidate.CompactedThroughMessageIndex;
        SemanticSummary = candidate.SemanticSummary;
        Coverage = candidate.Coverage;
        CoverageIndexes = candidate.CoverageIndexes;
        RetainedMessage = retainedMessage;
    }

    internal void UpdateHistory(List<AiChatMessage> messages, IReadOnlyList<AiChatMessage> accepted)
    {
        // The checkpoint is stored separately. Keep the exact tool turns the model saw.
        messages.RemoveRange(2, messages.Count - 2);
        messages.AddRange(accepted.Skip(3));
        CompactedThroughMessageIndex = 2;
    }
}
