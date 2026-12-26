namespace AiAssertions.Core.Tools.Codebase;

internal readonly record struct TextSearchMatch(string File, int Line, string Text, bool TextTruncated);
