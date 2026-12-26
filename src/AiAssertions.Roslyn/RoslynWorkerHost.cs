using System.Text.Json;
using AiAssertions.Core.Tools.Abstractions;

namespace AiAssertions.Roslyn;

internal static class RoslynWorkerHost
{
    internal const string WorkerArgument = "--aiassertions-roslyn-worker";

    internal static async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        ToolExecutionContext? context = null;
        RoslynToolConfiguration? configuration = null;

        try
        {
            while (await Console.In.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                RoslynWorkerRequest? request = null;
                RoslynWorkerResponse response;

                try
                {
                    request = JsonSerializer.Deserialize<RoslynWorkerRequest>(line)
                        ?? throw new InvalidOperationException("Worker request was empty.");

                    configuration ??= new RoslynToolConfiguration(
                        request.WorkspacePath,
                        request.ProjectPath,
                        request.TargetFramework,
                        IsolateProcess: false);

                    context ??= new ToolExecutionContext(request.CodebaseRoot, request.CodebaseRoot);

                    var result = await CreateTool(request.Tool, configuration)
                        .ExecuteInProcessAsync(request.ArgumentsJson, context, cancellationToken)
                        .ConfigureAwait(false);

                    response = new RoslynWorkerResponse { Id = request.Id, ResultJson = result };
                }
                catch (Exception exception)
                {
                    response = new RoslynWorkerResponse
                    {
                        Id = request?.Id ?? 0,
                        Error = $"Roslyn worker {exception.GetType().Name}: {exception.Message}"
                    };
                }

                await Console.Out.WriteLineAsync(JsonSerializer.Serialize(response)).ConfigureAwait(false);
                await Console.Out.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            return 0;
        }
        finally
        {
            if (context is not null)
                await context.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static IRoslynInProcessTool CreateTool(string name, RoslynToolConfiguration configuration) =>
        name switch
        {
            "resolve_symbol" => new ResolveSymbolTool(configuration),
            "find_references" => new FindReferencesTool(configuration),
            "find_callers" => new FindCallersTool(configuration),
            "find_implementations" => new FindImplementationsTool(configuration),
            _ => throw new ArgumentException($"Unknown Roslyn tool '{name}'.", nameof(name))
        };
}
