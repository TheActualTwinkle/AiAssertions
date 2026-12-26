using AiAssertions.Core.Tools.Codebase;
using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests;

public sealed class CodebaseIgnoreTests
{
    [Fact]
    public async Task A_nested_ignore_file_can_restore_files_only_in_a_visible_directory()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        Directory.CreateDirectory(directory.File(".git"));
        var root = Directory.CreateDirectory(directory.File("src")).FullName;
        Directory.CreateDirectory(directory.File("src/hidden"));
        await File.WriteAllTextAsync(directory.File(".gitignore"), "/src/*");
        await File.WriteAllTextAsync(directory.File("src/.gitignore"), "!public.txt");
        await File.WriteAllTextAsync(directory.File("src/public.txt"), "public");
        await File.WriteAllTextAsync(directory.File("src/hidden/.gitignore"), "!secret.txt");
        await File.WriteAllTextAsync(directory.File("src/hidden/public.txt"), "private");
        await File.WriteAllTextAsync(directory.File("src/hidden/secret.txt"), "private");
        var index = new CodebaseFileIndex(root, gitExecutable: directory.File("missing-git"));

        // Act.
        var visible = await index.GetFilesAsync(root, CancellationToken.None);

        // Assert.
        visible.Should().Equal(directory.File("src/public.txt"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Discovery_without_git_inherits_rules_from_the_nearest_repository(bool worktree)
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        var root = Directory.CreateDirectory(directory.File("repo/src/App")).FullName;

        if (worktree)
            await File.WriteAllTextAsync(directory.File("repo/.git"), "gitdir: ../metadata");
        else
            Directory.CreateDirectory(directory.File("repo/.git"));

        await File.WriteAllTextAsync(directory.File(".gitignore"), "public.txt");
        await File.WriteAllTextAsync(directory.File("repo/.gitignore"), "/src/App/private.txt\n*.tmp");
        await File.WriteAllTextAsync(directory.File("repo/src/.gitignore"), "!App/keep.tmp\n!App/restricted.tmp");
        await File.WriteAllTextAsync(directory.File("repo/src/App/.gitignore"), "restricted.tmp");
        await File.WriteAllTextAsync(directory.File("repo/src/App/private.txt"), "private");
        await File.WriteAllTextAsync(directory.File("repo/src/App/public.txt"), "public");
        await File.WriteAllTextAsync(directory.File("repo/src/App/keep.tmp"), "public");
        await File.WriteAllTextAsync(directory.File("repo/src/App/restricted.tmp"), "private");
        await File.WriteAllTextAsync(directory.File("repo/src/Other.txt"), "outside");
        var index = new CodebaseFileIndex(root, gitExecutable: directory.File("missing-git"));

        // Act.
        var visible = await index.GetFilesAsync(root, CancellationToken.None);
        var all = await index.GetFilesAsync(root, CancellationToken.None, includeIgnored: true);

        // Assert.
        visible.Select(Path.GetFileName).Should().BeEquivalentTo(".gitignore", "public.txt", "keep.tmp");
        all.Select(Path.GetFileName).Should().BeEquivalentTo(
            ".gitignore",
            "public.txt",
            "keep.tmp",
            "private.txt",
            "restricted.tmp");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_a_relative_root_inherits_solution_rules_outside_a_repository(bool relative)
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        var root = Directory.CreateDirectory(directory.File("src/App")).FullName;
        await File.WriteAllTextAsync(directory.File("Shop.slnx"), "<Solution />");
        await File.WriteAllTextAsync(directory.File(".gitignore"), "/src/App/private.txt");
        await File.WriteAllTextAsync(directory.File("src/App/private.txt"), "private");
        var client = new RecordingClient(RecordingClient.Call("search_files"), RecordingClient.Verdict());

        var agent = new AiAssertionAgentBuilder(client, directory.Path)
            .WithCodebaseRoot(relative ? "src/App" : root)
            .Build();

        // Act.
        await agent.VerifyThat("List the project files.");

        // Assert.
        var message = client.Requests.Last().Messages.Single(item => item.ToolCallId == "call-1");
        message.Content.Should().Contain("files");
        message.Content.Contains("private.txt").Should().Be(!relative);
    }

    [Fact]
    public async Task Parent_ignore_files_that_are_symbolic_links_are_skipped()
    {
        // Arrange.
        if (OperatingSystem.IsWindows())
            return;

        using var directory = new TemporaryDirectory();
        Directory.CreateDirectory(directory.File(".git"));
        var root = Directory.CreateDirectory(directory.File("src")).FullName;
        await File.WriteAllTextAsync(directory.File("rules.txt"), "*.txt");
        File.CreateSymbolicLink(directory.File(".gitignore"), directory.File("rules.txt"));
        await File.WriteAllTextAsync(directory.File("src/public.txt"), "public");
        var index = new CodebaseFileIndex(root, gitExecutable: directory.File("missing-git"));

        // Act.
        var visible = await index.GetFilesAsync(root, CancellationToken.None);

        // Assert.
        visible.Should().Equal(directory.File("src/public.txt"));
    }
}
