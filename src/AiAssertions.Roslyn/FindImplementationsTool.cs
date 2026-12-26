using AiAssertions.Core.Tools.Abstractions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;

namespace AiAssertions.Roslyn;

internal sealed class FindImplementationsTool : RoslynJsonTool<SymbolNavigationArguments>
{
    internal FindImplementationsTool(string? workspacePath = null)
        : this(new RoslynToolConfiguration(workspacePath, null, null, false))
    {
    }

    internal FindImplementationsTool(RoslynToolConfiguration configuration)
        : base(configuration)
    {
    }

    public override string Name => "find_implementations";

    public override string Description => "Finds source implementations of an interface, interface member, or overridable member across the loaded C# solution. Call resolve_symbol first and pass its symbol_id. Results are paginated; continue at next_offset while has_more is true.";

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

        var foundImplementations = await SymbolFinder
            .FindImplementationsAsync(symbol, state.Solution, scope.Projects, cancellationToken)
            .ConfigureAwait(false);

        var foundOverrides = IsOverridableMember(symbol) ?
            await SymbolFinder
                .FindOverridesAsync(symbol, state.Solution, scope.Projects, cancellationToken)
                .ConfigureAwait(false) :
            [];

        var implementations = foundImplementations
            .Concat(foundOverrides)
            .Where(implementation => implementation.Locations.Any(location =>
                location.IsInSource &&
                RoslynSymbolService.IsPathInsideRoot(context.CodebaseRoot, location.SourceTree?.FilePath)))
            .GroupBy(RoslynSymbolService.CreateSourceSymbolIdentity, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(implementation => implementation.ToDisplayString(), StringComparer.Ordinal)
            .ToArray();

        var page = implementations.Skip(offset).Take(max + 1).ToArray();
        var hasMore = page.Length > max;

        var results = page
            .Take(max)
            .Select(implementation => RoslynSymbolService.CreateSymbolResult(
                implementation,
                state.Solution,
                context.CodebaseRoot))
            .ToArray();

        return new
        {
            symbol = RoslynSymbolService.CreateSymbolResult(symbol, state.Solution, context.CodebaseRoot),
            implementations = results,
            returned_count = results.Length,
            offset,
            has_more = hasMore,
            next_offset = hasMore ? offset + results.Length : (int?)null,
            results_complete = state.Health.ResultsComplete,
            scope = RoslynSymbolService.CreateScopeMetadata(scope, context.CodebaseRoot),
            workspace = RoslynSymbolService.CreateWorkspaceMetadata(state)
        };
    }

    private static bool IsOverridableMember(ISymbol symbol) =>
        symbol switch
        {
            IMethodSymbol method => method.IsAbstract || method.IsVirtual || method.IsOverride,
            IPropertySymbol property => property.IsAbstract || property.IsVirtual || property.IsOverride,
            IEventSymbol @event => @event.IsAbstract || @event.IsVirtual || @event.IsOverride,
            _ => false
        };
}
