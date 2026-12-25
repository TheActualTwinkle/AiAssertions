using System.Text.Json;
using AiAssertions.Core.Tools.Abstractions;

namespace AiAssertions.Tests;

internal static class ToolTestExtensions
{
    internal static async Task<JsonElement> RunAsync(
        this IAiTool tool,
        ToolExecutionContext context,
        object arguments)
    {
        var json = await tool.ExecuteAsync(JsonSerializer.Serialize(arguments), context);

        return JsonSerializer.Deserialize<JsonElement>(json);
    }
}
