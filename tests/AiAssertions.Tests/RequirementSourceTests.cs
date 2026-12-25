using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests;

public sealed class RequirementSourceTests
{
    [Theory]
    [InlineData("requirement.md")]
    [InlineData("requirement.txt")]
    public async Task Local_requirements_reach_the_model(string fileName)
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        var path = directory.File(fileName);
        await File.WriteAllTextAsync(path, "Requirement from file");
        var client = new RecordingClient(RecordingClient.Verdict());
        var agent = AiAssertionAgent.CreateBuilder(client).Build();

        // Act.
        var result = await agent.VerifyAgainstFile(path);

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.Passed);

        client.Requests
            .Single().Messages
            .Should()
            .Contain(message => message.Content.Contains("Requirement from file"));
    }

    [Fact]
    public async Task Downloaded_requirements_reach_the_model()
    {
        // Arrange.
        await using var server = RequirementServer.Serving("Requirement from URL");
        var client = new RecordingClient(RecordingClient.Verdict());

        var agent = AiAssertionAgent
            .CreateBuilder(client)
            .Build();

        // Act.
        var result = await agent.VerifyAgainstUrl(server.Url);

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.Passed);
        client.Requests[0].Messages.Should().Contain(message => message.Content.Contains("Requirement from URL"));
    }

    [Fact]
    public async Task Requirement_downloads_share_the_check_timeout()
    {
        // Arrange.
        await using var server = RequirementServer.Stalled();
        var client = new RecordingClient(RecordingClient.Verdict());

        var agent = AiAssertionAgent
            .CreateBuilder(client)
            .WithTimeout(TimeSpan.FromMilliseconds(100))
            .WithExecutionTrace()
            .Build();

        // Act.
        var result = await agent.VerifyAgainstUrl(server.Url);

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.NotDetermined);
        result.Confidence.Should().Be(0);
        result.Reason.Should().Contain("Timed out after");
        result.ExecutionTrace.Should().NotBeNull();

        result.ExecutionTrace!.Entries
            .Should()
            .ContainSingle()
            .Which
            .Should()
            .BeOfType<AiAssertionFinalVerdictTraceEntry>();

        client.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Cancelling_a_download_stops_the_check()
    {
        // Arrange.
        await using var server = RequirementServer.Stalled();
        var client = new RecordingClient(RecordingClient.Verdict());
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var agent = AiAssertionAgent
            .CreateBuilder(client)
            .WithTimeout(TimeSpan.FromSeconds(5))
            .Build();

        // Act.
        var act = () => agent.VerifyAgainstUrl(
            server.Url,
            cancellation.Token);

        // Assert.
        await act.Should().ThrowAsync<OperationCanceledException>();
        client.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("requirement.md")]
    [InlineData("file:///tmp/requirement.md")]
    [InlineData("ftp://example.com/requirement.txt")]
    public async Task Remote_requirements_require_absolute_http_or_https_urls(string url)
    {
        // Arrange.
        var client = new RecordingClient(RecordingClient.Verdict());
        var agent = AiAssertionAgent.CreateBuilder(client).Build();

        // Act.
        var action = () => agent.VerifyAgainstUrl(url);

        // Assert.
        await action.Should().ThrowAsync<ArgumentException>().WithParameterName("url");
    }
}
