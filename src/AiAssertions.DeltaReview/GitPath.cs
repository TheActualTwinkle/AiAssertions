using System.Text;
using AiAssertions.Core.Tools.Codebase;

namespace AiAssertions.DeltaReview;

internal static class GitPath
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static string? ToScopedPath(string repository, string root, string path)
    {
        if (path.Length == 0 || path.Contains('\\') || path.Contains(':') || path.Any(char.IsControl) ||
            path.Split('/').Any(part => part is "" or "." or ".."))
            throw new InvalidDataException("Invalid repository-relative path in Git patch.");

        var full = Path.GetFullPath(path, repository);

        if (!PathSafety.IsInsideRoot(repository, full))
            throw new InvalidDataException("A patch path leads outside the repository.");

        if (!PathSafety.IsWithinDirectory(root, full) || !PathSafety.IsInsideRoot(root, full))
            return null;

        return PathSafety.GetPortableRelativePath(root, full);
    }

    internal static string Quote(string path) =>
        path.Contains('"') ? "\"" + path.Replace("\"", "\\\"") + "\"" : path;

    internal static string Decode(string value)
    {
        if (!value.StartsWith('"'))
            return value;

        if (value.Length < 2 || !value.EndsWith('"'))
            throw new InvalidDataException("Unterminated quoted Git path.");

        var bytes = new List<byte>();
        var end = value.Length - 1;

        for (var index = 1; index < end;)
        {
            var start = index;

            while (index < end && value[index] is not ('\\' or '"'))
                index++;

            bytes.AddRange(Utf8.GetBytes(value[start..index]));

            if (index == end)
                break;

            if (value[index] != '\\' || ++index >= end)
                throw new InvalidDataException("Invalid Git path escape.");

            if (value[index] is '"' or '\\')
                bytes.Add((byte)value[index++]);
            else
            {
                if (index + 3 > end || value[index] is < '0' or > '3' ||
                    value[index + 1] is < '0' or > '7' || value[index + 2] is < '0' or > '7')
                    throw new InvalidDataException("Invalid octal escape in Git path.");

                bytes.Add(Convert.ToByte(value.Substring(index, 3), 8));
                index += 3;
            }
        }

        try
        {
            return Utf8.GetString(bytes.ToArray());
        }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException("Git patch paths must be UTF-8.", error);
        }
    }
}
