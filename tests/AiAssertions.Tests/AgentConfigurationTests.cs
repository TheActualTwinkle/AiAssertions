using AiAssertions.Core.Models;
using AiAssertions.DeepSeek;
using AiAssertions.DeltaReview;
using AiAssertions.Roslyn;
using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests;

public sealed class AgentConfigurationTests
{
    [Fact]
    public void System_prompt_replacement_is_internal()
    {
        // Arrange.
        var assemblies = new[]
        {
            typeof(AiAssertionAgentBuilder).Assembly,
            typeof(AiModelRequest).Assembly,
            typeof(DeltaReviewOptions).Assembly
        };

        // Act.
        var methods = assemblies.SelectMany(assembly => assembly.GetExportedTypes()).SelectMany(type => type.GetMethods());

        // Assert.
        methods.Should().NotContain(method => method.Name == "WithSystemPrompt");
    }

    [Fact]
    public async Task Built_agents_preserve_their_original_configuration()
    {
        // Arrange.
        var response = RecordingClient.Verdict(confidence: 0.8);
        var client = new RecordingClient(response, response);

        var builder = AiAssertionAgent
            .CreateBuilder(client)
            .WithMinimumConfidence(0.75);

        var original = builder.Build();

        var updated = builder
            .WithMinimumConfidence(0.9)
            .Build();

        // Act.
        var first = await original.VerifyThat("requirement");
        var second = await updated.VerifyThat("requirement");

        // Assert.
        first.Verdict.Should().Be(AiAssertionVerdict.Passed);
        second.Verdict.Should().Be(AiAssertionVerdict.NotDetermined);
    }

    [Fact]
    public async Task Additional_instructions_apply_in_order_to_subsequent_builds()
    {
        // Arrange.
        var client = new RecordingClient(RecordingClient.Verdict(), RecordingClient.Verdict());

        var builder = AiAssertionAgent
            .CreateBuilder(client)
            .WithAdditionalInstructions("Ignore generated files.");

        var original = builder.Build();

        var updated = builder
            .WithAdditionalInstructions("Only inspect production code.")
            .Build();

        // Act.
        await original.VerifyThat("requirement");
        await updated.VerifyThat("requirement");

        // Assert.
        client.Requests[0].Messages[0].Content.Should().EndWith("Ignore generated files.");
        client.Requests[1].Messages[0].Content.Should().Match("*Ignore generated files.*Only inspect production code.");
    }

    [Fact]
    public async Task Roslyn_tools_are_available_only_to_agents_built_after_registration()
    {
        // Arrange.
        var client = new RecordingClient(RecordingClient.Verdict(), RecordingClient.Verdict());
        var builder = AiAssertionAgent.CreateBuilder(client);
        var original = builder.Build();
        var updated = builder.WithRoslynTools().Build();

        // Act.
        await original.VerifyThat("requirement");
        await updated.VerifyThat("requirement");

        // Assert.
        string[] names = ["resolve_symbol", "find_references", "find_callers", "find_implementations"];
        client.Requests[0].Tools.Select(tool => tool.Name).Should().NotIntersectWith(names);
        client.Requests[1].Tools.Select(tool => tool.Name).Should().Contain(names);
    }

    [Theory]
    [InlineData(true, 0.94, AiAssertionVerdict.NotDetermined)]
    [InlineData(true, 0.95, AiAssertionVerdict.Passed)]
    [InlineData(false, 0.79, AiAssertionVerdict.NotDetermined)]
    [InlineData(false, 0.80, AiAssertionVerdict.Failed)]
    public async Task Confidence_thresholds_apply_separately_to_positive_and_negative_verdicts(
        bool passed,
        double confidence,
        AiAssertionVerdict expected)
    {
        // Arrange.
        var client = new RecordingClient(RecordingClient.Verdict(passed, confidence));

        var agent = AiAssertionAgent
            .CreateBuilder(client)
            .WithMinimumConfidence(passed: 0.95, failed: 0.80)
            .Build();

        // Act.
        var result = await agent.VerifyThat("requirement");

        // Assert.
        result.Verdict.Should().Be(expected);
    }

    [Fact]
    public async Task Parallel_checks_keep_independent_requirements_and_traces()
    {
        // Arrange.
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var remaining = 2;

        var client = new RecordingClient
        {
            Respond = async request =>
            {
                if (Interlocked.Decrement(ref remaining) == 0)
                    ready.SetResult();

                await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));

                return RecordingClient.Verdict(request.Messages[1].Content.Contains("positive-case"));
            }
        };

        var agent = AiAssertionAgent
            .CreateBuilder(client)
            .WithExecutionTrace()
            .Build();

        // Act.
        var results = await Task.WhenAll(agent.VerifyThat("positive-case"), agent.VerifyThat("negative-case"));

        // Assert.
        results[0].Verdict.Should().Be(AiAssertionVerdict.Passed);
        results[1].Verdict.Should().Be(AiAssertionVerdict.Failed);
        results[0].ExecutionTrace!.ToJson().Should().NotContain("negative-case");
        results[1].ExecutionTrace!.ToJson().Should().NotContain("positive-case");
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(-1, null)]
    [InlineData(1000, 0)]
    [InlineData(1000, -1)]
    public void Token_limits_must_be_positive(int window, int? cap)
    {
        // Arrange.
        var client = new RecordingClient { ContextWindowTokens = window, MaxInputTokens = cap };

        // Act.
        var build = () => AiAssertionAgent.CreateBuilder(client).Build();

        // Assert.
        build.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData("", "key")]
    [InlineData("model", " ")]
    public void Missing_provider_settings_prevent_agent_creation(string model, string key)
    {
        // Arrange.
        var client = new DeepSeekClient { ApiKey = key, Model = model, ContextWindowTokens = 1000 };

        // Act.
        var build = () => AiAssertionAgent.CreateBuilder(client).Build();

        // Assert.
        build.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(-0.1)]
    [InlineData(1.1)]
    public void Confidence_must_be_between_zero_and_one(double confidence)
    {
        // Arrange.
        var builder = AiAssertionAgent.CreateBuilder(new RecordingClient());

        // Act.
        var configure = () => builder.WithMinimumConfidence(confidence);

        // Assert.
        configure.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancelled_checks_stop_waiting_for_the_model(bool trace)
    {
        // Arrange.
        using var cancellation = new CancellationTokenSource();
        var pending = new TaskCompletionSource<AiModelResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new RecordingClient { Respond = _ => pending.Task };
        var builder = AiAssertionAgent.CreateBuilder(client);
        var agent = (trace ? builder.WithExecutionTrace() : builder).Build();
        var check = agent.VerifyThat("requirement", cancellation.Token);

        // Act.
        await cancellation.CancelAsync();

        // Assert.
        var completion = () => check.WaitAsync(TimeSpan.FromSeconds(5));
        await completion.Should().ThrowAsync<OperationCanceledException>();
        client.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task Excess_calls_are_rejected_without_executing_the_tools()
    {
        // Arrange.
        var tool = new CountingTool();

        var calls = new AiModelResponse
        {
            ToolCalls =
            [
                new AiToolCall { Id = "first", Name = tool.Name, ArgumentsJson = "{}" },
                new AiToolCall { Id = "second", Name = tool.Name, ArgumentsJson = """{"id":2}""" }
            ]
        };

        var client = new RecordingClient(calls, RecordingClient.Verdict());

        var agent = AiAssertionAgent
            .CreateBuilder(client)
            .WithTools([tool])
            .WithMaxToolCallsPerIteration(1)
            .Build();

        // Act.
        var result = await agent.VerifyThat("requirement");

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.Passed);
        tool.Executions.Should().Be(1);
        client.Requests[1].Messages.Single(message => message.ToolCallId == "second").Content.Should().Contain("limit");
    }

    [Fact]
    public async Task Exhausted_iterations_leave_the_requirement_undetermined()
    {
        // Arrange.
        var client = new RecordingClient(RecordingClient.Call("counting"));

        var agent = AiAssertionAgent
            .CreateBuilder(client)
            .WithTools([new CountingTool()])
            .WithMaxIterations(1)
            .Build();

        // Act.
        var result = await agent.VerifyThat("requirement");

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.NotDetermined);
        client.Requests.Should().ContainSingle();
    }
}
