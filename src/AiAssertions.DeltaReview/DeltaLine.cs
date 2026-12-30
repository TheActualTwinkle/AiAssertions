namespace AiAssertions.DeltaReview;

internal readonly record struct DeltaLine(
    string Text,
    int OldLine,
    int NewLine,
    string? Header,
    bool NoNewline);
