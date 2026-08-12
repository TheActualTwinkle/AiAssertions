using AiAssertions.Core.Tools.Abstractions;

namespace AiAssertions.Roslyn;

/// <summary>
/// Adds Roslyn-powered navigation to codebase assertions.
/// </summary>
public static class CodebaseAssertionRoslynExtensions
{
    private const string SemanticNavigationPrompt = """
        C# semantic navigation is available through resolve_symbol, find_references, find_callers, and find_implementations.
        For requirements about exact C# symbol relationships, you MUST use semantic navigation as the final proof instead of relying on text search alone. This includes exact callers, references, interface implementations, and implementations or overrides of members.

        Required workflow:
        1. Call resolve_symbol first with the most qualified name available.
        2. Check its status and follow next_action. For ambiguous, refine with a namespace-qualified query, kind, project_path, or target_framework. For not_found, use text search to discover the exact declaration and resolve it again. Never guess or modify a symbol_id.
        3. Only when status is resolved, pass the returned symbol_id to find_references, find_callers, or find_implementations.
        4. For paginated navigation results, follow next_offset while has_more is true before making an exhaustive or "only" claim.
        5. Read only the returned source locations needed to provide concrete line evidence.

        Treat results_complete=false or workspace.status=degraded as incomplete evidence: refine project_path/target_framework or inspect the reported diagnostics before making an exhaustive claim. Semantic navigation proves symbol identity and relationships, but source inspection is still required for execution ordering, transactions, resource lifetime, and other control/data-flow claims. In find_callers results, distinguish is_direct=true from indirect dispatch. find_implementations supports interfaces, interface members, and overridable members; it is not a general AST query for arbitrary subclasses.
        """;

    /// <param name="configuration">The global AIAssert configuration builder.</param>
    extension(AiAssertConfiguration configuration)
    {
        /// <summary>
        /// Adds Roslyn-backed symbol navigation tools to all subsequent codebase assertions.
        /// </summary>
        /// <returns>The same configuration builder.</returns>
        public AiAssertConfiguration WithGlobalRoslynTools()
            => configuration.WithGlobalRoslynTools(_ => { });

        /// <summary>
        /// Adds configured Roslyn-backed symbol navigation tools to all subsequent codebase assertions.
        /// </summary>
        /// <param name="configure">Configures workspace selection.</param>
        /// <returns>The same configuration builder.</returns>
        public AiAssertConfiguration WithGlobalRoslynTools(Action<RoslynToolsOptions> configure)
        {
            ArgumentNullException.ThrowIfNull(configuration);
            ArgumentNullException.ThrowIfNull(configure);

            return configuration
                .WithGlobalTools(CreateTools(configure))
                .WithGlobalAdditionalSystemPrompt(SemanticNavigationPrompt);
        }
    }

    /// <param name="assertion">The assertion builder to extend.</param>
    extension(CodebaseAssertion assertion)
    {
        /// <summary>
        /// Adds symbol resolution, reference, caller, and implementation tools backed by Roslyn.
        /// </summary>
        /// <returns>A new assertion builder with Roslyn tools configured.</returns>
        public CodebaseAssertion WithRoslynTools()
            => assertion.WithRoslynTools(_ => { });

        /// <summary>
        /// Adds configured Roslyn-backed symbol navigation tools to an assertion.
        /// </summary>
        /// <param name="configure">Configures workspace selection.</param>
        /// <returns>A new assertion builder with Roslyn tools configured.</returns>
        public CodebaseAssertion WithRoslynTools(Action<RoslynToolsOptions> configure)
        {
            ArgumentNullException.ThrowIfNull(assertion);
            ArgumentNullException.ThrowIfNull(configure);

            return assertion
                .WithTools(CreateTools(configure))
                .WithAdditionalSystemPrompt(SemanticNavigationPrompt);
        }
    }

    private static IAiTool[] CreateTools(
        Action<RoslynToolsOptions> configure)
    {
        var options = new RoslynToolsOptions();
        configure(options);
        var configuration = RoslynToolConfiguration.Create(options);

        return
        [
            new ResolveSymbolTool(configuration),
            new FindReferencesTool(configuration),
            new FindCallersTool(configuration),
            new FindImplementationsTool(configuration)
        ];
    }
}
