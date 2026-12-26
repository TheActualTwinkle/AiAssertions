namespace AiAssertions.Core.Tools.Codebase;

internal sealed class GitIgnoreMatcher
{
    private readonly string _baseDirectory;
    private readonly List<GitIgnoreRule> _rules = [];
    private readonly Dictionary<string, bool> _ignoredDirectories = new(StringComparer.Ordinal);

    private GitIgnoreMatcher(string baseDirectory) =>
        _baseDirectory = baseDirectory;

    internal static GitIgnoreMatcher Load(string root, string? discoveredRoot)
    {
        var baseDirectory = FindRepositoryRoot(root) ?? discoveredRoot ?? root;
        var matcher = new GitIgnoreMatcher(baseDirectory);

        // Only consult ancestor ignore files. File discovery stays inside the selected root.
        var parents = new Stack<string>();

        for (var directory = new DirectoryInfo(root).Parent;
            directory is not null && PathSafety.IsWithinDirectory(baseDirectory, directory.FullName);
            directory = directory.Parent)
        {
            var file = new FileInfo(Path.Combine(directory.FullName, ".gitignore"));

            if (file.Exists && (file.Attributes & FileAttributes.ReparsePoint) == 0)
                parents.Push(file.FullName);
        }

        foreach (var file in parents)
            matcher.LoadRules(file);

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        var ignoreFiles = Directory
            .EnumerateFiles(root, ".gitignore", options)
            .Where(path => !PathSafety.IsIgnoredPath(Path.GetRelativePath(root, path)))
            .OrderBy(path => path.Count(character => character == Path.DirectorySeparatorChar))
            .ThenBy(path => path, StringComparer.Ordinal);

        foreach (var file in ignoreFiles)
            matcher.LoadRules(file);

        return matcher;
    }

    internal bool IsIgnored(string path) =>
        IsIgnored(PathSafety.GetPortableRelativePath(_baseDirectory, path), isDirectory: false);

    private bool IsIgnored(string relativePath, bool isDirectory)
    {
        var separator = relativePath.LastIndexOf('/');

        if (separator >= 0 && IsDirectoryIgnored(relativePath[..separator]))
            return true;

        for (var index = _rules.Count - 1; index >= 0; index--)
        {
            var rule = _rules[index];

            if ((isDirectory || !rule.DirectoryOnly) && rule.Regex.IsMatch(relativePath))
                return !rule.Negated;
        }

        return false;
    }

    private bool IsDirectoryIgnored(string directory)
    {
        // Rules load parent-first, so a directory's own rules cannot change its visibility.
        if (_ignoredDirectories.TryGetValue(directory, out var ignored))
            return ignored;

        ignored = IsIgnored(directory, isDirectory: true);
        _ignoredDirectories.Add(directory, ignored);

        return ignored;
    }

    private static string? FindRepositoryRoot(string root)
    {
        for (var directory = new DirectoryInfo(root); directory is not null; directory = directory.Parent)
            if (Path.Exists(Path.Combine(directory.FullName, ".git")))
                return directory.FullName;

        return null;
    }

    private void LoadRules(string path)
    {
        var directory = PathSafety.GetPortableRelativePath(_baseDirectory, Path.GetDirectoryName(path)!);

        if (directory != "." && IsDirectoryIgnored(directory))
            return;

        var baseDirectory = directory == "." ? string.Empty : directory;

        foreach (var rawLine in File.ReadLines(path))
        {
            var line = rawLine.TrimEnd();

            if (line.Length == 0)
                continue;

            if (line.StartsWith("\\#", StringComparison.Ordinal))
                line = line[1..];
            else if (line.StartsWith('#'))
                continue;

            var effectivePattern = line.StartsWith('!') ? line[1..] : line;

            if (effectivePattern.Trim('/').Length == 0)
                continue;

            _rules.Add(GitIgnoreRule.Create(baseDirectory, line));
        }
    }
}
