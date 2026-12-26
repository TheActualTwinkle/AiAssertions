using AiAssertions.Core.Tools.Abstractions;

namespace AiAssertions.Roslyn;

internal sealed class ResolveSymbolTool : RoslynJsonTool<ResolveSymbolArguments>
{
    internal ResolveSymbolTool(string? workspacePath = null)
        : this(new RoslynToolConfiguration(workspacePath, null, null, false))
    {
    }

    internal ResolveSymbolTool(RoslynToolConfiguration configuration)
        : base(configuration)
    {
    }

    public override string Name => "resolve_symbol";

    public override string Description => "Resolves a C# type or member name to opaque project-aware symbol IDs and source declarations. Check status and follow next_action. When status is resolved, pass the returned symbol_id unchanged to find_references, find_callers, or find_implementations.";

    public override string ParametersJsonSchema => """{"type":"object","required":["query"],"properties":{"query":{"type":"string","description":"Simple or qualified C# symbol name, such as OrderService.PlaceOrder. An opaque symbol_id previously returned by this tool is also accepted."},"kind":{"type":"string","description":"Optional symbol kind such as class, struct, interface, method, property, field, or event."},"project":{"type":"string","description":"Optional project display-name or .csproj filename filter."},"project_path":{"type":"string","description":"Optional exact .csproj path used to distinguish projects with the same name, such as ref and src projects."},"target_framework":{"type":"string","description":"Optional target framework used to distinguish multi-targeted variants, such as net10.0."},"max_results":{"type":"integer","description":"Maximum matches to return. Defaults to 20 and is limited to 100."}}}""";

    protected override async ValueTask<object> ExecuteAsync(
        ResolveSymbolArguments arguments,
        ToolExecutionContext context,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(arguments.Query);
        var max = Math.Clamp(arguments.MaxResults ?? 20, 1, 100);
        var state = await GetWorkspaceAsync(context, cancellationToken).ConfigureAwait(false);

        var symbols = await RoslynSymbolService
            .FindDeclarationsAsync(
                state,
                arguments.Query,
                arguments.Kind,
                arguments.Project,
                arguments.ProjectPath,
                arguments.TargetFramework,
                cancellationToken)
            .ConfigureAwait(false);

        var matches = symbols
            .Take(max)
            .Select(symbol => RoslynSymbolService.CreateSymbolResult(symbol, state.Solution, context.CodebaseRoot))
            .ToArray();

        var status = symbols.Count switch
        {
            0 when state.Health.FailureCount > 0 => "workspace_degraded",
            0 when state.Health.IsScopeRestricted => "scope_restricted",
            0 => "not_found",
            1 => "resolved",
            _ => "ambiguous"
        };

        var nextAction = status switch
        {
            "resolved" =>
                "Pass the returned symbol_id unchanged to the required semantic navigation tool.",
            "ambiguous" =>
                "Call resolve_symbol again with a more qualified query and/or kind/project_path/target_framework until exactly one match remains. Do not guess or modify a symbol_id.",
            "workspace_degraded" =>
                "The workspace is degraded, so absence is not conclusive. Refine project_path/target_framework or inspect workspace diagnostics before retrying.",
            "scope_restricted" =>
                "Only search inside the codebase root. If excluded code is required, return is_conclusive=false and describe the missing evidence in missing_evidence.",
            _ =>
                "Use text search to find the exact declaration name or project, then call resolve_symbol again."
        };

        return new
        {
            query = arguments.Query,
            status,
            matches,
            total_matches = symbols.Count,
            returned_count = matches.Length,
            results_complete = state.Health.ResultsComplete,
            next_action = nextAction,
            workspace = RoslynSymbolService.CreateWorkspaceMetadata(state)
        };
    }
}
