using System.Text.RegularExpressions;

namespace AiAssertions.Core.Tools.Codebase;

internal sealed record GitIgnoreRule(bool Negated, Regex Regex)
{
    internal static GitIgnoreRule Create(string baseDirectory, string pattern)
    {
        var negated = pattern.StartsWith('!');
        if (negated)
            pattern = pattern[1..];
        else if (pattern.StartsWith("\\!", StringComparison.Ordinal))
            pattern = pattern[1..];

        var anchored = pattern.StartsWith('/');
        if (anchored)
            pattern = pattern[1..];

        var directoryOnly = pattern.EndsWith('/');
        pattern = pattern.TrimEnd('/');
        var hasSlash = pattern.Contains('/');
        var escapedBase = baseDirectory.Length == 0
            ? string.Empty
            : Regex.Escape(baseDirectory) + "/";
        var prefix = anchored || hasSlash
            ? "^" + escapedBase
            : "^" + escapedBase + "(?:.*/)?";
        var suffix = directoryOnly ? "/.*$" : "(?:/.*)?$";
        var options = RegexOptions.CultureInvariant;
        if (OperatingSystem.IsWindows())
            options |= RegexOptions.IgnoreCase;

        return new GitIgnoreRule(
            negated,
            new Regex(prefix + ConvertPattern(pattern) + suffix, options, TimeSpan.FromMilliseconds(100)));
    }

    private static string ConvertPattern(string pattern)
    {
        var expression = new System.Text.StringBuilder(pattern.Length * 2);

        for (var index = 0; index < pattern.Length; index++)
        {
            var character = pattern[index];
            if (character == '\\' && index + 1 < pattern.Length)
            {
                expression.Append(Regex.Escape(pattern[++index].ToString()));
                continue;
            }

            if (character == '*')
            {
                if (index + 1 < pattern.Length && pattern[index + 1] == '*')
                {
                    index++;
                    if (index + 1 < pattern.Length && pattern[index + 1] == '/')
                    {
                        index++;
                        expression.Append("(?:.*/)?");
                    }
                    else
                    {
                        expression.Append(".*");
                    }
                }
                else
                {
                    expression.Append("[^/]*");
                }

                continue;
            }

            if (character == '[')
            {
                var closingBracket = pattern.IndexOf(']', index + 1);
                if (closingBracket > index + 1)
                {
                    var characterClass = pattern[(index + 1)..closingBracket];
                    expression.Append('[');
                    if (characterClass.StartsWith('!'))
                    {
                        expression.Append('^');
                        characterClass = characterClass[1..];
                    }

                    foreach (var classCharacter in characterClass)
                        expression.Append(classCharacter switch
                        {
                            '\\' => @"\\",
                            ']' => @"\]",
                            '^' => @"\^",
                            _ => classCharacter.ToString()
                        });

                    expression.Append(']');
                    index = closingBracket;
                    continue;
                }
            }

            expression.Append(character == '?' ? "[^/]" : Regex.Escape(character.ToString()));
        }

        return expression.ToString();
    }
}
