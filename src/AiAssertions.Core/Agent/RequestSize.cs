using AiAssertions.Core.Models;

namespace AiAssertions.Core.Agent;

internal readonly record struct RequestSize(AiRequestTokenCount Count, long LocalTokens, bool CountedByProvider)
{
    internal bool IsSmallerThan(RequestSize previous) =>
        CountedByProvider && previous.CountedByProvider ?
            Count.TotalTokens < previous.Count.TotalTokens :
            LocalTokens < previous.LocalTokens;
}
