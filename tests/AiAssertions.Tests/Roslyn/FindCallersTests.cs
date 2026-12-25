using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests.Roslyn;

public sealed class FindCallersTests
{
    [Theory]
    [InlineData("BasicNavigation", null)]
    [InlineData("MultipleFrameworks", "Navigation(net10.0)")]
    public async Task Each_direct_call_is_reported_once(string fixture, string? project)
    {
        // Arrange.
        await using var workspace = RoslynWorkspace.Open(fixture);
        var method = await workspace.ResolveSymbolAsync("Navigation.IWorker.Work", project);

        // Act.
        var callers = await workspace.FindCallersAsync(method);

        // Assert.
        var caller = callers.Should().ContainSingle().Which;
        caller.DisplayName.Should().Contain("Navigation.Caller.Run");
        caller.IsDirect.Should().BeTrue();
        caller.CallSiteCount.Should().Be(1);
    }

    [Theory]
    [InlineData("ReferencedProject")]
    [InlineData("OlderFramework")]
    public async Task Calls_across_project_boundaries_are_discovered(string fixture)
    {
        // Arrange.
        await using var workspace = RoslynWorkspace.Open(fixture);
        var method = await workspace.ResolveSymbolAsync("Contracts.IWorker.Work");

        // Act.
        var callers = await workspace.FindCallersAsync(method);

        // Assert.
        callers.Should().ContainSingle().Which.DisplayName.Should().Contain("App.Caller.Run");
    }

    [Fact]
    public async Task Calls_to_identically_named_methods_in_other_projects_are_excluded()
    {
        // Arrange.
        await using var workspace = RoslynWorkspace.Open("DuplicateSymbols");
        var method = await workspace.ResolveSymbolAsync("Shared.Target.Run", project: "Second");

        // Act.
        var callers = await workspace.FindCallersAsync(method);

        // Assert.
        callers.Should().ContainSingle().Which.DisplayName.Should().Be("Shared.SecondCaller.Call()");
    }
}
