using AiAssertions.Core.Assertions;

namespace AiAssertions.DeltaReview;

/// <summary>
/// Builds agents that check changes against a requirement using the current source tree.
/// </summary>
public static class AiAssertionAgentBuilderDeltaExtensions
{
    extension(AiAssertionAgentBuilder builder)
    {
        /// <summary>
        /// Reviews a Git patch relative to the repository containing the selected codebase.
        /// </summary>
        public AiAssertionAgent BuildForDeltaReview(string diff, DeltaReviewOptions? options = null)
        {
            ArgumentNullException.ThrowIfNull(builder);
            ArgumentException.ThrowIfNullOrWhiteSpace(diff);

            options ??= new DeltaReviewOptions();

            if (options.FullDeltaContextMaxRatio is not (> 0 and <= 1))
                throw new ArgumentOutOfRangeException(nameof(options.FullDeltaContextMaxRatio));

            if (options.FileListContextMaxRatio is not (> 0 and <= 1) ||
                options.FullDeltaContextMaxRatio > options.FileListContextMaxRatio)
                throw new ArgumentOutOfRangeException(nameof(options.FileListContextMaxRatio));

            return builder.BuildWithContext((snapshot, root, contextWindow) =>
            {
                var delta = GitDiffParser.Parse(diff, root);
                var configuration = snapshot.WithSystemPrompt(DeltaSystemPrompt.Text);

                if (delta.Files.Count == 0)
                {
                    var result = new AgentResult
                    {
                        Passed = true,
                        IsConclusive = true,
                        Confidence = 1,
                        Reason = "No changes within the configured codebase root."
                    };

                    configuration = configuration with { PrecomputedResult = result };
                }
                else
                    configuration = configuration with { ContextVariants = delta.CreateVariants(options, contextWindow) };

                return (configuration, [new ReadDeltaTool(delta.Files)]);
            });
        }

        /// <summary>
        /// Reads a Git patch once from an absolute path or a path relative to the working directory.
        /// </summary>
        public AiAssertionAgent BuildForDeltaReviewFromFile(string path, DeltaReviewOptions? options = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);

            var diff = File.ReadAllText(path);

            if (string.IsNullOrWhiteSpace(diff))
                throw new InvalidDataException("The Git patch file is empty.");

            return builder.BuildForDeltaReview(diff, options);
        }
    }
}
