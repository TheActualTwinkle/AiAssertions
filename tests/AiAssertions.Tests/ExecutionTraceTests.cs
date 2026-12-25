using System.Text.Json;
using AiAssertions.Core.Abstractions;
using AiAssertions.Core.Models;
using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests;

public sealed class ExecutionTraceTests
{
    [Theory]
    [InlineData(110, 10)]
    [InlineData(100, 0)]
    [InlineData(94, -6)]
    public async Task Trace_errors_distinguish_overestimates_from_underestimates(int estimate, double error)
    {
        // Arrange.
        var client = new RecordingClient(VerdictResponse())
        {
            Count = _ => new AiRequestTokenCount { TotalTokens = estimate }
        };

        var agent = AiAssertionAgent
            .CreateBuilder(client)
            .WithExecutionTrace()
            .Build();

        // Act.
        var result = await agent.VerifyThat("requirement");

        // Assert.
        var exchange = result.ExecutionTrace!.Entries.OfType<AiAssertionModelExchangeTraceEntry>().Single();
        exchange.EstimatedInputTokens.Should().Be(estimate);
        exchange.ActualInputTokens.Should().Be(100);
        exchange.EstimationErrorPercent.Should().Be(error);

        using var json = JsonDocument.Parse(result.ExecutionTrace.ToJson());
        var entry = json.RootElement.GetProperty("entries")[0];
        entry.GetProperty("estimatedInputTokens").GetInt64().Should().Be(estimate);
        entry.GetProperty("actualInputTokens").GetInt64().Should().Be(100);
        entry.GetProperty("estimationErrorPercent").GetDouble().Should().Be(error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    public async Task Missing_or_zero_prompt_usage_leaves_the_percentage_unknown(long? actual)
    {
        // Arrange.
        var response = VerdictResponse();

        var client = new RecordingClient(response with
        {
            Metadata = response.Metadata! with { Usage = new AiTokenUsage { PromptTokens = actual } }
        });

        var agent = AiAssertionAgent
            .CreateBuilder(client)
            .WithExecutionTrace()
            .Build();

        // Act.
        var result = await agent.VerifyThat("requirement");

        // Assert.
        var exchange = result.ExecutionTrace!.Entries.OfType<AiAssertionModelExchangeTraceEntry>().Single();
        exchange.EstimatedInputTokens.Should().BePositive();
        exchange.ActualInputTokens.Should().Be(actual);
        exchange.EstimationErrorPercent.Should().BeNull();
    }

    [Fact]
    public async Task Traces_preserve_the_order_of_model_exchanges_and_tool_calls()
    {
        // Arrange.
        var client = new RecordingClient(RecordingClient.Call("list_projects"), VerdictResponse());

        var agent = AiAssertionAgent
            .CreateBuilder(client)
            .WithExecutionTrace()
            .Build();

        // Act.
        var result = await agent.VerifyThat("requirement");

        // Assert.
        var entries = result.ExecutionTrace!.Entries;
        entries.Select(entry => entry.Sequence).Should().Equal(1, 2, 3, 4, 5);
        entries[0].Should().BeOfType<AiAssertionModelExchangeTraceEntry>();
        entries[1].Should().BeOfType<AiAssertionToolExecutionTraceEntry>().Which.ToolCallId.Should().Be("call-1");
        entries[2].Should().BeOfType<AiAssertionModelExchangeTraceEntry>();
        entries[3].Should().BeOfType<AiAssertionModelVerdictReceivedTraceEntry>();
        entries[4].Should().BeOfType<AiAssertionFinalVerdictTraceEntry>();
    }

    [Fact]
    public async Task Serialized_traces_identify_each_event_and_the_final_decision()
    {
        // Arrange.
        var client = new RecordingClient(RecordingClient.Call("list_projects"), VerdictResponse());

        var agent = AiAssertionAgent
            .CreateBuilder(client)
            .WithExecutionTrace()
            .Build();

        var result = await agent.VerifyThat("requirement");

        // Act.
        var serialized = result.ExecutionTrace!.ToJson();

        // Assert.
        using var json = JsonDocument.Parse(serialized);
        var entries = json.RootElement.GetProperty("entries");

        entries
            .EnumerateArray()
            .Select(entry => entry.GetProperty("kind").GetString())
            .Should()
            .Equal("modelExchange", "toolExecution", "modelExchange", "modelVerdictReceived", "finalVerdict");

        entries[4].GetProperty("verdict").GetString().Should().Be("passed");
        entries[4].GetProperty("decision").GetString().Should().Be("accepted");
    }

    [Fact]
    public async Task Low_confidence_traces_distinguish_the_model_verdict_from_the_final_decision()
    {
        // Arrange.
        var response = RecordingClient.Verdict(confidence: 0.5);

        var agent = AiAssertionAgent
            .CreateBuilder(new RecordingClient(response))
            .WithMinimumConfidence(0.9)
            .WithExecutionTrace()
            .Build();

        // Act.
        var result = await agent.VerifyThat("requirement");

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.NotDetermined);
        var modelVerdict = result.ExecutionTrace!.Entries.OfType<AiAssertionModelVerdictReceivedTraceEntry>().Single();
        modelVerdict.Passed.Should().BeTrue();
        modelVerdict.Confidence.Should().Be(0.5);

        var finalVerdict = result.ExecutionTrace.Entries.OfType<AiAssertionFinalVerdictTraceEntry>().Single();
        finalVerdict.Verdict.Should().Be(AiAssertionVerdict.NotDetermined);
        finalVerdict.ModelVerdictReceived.Should().BeTrue();
        finalVerdict.ModelPassed.Should().BeTrue();
        finalVerdict.ModelIsConclusive.Should().BeTrue();
        finalVerdict.AppliedConfidenceThreshold.Should().Be(0.9);
        finalVerdict.Decision.Should().Be(AiAssertionFinalVerdictDecision.BelowConfidenceThreshold);
        finalVerdict.Reason.Should().Contain("below the configured minimum");
    }

    [Fact]
    public async Task Unreadable_verdicts_include_the_parsing_reason_in_the_trace()
    {
        // Arrange.
        var response = new AiModelResponse
        {
            Content = "not json at all",
            ToolCalls = []
        };

        var agent = AiAssertionAgent
            .CreateBuilder(new RecordingClient(response))
            .WithExecutionTrace()
            .Build();

        // Act.
        var result = await agent.VerifyThat("requirement");

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.NotDetermined);
        var modelVerdict = result.ExecutionTrace!.Entries.OfType<AiAssertionModelVerdictReceivedTraceEntry>().Single();
        modelVerdict.IsConclusive.Should().BeFalse();
        modelVerdict.ParsingError.Should().Contain("Could not extract valid JSON");

        var finalVerdict = result.ExecutionTrace.Entries.OfType<AiAssertionFinalVerdictTraceEntry>().Single();
        finalVerdict.Verdict.Should().Be(AiAssertionVerdict.NotDetermined);
        finalVerdict.Decision.Should().Be(AiAssertionFinalVerdictDecision.ModelInconclusive);
        finalVerdict.Reason.Should().Contain("Could not extract valid JSON");
    }

    [Fact]
    public async Task Timeouts_record_a_final_decision_without_a_model_verdict()
    {
        // Arrange.
        var agent = AiAssertionAgent
            .CreateBuilder(new HangingClient())
            .WithTimeout(TimeSpan.FromMilliseconds(100))
            .WithExecutionTrace()
            .Build();

        // Act.
        var result = await agent.VerifyThat("requirement");

        // Assert.
        result.ExecutionTrace.Should().NotBeNull();

        result.ExecutionTrace!.Entries
            .Should()
            .NotContain(
                entry => entry is AiAssertionModelVerdictReceivedTraceEntry);

        var failedExchange = result.ExecutionTrace.Entries.OfType<AiAssertionModelExchangeTraceEntry>().Single();
        failedExchange.RequestMetadata!.RequestedModel.Should().Be("hanging-model");
        failedExchange.Response.Should().BeNull();
        failedExchange.Error.Should().Contain(nameof(TaskCanceledException));

        var finalVerdict = result.ExecutionTrace.Entries.OfType<AiAssertionFinalVerdictTraceEntry>().Single();
        finalVerdict.Verdict.Should().Be(AiAssertionVerdict.NotDetermined);
        finalVerdict.ModelVerdictReceived.Should().BeFalse();
        finalVerdict.ModelPassed.Should().BeNull();
        finalVerdict.ModelIsConclusive.Should().BeNull();
        finalVerdict.AppliedConfidenceThreshold.Should().BeNull();
        finalVerdict.Decision.Should().Be(AiAssertionFinalVerdictDecision.NoModelVerdict);
        finalVerdict.Reason.Should().Contain("Timed out");
    }

    private static AiRequestTokenCount CountCompactionInput(AiModelRequest request)
    {
        const int summaryTokens = 105;
        const int tokensWithToolResult = 950;
        const int normalTokens = 200;

        var tokens = request.Tools.Count == 0 ?
            summaryTokens :
            request.Messages.Any(message => message.Role == "tool") ? tokensWithToolResult : normalTokens;

        return new AiRequestTokenCount { TotalTokens = tokens, IsEstimate = false };
    }

    private static AiModelResponse VerdictResponse() =>
        RecordingClient.Verdict() with
        {
            Metadata = new AiModelResponseMetadata
            {
                Provider = "Test",
                RequestedModel = "test-model",
                ResponseModel = "test-model-2026-08-06",
                Temperature = 0.25,
                FinishReason = "stop",
                Usage = new AiTokenUsage
                {
                    PromptTokens = 100,
                    CompletionTokens = 20,
                    TotalTokens = 120
                }
            }
        };
}
