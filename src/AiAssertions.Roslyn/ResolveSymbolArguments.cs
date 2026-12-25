using System.Text.Json.Serialization;

namespace AiAssertions.Roslyn;

internal sealed record ResolveSymbolArguments
{
    [JsonPropertyName("query")]
    public string? Query { get; init; }

    [JsonPropertyName("kind")]
    public string? Kind { get; init; }

    [JsonPropertyName("project")]
    public string? Project { get; init; }

    [JsonPropertyName("project_path")]
    public string? ProjectPath { get; init; }

    [JsonPropertyName("target_framework")]
    public string? TargetFramework { get; init; }

    [JsonPropertyName("max_results")]
    public int? MaxResults { get; init; }
}
