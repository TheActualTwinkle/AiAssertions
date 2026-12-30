using System.Text.Json;
using AiAssertions.Core.Models;

namespace AiAssertions.Tests.DeltaReview;

internal sealed class DeltaFixture : IDisposable
{
    private readonly TemporaryDirectory _directory = new();

    internal DeltaFixture()
    {
        Directory.CreateDirectory(Path.Combine(Root, ".git"));
        File.WriteAllText(Path.Combine(Root, "Shop.slnx"), "<Solution />");
        Directory.CreateDirectory(Payments);
    }

    internal string Root => _directory.Path;

    internal string Payments => _directory.File("Source/Payments");

    internal AiAssertionAgentBuilder Builder(RecordingClient client) =>
        new(client, Root);

    internal static string Patch(string path = "Source/Payments/Order.cs", string added = "Publish();") =>
        $"diff --git a/{path} b/{path}\n--- a/{path}\n+++ b/{path}\n@@ -1 +1 @@\n-Commit();\n+{added}\n";

    internal static AiModelResponse Read(int id = 1, string callId = "read", int? charOffset = null) =>
        new()
        {
            ToolCalls =
            [
                new AiToolCall
                {
                    Id = callId,
                    Name = "read_delta",
                    ArgumentsJson = JsonSerializer.Serialize(new { file_id = id, char_offset = charOffset })
                }
            ]
        };

    public void Dispose() =>
        _directory.Dispose();
}
