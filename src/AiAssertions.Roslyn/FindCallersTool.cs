using AiAssertions.Core.Tools.Abstractions;
using Microsoft.CodeAnalysis.FindSymbols;

namespace AiAssertions.Roslyn;

internal sealed class FindCallersTool : RoslynJsonTool<SymbolNavigationArguments>
{
    internal FindCallersTool(string? workspacePath = null)
        : this(new RoslynToolConfiguration(workspacePath, null, null, false))
    {
    }

    internal FindCallersTool(RoslynToolConfiguration configuration)
        : base(configuration)
    {
    }

    public override string Name => "find_callers";

    public override string Description => "Finds C# symbols that call an exact method, property, or event across the loaded solution. Call resolve_symbol first and pass its symbol_id. Results are paginated; continue at next_offset while has_more is true.";

    public override string ParametersJsonSchema => SymbolNavigationSchema.Value;

    protected override async ValueTask<object> ExecuteAsync(
        SymbolNavigationArguments arguments,
        ToolExecutionContext context,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(arguments.SymbolId);
        var (offset, max) = RoslynSymbolService.ValidatePage(arguments.Offset, arguments.MaxResults);
        var state = await GetWorkspaceAsync(context, cancellationToken).ConfigureAwait(false);

        var symbol = await RoslynSymbolService
            .ResolveSymbolIdAsync(state.Solution, arguments.SymbolId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                $"Symbol ID '{arguments.SymbolId}' was not found. Call resolve_symbol again for the loaded solution.");

        var scope = RoslynSymbolService.CreateNavigationScope(
            state,
            symbol,
            arguments.ProjectPath,
            arguments.TargetFramework);

        var foundCallers = await SymbolFinder
            .FindCallersAsync(symbol, state.Solution, scope.Documents, cancellationToken)
            .ConfigureAwait(false);

        var callers = foundCallers
            .Where(caller => caller.Locations.Any(location =>
                RoslynSymbolService.IsPathInsideRoot(context.CodebaseRoot, location.SourceTree?.FilePath)))
            .GroupBy(
                caller => RoslynSymbolService.CreateSourceSymbolIdentity(caller.CallingSymbol),
                StringComparer.Ordinal)
            .OrderBy(group => group.First().CallingSymbol.ToDisplayString(), StringComparer.Ordinal)
            .ToArray();

        var page = callers.Skip(offset).Take(max + 1).ToArray();
        var hasMore = page.Length > max;

        var results = page
            .Take(max)
            .Select(callerGroup => new
            {
                caller = RoslynSymbolService.CreateSymbolResult(
                    callerGroup.First().CallingSymbol,
                    state.Solution,
                    context.CodebaseRoot),
                is_direct = callerGroup.Any(caller => caller.IsDirect),
                call_sites = callerGroup
                    .SelectMany(caller => caller.Locations)
                    .Where(location => location.IsInSource && location.SourceTree?.FilePath is not null)
                    .GroupBy(
                        location => $"{location.SourceTree!.FilePath}:{location.SourceSpan.Start}:{location.SourceSpan.Length}",
                        StringComparer.Ordinal)
                    .Select(group => group.First())
                    .Select(location => RoslynSymbolService.CreateLocationResult(
                        location,
                        state.Solution,
                        context.CodebaseRoot))
                    .Where(location => location is not null)
                    .ToArray()
            })
            .ToArray();

        return new
        {
            symbol = RoslynSymbolService.CreateSymbolResult(symbol, state.Solution, context.CodebaseRoot),
            callers = results,
            returned_count = results.Length,
            offset,
            has_more = hasMore,
            next_offset = hasMore ? offset + results.Length : (int?)null,
            results_complete = state.Health.ResultsComplete,
            scope = RoslynSymbolService.CreateScopeMetadata(scope, context.CodebaseRoot),
            workspace = RoslynSymbolService.CreateWorkspaceMetadata(state)
        };
    }
}
