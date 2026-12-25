using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests.Roslyn;

public sealed class ResolveSymbolTests
{
    [Fact]
    public async Task Isolated_workers_find_the_declaring_file()
    {
        // Arrange.
        await using var workspace = RoslynWorkspace.Open("BasicNavigation", isolateProcess: true);

        // Act.
        var result = await workspace.ResolveAsync("Navigation.IWorker.Work");

        // Assert.
        result.Status.Should().Be("resolved");
        result.Matches.Should().ContainSingle().Which.File.Should().Be("IWorker.cs");
    }

    [Theory]
    [InlineData("Navigation.slnx")]
    [InlineData("src/Shared.csproj")]
    public async Task Only_the_selected_project_and_framework_supply_declarations(string workspacePath)
    {
        // Arrange.
        await using var workspace = RoslynWorkspace.Open("ProjectVariants", workspacePath);

        // Act.
        var result = await workspace.ResolveAsync(
            "Shared.Target",
            projectPath: "src/Shared.csproj",
            targetFramework: "net10.0");

        // Assert.
        var match = result.Matches.Should().ContainSingle().Which;
        match.ProjectPath.Should().Be("src/Shared.csproj");
        match.TargetFramework.Should().Be("net10.0");
        match.File.Should().Be("src/Target.cs");
    }

    [Fact]
    public async Task Identical_method_names_in_different_projects_are_ambiguous()
    {
        // Arrange.
        await using var workspace = RoslynWorkspace.Open("DuplicateSymbols");

        // Act.
        var result = await workspace.ResolveAsync("Shared.Target.Run");

        // Assert.
        result.Status.Should().Be("ambiguous");
        result.Matches.Should().HaveCount(2);
    }

    [Fact]
    public async Task Symbol_ids_preserve_the_selected_project()
    {
        // Arrange.
        await using var workspace = RoslynWorkspace.Open("DuplicateSymbols");
        var method = await workspace.ResolveSymbolAsync("Shared.Target.Run", project: "Second");

        // Act.
        var result = await workspace.ResolveAsync(method);

        // Assert.
        result.Matches.Should().ContainSingle().Which.ProjectPath.Should().Be("Second/Second.csproj");
    }

    [Fact]
    public async Task Unknown_symbols_have_no_matches()
    {
        // Arrange.
        await using var workspace = RoslynWorkspace.Open("BasicNavigation");

        // Act.
        var result = await workspace.ResolveAsync("Navigation.Missing");

        // Assert.
        result.Status.Should().Be("not_found");
        result.Matches.Should().BeEmpty();
    }

    [Theory]
    [InlineData("../Outside.csproj", null, "workspacePath")]
    [InlineData("Navigation.csproj", "../Outside.csproj", "projectPath")]
    public async Task Navigation_cannot_leave_the_codebase(string workspacePath, string? projectPath, string parameter)
    {
        // Arrange.
        await using var workspace = RoslynWorkspace.Open("BasicNavigation", workspacePath, projectPath);

        // Act.
        var resolve = () => workspace.ResolveAsync("Navigation.IWorker");

        // Assert.
        await resolve.Should().ThrowAsync<ArgumentException>().WithParameterName(parameter);
    }
}
