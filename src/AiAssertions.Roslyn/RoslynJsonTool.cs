using System.Text.Encodings.Web;
using System.Text.Json;
using AiAssertions.Core.Tools.Abstractions;

namespace AiAssertions.Roslyn;

internal abstract class RoslynJsonTool<TArguments> : IAiTool, IRoslynInProcessTool
    where TArguments : class, new()
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    protected RoslynJsonTool(RoslynToolConfiguration configuration)
    {
        Configuration = configuration;
    }

    protected RoslynToolConfiguration Configuration { get; }

    public abstract string Name { get; }

    public abstract string Description { get; }

    public abstract string ParametersJsonSchema { get; }

    public async ValueTask<string> ExecuteAsync(
        string argumentsJson,
        ToolExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        if (Configuration.IsolateProcess)
        {
            var worker = await RoslynWorkerClientState
                .GetAsync(context, Configuration, cancellationToken)
                .ConfigureAwait(false);
            
            return await worker.ExecuteAsync(Name, argumentsJson, cancellationToken).ConfigureAwait(false);
        }

        return await ExecuteInProcessAsync(argumentsJson, context, cancellationToken).ConfigureAwait(false);
    }

    internal async ValueTask<string> ExecuteInProcessAsync(
        string argumentsJson,
        ToolExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        var arguments = string.IsNullOrWhiteSpace(argumentsJson)
            ? new TArguments()
            : JsonSerializer.Deserialize<TArguments>(argumentsJson, JsonOptions) ?? new TArguments();
        
        var result = await ExecuteAsync(arguments, context, cancellationToken).ConfigureAwait(false);

        return JsonSerializer.Serialize(result, JsonOptions);
    }

    ValueTask<string> IRoslynInProcessTool.ExecuteInProcessAsync(
        string argumentsJson,
        ToolExecutionContext context,
        CancellationToken cancellationToken) =>
        ExecuteInProcessAsync(argumentsJson, context, cancellationToken);

    protected abstract ValueTask<object> ExecuteAsync(
        TArguments arguments,
        ToolExecutionContext context,
        CancellationToken cancellationToken);

    protected ValueTask<RoslynWorkspaceState> GetWorkspaceAsync(
        ToolExecutionContext context,
        CancellationToken cancellationToken) =>
        RoslynWorkspaceState.GetAsync(context, Configuration, cancellationToken);
}
