using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests.Roslyn;

public sealed class FindImplementationsTests
{
    [Theory]
    [InlineData("BasicNavigation", null)]
    [InlineData("MultipleFrameworks", "Navigation(net10.0)")]
    public async Task Each_interface_implementation_is_reported_once(string fixture, string? project)
    {
        // Arrange.
        await using var workspace = RoslynWorkspace.Open(fixture);
        var method = await workspace.ResolveSymbolAsync("Navigation.IWorker.Work", project);

        // Act.
        var implementations = await workspace.FindImplementationsAsync(method);

        // Assert.
        implementations.Should().Equal("Navigation.Worker.Work()");
    }

    [Fact]
    public async Task Overrides_of_abstract_methods_are_discovered()
    {
        // Arrange.
        await using var workspace = RoslynWorkspace.Open("BasicNavigation");
        var method = await workspace.ResolveSymbolAsync("Navigation.BaseWorker.Work");

        // Act.
        var implementations = await workspace.FindImplementationsAsync(method);

        // Assert.
        implementations.Should().Equal("Navigation.DerivedWorker.Work()");
    }
}
