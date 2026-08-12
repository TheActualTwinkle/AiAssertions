using AiAssertions.Core.Tools.Abstractions;

namespace AiAssertions.Roslyn;

internal interface IRoslynInProcessTool
{
    ValueTask<string> ExecuteInProcessAsync(
        string argumentsJson,
        ToolExecutionContext context,
        CancellationToken cancellationToken = default);
}
