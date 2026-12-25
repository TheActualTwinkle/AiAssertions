using System.Text.Json.Serialization;

namespace AiAssertions.Core.Tools.Codebase;

internal sealed record FindFilesByNameToolArguments
{
    [JsonPropertyName("root")]
    public string? Root { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("include_ignored")]
    public bool IncludeIgnored { get; init; }

    [JsonPropertyName("max_results")]
    public int? MaxResults { get; init; }

    [JsonPropertyName("offset")]
    public int? Offset { get; init; }
}
