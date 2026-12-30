using System.Text;

namespace AiAssertions.DeltaReview;

internal static class DeltaRenderer
{
    internal static PreparedDelta Render(IReadOnlyList<DeltaFile> files, int excluded)
    {
        var patch = new StringBuilder();
        var list = new StringBuilder();
        var boundary = 0;

        for (var index = 0; index < files.Count; index++)
        {
            var file = files[index];

            if (file.Boundary)
                boundary++;

            AppendSection(patch, file);
            AppendEntry(list, file, index + 1);
        }

        var notice = excluded == 0 && boundary == 0 ?
            string.Empty :
            $"Excluded file changes: {excluded}. Cross-boundary moves shown as metadata only: {boundary}. " +
            "This is a partial view of the PR. Assess only in-scope changes.";

        return new PreparedDelta(files, patch.ToString(), list.ToString(), notice);
    }

    private static void AppendEntry(StringBuilder list, DeltaFile file, int id)
    {
        list.Append(id).Append(' ').Append(char.ToUpperInvariant(file.Status[0])).Append(' ');

        if (file.Binary)
            list.Append("binary ");
        else if (!file.Boundary)
        {
            var added = file.Lines.Count(line => line.Text[0] == '+');
            var removed = file.Lines.Count(line => line.Text[0] == '-');

            list.Append('+').Append(added).Append(" -").Append(removed).Append(' ');
        }

        if (file.PreviousPath is not null)
            list.Append(GitPath.Quote(file.PreviousPath)).Append(" -> ");

        list.Append(GitPath.Quote(file.Path)).Append('\n');
    }

    private static void AppendSection(StringBuilder patch, DeltaFile file)
    {
        var left = GitPath.Quote("a/" + (file.PreviousPath ?? file.Path));
        var right = GitPath.Quote("b/" + file.Path);
        patch.Append("diff --git ").Append(left).Append(' ').Append(right).Append('\n');

        if (file.Boundary)
        {
            patch.Append(file.Status).Append(" (metadata only");

            if (file.Binary)
                patch.Append(", binary");

            patch.Append(")\n");

            return;
        }

        if (file.Status == "added")
        {
            left = "/dev/null";

            if (file.NewMode is not null)
                patch.Append("new file mode ").Append(file.NewMode).Append('\n');
        }
        else if (file.Status == "deleted")
        {
            right = "/dev/null";

            if (file.OldMode is not null)
                patch.Append("deleted file mode ").Append(file.OldMode).Append('\n');
        }
        else if (file.OldMode is not null)
        {
            patch.Append("old mode ").Append(file.OldMode).Append('\n');
            patch.Append("new mode ").Append(file.NewMode).Append('\n');
        }

        if (file.PreviousPath is not null)
        {
            patch.Append("rename from ").Append(GitPath.Quote(file.PreviousPath)).Append('\n');
            patch.Append("rename to ").Append(GitPath.Quote(file.Path)).Append('\n');
        }

        if (file.Binary)
            patch.Append("Binary files ").Append(left).Append(" and ").Append(right).Append(" differ\n");

        if (file.Lines.Count == 0)
            return;

        patch.Append("--- ").Append(left).Append("\n+++ ").Append(right).Append('\n');

        foreach (var line in file.Lines)
        {
            if (line.Header is not null)
                patch.Append(line.Header).Append('\n');

            patch.Append(line.Text).Append('\n');

            if (line.NoNewline)
                patch.Append(GitDiffParser.NoNewlineMarker).Append('\n');
        }
    }
}
