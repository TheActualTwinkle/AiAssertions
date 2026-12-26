using AiAssertions.Core.Abstractions;
using AiAssertions.Core.Agent;
using AiAssertions.Core.Models;
using AiAssertions.Roslyn;
using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests;

public sealed class ContextBudgetTests
{
    [Fact]
    public async Task Standard_roslyn_tools_fit_a_four_thousand_token_prompt()
    {
        // Arrange.
        var client = new RecordingClient(RecordingClient.Verdict()) { MaxInputTokens = 4_000 };

        var agent = AiAssertionAgent
            .CreateBuilder(client)
            .WithRoslynTools()
            .WithExecutionTrace()
            .Build();

        // Act.
        var result = await agent.VerifyThat("Only teachers can edit students' marks.");

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.Passed);
        var exchange = result.ExecutionTrace!.Entries.OfType<AiAssertionModelExchangeTraceEntry>().Single();
        exchange.EstimatedInputTokens.Should().BePositive().And.BeLessThanOrEqualTo(4_000);
    }

    [Fact]
    public async Task Tool_schema_formatting_does_not_consume_extra_input_budget()
    {
        // Arrange.
        var client = new RecordingClient();

        var tool = new AiToolDefinition
        {
            Name = "find",
            Description = "Find a file",
            ParametersJsonSchema = """{"type":"object","properties":{"name":{"type":"string"}}}"""
        };

        var formatted = tool with
        {
            ParametersJsonSchema = """
                {
                    "type": "object",
                    "properties": {
                        "name": { "type": "string" }
                    }
                }
                """
        };

        var compact = new CodebaseContextBudget(client, [tool]);
        var expanded = new CodebaseContextBudget(client, [formatted]);
        var messages = new[] { UserMessage("Find settings") };

        // Act.
        var first = await compact.CountAsync(messages, true, CancellationToken.None);
        var second = await expanded.CountAsync(messages, true, CancellationToken.None);

        // Assert.
        second.TotalTokens.Should().Be(first.TotalTokens);
    }

    [Fact]
    public async Task New_tool_results_do_not_inflate_the_already_metered_prompt()
    {
        // Arrange.
        var client = new RecordingClient();
        var shortHistory = new CodebaseContextBudget(client, []);
        var longHistory = new CodebaseContextBudget(client, []);
        var first = UserMessage("requirement");

        var call = new AiChatMessage
        {
            Role = "assistant",
            Content = string.Empty,
            ToolCalls = RecordingClient.Call("find").ToolCalls
        };

        var result = new AiChatMessage { Role = "tool", ToolCallId = "call-1", Content = "Found one item." };
        shortHistory.RecordUsage([first], WithUsage(4_000));
        longHistory.RecordUsage([first], WithUsage(40_000));

        // Act.
        var small = await shortHistory.CountAsync([first, call, result], true, CancellationToken.None);
        var large = await longHistory.CountAsync([first, call, result], true, CancellationToken.None);

        // Assert.
        (large.TotalTokens - small.TotalTokens).Should().Be(36_000);
        small.TotalTokens.Should().BeInRange(4_350, 4_600);
    }

    [Theory]
    [InlineData(900, false, null, AiAssertionVerdict.Passed)]
    [InlineData(901, false, null, AiAssertionVerdict.NotDetermined)]
    [InlineData(901, true, null, AiAssertionVerdict.Passed)]
    [InlineData(901, true, 950, AiAssertionVerdict.Passed)]
    [InlineData(500, true, 500, AiAssertionVerdict.Passed)]
    [InlineData(501, true, 500, AiAssertionVerdict.NotDetermined)]
    public async Task Estimated_window_pressure_allows_generation_within_the_explicit_cap(
        int tokens,
        bool estimated,
        int? cap,
        AiAssertionVerdict expected)
    {
        // Arrange.
        var client = new RecordingClient(RecordingClient.Verdict())
        {
            ContextWindowTokens = 1000,
            MaxInputTokens = cap,
            Count = _ => new AiRequestTokenCount { TotalTokens = tokens, IsEstimate = estimated }
        };

        var agent = AiAssertionAgent.CreateBuilder(client).Build();

        // Act.
        var result = await agent.VerifyThat("requirement");

        // Assert.
        result.Verdict.Should().Be(expected);
        client.Requests.Should().HaveCount(expected == AiAssertionVerdict.Passed ? 1 : 0);
    }

    [Theory]
    [InlineData(799, 0)]
    [InlineData(800, 1)]
    public async Task Server_recounts_start_at_eighty_percent_of_the_budget(int expectedTokens, int recounts)
    {
        // Arrange.
        var calls = 0;

        var client = new RecordingClient
        {
            MaxInputTokens = 1000,
            Count = _ =>
            {
                calls++;

                return null;
            }
        };

        var budget = new CodebaseContextBudget(client, []);
        var first = UserMessage("first");
        var added = UserMessage("next");
        var delta = RequestTokenEstimator.EstimateMessages([added]);
        budget.RecordUsage([first], WithUsage(expectedTokens - delta));

        // Act.
        var count = await budget.CountAsync([first, added], true, CancellationToken.None);

        // Assert.
        count.TotalTokens.Should().Be(expectedTokens);
        calls.Should().Be(recounts);
    }

    [Theory]
    [InlineData(899, false)]
    [InlineData(900, true)]
    public async Task Summaries_start_at_ninety_percent_of_the_budget(int tokens, bool summarized)
    {
        // Arrange.
        var client = new RecordingClient(RecordingClient.Call("counting"), RecordingClient.Verdict())
        {
            MaxInputTokens = 1000,
            Summary = "Completed one operation.",
            Count = request => new AiRequestTokenCount
            {
                TotalTokens = request.Messages.Any(message => message.Role == "tool") ? tokens : 500,
                IsEstimate = false
            }
        };

        var agent = AiAssertionAgent
            .CreateBuilder(client)
            .WithTools([new CountingTool()])
            .Build();

        // Act.
        var result = await agent.VerifyThat("requirement");

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.Passed);
        client.Requests.Any(request => request.Tools.Count == 0).Should().Be(summarized);
    }

    [Fact]
    public async Task Compacted_requests_and_summaries_receive_independent_token_counts()
    {
        // Arrange.
        var counts = new List<AiModelRequest>();

        var client = new RecordingClient(
            RecordingClient.Call("counting") with { Metadata = WithUsage(920).Metadata },
            RecordingClient.Verdict())
        {
            MaxInputTokens = 1000,
            Count = request =>
            {
                counts.Add(request);
                var hasToolResult = request.Messages.Any(message => message.Role == "tool");

                return new AiRequestTokenCount { TotalTokens = hasToolResult ? 960 : 200, IsEstimate = false };
            },
            Summary = "Completed one operation."
        };

        var agent = AiAssertionAgent
            .CreateBuilder(client)
            .WithTools([new CountingTool()])
            .Build();

        // Act.
        var result = await agent.VerifyThat("requirement");

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.Passed);
        counts.Should().ContainSingle(request => request.Tools.Count == 0);

        counts
            .Should()
            .ContainSingle(request =>
                request.Tools.Count > 0 && request.Messages.Any(message => message.Content.Contains("Completed one operation.")));
    }

    [Fact]
    public async Task Changed_history_invalidates_previous_prompt_usage()
    {
        // Arrange.
        var client = new RecordingClient
        {
            Count = _ => new AiRequestTokenCount { TotalTokens = 42, IsEstimate = false }
        };

        var budget = new CodebaseContextBudget(client, []);
        budget.RecordUsage([UserMessage("before")], WithUsage(800));

        // Act.
        var count = await budget.CountAsync([UserMessage("after")], true, CancellationToken.None);

        // Assert.
        count.TotalTokens.Should().Be(42);
        count.IsEstimate.Should().BeFalse();
    }

    [Fact]
    public async Task Changed_tools_invalidate_previous_prompt_usage()
    {
        // Arrange.
        var client = new RecordingClient
        {
            Count = request => new AiRequestTokenCount { TotalTokens = request.Tools.Count * 100, IsEstimate = false }
        };

        var tools = new List<AiToolDefinition>();
        var messages = new[] { UserMessage("first") };
        var budget = new CodebaseContextBudget(client, tools);
        budget.RecordUsage(messages, WithUsage(800));
        tools.Add(new AiToolDefinition { Name = "test", Description = "A tool", ParametersJsonSchema = "{}" });

        // Act.
        var count = await budget.CountAsync(messages, true, CancellationToken.None);

        // Assert.
        count.TotalTokens.Should().Be(100);
        count.IsEstimate.Should().BeFalse();
    }

    [Fact]
    public async Task Missing_usage_falls_back_to_the_entire_history_including_tools()
    {
        // Arrange.
        var client = new RecordingClient { Count = _ => throw new HttpRequestException() };
        var tool = new AiToolDefinition { Name = "test", Description = "A tool", ParametersJsonSchema = "{}" };
        var messages = new[] { UserMessage("first"), UserMessage("second") };
        var budget = new CodebaseContextBudget(client, [tool]);
        budget.RecordUsage([messages[0]], new AiModelResponse());

        // Act.
        var count = await budget.CountAsync(messages, true, CancellationToken.None);

        // Assert.
        count.TotalTokens.Should().BeGreaterThan(RequestTokenEstimator.EstimateMessages(messages));
        count.IsEstimate.Should().BeTrue();
    }

    [Fact]
    public async Task Missing_usage_preserves_the_last_confirmed_input_count_across_turns()
    {
        // Arrange.
        var client = new RecordingClient
        {
            Count = request => request.Messages.Count == 1 ?
                new AiRequestTokenCount { TotalTokens = 3_000, IsEstimate = false } :
                null
        };

        var budget = new CodebaseContextBudget(client, []);
        var first = UserMessage("first");
        var second = UserMessage("second");
        await budget.CountAsync([first], true, CancellationToken.None);
        budget.RecordUsage([first], new AiModelResponse());

        // Act.
        var next = await budget.CountAsync([first, second], true, CancellationToken.None);
        budget.RecordUsage([first, second], WithUsage(0));
        var last = await budget.CountAsync([first, second, UserMessage("third")], true, CancellationToken.None);

        // Assert.
        next.TotalTokens.Should().BeGreaterThan(3_000);
        last.TotalTokens.Should().BeGreaterThan(next.TotalTokens);
        last.IsEstimate.Should().BeTrue();
    }

    [Fact]
    public async Task Tool_results_over_the_explicit_limit_are_not_sent_when_usage_is_missing()
    {
        // Arrange.
        var client = new RecordingClient(RecordingClient.Call("counting"))
        {
            MaxInputTokens = 3_010,
            Summary = "The counter returned 1.",
            Count = request => new AiRequestTokenCount
            {
                TotalTokens = request.Messages.Count == 2 ? 3_000 : 3_019,
                IsEstimate = false
            }
        };

        var agent = AiAssertionAgent
            .CreateBuilder(client)
            .WithTools([new CountingTool()])
            .Build();

        // Act.
        var result = await agent.VerifyThat("Check the counter.");

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.NotDetermined);
        result.Reason.Should().Contain("3019").And.Contain("3010");
        client.Requests.Should().ContainSingle(request => request.Tools.Count > 0);
    }

    [Theory]
    [InlineData(2_542, false)]
    [InlineData(2_450, true)]
    public async Task Compaction_only_replaces_tool_evidence_when_the_summary_saves_space(
        int summaryTokens,
        bool compacted)
    {
        // Arrange.
        var client = new RecordingClient(RecordingClient.Call("counting"), RecordingClient.Verdict())
        {
            ContextWindowTokens = 2_750,
            Summary = "The counter returned 1.",
            Count = request => new AiRequestTokenCount
            {
                TotalTokens = request.Messages.Count switch
                {
                    2 => 2_440,
                    3 => summaryTokens,
                    _ => 2_459
                },
                IsEstimate = false
            }
        };

        var agent = AiAssertionAgent
            .CreateBuilder(client)
            .WithTools([new CountingTool()])
            .WithExecutionTrace()
            .Build();

        // Act.
        var result = await agent.VerifyThat("Check the counter.");

        // Assert.
        var history = client.Requests.Last().Messages;
        var entries = result.ExecutionTrace!.Entries.OfType<AiAssertionConversationCompactionTraceEntry>();
        entries.Should().HaveCount(compacted ? 1 : 0);
        history.Last().Content.Should().Contain(compacted ? "The counter returned 1." : """{"value":1}""");
    }

    [Theory]
    [InlineData(false, false, AiAssertionVerdict.Passed)]
    [InlineData(false, true, AiAssertionVerdict.Passed)]
    [InlineData(true, false, AiAssertionVerdict.NotDetermined)]
    public async Task Context_overflow_allows_one_smaller_retry_in_the_same_iteration(
        bool rejectRetry,
        bool verboseSummary,
        AiAssertionVerdict expected)
    {
        // Arrange.
        var tool = new CountingTool();
        var client = OverflowingClient(tool, verboseSummary, rejectRetry);

        var agent = AiAssertionAgent
            .CreateBuilder(client)
            .WithTools([tool])
            .WithExecutionTrace()
            .WithMaxIterations(2)
            .Build();

        // Act.
        var result = await agent.VerifyThat("requirement");

        // Assert.
        result.Verdict.Should().Be(expected);
        tool.Executions.Should().Be(1);
        var exchanges = result.ExecutionTrace!.Entries.OfType<AiAssertionModelExchangeTraceEntry>().ToArray();
        exchanges.Should().HaveCount(3);
        exchanges[1].Error.Should().Contain(nameof(ContextWindowExceededException));

        result.ExecutionTrace.Entries
            .Should()
            .ContainSingle(entry => entry is AiAssertionConversationCompactionTraceEntry);

        exchanges[1].ActualInputTokens.Should().BeNull();
        exchanges[1].EstimationErrorPercent.Should().BeNull();
        exchanges[2].EstimatedInputTokens.Should().BePositive().And.BeLessThan(exchanges[1].EstimatedInputTokens);
        exchanges[2].Request.Messages.Take(2).Should().BeEquivalentTo(exchanges[1].Request.Messages.Take(2));
        exchanges[2].Request.Messages[2].Content.Should().Contain("The counter returned 1.");
    }

    [Theory]
    [InlineData(3_070, 2_179, false, AiAssertionVerdict.Passed)]
    [InlineData(3_070, 2_180, false, AiAssertionVerdict.NotDetermined)]
    [InlineData(3_070, 2_220, false, AiAssertionVerdict.NotDetermined)]
    [InlineData(128_000, 2_220, true, AiAssertionVerdict.NotDetermined)]
    public async Task Retry_requires_a_smaller_input_according_to_the_provider(
        int contextWindow,
        int retryTokens,
        bool isEstimate,
        AiAssertionVerdict expected)
    {
        // Arrange.
        var tool = new CountingTool();

        var client = OverflowingClient(
            tool,
            contextWindow: contextWindow,
            count: request => CountInput(request, retryTokens, isEstimate));

        var agent = AiAssertionAgent
            .CreateBuilder(client)
            .WithTools([tool])
            .Build();

        // Act.
        var result = await agent.VerifyThat("requirement");

        // Assert.
        result.Verdict.Should().Be(expected);
        tool.Executions.Should().Be(1);
        var generations = client.Requests.Where(request => request.Tools.Count > 0).ToArray();
        generations.Should().HaveCount(expected == AiAssertionVerdict.Passed ? 3 : 2);
    }

    [Fact]
    public async Task Mandatory_input_that_exceeds_the_window_is_not_retried()
    {
        // Arrange.
        var client = new RecordingClient { Respond = _ => throw new ContextWindowExceededException("overflow") };
        var agent = AiAssertionAgent.CreateBuilder(client).Build();

        // Act.
        var result = await agent.VerifyThat("requirement");

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.NotDetermined);
        result.Reason.Should().Contain("context window");
        client.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task Network_errors_do_not_trigger_compaction()
    {
        // Arrange.
        var client = new RecordingClient { Respond = _ => throw new HttpRequestException("offline") };
        var agent = AiAssertionAgent.CreateBuilder(client).Build();

        // Act.
        var check = () => agent.VerifyThat("requirement");

        // Assert.
        await check.Should().ThrowAsync<HttpRequestException>();
        client.Requests.Should().ContainSingle();
    }

    private static RecordingClient OverflowingClient(
        CountingTool tool,
        bool verboseSummary = false,
        bool rejectRetry = false,
        int contextWindow = 128_000,
        Func<AiModelRequest, AiRequestTokenCount?>? count = null)
    {
        var attempt = 0;

        return new RecordingClient
        {
            ContextWindowTokens = contextWindow,
            Count = count,
            Summary = verboseSummary ?
                "Findings:\nThe counter returned 1.\nCoverage:\n" + new string('x', 2_000) :
                "The counter returned 1.",
            Respond = _ => ++attempt switch
            {
                1 => Task.FromResult(RecordingClient.Call(tool.Name)),
                2 => throw new ContextWindowExceededException("overflow"),
                3 when rejectRetry => throw new ContextWindowExceededException("overflow"),
                _ => Task.FromResult(RecordingClient.Verdict())
            }
        };
    }

    private static AiRequestTokenCount CountInput(AiModelRequest request, int retryTokens, bool isEstimate)
    {
        const int initialTokens = 2_100;
        const int rejectedTokens = 2_180;

        var tokens = request.Messages.Any(message => message.Role == "tool") ?
            rejectedTokens :
            request.Messages.Count > 2 ? retryTokens : initialTokens;

        return new AiRequestTokenCount { TotalTokens = tokens, IsEstimate = isEstimate };
    }

    private static AiChatMessage UserMessage(string text) =>
        new() { Role = "user", Content = text };

    private static AiModelResponse WithUsage(int tokens) =>
        new()
        {
            Metadata = new AiModelResponseMetadata
            {
                Provider = "Test",
                RequestedModel = "test-model",
                Temperature = 0,
                Usage = new AiTokenUsage { PromptTokens = tokens, CompletionTokens = 5000 }
            }
        };
}
