namespace AiAssertions.DeltaReview;

/// <summary>
/// Limits the share of the model's context window used for changes in a delta review.
/// </summary>
public sealed class DeltaReviewOptions
{
    /// <summary>
    /// Gets the maximum share for the full in-scope patch. Defaults to 25%.
    /// </summary>
    public double FullDeltaContextMaxRatio { get; init; } = 0.25;

    /// <summary>
    /// Gets the maximum share for the changed file list. Defaults to 50%.
    /// </summary>
    public double FileListContextMaxRatio { get; init; } = 0.50;
}
