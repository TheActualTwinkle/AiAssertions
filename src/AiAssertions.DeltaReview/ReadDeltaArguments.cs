using System.Text.Json.Serialization;

namespace AiAssertions.DeltaReview;

internal sealed record ReadDeltaArguments
{
    [JsonPropertyName("file_id")]
    public int FileId { get; init; }

    public int Offset { get; init; }

    public int Limit { get; init; } = 120;

    [JsonPropertyName("char_offset")]
    public int? CharOffset { get; init; }
}
