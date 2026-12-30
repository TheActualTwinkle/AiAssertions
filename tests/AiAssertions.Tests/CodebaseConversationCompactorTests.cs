using AiAssertions.Core.Abstractions;
using AiAssertions.Core.Agent;
using AiAssertions.Core.Models;
using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests;

public sealed class CodebaseConversationCompactorTests
{
    [Fact]
    public async Task Short_histories_reach_the_model_unchanged()
    {
        // Arrange.
        var messages = StartConversation();
        AddReadFileTurn(messages, "call-1", "README.md", 1, new string('x', 200));
        AddReadFileTurn(messages, "call-2", ".gitignore", 1, new string('y', 200));
        var client = CreateSummaryClient("unused");

        // Act.
        var result = await CompactAsync(messages, client);

        // Assert.
        result.Should().Equal(messages);
        client.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Summaries_preserve_evidence_across_iterations()
    {
        // Arrange.
        var messages = StartConversation();
        AddReadFileTurn(messages, "call-1", "README.md", 1, new string('a', 9_000));
        AddReadFileTurn(messages, "call-2", "README.md", 121, new string('b', 9_000));
        AddReadFileTurn(messages, "call-3", ".gitignore", 1, new string('c', 1_000));
        var client = CreateSummaryClient("README.md lines 1-240 were inspected.");
        var checkpoint = new CodebaseConversationCheckpoint();

        var accepted = await CompactAsync(messages, client, checkpoint);
        checkpoint.UpdateHistory(messages, accepted);

        // Act.
        var next = await CompactAsync(messages, client, checkpoint);

        // Assert.
        client.Requests.Should().ContainSingle();
        GetCheckpoint(next).Content.Should().Contain("README.md lines 1-240 were inspected.");
        next.Should().NotContain(message => message.ToolCallId == "call-1" || message.ToolCallId == "call-2");
        next.Should().Contain(message => message.ToolCallId == "call-3" && message.Role == "tool");
    }

    [Fact]
    public async Task Rejected_compaction_keeps_the_previous_findings_and_new_tool_results()
    {
        // Arrange.
        var messages = StartConversation();
        AddReadFileTurn(messages, "first", "README.md", 1, new string('a', 18_000));
        var checkpoint = new CodebaseConversationCheckpoint();
        var client = CreateSummaryClient("README.md defines the retry policy.");
        var accepted = await CompactAsync(messages, client, checkpoint);
        checkpoint.UpdateHistory(messages, accepted);
        AddReadFileTurn(messages, "second", "Policy.cs", 1, "const int retries = 42;");

        var largerSummary = new RecordingClient
        {
            Summary = "An unnecessarily long replacement.",
            MaxInputTokens = 1_000,
            Count = request => new AiRequestTokenCount
            {
                TotalTokens = request.Messages.Any(message => message.Role == "tool") ? 950 : 990,
                IsEstimate = false
            }
        };

        // Act.
        var next = await CompactAsync(messages, largerSummary, checkpoint);
        var following = await CompactAsync(messages, client, checkpoint);

        // Assert.
        next.Should().Equal(following);
        GetCheckpoint(following).Content.Should().Contain("README.md defines the retry policy.");
        following.Last().Content.Should().Contain("retries = 42");
    }

    [Fact]
    public async Task Tight_budgets_keep_findings_before_checkpoint_instructions()
    {
        // Arrange.
        var messages = ToolTurn("""{"score":42}""");
        const string finding = "The score was 42.";

        var client = new RecordingClient
        {
            Summary = finding,
            MaxInputTokens = 1_000,
            Count = request => new AiRequestTokenCount
            {
                TotalTokens = request.Messages.Count switch
                {
                    2 => 500,
                    3 => 950 + request.Messages.Last().Content.Length,
                    _ => 1_010
                },
                IsEstimate = false
            }
        };

        // Act.
        var result = await CompactAsync(messages, client);

        // Assert.
        result.Take(2).Should().Equal(messages.Take(2));
        result.Last().Content.Should().Contain(finding);
    }

    [Fact]
    public async Task Oversized_single_turns_can_be_summarized()
    {
        // Arrange.
        var messages = StartConversation();
        AddReadFileTurn(messages, "call-1", "README.md", 1, new string('a', 18_000));
        var client = CreateSummaryClient("README.md lines 1-120 inspected.");

        // Act.
        var result = await CompactAsync(messages, client);

        // Assert.
        client.Requests.Should().ContainSingle();
        GetCheckpoint(result).Content.Should().Contain("README.md lines 1-120 inspected.");
        result.Should().NotContain(message => message.ToolCallId == "call-1");
    }

    [Fact]
    public async Task Unavailable_summaries_fall_back_to_local_evidence()
    {
        // Arrange.
        var messages = StartConversation();
        AddReadFileTurn(messages, "call-1", "README.md", 1, new string('a', 9_000));
        AddReadFileTurn(messages, "call-2", "README.md", 121, new string('b', 9_000));
        AddReadFileTurn(messages, "call-3", ".gitignore", 1, new string('c', 1_000));

        var client = CreateSummaryClient(null);

        // Act.
        var result = await CompactAsync(messages, client);

        // Assert.
        var state = GetCheckpoint(result);
        state.Content.Should().Contain("Deterministic fallback summary");
        state.Content.Should().Contain("read README.md lines 1-120 of 500");
    }

    [Fact]
    public async Task Unknown_tools_keep_their_arguments_and_both_ends_of_the_result_in_the_coverage_ledger()
    {
        // Arrange.
        var client = CreateSummaryClient("");
        var content = $$"""{"start":10,"text":"{{new string('x', 18_000)}}","next_offset":20}""";
        var messages = ToolTurn(content, "policy.cs", "inspect_policy");

        // Act.
        var result = await CompactAsync(messages, client);

        // Assert.
        var checkpoint = GetCheckpoint(result).Content;
        checkpoint.Should().Contain("Deterministic fallback summary")
            .And.Contain("""inspect_policy {"path":"policy.cs"}: {"start":10""")
            .And.Contain("middle omitted by checkpoint budget")
            .And.Contain("\"next_offset\":20}");
    }

    [Fact]
    public async Task Summary_requests_fit_the_input_limit()
    {
        // Arrange.
        var messages = StartConversation();
        AddReadFileTurn(messages, "call-1", "README.md", 1, new string('a', 18_000));
        const int maxTokens = 3_000;
        var client = CreateSummaryClient("README inspected.", maxTokens);

        // Act.
        await CompactAsync(messages, client);

        // Assert.
        var summary = client.Requests.Should().ContainSingle().Which;
        summary.Tools.Should().BeEmpty();
        RequestTokenEstimator.EstimateMessages(summary.Messages).Should().BeLessThanOrEqualTo(maxTokens);
    }

    [Fact]
    public async Task Insufficient_space_for_a_summary_skips_the_model_call()
    {
        // Arrange.
        var messages = StartConversation();
        AddReadFileTurn(messages, "call-1", "README.md", 1, new string('a', 18_000));
        var client = CreateSummaryClient("must not be requested", maxTokens: 1);

        // Act.
        await CompactAsync(messages, client);

        // Assert.
        client.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Failed_tool_calls_are_excluded_from_completed_work()
    {
        // Arrange.
        var messages = ToolTurn("""{"error":"Transient failure."}""", "failed.txt").ToList();
        AddReadFileTurn(messages, "call-2", "README.md", 1, new string('a', 18_000));
        AddReadFileTurn(messages, "call-3", ".gitignore", 1, new string('b', 1_000));
        var client = CreateSummaryClient(null);

        // Act.
        var result = await CompactAsync(messages, client);

        // Assert.
        var state = GetCheckpoint(result);
        state.Content.Should().Contain("README.md");
        state.Content.Should().NotContain("failed.txt");
        state.Content.Should().NotContain("ERROR: Transient failure");
    }

    [Fact]
    public void System_instructions_and_requirements_survive_truncation()
    {
        // Arrange.
        var system = Message("system", "system prompt");
        var initialUser = Message("user", "requirement");

        var messages = new[]
        {
            system,
            initialUser,
            Message("assistant", "older"),
            Message("assistant", "newer")
        };

        // Act.
        var result = BuildWithTokenLimit(messages, maxTokens: 1);

        // Assert.
        result.Should().Equal(system, initialUser);
    }

    [Fact]
    public void Tool_calls_and_their_results_are_omitted_together()
    {
        // Arrange.
        var messages = ToolTurn("large tool result").ToList();
        var latest = Message("assistant", "latest");
        messages.Add(latest);
        var limit = RequestTokenEstimator.EstimateMessages([messages[0], messages[1], latest]);

        // Act.
        var result = BuildWithTokenLimit(messages, limit);

        // Assert.
        result.Should().Equal(messages[0], messages[1], latest);
    }

    [Fact]
    public void Large_tool_results_shrink_without_breaking_call_groups()
    {
        // Arrange.
        var messages = ParallelToolCalls(count: 4);

        // Act.
        var result = CodebaseConversationCompactor.ApplyTokenLimit(messages, 300, 1_000);

        // Assert.
        var calls = result.Single(message => message.Role == "assistant").ToolCalls!;
        var results = result.Where(message => message.Role == "tool").ToArray();
        calls.Should().HaveCount(4);
        results.Select(message => message.ToolCallId).Should().Equal(calls.Select(call => call.Id));
        results.Should().OnlyContain(message => message.Content.Length < 2_000 && IsValidJson(message.Content));
    }

    [Fact]
    public void Truncated_unicode_results_remain_valid_json()
    {
        // Arrange.
        var prefix = string.Concat("{\"value\":\"", new string('a', 30));
        var largeResult = string.Concat(prefix, "😀", new string('b', 200), "\"}");
        var messages = ToolTurn(largeResult);

        // Act.
        var result = CodebaseConversationCompactor.ApplyTokenLimit(messages, 55, 100);

        // Assert.
        var content = result.Single(message => message.Role == "tool").Content;
        using var json = System.Text.Json.JsonDocument.Parse(content);
        json.RootElement.GetProperty("truncated").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public void Recent_results_survive_omission_of_older_notes()
    {
        // Arrange.
        var latest = $$"""{"content":"{{new string('n', 400)}}"}""";
        var messages = ToolTurn(latest).ToList();
        var older = Message("assistant", new string('o', 2_000));
        messages.Insert(2, older);

        // Act.
        var result = BuildWithTokenLimit(messages, maxTokens: 300);

        // Assert.
        result.Should().NotContain(older);
        result.Single(message => message.Role == "tool").Content.Should().Be(latest);
        RequestTokenEstimator.EstimateMessages(result).Should().BeLessThanOrEqualTo(300);
    }

    private static List<AiChatMessage> StartConversation() =>
        [Message("system", "system prompt"), Message("user", "requirement")];

    private static AiChatMessage GetCheckpoint(IReadOnlyList<AiChatMessage> messages) =>
        messages.Single(message => message.Content.StartsWith("Compacted assertion checkpoint", StringComparison.Ordinal));

    private static IReadOnlyList<AiChatMessage> BuildWithTokenLimit(
        IReadOnlyList<AiChatMessage> messages,
        int maxTokens) =>
        CodebaseConversationCompactor.ApplyTokenLimit(messages, maxTokens, 3000);

    private static RecordingClient CreateSummaryClient(string? summary, int maxTokens = 4_000) =>
        new()
        {
            Summary = summary,
            MaxInputTokens = maxTokens,
            Respond = _ => throw new NotSupportedException()
        };

    private static Task<IReadOnlyList<AiChatMessage>> CompactAsync(
        IReadOnlyList<AiChatMessage> messages,
        IAiModelClient client,
        CodebaseConversationCheckpoint? checkpoint = null)
    {
        var options = new CodebaseAssertionOptions { RecentToolCallTurns = 1, MaxCompactedStateChars = 4_000 };
        var budget = new CodebaseContextBudget(client, []);

        return CodebaseConversationCompactor.BuildRequestMessagesAsync(
            messages,
            new ModelExchangeClient(client),
            checkpoint ?? new CodebaseConversationCheckpoint(),
            options,
            budget,
            CancellationToken.None);
    }

    private static void AddReadFileTurn(
        ICollection<AiChatMessage> messages,
        string callId,
        string path,
        int startLine,
        string content)
    {
        messages.Add(new AiChatMessage
        {
            Role = "assistant",
            Content = string.Empty,
            ToolCalls =
            [
                new AiToolCall
                {
                    Id = callId,
                    Name = "read_file",
                    ArgumentsJson = $$"""{"path":"{{path}}","start_line":{{startLine}}}"""
                }
            ]
        });

        messages.Add(new AiChatMessage
        {
            Role = "tool",
            Name = "read_file",
            ToolCallId = callId,
            Content = $$"""{"file":"{{path}}","start_line":{{startLine}},"end_line":{{startLine + 119}},"line_count":120,"total_lines":500,"has_more":true,"next_start_line":{{startLine + 120}},"content_truncated":false,"content":"{{content}}"}"""
        });
    }

    private static AiChatMessage Message(string role, string content) =>
        new()
        {
            Role = role,
            Content = content
        };

    private static IReadOnlyList<AiChatMessage> ToolTurn(
        string content,
        string path = "file.txt",
        string tool = "read_file") =>
    [
        Message("system", "s"),
        Message("user", "u"),
        new AiChatMessage
        {
            Role = "assistant",
            Content = string.Empty,
            ToolCalls =
            [
                new AiToolCall
                {
                    Id = "call-1",
                    Name = tool,
                    ArgumentsJson = $$"""{"path":"{{path}}"}"""
                }
            ]
        },
        new AiChatMessage
        {
            Role = "tool",
            Content = content,
            ToolCallId = "call-1"
        }
    ];

    private static List<AiChatMessage> ParallelToolCalls(int count)
    {
        var toolCalls = Enumerable
            .Range(1, count)
            .Select(index => new AiToolCall
            {
                Id = $"call-{index}",
                Name = "read_file",
                ArgumentsJson = $$"""{"path":"file-{{index}}.txt"}"""
            })
            .ToArray();

        var messages = new List<AiChatMessage>
        {
            Message("system", "s"),
            Message("user", "u"),
            new()
            {
                Role = "assistant",
                Content = string.Empty,
                ToolCalls = toolCalls
            }
        };

        messages.AddRange(toolCalls.Select(call => new AiChatMessage
        {
            Role = "tool",
            Content = new string('x', 2_000),
            ToolCallId = call.Id
        }));

        return messages;
    }

    private static bool IsValidJson(string content)
    {
        try
        {
            using var _ = System.Text.Json.JsonDocument.Parse(content);

            return true;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }
}
