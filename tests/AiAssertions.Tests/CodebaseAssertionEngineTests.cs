using System.Diagnostics;
using System.Text.Json;
using AiAssertions.Core.Agent;
using AiAssertions.Core.Models;
using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests;

public sealed class CodebaseAssertionEngineTests
{
    [Fact]
    public async Task Initial_evidence_shares_one_file_limit_and_excludes_build_outputs()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        await CreateSourceTreeAsync(directory);

        var options = new CodebaseAssertionOptions
        {
            WorkingDirectory = directory.Path,
            IncludedPaths = ["src", "notes.md"]
        };

        var client = new RecordingClient(RecordingClient.Verdict());
        var engine = new CodebaseAssertionEngine(client, options: options);

        // Act.
        await engine.EvaluateAsync("requirement");

        // Assert.
        var request = client.Requests.Single();
        var evidence = request.Messages[1].Content;
        evidence.Should().Contain("File: ", Exactly.Times(20));
        evidence.Should().Contain("src/nested/18.cs").And.NotContain("src/nested/19.cs");
        evidence.Should().Contain(new string('x', 30_000)).And.NotContain(new string('x', 30_001));
        evidence.Should().NotContain("generated").And.NotContain("not source");
        request.Tools.Should().Contain(tool => tool.Name == "read_file");
    }

    [Fact]
    public async Task Repeated_tool_calls_reuse_results_regardless_of_argument_order()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        var tool = new CountingTool();

        var client = new RecordingClient(
            ToolResponse("call-1", """{"second":2,"first":1}"""),
            ToolResponse("call-2", """{"first":1,"second":2}"""),
            RecordingClient.Verdict());

        var engine = new CodebaseAssertionEngine(
            client,
            [tool],
            new CodebaseAssertionOptions { WorkingDirectory = directory.Path });

        // Act.
        var result = await engine.EvaluateAsync("requirement");

        // Assert.
        result.Passed.Should().BeTrue();
        tool.Executions.Should().Be(1);
        var cachedMessage = client.Requests[^1].Messages.Single(message => message.ToolCallId == "call-2");
        using var cachedResult = JsonDocument.Parse(cachedMessage.Content);
        cachedResult.RootElement.GetProperty("cached").GetBoolean().Should().BeTrue();
    }

    [Theory]
    [InlineData(@"Source\\Core\\Service.cs", "Source/Core/Service.cs")]
    [InlineData(@"Source\Core\Service.cs", "Source/Core/Service.cs")]
    [InlineData(@"Source\Core\new\test.cs", "Source/Core/new/test.cs")]
    public async Task Windows_evidence_paths_are_normalized_even_with_invalid_json_escaping(
        string path,
        string expected)
    {
        // Arrange.
        var client = new RecordingClient(new AiModelResponse
        {
            Content = $$$"""
                {
                    "passed": true, "confidence": 1, "is_conclusive": true, "reason": "ok",
                    "evidence": [{"file":"{{{path}}}","start_line":1,"end_line":2,"description":"code"}],
                    "missing_evidence": []
                }
                """
        });

        var agent = AiAssertionAgent.CreateBuilder(client).Build();

        // Act.
        var result = await agent.VerifyThat("requirement");

        // Assert.
        result.Evidence.Should().ContainSingle().Which.File.Should().Be(expected);
    }

    [Fact]
    public async Task Damaged_verdicts_retain_recoverable_evidence()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();

        var client = new RecordingClient(new AiModelResponse
        {
            Content = """{"passed":true,"confidence":0.91,"is_conclusive":true,"reason":"ok","evidence":[{"file":"Source\\Core\\Service.cs","start_line":3,"end_line":5,"description":"code"}],"missing_evidence":[] BROKEN""",
            ToolCalls = []
        });

        var engine = new CodebaseAssertionEngine(
            client,
            options: new CodebaseAssertionOptions { WorkingDirectory = directory.Path });

        // Act.
        var result = await engine.EvaluateAsync("requirement");

        // Assert.
        result.Passed.Should().BeTrue();
        result.Confidence.Should().Be(0.91);
        result.IsConclusive.Should().BeTrue();
        result.Reason.Should().Be("ok");
        result.Evidence.Should().ContainSingle().Which.File.Should().Be("Source/Core/Service.cs");

        result.MissingEvidence
            .Should()
            .ContainSingle()
            .Which.Description
            .Should()
            .Contain("parsed best-effort");
    }

    [Theory]
    [InlineData("Verdict follows:\n{0}\nEnd of verdict.")]
    [InlineData("The requirement is satisfied.\n```json\n{0}\n```")]
    public async Task Surrounding_text_does_not_hide_the_verdict(string template)
    {
        // Arrange.
        var verdict = RecordingClient.Verdict(confidence: 0.95);
        var client = new RecordingClient(verdict with { Content = string.Format(template, verdict.Content) });
        var agent = AiAssertionAgent.CreateBuilder(client).Build();

        // Act.
        var result = await agent.VerifyThat("requirement");

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.Passed);
        result.Confidence.Should().Be(0.95);
        result.MissingEvidence.Should().BeEmpty();
    }

    [Fact]
    public async Task Unreadable_verdicts_explain_why_the_check_is_inconclusive()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();

        var client = new RecordingClient(new AiModelResponse
        {
            Content = "not json at all",
            ToolCalls = []
        });

        var engine = new CodebaseAssertionEngine(
            client,
            options: new CodebaseAssertionOptions { WorkingDirectory = directory.Path });

        // Act.
        var result = await engine.EvaluateAsync("requirement");

        // Assert.
        result.Passed.Should().BeFalse();
        result.IsConclusive.Should().BeFalse();

        result.MissingEvidence
            .Should()
            .ContainSingle()
            .Which.Description
            .Should()
            .Contain("parsed best-effort");
    }

    [Fact]
    public async Task Failed_tool_calls_can_be_retried()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        var tool = new FailingOnceTool();

        var client = new RecordingClient(
            ToolResponse("call-1", "{}"),
            ToolResponse("call-2", "{}"),
            RecordingClient.Verdict());

        var engine = new CodebaseAssertionEngine(
            client,
            [tool],
            new CodebaseAssertionOptions { WorkingDirectory = directory.Path });

        // Act.
        var result = await engine.EvaluateAsync("requirement");

        // Assert.
        result.Passed.Should().BeTrue();
        tool.Executions.Should().Be(2);
        var retriedMessage = client.Requests[^1].Messages.Single(message => message.ToolCallId == "call-2");
        using var retriedResult = JsonDocument.Parse(retriedMessage.Content);
        retriedResult.RootElement.TryGetProperty("cached", out _).Should().BeFalse();
        retriedResult.RootElement.GetProperty("value").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task Checks_time_out_even_if_the_model_ignores_cancellation()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();

        var engine = new CodebaseAssertionEngine(
            new HangingClient(),
            options: new CodebaseAssertionOptions
            {
                WorkingDirectory = directory.Path,
                Timeout = TimeSpan.FromMilliseconds(100)
            });

        var stopwatch = Stopwatch.StartNew();

        // Act.
        var result = await engine.EvaluateAsync("requirement");

        stopwatch.Stop();

        // Assert.
        result.IsConclusive.Should().BeFalse();
        result.Reason.Should().Contain("Timed out");
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Checks_time_out_even_if_a_tool_ignores_cancellation(bool useSharedState)
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        var client = new RecordingClient(ToolResponse("call-1", "{}"));

        var engine = new CodebaseAssertionEngine(
            client,
            [new HangingTool(useSharedState)],
            new CodebaseAssertionOptions
            {
                WorkingDirectory = directory.Path,
                Timeout = TimeSpan.FromMilliseconds(100)
            });

        var stopwatch = Stopwatch.StartNew();

        // Act.
        var result = await engine.EvaluateAsync("requirement");

        stopwatch.Stop();

        // Assert.
        result.IsConclusive.Should().BeFalse();
        result.Reason.Should().Contain("Timed out");
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    private static async Task CreateSourceTreeAsync(TemporaryDirectory directory)
    {
        Directory.CreateDirectory(directory.File("src/nested"));
        Directory.CreateDirectory(directory.File("src/bin"));
        Directory.CreateDirectory(directory.File("src/obj"));
        await File.WriteAllTextAsync(directory.File("notes.md"), new string('x', 30_001));
        await File.WriteAllTextAsync(directory.File("src/bin/Output.cs"), "generated");
        await File.WriteAllTextAsync(directory.File("src/obj/Output.cs"), "generated");
        await File.WriteAllTextAsync(directory.File("src/Config.txt"), "not source");

        for (var index = 0; index < 20; index++)
            await File.WriteAllTextAsync(directory.File($"src/nested/{index:D2}.cs"), $"class Item{index} {{ }}");
    }

    private static AiModelResponse ToolResponse(
        string id,
        string argumentsJson,
        string name = "counting") =>
        new()
        {
            Content = null,
            ToolCalls =
            [
                new AiToolCall
                {
                    Id = id,
                    Name = name,
                    ArgumentsJson = argumentsJson
                }
            ]
        };
}
