using AiAssertions.Roslyn;
using FluentAssertions;
using Microsoft.CodeAnalysis;
using Xunit;

namespace AiAssertions.Tests.Roslyn;

public sealed class RoslynWorkspaceHealthTests
{
    [Fact]
    public void A_warning_alone_keeps_the_workspace_healthy()
    {
        // Arrange.
        var health = new RoslynWorkspaceHealth();

        // Act.
        health.Report(new WorkspaceDiagnostic(WorkspaceDiagnosticKind.Warning, "Optional analyzer unavailable."));

        // Assert.
        health.Status.Should().Be("healthy");
        health.ResultsComplete.Should().BeTrue();
        health.FailureCount.Should().Be(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Load_failures_take_priority_over_scope_restrictions(bool restricted)
    {
        // Arrange.
        var health = new RoslynWorkspaceHealth();
        var failure = new WorkspaceDiagnostic(WorkspaceDiagnosticKind.Failure, "Project load failed.");

        // Act.
        health.Report(failure);

        if (restricted)
            health.RestrictScope();

        // Assert.
        health.Status.Should().Be("degraded");
        health.ResultsComplete.Should().BeFalse();
        health.FailureCount.Should().Be(1);
        health.Diagnostics.Should().Contain(failure.Message);
        health.Diagnostics.Any(message => message.Contains("outside the codebase root")).Should().Be(restricted);
    }
}
