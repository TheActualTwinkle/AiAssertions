using System.Text.Json.Serialization;

namespace AiAssertions.Roslyn;

internal sealed record RoslynWorkerRequest
{
    [JsonPropertyName("id")]
    public required long Id { get; init; }

    [JsonPropertyName("tool")]
    public required string Tool { get; init; }

    [JsonPropertyName("arguments_json")]
    public required string ArgumentsJson { get; init; }

    [JsonPropertyName("codebase_root")]
    public required string CodebaseRoot { get; init; }

    [JsonPropertyName("workspace_path")]
    public string? WorkspacePath { get; init; }

    [JsonPropertyName("project_path")]
    public string? ProjectPath { get; init; }

    [JsonPropertyName("target_framework")]
    public string? TargetFramework { get; init; }
}
