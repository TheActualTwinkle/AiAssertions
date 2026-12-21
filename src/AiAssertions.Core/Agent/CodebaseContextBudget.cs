using System.Text.Json;
using AiAssertions.Core.Abstractions;
using AiAssertions.Core.Models;

namespace AiAssertions.Core.Agent;

internal sealed class CodebaseContextBudget(
    IToolCallingClient client,
    IReadOnlyList<AiToolDefinition> tools,
    int? maxInputTokens,
    Func<IReadOnlyList<AiChatMessage>, int>? tokenEstimator)
{
    internal int? MaxInputTokens { get; } = maxInputTokens;

    private readonly Func<IReadOnlyList<AiChatMessage>, int> _estimate = tokenEstimator ?? CodebaseConversationCompactor.EstimateTokens;
    private readonly int _toolTokens = (int)Math.Min(int.MaxValue, (JsonSerializer.Serialize(tools).Length + 3L) / 4);
    private IReadOnlyList<AiChatMessage>? _lastMessages;
    private int _lastMessageCount;
    private bool _lastIncludeTools;
    private AiRequestTokenCount? _lastCount;

    internal static async Task<CodebaseContextBudget> CreateAsync(
        IToolCallingClient client,
        IReadOnlyList<AiToolDefinition> tools,
        int? configuredLimit,
        Func<IReadOnlyList<AiChatMessage>, int>? tokenEstimator,
        CancellationToken cancellationToken)
    {
        AiModelContextLimits? limits = null;

        try
        {
            limits = await client.GetContextLimitsAsync(cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Discovery is optional for existing/custom providers.
        }

        long? inputLimit = configuredLimit is > 0 ? configuredLimit : null;

        if (limits?.MaxInputTokens is > 0)
            inputLimit = inputLimit is null ? limits.MaxInputTokens : Math.Min(inputLimit.Value, limits.MaxInputTokens.Value);

        if (limits?.ContextWindowTokens is > 0)
        {
            // Reserve room for generation when the server advertises a combined window.
            var reserve = Math.Max(1, limits.ContextWindowTokens.Value / 10);

            if (limits.MaxOutputTokens is > 0)
                reserve = Math.Min(reserve, limits.MaxOutputTokens.Value);

            var usable = Math.Max(1, limits.ContextWindowTokens.Value - reserve);
            inputLimit = inputLimit is null ? usable : Math.Min(inputLimit.Value, usable);
        }

        return new CodebaseContextBudget(
            client, tools,
            inputLimit is > 0 ? (int)Math.Min(int.MaxValue, inputLimit.Value) : null, tokenEstimator);
    }

    internal async Task<AiRequestTokenCount> CountAsync(
        IReadOnlyList<AiChatMessage> messages,
        bool includeTools,
        CancellationToken cancellationToken)
    {
        if (_lastCount is not null &&
            ReferenceEquals(messages, _lastMessages) &&
            messages.Count == _lastMessageCount &&
            includeTools == _lastIncludeTools)
            return _lastCount;

        AiRequestTokenCount? result = null;

        try
        {
            result = includeTools ?
                await client.CountTokensAsync(new AiToolRequest { Messages = messages, Tools = tools }, cancellationToken)
                    .WaitAsync(cancellationToken).ConfigureAwait(false) :
                await client.CountTokensAsync(new AiTextRequest { Messages = messages }, cancellationToken)
                    .WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Use the existing local estimator if optional counting fails.
        }

        _lastCount = result is { TotalTokens: >= 0 }
            ? result
            : new AiRequestTokenCount
            {
                TotalTokens = EstimateTokens(messages, includeTools),
                IsEstimate = true
            };

        _lastMessages = messages;
        _lastMessageCount = messages.Count;
        _lastIncludeTools = includeTools;

        return _lastCount;
    }

    internal long EstimateTokens(IReadOnlyList<AiChatMessage> messages, bool includeTools) =>
        Math.Max(0, (long)_estimate(messages)) + (includeTools ? _toolTokens : 0);

    internal bool ExceedsConfirmedLimit(AiRequestTokenCount count) =>
        !count.IsEstimate && MaxInputTokens is > 0 && count.TotalTokens > MaxInputTokens.Value;

    internal async Task<IReadOnlyList<AiChatMessage>> FitAsync(
        IReadOnlyList<AiChatMessage> messages,
        bool includeTools,
        int maxToolResultChars,
        CancellationToken cancellationToken)
    {
        if (MaxInputTokens is not > 0)
            return messages;

        // Server counts guide the existing protocol-aware fitting logic. Recount each
        // candidate rather than assuming a character estimate is the model's tokenizer.
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var count = await CountAsync(messages, includeTools, cancellationToken).ConfigureAwait(false);

            if (count.TotalTokens <= MaxInputTokens.Value ||
                messages.Count <= 2)
                return messages;

            var mandatory = messages.Take(2).ToArray();
            var mandatoryCount = await CountAsync(mandatory, includeTools, cancellationToken).ConfigureAwait(false);

            if (mandatoryCount.TotalTokens >= MaxInputTokens.Value)
                // An estimate alone must not discard the entire investigation history.
                return mandatoryCount.IsEstimate ? messages : mandatory;

            var mandatoryEstimate = Math.Max(0, _estimate(mandatory));
            var variableEstimate = Math.Max(0, (long)_estimate(messages) - mandatoryEstimate);

            var target = mandatoryEstimate + variableEstimate
                * ((double)(MaxInputTokens.Value - mandatoryCount.TotalTokens)
                   / Math.Max(1, count.TotalTokens - mandatoryCount.TotalTokens)) * 0.9;

            messages = CodebaseConversationCompactor.BuildRequestMessages(
                messages,
                false, 1,
                maxToolResultChars, 16_000,
                (int)Math.Clamp(target, 1, int.MaxValue), _estimate);
        }

        return messages;
    }
}
