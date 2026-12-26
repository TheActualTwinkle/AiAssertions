using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests.Roslyn;

public sealed class FindReferencesTests
{
    [Theory]
    [InlineData("BasicNavigation", null)]
    [InlineData("MultipleFrameworks", "Navigation(net10.0)")]
    public async Task Each_reference_to_an_interface_method_is_reported_once(string fixture, string? project)
    {
        // Arrange.
        await using var workspace = RoslynWorkspace.Open(fixture);
        var method = await workspace.ResolveSymbolAsync("Navigation.IWorker.Work", project);

        // Act.
        var references = await workspace.FindReferencesAsync(method);

        // Assert.
        references.Should().Equal("Caller.cs");
    }
}
