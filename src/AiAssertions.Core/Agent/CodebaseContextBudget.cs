using AiAssertions.Core.Abstractions;
using AiAssertions.Core.Models;

namespace AiAssertions.Core.Agent;

/// <summary>
/// Tracks the exact prefix sent by one check. Summaries never update its usage.
/// </summary>
internal sealed class CodebaseContextBudget(
    IAiModelClient client,
    IReadOnlyList<AiToolDefinition> tools,
    bool enforceEstimatedBudget = false)
{
    // Keep the system prompt, the requirement with its context, and the checkpoint together.
    private const int CheckpointPrefixLength = 3;

    private AiToolDefinition[] _definitions = tools.ToArray();
    private int _toolTokens = RequestTokenEstimator.EstimateTools(tools);
    private IReadOnlyList<AiChatMessage>? _sent;
    private long? _promptTokens;
    private RequestMeasurement? _measurement;

    internal int MaxInputTokens { get; } = Math.Min(
        client.MaxInputTokens ?? int.MaxValue,
        client.ContextWindowTokens - client.ContextWindowTokens / 10);

    internal void RecordUsage(IReadOnlyList<AiChatMessage> sent, AiModelResponse response)
    {
        var tokens = response.Metadata?.Usage?.PromptTokens;

        if (tokens is not > 0 && _measurement is { IncludesTools: true, Count.IsEstimate: false } &&
            sent.SequenceEqual(_measurement.Messages))
            tokens = _measurement.Count.TotalTokens;

        if (tokens is > 0)
        {
            _sent = sent.ToArray();
            _promptTokens = tokens;
        }
        else if (!ExtendsHistory(sent))
            Reset();

        _measurement = null;
    }

    internal void Reset()
    {
        _sent = null;
        _promptTokens = null;
        _measurement = null;
    }

    private bool ExtendsHistory(IReadOnlyList<AiChatMessage> messages) =>
        _sent is not null && messages.Count >= _sent.Count && messages.Take(_sent.Count).SequenceEqual(_sent);

    internal CodebaseContextBudget CreateIndependent() =>
        new(client, tools, enforceEstimatedBudget);

    internal void AcceptCompaction(CodebaseContextBudget candidate)
    {
        Reset();
        _measurement = candidate._measurement;
    }

    internal bool BlocksGeneration(AiRequestTokenCount count) =>
        count.TotalTokens > client.MaxInputTokens ||
        (enforceEstimatedBudget || !count.IsEstimate) && count.TotalTokens > MaxInputTokens;

    internal async Task<RequestSize> MeasureAsync(
        IReadOnlyList<AiChatMessage> messages,
        CancellationToken cancellationToken)
    {
        // Incremental usage counts and full local estimates cannot be compared across compaction.
        var count = await CountAsync(messages, true, cancellationToken, checkProvider: true).ConfigureAwait(false);
        var localTokens = (long)RequestTokenEstimator.EstimateMessages(messages) + _toolTokens;

        return new RequestSize(count, localTokens, _measurement!.CountedByProvider);
    }

    internal async Task<AiRequestTokenCount> CountAsync(
        IReadOnlyList<AiChatMessage> messages,
        bool includeTools,
        CancellationToken cancellationToken,
        bool checkProvider = false)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (includeTools && !tools.SequenceEqual(_definitions))
        {
            Reset();
            _definitions = tools.ToArray();
            _toolTokens = RequestTokenEstimator.EstimateTools(_definitions);
        }

        if (_measurement is { } cached && (!checkProvider || cached.ProviderChecked) &&
            cached.IncludesTools == includeTools && messages.SequenceEqual(cached.Messages))
            return cached.Count;

        if (includeTools && !ExtendsHistory(messages))
            Reset();

        var extendsHistory = includeTools && _sent is not null;

        var estimate = extendsHistory && _promptTokens is > 0 ?
            _promptTokens.Value + RequestTokenEstimator.EstimateMessages(messages, _sent!.Count) :
            (long)RequestTokenEstimator.EstimateMessages(messages) + (includeTools ? _toolTokens : 0);

        AiRequestTokenCount? count = null;
        var providerChecked = checkProvider || !extendsHistory || estimate >= MaxInputTokens * 0.8;

        if (providerChecked)
        {
            var request = new AiModelRequest
            {
                Messages = messages,
                Tools = includeTools ? tools : []
            };

            try
            {
                count = await client
                    .CountTokensAsync(request, cancellationToken)
                    .WaitAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // A failed optional counter should not prevent a model request.
            }
        }

        var countedByProvider = count is { TotalTokens: >= 0 };

        if (!countedByProvider)
            count = new AiRequestTokenCount { TotalTokens = estimate, IsEstimate = true };

        _measurement = new RequestMeasurement(messages.ToArray(), includeTools, count!, providerChecked, countedByProvider);

        return _measurement.Count;
    }

    internal async Task<IReadOnlyList<AiChatMessage>?> TryFitAsync(
        IReadOnlyList<AiChatMessage> messages,
        RequestSize original,
        int? maxToolResultChars,
        CancellationToken cancellationToken,
        RequestSize? previousContext = null)
    {
        var size = await MeasureAsync(messages, cancellationToken).ConfigureAwait(false);

        // Compare representations with identical history before trimming any tool results.
        if (previousContext is { } previous && !size.IsSmallerThan(previous))
            return null;

        if (maxToolResultChars is { } limit && messages.Count > CheckpointPrefixLength && BlocksGeneration(size.Count))
        {
            var checkpoint = messages[2];
            messages = await FitAsync(messages, limit, cancellationToken).ConfigureAwait(false);

            if (messages.Count <= CheckpointPrefixLength || messages[2] != checkpoint)
                return null;

            size = await MeasureAsync(messages, cancellationToken).ConfigureAwait(false);
        }

        return size.IsSmallerThan(original) && !BlocksGeneration(size.Count) ? messages : null;
    }

    private async Task<IReadOnlyList<AiChatMessage>> FitAsync(
        IReadOnlyList<AiChatMessage> messages,
        int maxToolResultChars,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 8 && messages.Count > CheckpointPrefixLength; attempt++)
        {
            var count = await CountAsync(messages, true, cancellationToken).ConfigureAwait(false);

            if (count.TotalTokens <= MaxInputTokens)
                break;

            var mandatory = messages.Take(CheckpointPrefixLength).ToArray();
            var mandatoryCount = await CountAsync(mandatory, true, cancellationToken).ConfigureAwait(false);

            if (mandatoryCount.TotalTokens >= MaxInputTokens)
                return mandatoryCount.IsEstimate && !BlocksGeneration(count) ? messages : mandatory;

            var fixedSize = RequestTokenEstimator.EstimateMessages(mandatory);
            var historySize = RequestTokenEstimator.EstimateMessages(messages) - fixedSize;

            var ratio = (double)(MaxInputTokens - mandatoryCount.TotalTokens) /
                Math.Max(1, count.TotalTokens - mandatoryCount.TotalTokens);

            var target = fixedSize + (int)(historySize * ratio * 0.9);

            var fitted = CodebaseConversationCompactor.ApplyTokenLimit(
                messages,
                target,
                maxToolResultChars,
                CheckpointPrefixLength);

            if (fitted.SequenceEqual(messages))
                break;

            messages = fitted;
        }

        return messages;
    }
}
