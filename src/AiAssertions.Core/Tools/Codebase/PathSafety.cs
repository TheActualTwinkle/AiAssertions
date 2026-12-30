using AiAssertions.Core.Tools.Abstractions;

namespace AiAssertions.Core.Tools.Codebase;

internal static class PathSafety
{
    internal static string GetPortableRelativePath(string root, string path) =>
        ToPortablePath(Path.GetRelativePath(root, path));

    internal static string ToPortablePath(string path) =>
        path.Replace('\\', '/');

    internal static (string Root, string? DiscoveredRoot) ResolveCodebaseRoot(
        string workingDirectory,
        string? configuredRoot)
    {
        if (configuredRoot is null)
            return (DiscoverRoot(workingDirectory), null);

        var discoveredRoot = Path.IsPathFullyQualified(configuredRoot) ? null : DiscoverRoot(workingDirectory);
        var root = discoveredRoot is null ?
            Path.GetFullPath(configuredRoot) :
            ResolveInsideRoot(discoveredRoot, configuredRoot);

        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Codebase root directory was not found: '{root}'.");

        return (Path.TrimEndingDirectorySeparator(root), discoveredRoot);
    }

    internal static string ResolveRoot(ToolExecutionContext context, string? requestedRoot) =>
        string.IsNullOrWhiteSpace(requestedRoot) ?
            context.CodebaseRoot :
            ResolveInsideRoot(context.CodebaseRoot, requestedRoot);

    internal static string ResolveInsideRoot(string root, string path)
    {
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, root));

        if (!IsInsideRoot(root, fullPath))
            throw new InvalidOperationException("The requested path is outside the project root.");

        return fullPath;
    }

    internal static bool IsWithinDirectory(string root, string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        return path.Equals(root, comparison) ||
            (path.StartsWith(root, comparison) &&
                (Path.EndsInDirectorySeparator(root) || path[root.Length] == Path.DirectorySeparatorChar));
    }

    internal static bool IsInsideRoot(string root, string path)
    {
        var fullPath = Path.GetFullPath(path);

        if (!IsWithinDirectory(root, fullPath))
            return false;

        var resolved = ResolvePhysicalPath(fullPath, root);

        return resolved == fullPath || IsWithinDirectory(ResolvePhysicalPath(root), resolved);
    }

    internal static string? FindRepositoryRoot(string root)
    {
        for (var directory = new DirectoryInfo(root); directory is not null; directory = directory.Parent)
            if (Path.Exists(Path.Combine(directory.FullName, ".git")))
                return directory.FullName;

        return null;
    }

    internal static string DiscoverRoot(string workingDirectory)
    {
        var directory = new DirectoryInfo(workingDirectory);

        while (directory is not null)
        {
            var hasSolutionMarker = directory.EnumerateFiles("*.sln", SearchOption.TopDirectoryOnly).Any() ||
                directory.EnumerateFiles("*.slnx", SearchOption.TopDirectoryOnly).Any();

            if (hasSolutionMarker)
                return directory.FullName;

            directory = directory.Parent;
        }

        directory = new DirectoryInfo(workingDirectory);

        while (directory is not null)
        {
            var hasRootMarker = directory.EnumerateFiles("*.csproj", SearchOption.TopDirectoryOnly).Any() ||
                Directory.Exists(Path.Combine(directory.FullName, ".git"));

            if (hasRootMarker)
                return directory.FullName;

            directory = directory.Parent;
        }

        return Path.GetFullPath(workingDirectory);
    }

    internal static bool IsIgnoredPath(string relativePath) =>
        relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(segment => IgnoredDirectoryNames.Contains(segment));

    private static string ResolvePhysicalPath(string path, string? start = null, int depth = 0)
    {
        if (depth > 40)
            throw new IOException("Too many symbolic links in the requested path.");

        var current = start ?? Path.GetPathRoot(path)!;

        foreach (var segment in Path.GetRelativePath(current, path).Split(Path.DirectorySeparatorChar))
        {
            if (segment == ".")
                continue;

            current = Path.Combine(current, segment);
            FileSystemInfo entry = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);

            if (!entry.Exists || (entry.Attributes & FileAttributes.ReparsePoint) == 0)
                continue;

            var target = entry.ResolveLinkTarget(returnFinalTarget: true)
                ?? throw new IOException("Could not resolve a symbolic link.");

            current = ResolvePhysicalPath(target.FullName, depth: depth + 1);
        }

        return current;
    }

    private static readonly HashSet<string> IgnoredDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        ".idea",
        ".vs",
        ".vscode",
        "bin",
        "obj",
        "node_modules"
    };
}
