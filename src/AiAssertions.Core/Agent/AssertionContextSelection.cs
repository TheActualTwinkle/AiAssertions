using AiAssertions.Core.Models;

namespace AiAssertions.Core.Agent;

/// <summary>
/// Tracks which representation is in use for one assertion. A retry can only move forward.
/// </summary>
internal sealed class AssertionContextSelection(IReadOnlyList<AssertionContextVariant> variants, string userMessage)
{
    private int _selected;

    internal async Task<string?> PrepareAsync(
        List<AiChatMessage> messages,
        CodebaseContextBudget budget,
        CancellationToken cancellationToken)
    {
        var error = "No context variant fits the input budget.";

        for (var index = 0; index < variants.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var variant = variants[index];

            if (variant.EstimatedTokens > variant.MaxTokens)
            {
                error = $"Additional context needs {variant.EstimatedTokens} estimated tokens, exceeding its limit of {variant.MaxTokens}.";
                continue;
            }

            var candidate = messages.ToArray();
            candidate[1] = CreateMessage(variant);
            var count = await budget.CountAsync(candidate, true, cancellationToken).ConfigureAwait(false);

            if (budget.BlocksGeneration(count))
            {
                error = $"Request needs {count.TotalTokens} tokens, exceeding the input limit of {budget.MaxInputTokens}.";
                continue;
            }

            _selected = index;
            messages[1] = candidate[1];

            return null;
        }

        return error;
    }

    internal async Task<IReadOnlyList<AiChatMessage>?> TryReduceAsync(
        IReadOnlyList<AiChatMessage> messages,
        CodebaseContextBudget budget,
        CancellationToken cancellationToken,
        (RequestSize Original, int MaxToolResultChars)? compaction = null)
    {
        RequestSize? current = null;

        for (var index = _selected + 1; index < variants.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var variant = variants[index];

            if (variant.EstimatedTokens > variant.MaxTokens)
                continue;

            current ??= await budget.MeasureAsync(messages, cancellationToken).ConfigureAwait(false);
            var smaller = messages.ToArray();
            smaller[1] = CreateMessage(variant);

            var candidate = budget.CreateIndependent();
            var fitted = await candidate
                .TryFitAsync(
                    smaller,
                    compaction?.Original ?? current.Value,
                    compaction?.MaxToolResultChars,
                    cancellationToken,
                    current)
                .ConfigureAwait(false);

            if (fitted is null)
                continue;

            _selected = index;
            budget.AcceptCompaction(candidate);

            return fitted;
        }

        return null;
    }

    private AiChatMessage CreateMessage(AssertionContextVariant variant) =>
        new()
        {
            Role = "user",
            Content = $"{userMessage}\n{variant.Header}{variant.Content}"
        };
}
