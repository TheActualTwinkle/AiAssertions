using System.Text;
using AiAssertions.Core.Tools.Abstractions;
using AiAssertions.Core.Tools.Codebase;

namespace AiAssertions.DeltaReview;

internal sealed class ReadDeltaTool(IReadOnlyList<DeltaFile> files) : JsonTool<ReadDeltaArguments>
{
    private const int MaxContentChars = 30_000;

    public override string Name => "read_delta";

    public override string Description => """
        Read changes from the in-scope patch, including removed lines. File IDs start at 1 in patch or file list order.
        You may repeat a previously completed call when the original content is no longer available after conversation compaction and is necessary to evaluate the requirement.
        Do not request content that is already available in context.
        If content_truncated is true and you need the rest of the line, keep file_id and offset unchanged and pass next_char_offset as char_offset.
        Use next_offset to move to the next line instead. Metadata-only entries have no patch lines.
        """;

    public override string ParametersJsonSchema => """
        {
          "type": "object",
          "required": ["file_id"],
          "properties": {
            "file_id": {"type": "integer", "minimum": 1},
            "offset": {"type": "integer", "minimum": 0, "description": "Number of patch lines to skip, excluding headers and newline markers. Defaults to 0."},
            "limit": {"type": "integer", "minimum": 1, "maximum": 400, "description": "Lines to return. Defaults to 120."},
            "char_offset": {"type": "integer", "minimum": 0, "description": "Read only this line starting at a UTF-16 offset in its text, excluding the diff prefix."}
          }
        }
        """;

    protected override ValueTask<object> ExecuteAsync(
        ReadDeltaArguments arguments,
        ToolExecutionContext context,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (arguments.FileId < 1 || arguments.FileId > files.Count)
            throw new ArgumentOutOfRangeException(nameof(arguments), "Unknown file_id.");

        var file = files[arguments.FileId - 1];
        var lines = file.Lines;
        var start = arguments.Offset;

        if (start < 0 || start > lines.Count || arguments.Limit < 1)
            throw new ArgumentOutOfRangeException(nameof(arguments), "Invalid offset or limit.");

        var limit = Math.Min(400, arguments.Limit);
        var end = start + Math.Min(lines.Count - start, limit);
        var content = new StringBuilder();
        var next = start;
        int? nextChar = null;

        if (arguments.CharOffset is null)
            next = AppendPage(content, lines, start, end);

        if (arguments.CharOffset.HasValue || (start < end && next == start))
        {
            if (start == lines.Count)
                throw new ArgumentOutOfRangeException(nameof(arguments), "No line at this offset.");

            nextChar = AppendFragment(content, lines[start], arguments.CharOffset ?? 0);
            next = start + 1;
        }

        return ValueTask.FromResult<object>(new
        {
            file_id = arguments.FileId,
            file = file.Path,
            previous_path = file.PreviousPath,
            status = file.Status,
            binary = file.Binary,
            metadata_only = file.Boundary || file.Binary,
            old_mode = file.OldMode,
            new_mode = file.NewMode,
            offset = start,
            line_count = next - start,
            char_offset = arguments.CharOffset,
            content_truncated = nextChar.HasValue,
            next_char_offset = nextChar,
            has_more = next < lines.Count,
            next_offset = next < lines.Count ? next : (int?)null,
            content = content.ToString()
        });
    }

    private static int AppendPage(StringBuilder content, IReadOnlyList<DeltaLine> lines, int start, int end)
    {
        var index = start;

        while (index < end)
        {
            var first = lines[index];
            var stop = index;
            var oldCount = 0;
            var newCount = 0;
            var length = content.Length;
            var header = string.Empty;

            while (stop < end && (stop == index || lines[stop].Header is null))
            {
                var line = lines[stop];

                if (line.Text[0] != '+')
                    oldCount++;

                if (line.Text[0] != '-')
                    newCount++;

                var candidate = Header(first, oldCount, newCount);
                var complete = stop + 1 == lines.Count || lines[stop + 1].Header is not null;

                if (complete && first.Header is not null && first.Header.Length <= 500)
                    candidate = first.Header;

                length += line.Text.Length + 1 + (line.NoNewline ? GitDiffParser.NoNewlineMarker.Length + 1 : 0);

                if ((long)length + candidate.Length + (index == start ? 0 : 1) > MaxContentChars)
                    break;

                header = candidate;
                stop++;
            }

            // Start the next hunk on a fresh page if it cannot fit here.
            if (stop == index || (index > start && stop < lines.Count && lines[stop].Header is null))
                break;

            if (index > start)
                content.Append('\n');

            content.Append(header);

            while (index < stop)
            {
                var line = lines[index++];
                content.Append('\n').Append(line.Text);

                if (line.NoNewline)
                    content.Append('\n').Append(GitDiffParser.NoNewlineMarker);
            }

            if (index < lines.Count && lines[index].Header is null)
                break;
        }

        return index;
    }

    private static int? AppendFragment(StringBuilder content, DeltaLine line, int offset)
    {
        var text = line.Text.AsSpan(1);

        if (offset < 0 || offset > text.Length || (offset < text.Length && char.IsLowSurrogate(text[offset])))
            throw new ArgumentOutOfRangeException(nameof(offset), "Invalid char_offset.");

        content.Append(Header(line, line.Text[0] == '+' ? 0 : 1, line.Text[0] == '-' ? 0 : 1));
        content.Append('\n').Append(line.Text[0]);

        var suffix = line.NoNewline ? GitDiffParser.NoNewlineMarker.Length + 1 : 0;
        var count = Math.Min(text.Length - offset, MaxContentChars - content.Length - suffix);

        if (count > 0 && char.IsHighSurrogate(text[offset + count - 1]))
            count--;

        content.Append(text.Slice(offset, count));

        if (offset + count < text.Length)
            return offset + count;

        if (line.NoNewline)
            content.Append('\n').Append(GitDiffParser.NoNewlineMarker);

        return null;
    }

    private static string Header(DeltaLine first, int oldCount, int newCount)
    {
        var oldStart = oldCount == 0 ? first.OldLine - 1 : first.OldLine;
        var newStart = newCount == 0 ? first.NewLine - 1 : first.NewLine;

        return $"@@ -{oldStart},{oldCount} +{newStart},{newCount} @@";
    }
}
