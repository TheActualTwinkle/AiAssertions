using AiAssertions.Core.Agent;

namespace AiAssertions.DeltaReview;

internal sealed record PreparedDelta(
    IReadOnlyList<DeltaFile> Files,
    string FullDelta,
    string FileList,
    string ScopeNotice)
{
    internal IReadOnlyList<AssertionContextVariant> CreateVariants(DeltaReviewOptions options, int contextWindow)
    {
        var notice = string.IsNullOrEmpty(ScopeNotice) ? string.Empty : ScopeNotice + "\n";

        return
        [
            new AssertionContextVariant(FullDelta, (int)(contextWindow * options.FullDeltaContextMaxRatio))
            {
                Header = $"{notice}Full delta (paths relative to codebase_root):\n"
            },
            new AssertionContextVariant(FileList, (int)(contextWindow * options.FileListContextMaxRatio))
            {
                Header = $"{notice}Changed files (paths relative to codebase_root):\n"
            }
        ];
    }
}
