using AiAssertions.Core.Abstractions;
using AiAssertions.Core.Agent;
using AiAssertions.Core.Models;
using AiAssertions.DeltaReview;
using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests.DeltaReview;

public sealed class DeltaBudgetTests
{
    [Theory]
    [InlineData(0, 0.5)]
    [InlineData(-0.2, 0.5)]
    [InlineData(0.7, 0.5)]
    [InlineData(1.1, 1)]
    [InlineData(0.25, 1.1)]
    [InlineData(double.NaN, 1)]
    [InlineData(0.25, double.NaN)]
    [InlineData(double.PositiveInfinity, 1)]
    [InlineData(1, double.NegativeInfinity)]
    public void Invalid_context_shares_are_rejected_at_build_time(double full, double list)
    {
        // Arrange.
        using var repo = new DeltaFixture();
        var options = new DeltaReviewOptions { FullDeltaContextMaxRatio = full, FileListContextMaxRatio = list };

        // Act.
        var build = () => repo.Builder(new RecordingClient()).BuildForDeltaReview(DeltaFixture.Patch(), options);

        // Assert.
        build.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(45_000, true)]
    [InlineData(45_001, false)]
    public async Task Only_in_scope_changes_within_the_local_limit_reach_the_provider(int tokens, bool full)
    {
        // Arrange.
        using var repo = new DeltaFixture();
        var counts = new List<string>();

        var client = new RecordingClient(RecordingClient.Verdict())
        {
            ContextWindowTokens = 180_000,
            Count = request =>
            {
                counts.Add(request.Messages[1].Content);

                return null;
            }
        };

        var empty = GitDiffParser.Parse(DeltaFixture.Patch(added: ""), repo.Payments);
        var length = (int)Math.Floor(tokens * 4 / 1.07) - empty.FullDelta.Length;
        var diff = DeltaFixture.Patch("Other", new string('x', 200_000)) + DeltaFixture.Patch(added: new string('y', length));
        var agent = repo.Builder(client).WithCodebaseRoot(repo.Payments).BuildForDeltaReview(diff);

        // Act.
        var result = await agent.VerifyThat("Check the transaction.");

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.Passed);
        counts.Should().ContainSingle();
        counts.Single().Should().NotContain("xxxxxxxxxx");
        counts.Single().Contains("yyyyyyyyyy").Should().Be(full);
        client.Requests.Single().Messages[1].Content.Contains("Full delta").Should().Be(full);
        client.Requests.Single().Tools.Should().ContainSingle(t => t.Name == "read_delta");
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task File_list_share_has_an_inclusive_limit(int excess, bool fits)
    {
        // Arrange.
        using var repo = new DeltaFixture();
        var counts = 0;

        var client = new RecordingClient(RecordingClient.Verdict())
        {
            ContextWindowTokens = 65_536,
            Count = _ =>
            {
                counts++;

                return null;
            }
        };

        var diff = DeltaFixture.Patch();
        var size = RequestTokenEstimator.EstimateText(GitDiffParser.Parse(diff, repo.Root).FileList);

        var options = new DeltaReviewOptions
        {
            FullDeltaContextMaxRatio = 1d / client.ContextWindowTokens,
            FileListContextMaxRatio = (double)(size - excess) / client.ContextWindowTokens
        };

        var agent = repo.Builder(client).BuildForDeltaReview(diff, options);

        // Act.
        var result = await agent.VerifyThat("Check the transaction.");

        // Assert.
        counts.Should().Be(fits ? 1 : 0);
        client.Requests.Should().HaveCount(fits ? 1 : 0);
        result.Verdict.Should().Be(fits ? AiAssertionVerdict.Passed : AiAssertionVerdict.NotDetermined);

        if (!fits)
            result.Reason.Should().Contain($"{size} estimated tokens").And.Contain($"limit of {size - 1}");
    }

    [Theory]
    [InlineData(1_000, true)]
    [InlineData(1_001, false)]
    public async Task Total_input_cap_still_applies_with_both_shares_at_one(int listSize, bool fits)
    {
        // Arrange.
        using var repo = new DeltaFixture();

        var client = new RecordingClient(RecordingClient.Verdict())
        {
            MaxInputTokens = 1_000,
            Count = request => Exact(request.Messages[1].Content.Contains("Full delta") ? 1_500 : listSize)
        };

        var options = new DeltaReviewOptions { FullDeltaContextMaxRatio = 1, FileListContextMaxRatio = 1 };
        var agent = repo.Builder(client).BuildForDeltaReview(DeltaFixture.Patch(), options);

        // Act.
        var result = await agent.VerifyThat("Check the transaction.");

        // Assert.
        if (fits)
            client.Requests.Single().Messages[1].Content.Should().Contain("Changed files");
        else
        {
            result.Verdict.Should().Be(AiAssertionVerdict.NotDetermined);
            result.Reason.Should().Contain("1001").And.Contain("1000");
            client.Requests.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task Provider_rejection_of_the_first_request_can_switch_to_a_smaller_file_list()
    {
        // Arrange.
        using var repo = new DeltaFixture();
        var turn = 0;

        var client = new RecordingClient
        {
            Respond = _ => ++turn switch
            {
                1 => throw new ContextWindowExceededException("over the limit"),
                2 => Task.FromResult(DeltaFixture.Read()),
                _ => Task.FromResult(RecordingClient.Verdict())
            }
        };

        var agent = repo.Builder(client).BuildForDeltaReview(DeltaFixture.Patch());

        // Act.
        var first = await agent.VerifyThat("Check the transaction.");
        var second = await agent.VerifyThat("Check another requirement.");

        // Assert.
        first.Verdict.Should().Be(AiAssertionVerdict.Passed);
        second.Verdict.Should().Be(AiAssertionVerdict.Passed);
        client.Requests[0].Messages[1].Content.Should().Contain("Full delta");
        client.Requests[1].Messages[1].Content.Should().Contain("Changed files").And.Contain("1 M +1 -1");
        client.Requests[2].Messages[1].Content.Should().Contain("Changed files");
        client.Requests[2].Messages[^1].Content.Should().Contain("-Commit();");
        client.Requests[3].Messages[1].Content.Should().Contain("Full delta");
    }

    [Fact]
    public async Task Equally_expensive_list_cannot_retry_a_rejected_request()
    {
        // Arrange.
        using var repo = new DeltaFixture();

        var client = new RecordingClient
        {
            Count = _ => Exact(1_000),
            Respond = _ => throw new ContextWindowExceededException("over the limit")
        };

        var agent = repo.Builder(client).BuildForDeltaReview(DeltaFixture.Patch());

        // Act.
        var result = await agent.VerifyThat("Check the transaction.");

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.NotDetermined);
        result.Reason.Should().Contain("context window");
        client.Requests.Should().ContainSingle();
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Compaction_preserves_scope_and_cached_patch_lines(bool semantic, bool keepFull)
    {
        // Arrange.
        using var repo = new DeltaFixture();

        var client = new RecordingClient(DeltaFixture.Read(), DeltaFixture.Read(callId: "again"), RecordingClient.Verdict())
        {
            MaxInputTokens = 1_000,
            Summary = semantic ? "The first line removed the commit." : "",
            Count = request =>
            {
                if (request.Tools.Count == 0)
                    return Exact(100);

                if (request.Messages.Any(message => message.Role == "tool"))
                    return Exact(1_200);

                if (!keepFull && request.Messages.Count > 2 && request.Messages[1].Content.Contains("Full delta"))
                    return Exact(1_100);

                return Exact(400);
            }
        };

        var agent = repo.Builder(client)
            .WithExecutionTrace()
            .WithCodebaseRoot(repo.Payments)
            .BuildForDeltaReview(DeltaFixture.Patch() + DeltaFixture.Patch("Outside", "hidden text"));

        // Act.
        var result = await agent.VerifyThat("Check the transaction.");

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.Passed);
        var requests = client.Requests.Where(request => request.Tools.Count != 0).ToArray();
        requests.Should().HaveCount(3);

        foreach (var request in requests.Skip(1))
        {
            request.Messages[0].Content.Should().Contain("Do not lower your confidence");
            request.Messages[1].Content.Should().Contain("partial view").And.Contain(keepFull ? "Full delta" : "Changed files");
            request.Messages[2].Content.Should().Contain("read_delta").And.Contain("file_id");
        }

        var traces = result.ExecutionTrace!.Entries;
        traces.OfType<AiAssertionConversationCompactionTraceEntry>().Should().HaveCount(2);
        traces.OfType<AiAssertionToolExecutionTraceEntry>().Select(item => item.CacheHit).Should().Equal(false, true);
        result.ExecutionTrace.ToJson().Should().NotContain("hidden text");
    }

    [Theory]
    [InlineData(true, 0, "Full delta")]
    [InlineData(true, 7_500, "Changed files")]
    [InlineData(false, 7_500, "Changed files")]
    [InlineData(true, 18_000, null)]
    public async Task Compaction_preserves_the_latest_tool_turn_with_the_most_detailed_viable_context(
        bool semantic,
        int notesLength,
        string? expectedContext)
    {
        // Arrange.
        using var repo = new DeltaFixture();
        var diff = DeltaFixture.Patch("First.cs") + DeltaFixture.Patch("Second.cs", new string('x', 10_000));
        var latest = DeltaFixture.Read(2, "latest") with { Content = new string('a', notesLength) };
        var client = new RecordingClient(DeltaFixture.Read(), latest, RecordingClient.Verdict())
        {
            MaxInputTokens = 7_000,
            Summary = semantic ? "Inspected First.cs." : ""
        };

        var agent = repo.Builder(client).BuildForDeltaReview(diff);

        // Act.
        var result = await agent.VerifyThat("Check the transaction.");

        // Assert.
        var requests = client.Requests.Where(request => request.Tools.Count > 0).ToArray();
        requests[0].Messages[1].Content.Should().Contain("Full delta");
        client.Requests.Should().ContainSingle(request => request.Tools.Count == 0);

        if (expectedContext is null)
        {
            result.Verdict.Should().Be(AiAssertionVerdict.NotDetermined);
            requests.Should().HaveCount(2);

            return;
        }

        result.Verdict.Should().Be(AiAssertionVerdict.Passed);
        requests.Should().HaveCount(3);
        var messages = requests[^1].Messages;
        messages[0].Should().Be(requests[0].Messages[0]);
        messages[1].Content.Should().Contain("Check the transaction.").And.Contain(expectedContext);
        messages[2].Content.Should().Contain(semantic ? "Inspected First.cs." : "Deterministic fallback summary");
        messages[^2].ToolCalls.Should().ContainSingle(call => call.Id == "latest");
        messages[^1].ToolCallId.Should().Be("latest");
        messages[^1].Content.Should().Contain("\"truncated\":true");
    }

    [Fact]
    public async Task Failed_file_list_fit_can_retry_with_a_shorter_checkpoint()
    {
        // Arrange.
        using var repo = new DeltaFixture();
        var diff = DeltaFixture.Patch("First.cs") + DeltaFixture.Patch("Second.cs", new string('x', 10_000));
        var client = new RecordingClient(DeltaFixture.Read(), DeltaFixture.Read(2, "latest"), RecordingClient.Verdict())
        {
            MaxInputTokens = 1_000,
            Summary = "Inspected First.cs.",
            Count = request =>
            {
                if (request.Tools.Count == 0)
                    return Exact(100);

                var tokens = request.Messages[1].Content.Contains("Full delta") ? 800 : 300;

                // The full checkpoint leaves no room for the latest turn, even with the file list.
                if (request.Messages.Count > 2 && request.Messages[2].Role == "user")
                    tokens += request.Messages[2].Content.StartsWith("Compacted assertion", StringComparison.Ordinal) ? 700 : 200;

                var toolChars = request.Messages.Where(message => message.Role == "tool").Sum(message => message.Content.Length);

                return Exact(tokens + toolChars / 4);
            }
        };

        var agent = repo.Builder(client).BuildForDeltaReview(diff);

        // Act.
        var result = await agent.VerifyThat("Check the transaction.");

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.Passed);
        client.Requests.Should().ContainSingle(request => request.Tools.Count == 0);
        var messages = client.Requests[^1].Messages;
        messages[1].Content.Should().Contain("Changed files");
        messages[2].Content.Should().Contain("Inspected First.cs.");
        messages[^1].ToolCallId.Should().Be("latest");
        messages[^1].Content.Should().Contain("\"truncated\":true").And.Contain("xxxxxxxxxx");
    }

    private static AiRequestTokenCount Exact(int count) =>
        new() { TotalTokens = count, IsEstimate = false };
}
