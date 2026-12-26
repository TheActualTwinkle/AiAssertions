namespace AiAssertions.Roslyn;

/// <summary>
/// Configures Roslyn-backed code navigation tools.
/// </summary>
public sealed record RoslynToolsOptions
{
    /// <summary>
    /// Gets or sets the solution or C# project to load, relative to the codebase root or as an absolute path
    /// inside that root. When omitted, the package discovers a solution or project automatically.
    /// </summary>
    public string? WorkspacePath { get; set; }

    /// <summary>
    /// Gets or sets an exact C# project path used as the default semantic scope. The path is relative to the
    /// codebase root or absolute inside it. When omitted, navigation derives its scope from the resolved symbol.
    /// </summary>
    public string? ProjectPath { get; set; }

    /// <summary>
    /// Gets or sets the preferred target framework for multi-targeted projects, for example <c>net10.0</c>.
    /// </summary>
    public string? TargetFramework { get; set; }

    /// <summary>
    /// Gets or sets whether Roslyn runs in a worker process so compiler failures cannot terminate the assertion
    /// process. Enabled by default.
    /// </summary>
    public bool IsolateProcess { get; set; } = true;
}
