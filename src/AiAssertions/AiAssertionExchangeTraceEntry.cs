using AiAssertions.Core.Models;

namespace AiAssertions;

/// <summary>
/// Records one model request, including the input count used to decide whether to send it.
/// </summary>
public abstract record AiAssertionExchangeTraceEntry : AiAssertionExecutionTraceEntry
{
    /// <summary>
    /// Gets the request sent to the model.
    /// </summary>
    public required AiModelRequest Request { get; init; }

    /// <summary>
    /// Gets the model configuration recorded before the request was sent, when supplied by the client.
    /// </summary>
    public AiModelRequestMetadata? RequestMetadata { get; init; }

    /// <summary>
    /// Gets the response returned by the model, or <see langword="null"/> when the exchange failed.
    /// </summary>
    public AiModelResponse? Response { get; init; }

    /// <summary>
    /// Gets the error reported by a failed exchange, or <see langword="null"/> when it succeeded.
    /// </summary>
    public string? Error { get; init; }

    /// <summary>
    /// Gets the final preflight input count, including tools, before this request was sent.
    /// </summary>
    public long EstimatedInputTokens { get; init; }

    /// <summary>
    /// Gets the full input usage reported by the provider, including cached input when available.
    /// </summary>
    public long? ActualInputTokens => Response?.Metadata?.Usage?.PromptTokens;

    /// <summary>
    /// Gets the signed percentage error. Positive values mean an overestimate.
    /// </summary>
    /// <remarks>
    /// Unavailable when the provider did not report a positive prompt count.
    /// </remarks>
    public double? EstimationErrorPercent =>
        ActualInputTokens is > 0 ?
            (EstimatedInputTokens - ActualInputTokens.Value) * 100.0 / ActualInputTokens.Value :
            null;
}
