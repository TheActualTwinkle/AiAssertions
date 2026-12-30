using System.Collections.Immutable;
using AiAssertions.Core.Tools.Abstractions;
using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;

namespace AiAssertions.Roslyn;

internal sealed class RoslynWorkspaceState : IDisposable
{
    private const string ContextStateKey = "roslyn-workspace";
    private static readonly Lock RegistrationLock = new();

    private RoslynWorkspaceState(
        MSBuildWorkspace workspace,
        Solution solution,
        string codebaseRoot,
        string loadedPath,
        string? defaultProjectPath,
        string? defaultTargetFramework,
        RoslynWorkspaceHealth health)
    {
        Workspace = workspace;
        Solution = solution;
        CodebaseRoot = codebaseRoot;
        LoadedPath = loadedPath;
        DefaultProjectPath = defaultProjectPath;
        DefaultTargetFramework = defaultTargetFramework;
        Health = health;
    }

    internal MSBuildWorkspace Workspace { get; }

    internal Solution Solution { get; }

    internal string CodebaseRoot { get; }

    internal string LoadedPath { get; }

    internal string? DefaultProjectPath { get; }

    internal string? DefaultTargetFramework { get; }

    internal RoslynWorkspaceHealth Health { get; }

    internal static ValueTask<RoslynWorkspaceState> GetAsync(
        ToolExecutionContext context,
        RoslynToolConfiguration configuration,
        CancellationToken cancellationToken) =>
        context.GetOrAddStateAsync(
            $"{ContextStateKey}:{configuration.Identity}",
            token => new ValueTask<RoslynWorkspaceState>(LoadAsync(
                context.CodebaseRoot,
                configuration,
                token)),
            cancellationToken);

    public void Dispose() =>
        Workspace.Dispose();

    private static async Task<RoslynWorkspaceState> LoadAsync(
        string codebaseRoot,
        RoslynToolConfiguration configuration,
        CancellationToken cancellationToken)
    {
        EnsureMsBuildRegistered();

        var target = ResolveLoadTarget(codebaseRoot, configuration.WorkspacePath);
        var defaultProjectPath = ResolveOptionalProjectPath(codebaseRoot, configuration.ProjectPath);
        var health = new RoslynWorkspaceHealth();

        var workspace = MSBuildWorkspace.Create(new Dictionary<string, string>
        {
            ["AlwaysCompileMarkupFilesInSeparateDomain"] = "false"
        });

        workspace.SkipUnrecognizedProjects = true;
        workspace.LoadMetadataForReferencedProjects = false;
        workspace.RegisterWorkspaceFailedHandler(args => health.Report(args.Diagnostic));

        try
        {
            Solution solution;

            if (IsSolution(target))
                solution = await workspace
                    .OpenSolutionAsync(target, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            else
                solution = (await workspace
                    .OpenProjectAsync(target, cancellationToken: cancellationToken)
                    .ConfigureAwait(false))
                    .Solution;

            solution = RestrictNavigationScope(solution, codebaseRoot, health);
            solution = RemoveUnresolvedAnalyzerReferences(solution, health);

            ValidateDefaultProjectScope(
                solution,
                defaultProjectPath,
                configuration.TargetFramework);

            return new RoslynWorkspaceState(
                workspace,
                solution,
                codebaseRoot,
                ToPortableRelativePath(codebaseRoot, target),
                defaultProjectPath is null ?
                    null :
                    ToPortableRelativePath(codebaseRoot, defaultProjectPath),
                configuration.TargetFramework,
                health);
        }
        catch
        {
            workspace.Dispose();
            throw;
        }
    }

    private static Solution RestrictNavigationScope(Solution solution, string root, RoslynWorkspaceHealth health)
    {
        var original = solution;

        foreach (var project in original.Projects)
            if (!RoslynSymbolService.IsPathInsideRoot(root, project.FilePath))
                solution = solution.RemoveProject(project.Id);

        var excluded = solution.Projects
            .SelectMany(project => project.Documents)
            .Where(document => !RoslynSymbolService.IsPathInsideRoot(root, document.FilePath))
            .Select(document => document.Id)
            .ToImmutableArray();

        if (excluded.Length > 0)
            solution = solution.RemoveDocuments(excluded);

        if (solution != original)
            health.RestrictScope();

        return solution;
    }

    private static Solution RemoveUnresolvedAnalyzerReferences(
        Solution solution,
        RoslynWorkspaceHealth health)
    {
        foreach (var project in solution.Projects)
        {
            var resolvedReferences = project.AnalyzerReferences
                .Where(reference => reference.GetType().Name != "UnresolvedAnalyzerReference")
                .ToArray();

            var removedCount = project.AnalyzerReferences.Count - resolvedReferences.Length;

            if (removedCount == 0)
                continue;

            solution = solution.WithProjectAnalyzerReferences(project.Id, resolvedReferences);

            health.Add(
                $"Ignored {removedCount} unresolved analyzer reference(s) in project '{project.Name}'.");
        }

        return solution;
    }

    private static void EnsureMsBuildRegistered()
    {
        lock (RegistrationLock)
        {
            if (!MSBuildLocator.IsRegistered)
                MSBuildLocator.RegisterDefaults();
        }
    }

    private static string DiscoverLoadTarget(string root)
    {
        var topLevelSolutions = Directory
            .EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly)
            .Where(IsSolution)
            .Where(path => RoslynSymbolService.IsPathInsideRoot(root, path))
            .OrderBy(path => Path.GetExtension(path).Equals(".slnx", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(path => path, StringComparer.Ordinal)
            .ToArray();

        if (topLevelSolutions.Length > 0)
            return topLevelSolutions[0];

        var candidates = EnumerateProjectFiles(root)
            .Where(path => RoslynSymbolService.IsPathInsideRoot(root, path))
            .OrderBy(path => path.Count(character => character == Path.DirectorySeparatorChar))
            .ThenBy(path => IsSolution(path) ? 0 : 1)
            .ThenBy(path => path, StringComparer.Ordinal)
            .ToArray();

        return candidates.FirstOrDefault()
            ?? throw new InvalidOperationException(
                $"No .slnx, .sln, or .csproj file was found under '{root}'.");
    }

    private static string ResolveLoadTarget(string root, string? workspacePath)
    {
        if (string.IsNullOrWhiteSpace(workspacePath))
            return DiscoverLoadTarget(root);

        var target = Path.GetFullPath(
            Path.IsPathRooted(workspacePath) ?
                workspacePath :
                Path.Combine(root, workspacePath));

        if (!RoslynSymbolService.IsPathInsideRoot(root, target))
            throw new ArgumentException(
                "Roslyn workspace path must stay inside the codebase root.",
                nameof(workspacePath));

        if (!File.Exists(target))
            throw new FileNotFoundException("Roslyn workspace file was not found.", target);

        if (!IsSolution(target) &&
            !Path.GetExtension(target).Equals(".csproj", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(
                "Roslyn workspace path must reference a .slnx, .sln, or .csproj file.",
                nameof(workspacePath));

        return target;
    }

    private static string? ResolveOptionalProjectPath(string root, string? projectPath)
    {
        if (string.IsNullOrWhiteSpace(projectPath))
            return null;

        var target = Path.GetFullPath(
            Path.IsPathRooted(projectPath) ?
                projectPath :
                Path.Combine(root, projectPath));

        if (!RoslynSymbolService.IsPathInsideRoot(root, target))
            throw new ArgumentException(
                "Roslyn project path must stay inside the codebase root.",
                nameof(projectPath));

        if (!File.Exists(target))
            throw new FileNotFoundException("Roslyn project file was not found.", target);

        if (!Path.GetExtension(target).Equals(".csproj", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(
                "Roslyn project path must reference a .csproj file.",
                nameof(projectPath));

        return target;
    }

    private static void ValidateDefaultProjectScope(
        Solution solution,
        string? projectPath,
        string? targetFramework)
    {
        if (projectPath is null && string.IsNullOrWhiteSpace(targetFramework))
            return;

        var candidates = solution.Projects.Where(project => project.Language == LanguageNames.CSharp);

        if (projectPath is not null)
            candidates = candidates.Where(project =>
                project.FilePath is not null &&
                RoslynSymbolService.PathsEqual(project.FilePath, projectPath));

        if (!string.IsNullOrWhiteSpace(targetFramework))
            candidates = candidates.Where(project =>
                RoslynSymbolService.ProjectMatchesTargetFramework(project, targetFramework));

        if (!candidates.Any())
            throw new InvalidOperationException(
                "No loaded C# project matches the configured ProjectPath and TargetFramework scope.");
    }

    private static IEnumerable<string> EnumerateProjectFiles(string root)
    {
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.TryPop(out var directory))
        {
            IEnumerable<string> files;
            IEnumerable<string> directories;

            try
            {
                files = Directory.EnumerateFiles(directory, "*", options).ToArray();
                directories = Directory.EnumerateDirectories(directory, "*", options).ToArray();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
                if (IsSolution(file) || Path.GetExtension(file).Equals(".csproj", StringComparison.OrdinalIgnoreCase))
                    yield return file;

            foreach (var child in directories)
                if (Path.GetFileName(child) is not ("bin" or "obj" or ".git" or ".idea"))
                    pending.Push(child);
        }
    }

    private static bool IsSolution(string path) =>
        Path.GetExtension(path).Equals(".sln", StringComparison.OrdinalIgnoreCase) ||
        Path.GetExtension(path).Equals(".slnx", StringComparison.OrdinalIgnoreCase);

    internal static string ToPortableRelativePath(string root, string path) =>
        Path.GetRelativePath(root, path).Replace('\\', '/');
}
