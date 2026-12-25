namespace AiAssertions.Core.Tools.Codebase;

internal sealed class GitIgnoreMatcher
{
    private readonly IReadOnlyList<GitIgnoreRule> _rules;

    private GitIgnoreMatcher(IReadOnlyList<GitIgnoreRule> rules) =>
        _rules = rules;

    internal static GitIgnoreMatcher Load(string root)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        var ignoreFiles = Directory
            .EnumerateFiles(root, ".gitignore", options)
            .Select(path => new
            {
                Path = path,
                RelativePath = Path.GetRelativePath(root, path).Replace('\\', '/')
            })
            .Where(item => !PathSafety.IsIgnoredPath(item.RelativePath))
            .OrderBy(item => item.RelativePath.Count(character => character == '/'))
            .ThenBy(item => item.RelativePath, StringComparer.Ordinal)
            .ToArray();

        var rules = new List<GitIgnoreRule>();

        foreach (var ignoreFile in ignoreFiles)
        {
            if (rules.Count > 0 && new GitIgnoreMatcher(rules).IsIgnored(ignoreFile.RelativePath))
                continue;

            var baseDirectory = Path.GetDirectoryName(ignoreFile.RelativePath)?.Replace('\\', '/') ?? string.Empty;

            foreach (var rawLine in File.ReadLines(ignoreFile.Path))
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

                rules.Add(GitIgnoreRule.Create(baseDirectory, line));
            }
        }

        return new GitIgnoreMatcher(rules);
    }

    internal bool IsIgnored(string relativePath)
    {
        var normalizedPath = relativePath.Replace('\\', '/');
        var ignored = false;

        foreach (var rule in _rules)
            if (rule.Regex.IsMatch(normalizedPath))
                ignored = !rule.Negated;

        return ignored;
    }
}
