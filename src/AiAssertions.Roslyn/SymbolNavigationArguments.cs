using System.Text.Json.Serialization;

namespace AiAssertions.Roslyn;

internal sealed record SymbolNavigationArguments
{
    [JsonPropertyName("symbol_id")]
    public string? SymbolId { get; init; }

    [JsonPropertyName("max_results")]
    public int? MaxResults { get; init; }

    [JsonPropertyName("offset")]
    public int? Offset { get; init; }

    [JsonPropertyName("project_path")]
    public string? ProjectPath { get; init; }

    [JsonPropertyName("target_framework")]
    public string? TargetFramework { get; init; }
}
