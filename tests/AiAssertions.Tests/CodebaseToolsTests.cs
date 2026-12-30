using System.Diagnostics;
using System.Text.Json;
using AiAssertions.Core.Tools.Abstractions;
using AiAssertions.Core.Tools.Codebase;
using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests;

public sealed class CodebaseToolsTests
{
    [Fact]
    public async Task Unicode_file_pages_retain_readable_text_and_pagination()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        await File.WriteAllTextAsync(directory.File("README.md"), "First\nCafé\nThird");
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        // Act.
        var json = await new ReadFileTool()
            .ExecuteAsync(
                """{"path":"README.md","start_line":2,"line_count":1}""",
                context);

        // Assert.
        json.Should().Contain("Café");
        var page = JsonSerializer.Deserialize<JsonElement>(json);
        page.GetProperty("content").GetString().Should().Be("2: Café");
        page.GetProperty("total_lines").GetInt32().Should().Be(3);
        page.GetProperty("next_start_line").GetInt32().Should().Be(3);
    }

    [Theory]
    [InlineData("files")]
    [InlineData("names")]
    [InlineData("text")]
    public async Task Ignored_files_require_explicit_discovery(string search)
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        await File.WriteAllTextAsync(directory.File(".gitignore"), "*.txt");
        await File.WriteAllTextAsync(directory.File("item-hidden.txt"), "needle");
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        // Act.
        var defaults = await SearchAsync(context, search);
        var all = await SearchAsync(context, search, includeIgnored: true);

        // Assert.
        defaults.Should().NotContain("item-hidden.txt");
        all.Should().Contain("item-hidden.txt");
    }

    [Fact]
    public async Task Project_discovery_honors_exceptions_to_ignore_rules()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        await File.WriteAllTextAsync(directory.File(".gitignore"), "*.csproj\n!App.csproj");
        await File.WriteAllTextAsync(directory.File("App.csproj"), "<Project />");
        await File.WriteAllTextAsync(directory.File("Ignored.csproj"), "<Project />");
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        // Act.
        var projects = await new ListProjectsTool().ExecuteAsync("{}", context);

        // Assert.
        projects.Should().Contain("App.csproj").And.NotContain("Ignored.csproj");
    }

    [Fact]
    public async Task Explicit_paths_allow_reading_ignored_files()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        await File.WriteAllTextAsync(directory.File(".gitignore"), "private.txt");
        await File.WriteAllTextAsync(directory.File("private.txt"), "private content");
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        // Act.
        var page = await new ReadFileTool().RunAsync(context, new { path = "private.txt" });

        // Assert.
        page.GetProperty("content").GetString().Should().Contain("private content");
    }

    [Fact]
    public async Task Ide_files_remain_hidden_even_when_ignored_files_are_requested()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        Directory.CreateDirectory(directory.File(".idea"));
        await File.WriteAllTextAsync(directory.File(".idea/shelf.txt"), "shelf");
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        // Act.
        var files = await SearchAsync(context, "files", includeIgnored: true);

        // Assert.
        files.Should().NotContain(".idea/shelf.txt");
    }

    [Fact]
    public async Task Plain_text_search_treats_pipes_literally_within_the_requested_scope()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        Directory.CreateDirectory(directory.File("docs"));
        Directory.CreateDirectory(directory.File("other"));
        await File.WriteAllTextAsync(directory.File("docs/literal.txt"), "alpha|beta");
        await File.WriteAllTextAsync(directory.File("docs/alpha.txt"), "alpha");
        await File.WriteAllTextAsync(directory.File("other/literal.txt"), "alpha|beta");
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        var search = new SearchTextTool();
        var options = new { query = "alpha|beta", path = "docs", glob = "*.txt", use_regex = false };

        // Act.
        var literal = await search.RunAsync(context, options);
        var regex = await search.RunAsync(context, options with { use_regex = true });

        // Assert.
        FileNames(literal).Should().Equal("docs/literal.txt");
        FileNames(regex).Should().BeEquivalentTo("docs/literal.txt", "docs/alpha.txt");
    }

    [Fact]
    public async Task File_results_use_portable_paths()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        Directory.CreateDirectory(directory.File("nested"));
        await File.WriteAllTextAsync(directory.File("nested/file.txt"), "needle");
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        // Act.
        var files = await new SearchFilesTool().RunAsync(context, new { });
        var names = await new FindFilesByNameTool().RunAsync(context, new { name = "file" });
        var text = await new SearchTextTool().RunAsync(context, new { query = "needle" });
        var page = await new ReadFileTool().RunAsync(context, new { path = "nested/file.txt" });

        // Assert.
        FileNames(files).Should().Equal("nested/file.txt");
        FileNames(names).Should().Equal("nested/file.txt");
        FileNames(text).Should().Equal("nested/file.txt");
        page.GetProperty("file").GetString().Should().Be("nested/file.txt");
    }

    [Fact]
    public async Task Search_finds_matches_beyond_two_megabytes()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        var content = string.Concat(new string('x', (2 * 1024 * 1024) + 1), "\nneedle-after-two-megabytes\n");
        await File.WriteAllTextAsync(directory.File("large.txt"), content);
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        // Act.
        var json = await new SearchTextTool()
            .ExecuteAsync(
                """{"query":"needle-after-two-megabytes","extension":".txt"}""",
                context);

        // Assert.
        using var result = JsonDocument.Parse(json);
        var matches = result.RootElement.GetProperty("matches");
        matches.GetArrayLength().Should().Be(1);
        matches[0].GetProperty("file").GetString().Should().Be("large.txt");
    }

    [Fact]
    public async Task Ignored_ancestor_names_do_not_hide_the_project_root()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        var project = directory.File(".cache/project");
        Directory.CreateDirectory(project);
        await File.WriteAllTextAsync(Path.Combine(project, "visible.txt"), "visible");
        await using var context = new ToolExecutionContext(project, project);

        // Act.
        var json = await new SearchFilesTool().ExecuteAsync("{}", context);

        // Assert.
        json.Should().Contain("visible.txt");
    }

    [Fact]
    public async Task Search_works_without_ripgrep()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();

        await File.WriteAllTextAsync(directory.File("document.txt"), "needle");
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);
        var search = new SearchTextTool(directory.File("missing-rg"));

        // Act.
        var result = await search.RunAsync(context, new { query = "needle" });

        // Assert.
        var match = result.GetProperty("matches").EnumerateArray().Should().ContainSingle().Which;
        match.GetProperty("file").GetString().Should().Be("document.txt");
        match.GetProperty("line").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task Recursive_globs_match_zero_or_more_directories()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        Directory.CreateDirectory(directory.File("Source/Nested"));
        await File.WriteAllTextAsync(directory.File("Source/Root.cs"), "needle");
        await File.WriteAllTextAsync(directory.File("Source/Nested/Child.cs"), "needle");
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        // Act.
        var files = await new SearchFilesTool().RunAsync(context, new { glob = "Source/**/*.cs" });
        var matches = await new SearchTextTool().RunAsync(context, new { query = "needle", glob = "Source/**/*.cs" });

        // Assert.
        string[] expected = ["Source/Root.cs", "Source/Nested/Child.cs"];
        FileNames(files).Should().BeEquivalentTo(expected);
        FileNames(matches).Should().BeEquivalentTo(expected);
    }

    [Theory]
    [InlineData("files")]
    [InlineData("text")]
    [InlineData("regex")]
    public async Task Extensions_without_dots_filter_search_results(string search)
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        await File.WriteAllTextAsync(directory.File("match.txt"), "needle");
        await File.WriteAllTextAsync(directory.File("other.md"), "needle");
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        // Act.
        var files = await SearchAsync(context, search, extension: "txt");

        // Assert.
        files.Should().Equal("match.txt");
    }

    [Fact]
    public async Task Nested_ignore_rules_apply_to_discovery_by_default()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        Directory.CreateDirectory(directory.File("src/generated"));

        await File.WriteAllTextAsync(
            directory.File("src/.gitignore"),
            "generated/\ncache/\n*.tmp\n!important.tmp\nfile[0-9].log\n");

        await File.WriteAllTextAsync(directory.File("src/visible.txt"), "visible");
        await File.WriteAllTextAsync(directory.File("src/cache"), "a file, not an ignored directory");
        await File.WriteAllTextAsync(directory.File("src/generated/hidden.txt"), "hidden");
        await File.WriteAllTextAsync(directory.File("src/hidden.tmp"), "hidden");
        await File.WriteAllTextAsync(directory.File("src/important.tmp"), "important");
        await File.WriteAllTextAsync(directory.File("src/file7.log"), "hidden");
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        // Act.
        var defaults = (await SearchAsync(context, "files")).ToArray();
        var all = await SearchAsync(context, "files", includeIgnored: true);

        // Assert.
        string[] ignored = ["src/generated/hidden.txt", "src/hidden.tmp", "src/file7.log"];
        defaults.Should().Contain(["src/visible.txt", "src/cache", "src/important.tmp"]);
        defaults.Should().NotIntersectWith(ignored);
        all.Should().Contain(ignored);
    }

    [Theory]
    [InlineData("list_projects")]
    [InlineData("find_files_by_name")]
    [InlineData("search_files")]
    [InlineData("read_file")]
    [InlineData("search_text")]
    public async Task Built_in_tools_can_only_narrow_the_selected_root(string name)
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        var root = Directory.CreateDirectory(directory.File("src"));
        Directory.CreateDirectory(directory.File("src/App"));
        await File.WriteAllTextAsync(directory.File("src/App/Inside.csproj"), "needle");
        await File.WriteAllTextAsync(directory.File("Outside.csproj"), "needle");
        await using var context = new ToolExecutionContext(directory.Path, root.FullName);
        var tool = DefaultCodebaseTools.Create().Single(candidate => candidate.Name == name);
        var arguments = new
        {
            name = ".csproj",
            path = name == "read_file" ? "Inside.csproj" : ".",
            query = "needle",
            root = "App",
            include_ignored = true
        };

        // Act.
        var inside = await tool.RunAsync(context, arguments);
        var widen = () => tool.RunAsync(context, arguments with { root = directory.Path });

        // Assert.
        inside.ToString().Should().Contain("Inside.csproj").And.NotContain("Outside.csproj");
        await widen.Should().ThrowAsync<InvalidOperationException>();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task File_paths_cannot_reach_a_sibling_with_a_similar_name(bool absolute)
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        var root = Directory.CreateDirectory(directory.File("src"));
        Directory.CreateDirectory(directory.File("src-extra"));
        var sibling = directory.File("src-extra/Other.cs");
        await File.WriteAllTextAsync(sibling, "outside");
        await using var context = new ToolExecutionContext(directory.Path, root.FullName);
        var path = absolute ? sibling : "../src-extra/Other.cs";

        // Act.
        var read = () => new ReadFileTool().RunAsync(context, new { path });
        var search = () => new SearchTextTool().RunAsync(context, new { path, query = "outside" });

        // Assert.
        await read.Should().ThrowAsync<InvalidOperationException>();
        await search.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task A_nested_root_honors_the_repository_ignore_rules_without_listing_siblings()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        await InitializeRepositoryAsync(directory.Path);
        var root = Directory.CreateDirectory(directory.File("src")).FullName;
        await File.WriteAllTextAsync(directory.File(".gitignore"), "/src/private.txt");
        await File.WriteAllTextAsync(directory.File("src/public.txt"), "needle");
        await File.WriteAllTextAsync(directory.File("src/private.txt"), "needle");
        await File.WriteAllTextAsync(directory.File("outside.txt"), "needle");
        await using var context = new ToolExecutionContext(directory.Path, root);

        // Act.
        var visible = await SearchAsync(context, "files");
        var all = await SearchAsync(context, "files", includeIgnored: true);

        // Assert.
        visible.Should().Equal("public.txt");
        all.Should().BeEquivalentTo("private.txt", "public.txt");
    }

    [Theory]
    [InlineData(false, "rg")]
    [InlineData(false, "unavailable-ripgrep")]
    [InlineData(true, "rg")]
    [InlineData(true, "unavailable-ripgrep")]
    public async Task Searches_exclude_external_links_even_when_ignored_files_are_requested(bool git, string executable)
    {
        // Arrange.
        if (OperatingSystem.IsWindows())
            return;

        using var directory = new TemporaryDirectory();
        var root = Directory.CreateDirectory(directory.File("src")).FullName;

        if (git)
            await InitializeRepositoryAsync(root);

        await File.WriteAllTextAsync(directory.File("src/.gitignore"), "*.txt");
        await File.WriteAllTextAsync(directory.File("src/inside.txt"), "needle");
        await File.WriteAllTextAsync(directory.File("outside.txt"), "needle");
        File.CreateSymbolicLink(directory.File("src/link.txt"), directory.File("outside.txt"));
        await using var context = new ToolExecutionContext(directory.Path, root);
        var search = new SearchTextTool(executable);

        // Act.
        var files = await new SearchFilesTool().RunAsync(context, new { extension = ".txt", include_ignored = true });
        var matches = await search.RunAsync(context, new { query = "needle", include_ignored = true });

        // Assert.
        FileNames(files).Should().Equal("inside.txt");
        FileNames(matches).Should().Equal("inside.txt");
    }

    [Fact]
    public async Task Symbolic_links_cannot_escape_the_project_root()
    {
        // Arrange.
        if (OperatingSystem.IsWindows())
            return;

        using var directory = new TemporaryDirectory();
        using var outside = new TemporaryDirectory();
        await File.WriteAllTextAsync(outside.File("secret.txt"), "secret");
        Directory.CreateSymbolicLink(directory.File("outside-link"), outside.Path);
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        // Act.
        var action = () => new ReadFileTool()
            .ExecuteAsync(
                """{"path":"outside-link/secret.txt"}""",
                context)
            .AsTask();

        // Assert.
        await action
            .Should()
            .ThrowAsync<InvalidOperationException>()
            .WithMessage("*outside the project root*");
    }

    [Theory]
    [InlineData("files")]
    [InlineData("names")]
    [InlineData("text")]
    public async Task Search_pages_cover_every_matching_file_once(string search)
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        var files = Enumerable.Range(1, 5).Select(index => $"item-{index}.txt").ToArray();

        foreach (var file in files)
            await File.WriteAllTextAsync(directory.File(file), "needle");

        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        // Act.
        var first = await ReadPageAsync(context, search, offset: 0);
        var second = await ReadPageAsync(context, search, first.GetProperty("next_offset").GetInt32());
        var last = await ReadPageAsync(context, search, second.GetProperty("next_offset").GetInt32());

        // Assert.
        AssertPage(first, 0, 2);
        AssertPage(second, 2, 4);
        last.GetProperty("has_more").GetBoolean().Should().BeFalse();
        last.GetProperty("next_offset").ValueKind.Should().Be(JsonValueKind.Null);
        JsonElement[] pages = [first, second, last];
        pages.SelectMany(FileNames).Should().BeEquivalentTo(files);
    }

    [Fact]
    public async Task Long_lines_preserve_the_text_around_the_match()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        var line = string.Concat(new string('x', 1_000_000), "needle-at-the-end");
        await File.WriteAllTextAsync(directory.File("large-line.txt"), line);
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        // Act.
        var searchJson = await new SearchTextTool()
            .ExecuteAsync(
                """{"query":"needle-at-the-end"}""",
                context);

        var readJson = await new ReadFileTool()
            .ExecuteAsync(
                """{"path":"large-line.txt"}""",
                context);

        // Assert.
        using var search = JsonDocument.Parse(searchJson);
        using var read = JsonDocument.Parse(readJson);
        var match = search.RootElement.GetProperty("matches")[0];
        var matchText = match.GetProperty("text").GetString();
        matchText.Should().Contain("needle-at-the-end");
        matchText.Length.Should().BeLessThanOrEqualTo(500);
        match.GetProperty("text_truncated").GetBoolean().Should().BeTrue();
        read.RootElement.GetProperty("content").GetString()!.Length.Should().BeLessThan(1_100);
        read.RootElement.GetProperty("content_truncated").GetBoolean().Should().BeTrue();
        read.RootElement.GetProperty("truncated_line_count").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task File_pages_continue_after_the_output_limit()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        var lines = Enumerable.Range(1, 100).Select(index => $"{index} {new string('x', 900)}");
        await File.WriteAllLinesAsync(directory.File("many-lines.txt"), lines);
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        // Act.
        var json = await new ReadFileTool()
            .ExecuteAsync(
                """{"path":"many-lines.txt","line_count":100}""",
                context);

        // Assert.
        using var result = JsonDocument.Parse(json);
        result.RootElement.GetProperty("content").GetString()!.Length.Should().BeLessThanOrEqualTo(30_000);
        result.RootElement.GetProperty("content_truncated").GetBoolean().Should().BeTrue();
        result.RootElement.GetProperty("has_more").GetBoolean().Should().BeTrue();

        result.RootElement
            .GetProperty("next_start_line")
            .GetInt32()
            .Should()
            .Be(result.RootElement.GetProperty("end_line").GetInt32() + 1);
    }

    private static async Task InitializeRepositoryAsync(string root)
    {
        using var init = Process.Start(new ProcessStartInfo("git")
        {
            ArgumentList = { "init", "--quiet", root },
            UseShellExecute = false
        })!;

        await init.WaitForExitAsync();
        init.ExitCode.Should().Be(0);
    }

    private static void AssertPage(JsonElement page, int offset, int nextOffset)
    {
        FileNames(page).Should().HaveCount(2);
        page.GetProperty("returned_count").GetInt32().Should().Be(2);
        page.GetProperty("offset").GetInt32().Should().Be(offset);
        page.GetProperty("has_more").GetBoolean().Should().BeTrue();
        page.GetProperty("next_offset").GetInt32().Should().Be(nextOffset);
    }

    private static async Task<IEnumerable<string>> SearchAsync(
        ToolExecutionContext context,
        string search,
        bool includeIgnored = false,
        string? extension = null)
    {
        var page = await ReadPageAsync(context, search, 0, 50, includeIgnored, extension);

        return FileNames(page);
    }

    private static Task<JsonElement> ReadPageAsync(
        ToolExecutionContext context,
        string search,
        int offset,
        int pageSize = 2,
        bool includeIgnored = false,
        string? extension = null)
    {
        return search switch
        {
            "files" => new SearchFilesTool().RunAsync(
                context,
                new { extension, include_ignored = includeIgnored, max_results = pageSize, offset }),
            "names" => new FindFilesByNameTool().RunAsync(
                context,
                new { name = "item-", include_ignored = includeIgnored, max_results = pageSize, offset }),
            "text" or "regex" => new SearchTextTool().RunAsync(
                context,
                new
                {
                    query = "needle",
                    use_regex = search == "regex",
                    include_ignored = includeIgnored,
                    extension,
                    max_results = pageSize,
                    offset
                }),
            _ => throw new ArgumentOutOfRangeException(nameof(search))
        };
    }

    private static IEnumerable<string> FileNames(JsonElement page) =>
        page.TryGetProperty("files", out var files) ?
            files.EnumerateArray().Select(file => file.GetString()!) :
            page.GetProperty("matches").EnumerateArray().Select(match => match.GetProperty("file").GetString()!);
}
