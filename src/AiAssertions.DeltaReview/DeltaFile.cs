namespace AiAssertions.DeltaReview;

internal sealed record DeltaFile(
    string Path,
    string? PreviousPath,
    string Status,
    bool Binary,
    bool Boundary,
    string? OldMode,
    string? NewMode,
    IReadOnlyList<DeltaLine> Lines);
