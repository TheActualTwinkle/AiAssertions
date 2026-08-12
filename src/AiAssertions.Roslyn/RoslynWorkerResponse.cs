using System.Text.Json.Serialization;

namespace AiAssertions.Roslyn;

internal sealed record RoslynWorkerResponse
{
    [JsonPropertyName("id")]
    public required long Id { get; init; }

    [JsonPropertyName("result_json")]
    public string? ResultJson { get; init; }

    [JsonPropertyName("error")]
    public string? Error { get; init; }
}
