using AiAssertions.Core.Abstractions;
using AiAssertions.Core.Agent;
using AiAssertions.Core.Models;
using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests;

public sealed class AssertionContextTests
{
    [Fact]
    public async Task Initial_selection_checks_the_local_limit_before_the_request_budget()
    {
        // Arrange.
        var measured = new List<string>();
        var client = new RecordingClient(RecordingClient.Verdict())
        {
            MaxInputTokens = 1_000,
            Count = request =>
            {
                measured.Add(Context(request));

                return Exact(Context(request) == "Index" ? 1_000 : 1_001);
            }
        };

        var agent = CreateAgent(client, detailLimit: 1);

        // Act.
        var result = await agent.VerifyThat("Check the transaction.");

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.Passed);
        measured.Should().Equal("Review notes", "Index");
        Context(client.Requests.Single()).Should().Be("Index");
    }

    [Theory]
    [InlineData(600, true)]
    [InlineData(900, false)]
    [InlineData(950, false)]
    public async Task Rejected_requests_retry_only_with_progressively_smaller_contexts(int notesSize, bool useNotes)
    {
        // Arrange.
        var client = new RecordingClient
        {
            Count = request => Exact(Context(request) switch
            {
                "Detailed evidence" => 900,
                "Review notes" => notesSize,
                _ => 300
            }),
            Respond = request => Context(request) == "Index" ?
                Task.FromResult(RecordingClient.Verdict()) :
                throw new ContextWindowExceededException("Too large.")
        };

        var agent = CreateAgent(client);

        // Act.
        var result = await agent.VerifyThat("Check the transaction.");

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.Passed);
        string[] expected = useNotes ? ["Detailed evidence", "Review notes", "Index"] : ["Detailed evidence", "Index"];
        client.Requests.Select(Context).Should().Equal(expected);
    }

    [Fact]
    public async Task Concurrent_checks_on_one_agent_choose_their_contexts_independently()
    {
        // Arrange.
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<AiModelResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new RecordingClient
        {
            Respond = request =>
            {
                if (request.Messages[1].Content.Contains("First rule"))
                {
                    if (Context(request) == "Detailed evidence")
                        throw new ContextWindowExceededException("Too large.");

                    if (Context(request) == "Review notes")
                    {
                        waiting.TrySetResult();

                        return pending.Task;
                    }
                }

                return Task.FromResult(RecordingClient.Verdict());
            }
        };

        var agent = CreateAgent(client);

        // Act.
        var first = agent.VerifyThat("First rule");
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = await agent.VerifyThat("Second rule");
        pending.SetException(new ContextWindowExceededException("Still too large."));
        var resumed = await first;

        // Assert.
        second.Verdict.Should().Be(AiAssertionVerdict.Passed);
        resumed.Verdict.Should().Be(AiAssertionVerdict.Passed);
        client.Requests.Select(Context).Should().Equal("Detailed evidence", "Review notes", "Detailed evidence", "Index");
    }

    [Theory]
    [InlineData("The result is 1.")]
    [InlineData("")]
    public async Task Repeated_compaction_keeps_the_selected_context_and_uses_separate_summary_instructions(string summary)
    {
        // Arrange.
        var turn = 0;
        var client = new RecordingClient
        {
            MaxInputTokens = 1_000,
            Summary = summary,
            Respond = _ => Task.FromResult(++turn switch
            {
                1 => RecordingClient.Call("counting", "first"),
                2 => RecordingClient.Call("counting", "second"),
                _ => RecordingClient.Verdict()
            }),
            Count = request =>
            {
                if (request.Tools.Count == 0)
                    return Exact(100);

                if (request.Messages.Any(message => message.Role == "tool"))
                    return Exact(1_200);

                // After the second compaction every variant would fit again.
                return Exact(turn == 1 && Context(request) != "Index" ? 1_100 : 850);
            }
        };

        var agent = CreateAgent(client);

        // Act.
        var result = await agent.VerifyThat("Check the transaction.");

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.Passed);
        var main = client.Requests.Where(request => request.Tools.Count > 0).ToArray();
        main.Select(Context).Should().Equal("Detailed evidence", "Index", "Index");
        main.Should().OnlyContain(request => request.Messages[0].Content.Contains("Review instruction."));
        main.Skip(1).Should().OnlyContain(request => request.Messages[2].Content.Contains("counting"));

        var summaries = client.Requests.Where(request => request.Tools.Count == 0).ToArray();
        summaries.Should().HaveCount(2);

        foreach (var request in summaries)
            request.Messages[0].Content.Should().Contain("Reviewed and outstanding work")
                .And.Contain("exact continuation offsets").And.Contain("causal relationships")
                .And.NotContain("Review instruction.");
    }

    [Theory]
    [InlineData(600, AiAssertionVerdict.Passed)]
    [InlineData(700, AiAssertionVerdict.NotDetermined)]
    public async Task Compaction_must_reduce_the_rejected_request_even_when_the_checkpoint_adds_text(
        int indexSize,
        AiAssertionVerdict expected)
    {
        // Arrange.
        var client = new RecordingClient
        {
            Summary = "The result is 1.",
            Count = request =>
            {
                if (request.Tools.Count == 0 || request.Messages.Count == 2)
                    return Exact(400);

                if (request.Messages.Any(message => message.Role == "tool"))
                    return Exact(700);

                return Exact(Context(request) switch
                {
                    "Detailed evidence" => 900,
                    "Review notes" => 800,
                    _ => indexSize
                });
            },
            Respond = request => request.Messages.Count switch
            {
                2 => Task.FromResult(RecordingClient.Call("counting")),
                3 => Task.FromResult(RecordingClient.Verdict()),
                _ => throw new ContextWindowExceededException("Too large.")
            }
        };

        var agent = CreateAgent(client);

        // Act.
        var result = await agent.VerifyThat("Check the transaction.");

        // Assert.
        result.Verdict.Should().Be(expected);
        var requests = client.Requests.Where(request => request.Tools.Count > 0);
        string[] contexts = expected == AiAssertionVerdict.Passed ?
            ["Detailed evidence", "Detailed evidence", "Index"] :
            ["Detailed evidence", "Detailed evidence"];

        requests.Select(Context).Should().Equal(contexts);
    }

    private static AiAssertionAgent CreateAgent(RecordingClient client, int detailLimit = 100) =>
        AiAssertionAgent.CreateBuilder(client)
            .WithAdditionalInstructions("Review instruction.")
            .BuildWithContext((options, _, _) => (options with
            {
                ContextVariants = [new("Detailed evidence", detailLimit), new("Review notes", 100), new("Index", 100)]
            }, [new CountingTool()]));

    private static string Context(AiModelRequest request) =>
        request.Messages[1].Content.Split('\n')[^1];

    private static AiRequestTokenCount Exact(int count) =>
        new() { TotalTokens = count, IsEstimate = false };
}
