using System.Globalization;
using System.Text.RegularExpressions;
using AiAssertions.Core.Tools.Codebase;

namespace AiAssertions.DeltaReview;

internal sealed partial class GitDiffParser(string[] lines)
{
    private const string SectionPrefix = "diff --git ";
    internal const string NoNewlineMarker = @"\ No newline at end of file";

    private int _index;

    internal static PreparedDelta Parse(string diff, string root)
    {
        var repository = PathSafety.FindRepositoryRoot(root)
            ?? throw new InvalidOperationException("Delta review requires a codebase inside a Git working tree (.git was not found).");

        var normalized = diff.TrimStart('\uFEFF').Replace("\r\n", "\n");
        var patch = (normalized.EndsWith('\n') ? normalized[..^1] : normalized).Split('\n');
        var parser = new GitDiffParser(patch);
        var files = new List<DeltaFile>();
        var excluded = 0;

        while (parser._index < patch.Length)
        {
            var file = parser.ReadSection(repository, root);

            if (file is null)
                excluded++;
            else
                files.Add(file);
        }

        return DeltaRenderer.Render(files, excluded);
    }

    private bool At(string prefix) =>
        _index < lines.Length && lines[_index].StartsWith(prefix, StringComparison.Ordinal);

    private string Take(string prefix)
    {
        if (!At(prefix))
            throw Invalid($"Expected '{prefix}'.");

        return lines[_index++][prefix.Length..];
    }

    private InvalidDataException Invalid(string message) =>
        new($"Invalid Git patch near line {_index + 1}. {message}");

    private DeltaFile? ReadSection(string repository, string root)
    {
        var header = Take(SectionPrefix);
        string? oldMode = null;
        string? newMode = null;
        string? renameFrom = null;
        string? renameTo = null;
        var added = false;
        var deleted = false;

        while (_index < lines.Length)
        {
            if (At("new file mode ") && newMode is null && oldMode is null)
            {
                added = true;
                newMode = ReadMode("new file mode ");
            }
            else if (At("deleted file mode ") && oldMode is null && newMode is null)
            {
                deleted = true;
                oldMode = ReadMode("deleted file mode ");
            }
            else if (At("old mode ") && oldMode is null && newMode is null)
            {
                oldMode = ReadMode("old mode ");
                newMode = ReadMode("new mode ");
            }
            else if (At("rename from ") && renameFrom is null)
            {
                renameFrom = GitPath.Decode(Take("rename from "));
                renameTo = GitPath.Decode(Take("rename to "));
            }
            else if (At("index ") || At("similarity index ") || At("dissimilarity index "))
                _index++;
            else
                break;
        }

        var (oldPath, newPath) = ParsePaths(header, renameFrom, renameTo);
        var scopedOld = GitPath.ToScopedPath(repository, root, oldPath);
        var scopedNew = oldPath == newPath ? scopedOld : GitPath.ToScopedPath(repository, root, newPath);
        var binary = false;
        var content = new List<DeltaLine>();

        if (At("--- "))
        {
            var before = GitPath.Decode(Take("--- ").TrimEnd('\t'));
            var after = GitPath.Decode(Take("+++ ").TrimEnd('\t'));
            added |= before == "/dev/null";
            deleted |= after == "/dev/null";

            if (before != (added ? "/dev/null" : "a/" + oldPath) ||
                after != (deleted ? "/dev/null" : "b/" + newPath))
                throw Invalid("File headers disagree with the section paths.");

            if (!At("@@ "))
                throw Invalid("Missing hunk after file headers.");

            while (At("@@ "))
                ReadHunk(content, added, deleted);
        }
        else if (At("Binary files "))
        {
            var summary = Take("Binary files ");
            var left = added ? "/dev/null" : "a/" + oldPath;
            var right = deleted ? "/dev/null" : "b/" + newPath;

            if (!summary.EndsWith(" differ", StringComparison.Ordinal) ||
                !MatchesPair(summary[..^7], " and ", left, right))
                throw Invalid("Binary file paths disagree with the section header.");

            binary = true;
        }
        else if (At("GIT binary patch"))
        {
            SkipBinaryPatch();
            binary = true;
        }
        else if (oldMode is null && newMode is null && renameFrom is null)
            throw Invalid("Missing file changes.");

        if ((added && deleted) || ((added || deleted) && renameFrom is not null))
            throw Invalid("Conflicting change types.");

        while (_index < lines.Length && lines[_index].Length == 0)
            _index++;

        if (_index < lines.Length && !At(SectionPrefix))
            throw Invalid("Unsupported section or incorrect hunk line counts.");

        if (scopedOld is null && scopedNew is null)
            return null;

        if (scopedOld is null || scopedNew is null)
            return new DeltaFile(
                scopedNew ?? scopedOld!,
                null,
                scopedOld is null ? "added" : "deleted",
                binary,
                true,
                scopedOld is null ? null : oldMode,
                scopedNew is null ? null : newMode,
                []);

        var status = renameFrom is not null ? "renamed" : added ? "added" : deleted ? "deleted" : "modified";

        return new DeltaFile(
            scopedNew,
            renameFrom is null ? null : scopedOld,
            status,
            binary,
            false,
            oldMode,
            newMode,
            content);
    }

    private string ReadMode(string prefix)
    {
        var mode = Take(prefix);

        if (mode.Length != 6 || mode.Any(c => c is < '0' or > '7'))
            throw Invalid("Malformed Git file mode.");

        return mode;
    }

    private (string OldPath, string NewPath) ParsePaths(string header, string? from, string? to)
    {
        if (from is not null && to is not null)
        {
            if (!MatchesPair(header, " ", "a/" + from, "b/" + to))
                throw Invalid("Rename paths disagree with the section header.");

            return (from, to);
        }

        // Without a rename Git prints the same path twice, even if it contains spaces.
        var middle = header.Length / 2;

        if (header.Length % 2 == 0 || header[middle] != ' ')
            throw Invalid("Expected matching a/ and b/ paths.");

        var first = GitPath.Decode(header[..middle]);
        var second = GitPath.Decode(header[(middle + 1)..]);

        if (!first.StartsWith("a/", StringComparison.Ordinal) || second != "b/" + first[2..])
            throw Invalid("Expected matching a/ and b/ paths.");

        return (first[2..], second[2..]);
    }

    private static bool MatchesPair(string text, string separator, string left, string right)
    {
        var boundary = left.Length;

        if (text.StartsWith('"'))
        {
            boundary = 1;

            while (boundary < text.Length && text[boundary] != '"')
                boundary += text[boundary] == '\\' ? 2 : 1;

            boundary++;
        }

        return boundary < text.Length &&
               text.AsSpan(boundary).StartsWith(separator, StringComparison.Ordinal) &&
               GitPath.Decode(text[..boundary]) == left &&
               GitPath.Decode(text[(boundary + separator.Length)..]) == right;
    }

    private void SkipBinaryPatch()
    {
        if (lines[_index++] != "GIT binary patch")
            throw Invalid("Malformed binary patch header.");

        do
        {
            if (!At("literal ") && !At("delta "))
                throw Invalid("Expected a binary block.");

            var block = lines[_index++];

            if (!int.TryParse(block.AsSpan(block.IndexOf(' ') + 1), NumberStyles.None, CultureInfo.InvariantCulture, out _))
                throw Invalid("Invalid binary block length.");

            var start = _index;

            while (_index < lines.Length && lines[_index].Length != 0 && !At(SectionPrefix))
            {
                var row = lines[_index++];
                var size = row[0] switch
                {
                    >= 'A' and <= 'Z' => row[0] - 'A' + 1,
                    >= 'a' and <= 'z' => row[0] - 'a' + 27,
                    _ => 0
                };

                if (size == 0 || row.Length != 1 + (size + 3) / 4 * 5)
                    throw Invalid("Invalid binary block.");
            }

            if (_index == start)
                throw Invalid("Empty binary block.");

            if (_index < lines.Length && lines[_index].Length == 0)
                _index++;
        }
        while (At("literal ") || At("delta "));
    }

    private void ReadHunk(List<DeltaLine> content, bool added, bool deleted)
    {
        var header = lines[_index++];
        var match = HunkHeader().Match(header);

        if (!match.Success)
            throw Invalid("Malformed hunk header.");

        var oldLine = Number(match.Groups[1]);
        var oldCount = Number(match.Groups[2]);
        var newLine = Number(match.Groups[3]);
        var newCount = Number(match.Groups[4]);

        if ((oldLine == 0 && oldCount > 0) || (newLine == 0 && newCount > 0) ||
            (added && oldCount > 0) || (deleted && newCount > 0) ||
            (oldCount == 0 && newCount == 0) || oldLine > int.MaxValue - Math.Max(oldCount, 1) ||
            newLine > int.MaxValue - Math.Max(newCount, 1))
            throw Invalid("Invalid hunk range.");

        // Store the next actual line on each side, even at a zero-length range.
        if (oldCount == 0)
            oldLine++;

        if (newCount == 0)
            newLine++;

        var first = true;

        while (oldCount > 0 || newCount > 0)
        {
            if (_index == lines.Length)
                throw Invalid("Incomplete hunk.");

            // Git can omit the space on blank context lines with diff.suppressBlankEmpty.
            var text = lines[_index++];

            if (text.Length == 0)
                text = " ";

            if (text[0] is not (' ' or '+' or '-'))
                throw Invalid("Incomplete hunk.");

            var noNewline = _index < lines.Length && lines[_index] == NoNewlineMarker;

            if (noNewline)
                _index++;

            content.Add(new DeltaLine(text, oldLine, newLine, first ? header : null, noNewline));
            first = false;

            if (text[0] != '+')
            {
                oldLine++;
                oldCount--;
            }

            if (text[0] != '-')
            {
                newLine++;
                newCount--;
            }

            if (oldCount < 0 || newCount < 0)
                throw Invalid("Hunk exceeds its declared range.");
        }
    }

    private int Number(Group group)
    {
        if (!group.Success)
            return 1;

        if (!int.TryParse(group.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            throw Invalid("Invalid hunk line number.");

        return value;
    }

    [GeneratedRegex(@"^@@ -([0-9]+)(?:,([0-9]+))? \+([0-9]+)(?:,([0-9]+))? @@(?: .*)?$")]
    private static partial Regex HunkHeader();
}
