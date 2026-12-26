using AiAssertions.Core.Tools.Abstractions;
using Microsoft.CodeAnalysis.FindSymbols;

namespace AiAssertions.Roslyn;

internal sealed class FindReferencesTool : RoslynJsonTool<SymbolNavigationArguments>
{
    internal FindReferencesTool(string? workspacePath = null)
        : this(new RoslynToolConfiguration(workspacePath, null, null, false))
    {
    }

    internal FindReferencesTool(RoslynToolConfiguration configuration)
        : base(configuration)
    {
    }

    public override string Name => "find_references";

    public override string Description => "Finds source references to an exact C# symbol across the loaded solution. Call resolve_symbol first and pass its symbol_id. Results are paginated; continue at next_offset while has_more is true.";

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

        var referencedSymbols = await SymbolFinder
            .FindReferencesAsync(symbol, state.Solution, scope.Documents, cancellationToken)
            .ConfigureAwait(false);

        var locations = referencedSymbols
            .SelectMany(reference => reference.Locations)
            .Where(reference =>
                reference.Location.IsInSource &&
                RoslynSymbolService.IsPathInsideRoot(
                    context.CodebaseRoot,
                    reference.Location.SourceTree?.FilePath))
            .GroupBy(
                reference => $"{reference.Location.SourceTree!.FilePath}:{reference.Location.SourceSpan.Start}:{reference.Location.SourceSpan.Length}",
                StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(reference => reference.Document.FilePath, StringComparer.Ordinal)
            .ThenBy(reference => reference.Location.SourceSpan.Start)
            .Select(reference => RoslynSymbolService.CreateLocationResult(
                reference.Location,
                state.Solution,
                context.CodebaseRoot))
            .Where(location => location is not null)
            .ToArray();

        var page = locations.Skip(offset).Take(max + 1).ToArray();
        var hasMore = page.Length > max;
        var references = page.Take(max).ToArray();

        return new
        {
            symbol = RoslynSymbolService.CreateSymbolResult(symbol, state.Solution, context.CodebaseRoot),
            references,
            returned_count = references.Length,
            offset,
            has_more = hasMore,
            next_offset = hasMore ? offset + references.Length : (int?)null,
            results_complete = state.Health.ResultsComplete,
            scope = RoslynSymbolService.CreateScopeMetadata(scope, context.CodebaseRoot),
            workspace = RoslynSymbolService.CreateWorkspaceMetadata(state)
        };
    }
}
