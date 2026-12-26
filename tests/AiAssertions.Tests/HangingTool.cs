using AiAssertions.Core.Tools.Abstractions;

namespace AiAssertions.Tests;

internal sealed class HangingTool(bool useSharedState = false) : IAiTool
{
    public string Name => "counting";

    public string Description => "Never completes.";

    public string ParametersJsonSchema => """{"type":"object"}""";

    public ValueTask<string> ExecuteAsync(
        string argumentsJson,
        ToolExecutionContext context,
        CancellationToken cancellationToken = default) =>
        useSharedState ?
            context.GetOrAddStateAsync("index", NeverComplete, cancellationToken) :
            NeverComplete(cancellationToken);

    private static ValueTask<string> NeverComplete(CancellationToken _) =>
        new(new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously).Task);
}
