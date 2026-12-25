using System.Text;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;

namespace AiAssertions.Roslyn;

internal static class RoslynSymbolService
{
    private const string SymbolHandlePrefix = "rs1:";

    internal static async Task<IReadOnlyList<ISymbol>> FindDeclarationsAsync(
        RoslynWorkspaceState state,
        string query,
        string? kind,
        string? projectFilter,
        string? projectPath,
        string? targetFramework,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        var solution = state.Solution;

        if (LooksLikeSymbolId(query))
        {
            var resolved = await ResolveSymbolIdAsync(solution, query, cancellationToken).ConfigureAwait(false);

            return resolved is null ? [] : [resolved];
        }

        var name = ExtractSimpleName(query);
        var symbols = new List<ISymbol>();

        foreach (var project in FilterProjects(
            state,
            projectFilter,
            projectPath ?? state.DefaultProjectPath,
            targetFramework ?? state.DefaultTargetFramework))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var declarations = await SymbolFinder
                .FindSourceDeclarationsAsync(
                    project,
                    name,
                    ignoreCase: true,
                    SymbolFilter.TypeAndMember,
                    cancellationToken)
                .ConfigureAwait(false);

            symbols.AddRange(declarations.Where(symbol =>
                MatchesKind(symbol, kind) && MatchesQuery(symbol, query)));
        }

        return symbols
            .Where(symbol => symbol.GetDocumentationCommentId() is not null)
            .GroupBy(symbol => CreateSymbolId(symbol, solution), StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(symbol => GetMatchRank(symbol, query))
            .ThenBy(symbol => symbol.ToDisplayString(), StringComparer.Ordinal)
            .ToArray();
    }

    internal static async Task<ISymbol?> ResolveSymbolIdAsync(
        Solution solution,
        string symbolId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbolId);

        if (TryParseSymbolId(symbolId, out var projectGuid, out var documentationId))
        {
            var project = solution.Projects.FirstOrDefault(candidate => candidate.Id.Id == projectGuid);

            if (project is null)
                return null;

            return await ResolveDocumentationIdAsync(project, documentationId, cancellationToken)
                .ConfigureAwait(false);
        }

        foreach (var project in solution.Projects.Where(project => project.Language == LanguageNames.CSharp))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var symbol = await ResolveDocumentationIdAsync(project, symbolId, cancellationToken)
                .ConfigureAwait(false);

            if (symbol is not null)
                return symbol;
        }

        return null;
    }

    internal static object CreateSymbolResult(ISymbol symbol, Solution solution, string root)
    {
        var project = GetProject(symbol, solution);

        return new
        {
            symbol_id = CreateSymbolId(symbol, solution),
            name = symbol.Name,
            display_name = symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat),
            kind = GetKind(symbol),
            project = project?.Name,
            project_path = project?.FilePath is null ?
                null :
                RoslynWorkspaceState.ToPortableRelativePath(root, project.FilePath),
            target_framework = project is null ? null : GetTargetFramework(project),
            declarations = symbol.Locations
                .Where(location => location.IsInSource)
                .Select(location => CreateLocationResult(location, solution, root))
                .Where(location => location is not null)
                .ToArray()
        };
    }

    internal static object? CreateLocationResult(Location location, Solution solution, string root)
    {
        if (!location.IsInSource ||
            location.SourceTree?.FilePath is not { Length: > 0 } path ||
            !IsPathInsideRoot(root, path))
            return null;

        var lineSpan = location.GetLineSpan();

        return new
        {
            file = RoslynWorkspaceState.ToPortableRelativePath(root, path),
            start_line = lineSpan.StartLinePosition.Line + 1,
            start_column = lineSpan.StartLinePosition.Character + 1,
            end_line = lineSpan.EndLinePosition.Line + 1,
            end_column = lineSpan.EndLinePosition.Character + 1,
            project = solution.GetDocument(location.SourceTree)?.Project.Name
        };
    }

    internal static object CreateWorkspaceMetadata(RoslynWorkspaceState state) =>
        new
        {
            loaded_from = state.LoadedPath,
            project_count = state.Solution.ProjectIds.Count,
            status = state.IsDegraded ? "degraded" : "healthy",
            results_complete = !state.IsDegraded,
            failure_count = state.FailureCount,
            diagnostics = state.Diagnostics
        };

    internal static NavigationScope CreateNavigationScope(
        RoslynWorkspaceState state,
        ISymbol symbol,
        string? projectPath,
        string? targetFramework)
    {
        var declaringProject = GetProject(symbol, state.Solution)
            ?? throw new InvalidOperationException("The resolved symbol does not belong to a loaded source project.");

        var effectiveProjectPath = projectPath
            ?? state.DefaultProjectPath
            ?? (declaringProject.FilePath is null ?
                null :
                RoslynWorkspaceState.ToPortableRelativePath(state.CodebaseRoot, declaringProject.FilePath));

        var effectiveTargetFramework = targetFramework
            ?? state.DefaultTargetFramework
            ?? GetTargetFramework(declaringProject);

        var roots = string.IsNullOrWhiteSpace(effectiveProjectPath) ?
            [declaringProject] :
            FilterProjects(state, null, effectiveProjectPath, effectiveTargetFramework).ToArray();

        if (roots.Length == 0)
            throw new InvalidOperationException(
                "No loaded C# project matches the requested navigation project_path and target_framework.");

        var portableProjectPath = effectiveProjectPath is null ?
            null :
            RoslynWorkspaceState.ToPortableRelativePath(
                state.CodebaseRoot,
                ResolveProjectPath(state.CodebaseRoot, effectiveProjectPath));

        var graph = state.Solution.GetProjectDependencyGraph();

        var projectIds = roots
            .SelectMany(root => graph.GetProjectsThatTransitivelyDependOnThisProject(root.Id).Append(root.Id))
            .ToHashSet();

        var projects = state.Solution.Projects
            .Where(project => project.Language == LanguageNames.CSharp && projectIds.Contains(project.Id))
            .ToImmutableHashSet();

        var documents = projects
            .SelectMany(project => project.Documents)
            .Where(document => document.FilePath is not null &&
                IsPathInsideRoot(state.CodebaseRoot, document.FilePath))
            .ToImmutableHashSet();

        return new NavigationScope(
            projects,
            documents,
            portableProjectPath,
            effectiveTargetFramework);
    }

    internal static object CreateScopeMetadata(NavigationScope scope, string root) =>
        new
        {
            project_path = scope.ProjectPath,
            target_framework = scope.TargetFramework,
            project_count = scope.Projects.Count,
            document_count = scope.Documents.Count,
            projects = scope.Projects
                .OrderBy(project => project.FilePath, StringComparer.Ordinal)
                .ThenBy(project => project.Name, StringComparer.Ordinal)
                .Select(project => new
                {
                    project.Name,
                    project_path = project.FilePath is null ?
                        null :
                        RoslynWorkspaceState.ToPortableRelativePath(root, project.FilePath),
                    target_framework = GetTargetFramework(project)
                })
                .ToArray()
        };

    internal static (int Offset, int Max) ValidatePage(int? offset, int? maxResults)
    {
        var resolvedOffset = offset ?? 0;

        if (resolvedOffset < 0)
            throw new ArgumentOutOfRangeException(nameof(offset), "Offset must not be negative.");

        return (resolvedOffset, Math.Clamp(maxResults ?? 50, 1, 200));
    }

    internal static string CreateSourceSymbolIdentity(ISymbol symbol)
    {
        var symbolIdentity = symbol.GetDocumentationCommentId()
            ?? symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        var sourcePaths = symbol.Locations
            .Where(location => location.IsInSource && location.SourceTree?.FilePath is not null)
            .Select(location => location.SourceTree!.FilePath)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

        return $"{symbolIdentity}|{string.Join(';', sourcePaths)}";
    }

    private static IEnumerable<Project> FilterProjects(
        RoslynWorkspaceState state,
        string? projectFilter,
        string? projectPath,
        string? targetFramework)
    {
        var projects = state.Solution.Projects.Where(project => project.Language == LanguageNames.CSharp);

        if (!string.IsNullOrWhiteSpace(projectFilter))
            projects = projects.Where(project =>
                project.Name.Contains(projectFilter, StringComparison.OrdinalIgnoreCase) ||
                (project.FilePath is not null &&
                    Path.GetFileName(project.FilePath).Contains(projectFilter, StringComparison.OrdinalIgnoreCase)));

        if (!string.IsNullOrWhiteSpace(projectPath))
        {
            var absoluteProjectPath = ResolveProjectPath(state.CodebaseRoot, projectPath);

            projects = projects.Where(project => project.FilePath is not null &&
                PathsEqual(project.FilePath, absoluteProjectPath));
        }

        if (!string.IsNullOrWhiteSpace(targetFramework))
            projects = projects.Where(project => ProjectMatchesTargetFramework(project, targetFramework));

        return projects;
    }

    private static string ResolveProjectPath(string root, string projectPath)
    {
        var absolutePath = Path.GetFullPath(
            Path.IsPathRooted(projectPath) ? projectPath : Path.Combine(root, projectPath));

        if (!IsPathInsideRoot(root, absolutePath))
            throw new ArgumentException("Project path must stay inside the codebase root.", nameof(projectPath));

        return absolutePath;
    }

    internal static bool ProjectMatchesTargetFramework(Project project, string targetFramework) =>
        GetTargetFramework(project)?.Equals(targetFramework.Trim(), StringComparison.OrdinalIgnoreCase) == true;

    internal static string? GetTargetFramework(Project project)
    {
        var open = project.Name.LastIndexOf('(');

        if (open >= 0 && project.Name.EndsWith(')'))
            return project.Name[(open + 1)..^1];

        if (project.OutputFilePath is not { Length: > 0 } outputPath)
            return null;

        return outputPath
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
            .Reverse()
            .FirstOrDefault(IsTargetFrameworkDirectoryName);
    }

    private static bool IsTargetFrameworkDirectoryName(string value) =>
        value.StartsWith("netstandard", StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith("netcoreapp", StringComparison.OrdinalIgnoreCase) ||
        (value.Length > 3 &&
            value.StartsWith("net", StringComparison.OrdinalIgnoreCase) &&
            char.IsDigit(value[3]));

    private static bool MatchesKind(ISymbol symbol, string? requestedKind)
    {
        if (string.IsNullOrWhiteSpace(requestedKind))
            return true;

        return GetKind(symbol).Equals(requestedKind, StringComparison.OrdinalIgnoreCase) ||
            symbol.Kind.ToString().Equals(requestedKind, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesQuery(ISymbol symbol, string query)
    {
        if (!query.Contains('.') && !query.Contains(':'))
            return symbol.Name.Equals(query, StringComparison.OrdinalIgnoreCase);

        var normalizedQuery = Normalize(query);
        var display = Normalize(symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat));
        var fullyQualified = Normalize(symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));

        return display.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase) ||
            fullyQualified.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase);
    }

    private static int GetMatchRank(ISymbol symbol, string query)
    {
        var normalizedQuery = Normalize(query);
        var display = Normalize(symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat));

        if (display.Equals(normalizedQuery, StringComparison.OrdinalIgnoreCase))
            return 0;

        if (display.EndsWith(normalizedQuery, StringComparison.OrdinalIgnoreCase))
            return 1;

        return 2;
    }

    private static Project? GetProject(ISymbol symbol, Solution solution)
    {
        var tree = symbol.Locations.FirstOrDefault(location => location.IsInSource)?.SourceTree;

        return tree is null ? null : solution.GetDocument(tree)?.Project;
    }

    private static string GetKind(ISymbol symbol) =>
        symbol switch
        {
            INamedTypeSymbol type => type.TypeKind.ToString().ToLowerInvariant(),
            IMethodSymbol method when method.MethodKind == MethodKind.Constructor => "constructor",
            _ => symbol.Kind.ToString().ToLowerInvariant()
        };

    private static bool LooksLikeSymbolId(string query) =>
        query.StartsWith(SymbolHandlePrefix, StringComparison.Ordinal) ||
        (query.Length > 2 &&
            query[1] == ':' &&
            "NTMFPE".Contains(query[0], StringComparison.Ordinal));

    private static string ExtractSimpleName(string query)
    {
        var value = query.Trim();
        var parameters = value.IndexOf('(');

        if (parameters >= 0)
            value = value[..parameters];

        var separator = Math.Max(value.LastIndexOf('.'), value.LastIndexOf(':'));

        if (separator >= 0)
            value = value[(separator + 1)..];

        var generic = value.IndexOfAny(['<', '`']);

        return generic >= 0 ? value[..generic] : value;
    }

    private static string Normalize(string value) =>
        value
            .Replace("global::", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal);

    private static string CreateSymbolId(ISymbol symbol, Solution solution)
    {
        var documentationId = symbol.GetDocumentationCommentId()
            ?? throw new InvalidOperationException("Only symbols with documentation IDs can be navigated.");

        var sourceTree = symbol.Locations.FirstOrDefault(location => location.IsInSource)?.SourceTree;
        var project = sourceTree is null ? null : solution.GetDocument(sourceTree)?.Project;

        if (project is null)
            throw new InvalidOperationException("The symbol's source project could not be identified.");

        var encodedDocumentationId = Convert
            .ToBase64String(Encoding.UTF8.GetBytes(documentationId))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

        return $"{SymbolHandlePrefix}{project.Id.Id:N}:{encodedDocumentationId}";
    }

    private static bool TryParseSymbolId(
        string symbolId,
        out Guid projectGuid,
        out string documentationId)
    {
        projectGuid = default;
        documentationId = string.Empty;

        if (!symbolId.StartsWith(SymbolHandlePrefix, StringComparison.Ordinal))
            return false;

        var separator = symbolId.IndexOf(':', SymbolHandlePrefix.Length);

        if (separator < 0 ||
            !Guid.TryParseExact(
                symbolId.AsSpan(SymbolHandlePrefix.Length, separator - SymbolHandlePrefix.Length),
                "N",
                out projectGuid))
            return false;

        try
        {
            var encoded = symbolId[(separator + 1)..]
                .Replace('-', '+')
                .Replace('_', '/');

            encoded = encoded.PadRight(encoded.Length + ((4 - encoded.Length % 4) % 4), '=');
            documentationId = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));

            return !string.IsNullOrWhiteSpace(documentationId);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static async Task<ISymbol?> ResolveDocumentationIdAsync(
        Project project,
        string documentationId,
        CancellationToken cancellationToken)
    {
        if (project.Language != LanguageNames.CSharp)
            return null;

        var compilation = await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);

        return compilation is null ?
            null :
            DocumentationCommentId.GetFirstSymbolForDeclarationId(documentationId, compilation);
    }

    internal static bool IsPathInsideRoot(string root, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var relativePath = Path.GetRelativePath(root, path);

        return !Path.IsPathRooted(relativePath) &&
            relativePath != ".." &&
            !relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
            !relativePath.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal);
    }

    internal static bool PathsEqual(string left, string right) =>
        Path
            .GetFullPath(left)
            .Equals(
                Path.GetFullPath(right),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
