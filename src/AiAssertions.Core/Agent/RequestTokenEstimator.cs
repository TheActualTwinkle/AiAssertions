using System.Text;
using System.Text.Json;
using AiAssertions.Core.Assertions;
using AiAssertions.Core.Models;

namespace AiAssertions.Core.Agent;

/// <summary>
/// Estimates only the part of a request without a provider count.
/// </summary>
internal static class RequestTokenEstimator
{
    private const double TextBytesPerToken = 4;
    private const double ToolBytesPerToken = 3.5;
    private const double LocalMargin = 1.07;
    private const int NumberedLineExtraBytes = 6;
    private const int MessageOverhead = 4;
    private const int CallOverhead = 10;
    private const int ToolOverhead = 18;

    // A previous prompt count does not include the next assistant turn. A single allowance
    // covers the observed gap between visible tool messages and metered prompt growth.
    private const int ToolTurnAllowance = 384;

    internal static int EstimateText(string text) =>
        EstimateBytes(TextSize(text));

    internal static int EstimateTools(IReadOnlyList<AiToolDefinition> definitions)
    {
        var tokens = 0;

        foreach (var tool in definitions)
        {
            var bytes = Encoding.UTF8.GetByteCount(tool.Name) +
                Encoding.UTF8.GetByteCount(tool.Description) +
                SchemaSize(tool.ParametersJsonSchema);

            tokens += ToolOverhead + EstimateBytes(bytes);
        }

        return tokens;
    }

    private static int SchemaSize(string schema)
    {
        // Providers embed a JSON object. Serializing the schema as a string counts escaped quotes twice.
        try
        {
            using var document = JsonDocument.Parse(schema);

            return JsonSerializer.SerializeToUtf8Bytes(document.RootElement, AssertionJson.Options).Length;
        }
        catch (JsonException)
        {
            // A custom provider may accept a non-standard schema.
            return Encoding.UTF8.GetByteCount(schema);
        }
    }

    internal static int EstimateMessages(IReadOnlyList<AiChatMessage> messages, int startIndex = 0)
    {
        var tokens = 0;
        var needsAllowance = false;

        for (var index = startIndex; index < messages.Count; index++)
        {
            var message = messages[index];
            tokens += EstimateMessage(message);
            needsAllowance |= message.ToolCalls is { Count: > 0 } && message.Continuation is null;
        }

        return startIndex > 0 && needsAllowance ? tokens + ToolTurnAllowance : tokens;
    }

    internal static int EstimateMessage(AiChatMessage message)
    {
        // Gemini replays the original parts, which already include all function calls.
        if (message.Continuation?.GeminiPartsJson is { } parts)
            return MessageOverhead + EstimateBytes(Encoding.UTF8.GetByteCount(parts));

        var bytes = Encoding.UTF8.GetByteCount(message.Role) +
            TextSize(message.Content) +
            TextSize(message.Continuation?.ReasoningContent ?? string.Empty) +
            Encoding.UTF8.GetByteCount(message.Name ?? string.Empty) +
            Encoding.UTF8.GetByteCount(message.ToolCallId ?? string.Empty);

        var tokens = MessageOverhead + EstimateBytes(bytes, message.Role == "tool");

        if (message.ToolCalls is null)
            return tokens;

        foreach (var call in message.ToolCalls)
        {
            var callBytes = Encoding.UTF8.GetByteCount(call.Id) +
                Encoding.UTF8.GetByteCount(call.Name) +
                Encoding.UTF8.GetByteCount(call.ArgumentsJson);

            tokens += CallOverhead + EstimateBytes(callBytes);
        }

        return tokens;
    }

    private static int TextSize(string text)
    {
        var bytes = Encoding.UTF8.GetByteCount(text);
        var spaces = 0;

        // Source indentation usually encodes as runs. Keep a cost for long runs.
        foreach (var character in text)
        {
            if (character != ' ')
            {
                spaces = 0;
                continue;
            }

            spaces++;

            if (spaces > 3 && spaces % 16 != 0)
                bytes--;
        }

        // Numbered source lines in JSON keep their escaped separators even in a text-only summary.
        // Allow extra tokens for the separator, line number and colon.
        var remaining = text.AsSpan();

        while (remaining.IndexOf(@"\n") is var index && index >= 0)
        {
            remaining = remaining[(index + 2)..];
            var digits = remaining.IndexOfAnyExceptInRange('0', '9');

            if (digits > 0 && remaining[digits] == ':')
                bytes += NumberedLineExtraBytes;
        }

        return bytes;
    }

    private static int EstimateBytes(int bytes, bool toolResult = false) =>
        (int)Math.Ceiling(bytes * LocalMargin / (toolResult ? ToolBytesPerToken : TextBytesPerToken));
}
