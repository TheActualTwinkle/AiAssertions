using AiAssertions.DeltaReview;
using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests.DeltaReview;

public sealed class GitDiffParserTests
{
    [Theory]
    [InlineData("a/My File.cs", "a/My File.cs")]
    [InlineData("b/File b/Name.cs", "b/File b/Name.cs")]
    [InlineData("café.cs", "café.cs")]
    [InlineData(@"caf\303\251.cs", "café.cs")]
    [InlineData(@"File\""Name.cs", "File\"Name.cs")]
    public void Git_paths_keep_their_actual_names_and_directories(string encoded, string expected)
    {
        // Arrange.
        using var repo = new DeltaFixture();
        var left = encoded.Contains('\\') ? $"\"a/{encoded}\"" : $"a/{encoded}";
        var right = encoded.Contains('\\') ? $"\"b/{encoded}\"" : $"b/{encoded}";
        var diff = $"diff --git {left} {right}\r\n--- {left}\t\r\n+++ {right}\t\r\n@@ -1 +1 @@\r\n-a\r\n+b\r\n";

        // Act.
        var delta = GitDiffParser.Parse(diff, repo.Root);

        // Assert.
        delta.Files.Single().Path.Should().Be(expected);
        delta.FileList.Should().StartWith("1 M +1 -1 ");
    }

    [Theory]
    [InlineData("diff --git a/F b/F\nnew file mode 100644\n--- /dev/null\n+++ b/F\n@@ -0,0 +1 @@\n+new", "added", 1)]
    [InlineData("diff --git a/F b/F\ndeleted file mode 100644\n--- a/F\n+++ /dev/null\n@@ -1 +0,0 @@\n-old", "deleted", 1)]
    [InlineData("diff --git a/F b/F\nnew file mode 100644\nindex 0000000..e69de29", "added", 0)]
    [InlineData("diff --git a/F b/F\ndeleted file mode 100644", "deleted", 0)]
    [InlineData("diff --git a/F b/F\nold mode 100644\nnew mode 100755", "modified", 0)]
    [InlineData("diff --git a/a/F b/b/F\nrename from a/F\nrename to b/F", "renamed", 0)]
    public void File_operations_survive_even_without_hunks(string diff, string status, int count)
    {
        // Arrange.
        using var repo = new DeltaFixture();

        // Act.
        var delta = GitDiffParser.Parse(diff, repo.Root);

        // Assert.
        var file = delta.Files.Single();
        file.Status.Should().Be(status);
        file.Lines.Should().HaveCount(count);
        delta.FullDelta.Should().Contain(diff.Split('\n')[1]);
    }

    [Theory]
    [InlineData("Source/Payments/Old", "Source/Payments/New", "renamed", 2)]
    [InlineData("Source/Auth/Old", "Source/Payments/New", "added", 0)]
    [InlineData("Source/Payments/Old", "Source/Auth/New", "deleted", 0)]
    [InlineData("Source/Auth/Old", "Source/Auth/New", null, 0)]
    public void Moves_expose_only_the_selected_side(string from, string to, string? status, int lineCount)
    {
        // Arrange.
        using var repo = new DeltaFixture();

        var diff = $"""
            diff --git a/{from} b/{to}
            similarity index 76%
            rename from {from}
            rename to {to}
            --- a/{from}
            +++ b/{to}
            @@ -1 +1 @@
            -before
            +after
            """;

        // Act.
        var delta = GitDiffParser.Parse(diff, repo.Payments);

        // Assert.
        delta.FullDelta.Should().NotContain("Source/");
        delta.FileList.Should().NotContain("Source/");
        delta.Files.SingleOrDefault()?.Status.Should().Be(status);
        delta.Files.SelectMany(file => file.Lines).Should().HaveCount(lineCount);

        if (status == "renamed")
            delta.FileList.Should().Contain("1 R +1 -1 Old -> New");
        else
            delta.FullDelta.Should().NotContain("before").And.NotContain("after");
    }

    [Theory]
    [InlineData("Binary files a/F and b/F differ")]
    [InlineData("GIT binary patch\nliteral 3\nCcmZQz\n\nliteral 0\nHcmV?d00001")]
    public void Binary_content_stays_out_of_the_prepared_patch(string body)
    {
        // Arrange.
        using var repo = new DeltaFixture();

        // Act.
        var delta = GitDiffParser.Parse("diff --git a/F b/F\n" + body, repo.Root);

        // Assert.
        delta.Files.Single().Binary.Should().BeTrue();
        delta.Files.Single().Lines.Should().BeEmpty();
        delta.FullDelta.Should().Contain("Binary files").And.NotContain("cmZQz");
        delta.FileList.Should().Contain("1 M binary F");
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("diff --git a/F b/F\nindex 123..456")]
    [InlineData("diff --git a/F b/F\n--- a/F\n+++ b/F\n@@ -2,2 +2,2 @@\n-a\n+b")]
    [InlineData("diff --git a/F b/F\n--- a/F\n+++ b/F\n@@ -1 +1 @@\n-a\n+b\n+extra")]
    [InlineData("diff --git a/F b/F\n--- a/F\n+++ b/Other\n@@ -1 +1 @@\n-a\n+b")]
    [InlineData("diff --git a/F b/F\nunsupported metadata")]
    [InlineData("diff --git a/F b/F\nold mode 100644\nnew mode 100755\nunknown")]
    [InlineData("diff --git a/F b/F\nGIT binary patch\nliteral 123")]
    [InlineData("diff --git a/../old b/F\nrename from ../old\nrename to F")]
    [InlineData("diff --git a/F b/../new\nrename from F\nrename to ../new")]
    [InlineData("diff --git a//outside b//outside\nnew file mode 100644")]
    [InlineData("diff --git \"a/\\056\\056/out\" \"b/\\056\\056/out\"\nnew file mode 100644")]
    [InlineData("diff --git a/F b/F\nBinary files a/F and b/Else differ")]
    public void Malformed_sections_outside_the_scope_reject_the_entire_review(string invalid)
    {
        // Arrange.
        using var repo = new DeltaFixture();
        var client = new RecordingClient();
        var builder = repo.Builder(client).WithCodebaseRoot(repo.Payments);

        // Act.
        var build = () => builder.BuildForDeltaReview(DeltaFixture.Patch() + invalid);

        // Assert.
        build.Should().Throw<InvalidDataException>();
        client.Requests.Should().BeEmpty();
    }

    [Fact]
    public void Blank_context_lines_may_omit_the_git_space_prefix()
    {
        // Arrange.
        using var repo = new DeltaFixture();
        const string diff = "diff --git a/F b/F\n--- a/F\n+++ b/F\n@@ -1,3 +1,3 @@\n\n-old\n+new\n\n";

        // Act.
        var delta = GitDiffParser.Parse(diff, repo.Root);

        // Assert.
        delta.Files.Single().Lines.Select(line => line.Text).Should().Equal(" ", "-old", "+new", " ");
        delta.FileList.Should().Contain("+1 -1");
    }

    [Fact]
    public void Worktrees_use_the_nearest_git_marker_from_the_selected_root()
    {
        // Arrange.
        using var repo = new DeltaFixture();
        File.WriteAllText(Path.Combine(repo.Payments, ".git"), "gitdir: ../worktrees/payments");

        // Act.
        var delta = GitDiffParser.Parse(DeltaFixture.Patch("Order.cs"), repo.Payments);

        // Assert.
        delta.Files.Single().Path.Should().Be("Order.cs");
    }
}
