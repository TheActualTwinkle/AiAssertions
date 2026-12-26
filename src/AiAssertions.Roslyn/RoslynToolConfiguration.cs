namespace AiAssertions.Roslyn;

internal sealed record RoslynToolConfiguration(
    string? WorkspacePath,
    string? ProjectPath,
    string? TargetFramework,
    bool IsolateProcess)
{
    internal static RoslynToolConfiguration Create(RoslynToolsOptions options) =>
        new(
            Normalize(options.WorkspacePath),
            Normalize(options.ProjectPath),
            Normalize(options.TargetFramework),
            options.IsolateProcess);

    internal string Identity => string.Join(
        "|",
        WorkspacePath ?? "<auto>",
        ProjectPath ?? "<symbol>",
        TargetFramework ?? "<auto>",
        IsolateProcess ? "worker" : "in-process");

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
