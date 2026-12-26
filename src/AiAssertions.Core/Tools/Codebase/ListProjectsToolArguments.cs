using System.Text.Json.Serialization;

namespace AiAssertions.Core.Tools.Codebase;

internal sealed record ListProjectsToolArguments
{
    [JsonPropertyName("root")]
    public string? Root { get; init; }
}
