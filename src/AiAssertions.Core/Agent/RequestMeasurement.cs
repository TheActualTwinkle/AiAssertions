using AiAssertions.Core.Models;

namespace AiAssertions.Core.Agent;

internal sealed record RequestMeasurement(
    IReadOnlyList<AiChatMessage> Messages,
    bool IncludesTools,
    AiRequestTokenCount Count,
    bool ProviderChecked,
    bool CountedByProvider);
