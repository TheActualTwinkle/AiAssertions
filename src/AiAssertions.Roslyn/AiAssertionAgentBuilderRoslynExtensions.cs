using AiAssertions.Core.Tools.Abstractions;

namespace AiAssertions.Roslyn;

/// <summary>
/// Adds Roslyn-powered navigation to codebase assertions.
/// </summary>
public static class AiAssertionAgentBuilderRoslynExtensions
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

        When results_complete=false, an empty result cannot establish absence across the whole codebase. For a degraded workspace, check diagnostics and refine project_path or target_framework where helpful.
        scope_restricted means projects or files outside the codebase root were excluded. Stay inside the root and never retry a denied path. If local evidence settles the requirement, return a conclusive verdict. If you need excluded code to decide, return is_conclusive=false and passed=false. Explain why in reason and list the required evidence in missing_evidence, including its expected location when known.

        Semantic navigation proves symbol identity and relationships, but source inspection is still required for execution ordering, transactions, resource lifetime, and other control/data-flow claims. In find_callers results, distinguish is_direct=true from indirect dispatch. find_implementations supports interfaces, interface members, and overridable members; it is not a general AST query for arbitrary subclasses.
        """;

    /// <param name="assertion">The assertion builder to extend.</param>
    extension(AiAssertionAgentBuilder assertion)
    {
        /// <summary>
        /// Includes declarations matching the namespace, containing types and generic arity of T.
        /// </summary>
        /// <remarks>
        /// Parses C# source without loading a workspace or registering navigation tools.
        /// </remarks>
        public AiAssertionAgentBuilder IncludeType<T>()
        {
            ArgumentNullException.ThrowIfNull(assertion);

            var type = typeof(T);
            var definition = type.IsGenericType ? type.GetGenericTypeDefinition() : type;

            return assertion.IncludeSources($"global::{definition.FullName}", TypeDeclarationSearch.Matches);
        }

        /// <summary>
        /// Includes declarations by simple or qualified C# name, including partial declarations.
        /// </summary>
        /// <remarks>
        /// Simple names match all namespaces and generic arities. No navigation tools are required.
        /// </remarks>
        public AiAssertionAgentBuilder IncludeType(string typeName)
        {
            ArgumentNullException.ThrowIfNull(assertion);
            ArgumentException.ThrowIfNullOrWhiteSpace(typeName);

            return assertion.IncludeSources(typeName.Trim(), TypeDeclarationSearch.Matches);
        }

        /// <summary>
        /// Adds symbol resolution, reference, caller, and implementation tools backed by Roslyn.
        /// </summary>
        /// <returns>The same builder with Roslyn tools configured.</returns>
        public AiAssertionAgentBuilder WithRoslynTools() =>
            assertion.WithRoslynTools(_ => { });

        /// <summary>
        /// Adds configured Roslyn-backed symbol navigation tools to an assertion.
        /// </summary>
        /// <param name="configure">Configures workspace selection.</param>
        /// <returns>The same builder with Roslyn tools configured.</returns>
        public AiAssertionAgentBuilder WithRoslynTools(Action<RoslynToolsOptions> configure)
        {
            ArgumentNullException.ThrowIfNull(assertion);
            ArgumentNullException.ThrowIfNull(configure);

            return assertion
                .WithTools(CreateTools(configure))
                .WithAdditionalInstructions(SemanticNavigationPrompt);
        }
    }

    private static IAiTool[] CreateTools(Action<RoslynToolsOptions> configure)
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
