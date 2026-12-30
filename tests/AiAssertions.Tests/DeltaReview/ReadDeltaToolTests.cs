using System.Text;
using System.Text.Json;
using AiAssertions.Core.Tools.Abstractions;
using AiAssertions.DeltaReview;
using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests.DeltaReview;

public sealed class ReadDeltaToolTests
{
    [Fact]
    public async Task Split_hunks_preserve_both_line_numbers_and_skip_newline_markers()
    {
        // Arrange.
        using var repo = new DeltaFixture();
        await using var context = new ToolExecutionContext(repo.Root);

        const string diff = """
            diff --git a/F b/F
            --- a/F
            +++ b/F
            @@ -42,3 +42,2 @@
             context
            -removed
            -old
            \ No newline at end of file
            +new
            @@ -53 +52 @@
            -first
            +last
            """;

        var tool = new ReadDeltaTool(GitDiffParser.Parse(diff, repo.Root).Files);

        // Act.
        var first = await ReadAsync(tool, context, 0, 2);
        var second = await ReadAsync(tool, context, first.GetProperty("next_offset").GetInt32(), 2);
        var third = await ReadAsync(tool, context, second.GetProperty("next_offset").GetInt32(), 2);

        // Assert.
        first.GetProperty("content").GetString().Should().Be("@@ -42,2 +42,1 @@\n context\n-removed");
        second.GetProperty("content").GetString().Should().Be("@@ -44,1 +43,1 @@\n-old\n\\ No newline at end of file\n+new");
        third.GetProperty("content").GetString().Should().Be("@@ -53 +52 @@\n-first\n+last");
        third.GetProperty("has_more").GetBoolean().Should().BeFalse();
        third.GetProperty("next_offset").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Page_boundaries_prefer_complete_hunks()
    {
        // Arrange.
        using var repo = new DeltaFixture();
        await using var context = new ToolExecutionContext(repo.Root);
        var diff = DeltaFixture.Patch() + "@@ -8 +8 @@\n-old\n+new";
        var tool = new ReadDeltaTool(GitDiffParser.Parse(diff, repo.Root).Files);

        // Act.
        var page = await ReadAsync(tool, context, 0, 3);

        // Assert.
        page.GetProperty("next_offset").GetInt32().Should().Be(2);
        page.GetProperty("content").GetString().Should().EndWith("+Publish();");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Long_removed_lines_can_be_read_in_full_or_skipped(bool last)
    {
        // Arrange.
        using var repo = new DeltaFixture();
        await using var context = new ToolExecutionContext(repo.Root);
        var text = string.Concat(Enumerable.Repeat("😀abc", 20_000));
        var range = last ? "@@ -1 +0,0 @@" : "@@ -1 +1 @@";
        var diff = $"diff --git a/F b/F\n--- a/F\n+++ b/F\n{range}\n-{text}" + (last ? "" : "\n+next");
        var delta = GitDiffParser.Parse(diff, repo.Root);
        var tool = new ReadDeltaTool(delta.Files);
        var result = new StringBuilder();
        var pages = new List<JsonElement>();
        int? cursor = null;

        // Act.
        do
        {
            var page = await ReadAsync(tool, context, 0, 120, cursor);
            pages.Add(page);
            var content = page.GetProperty("content").GetString()!;
            result.Append(content.AsSpan(content.IndexOf('\n') + 2));
            cursor = page.GetProperty("next_char_offset").Deserialize<int?>();
        }
        while (cursor.HasValue && pages.Count < 10);

        // Assert.
        delta.FullDelta.Should().Contain(text);
        result.ToString().Should().Be(text);
        pages.Should().HaveCount(4);
        pages.All(page => page.GetProperty("content").GetString()!.Length <= 30_000).Should().BeTrue();
        pages.All(page => page.GetProperty("has_more").GetBoolean() == !last).Should().BeTrue();
        pages[0].GetProperty("content_truncated").GetBoolean().Should().BeTrue();
        pages[^1].GetProperty("content_truncated").GetBoolean().Should().BeFalse();
        pages[0].GetProperty("next_offset").Deserialize<int?>().Should().Be(last ? null : 1);
    }

    [Fact]
    public async Task Adjacent_long_lines_move_to_the_next_page_without_losing_text()
    {
        // Arrange.
        using var repo = new DeltaFixture();
        await using var context = new ToolExecutionContext(repo.Root);
        var text = new string('x', 20_000);
        var diff = $"diff --git a/F b/F\n--- a/F\n+++ b/F\n@@ -7 +7 @@\n-{text}\n+{text}";
        var tool = new ReadDeltaTool(GitDiffParser.Parse(diff, repo.Root).Files);

        // Act.
        var first = await ReadAsync(tool, context, 0, 120);
        var second = await ReadAsync(tool, context, first.GetProperty("next_offset").GetInt32(), 120);

        // Assert.
        first.GetProperty("content").GetString().Should().Be("@@ -7,1 +6,0 @@\n-" + text);
        second.GetProperty("content").GetString().Should().Be("@@ -7,0 +7,1 @@\n+" + text);
    }

    [Fact]
    public async Task Metadata_only_moves_cannot_expose_an_external_path_or_body()
    {
        // Arrange.
        using var repo = new DeltaFixture();
        await using var context = new ToolExecutionContext(repo.Payments);

        const string diff = """
            diff --git a/Source/Payments/F b/Outside
            rename from Source/Payments/F
            rename to Outside
            --- a/Source/Payments/F
            +++ b/Outside
            @@ -1 +1 @@
            -old
            +hidden
            """;

        var tool = new ReadDeltaTool(GitDiffParser.Parse(diff, repo.Payments).Files);

        // Act.
        var page = await ReadAsync(tool, context, 0, 120);

        // Assert.
        page.GetProperty("status").GetString().Should().Be("deleted");
        page.GetProperty("content").GetString().Should().BeEmpty();
        page.GetRawText().Should().NotContain("Outside").And.NotContain("hidden");
    }

    private static async Task<JsonElement> ReadAsync(
        ReadDeltaTool tool,
        ToolExecutionContext context,
        int offset,
        int limit,
        int? character = null)
    {
        var arguments = JsonSerializer.Serialize(new { file_id = 1, offset, limit, char_offset = character });
        var content = await tool.ExecuteAsync(arguments, context);

        return JsonSerializer.Deserialize<JsonElement>(content);
    }
}
