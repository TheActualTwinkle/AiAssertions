using System.Text.Json;
using AiAssertions.Core.Models;
using AiAssertions.DeltaReview;
using AiAssertions.Roslyn;
using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests.DeltaReview;

public sealed class DeltaAgentTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Full_reviews_are_identical_before_and_after_building_a_delta_agent(bool roslyn, bool outside)
    {
        // Arrange.
        using var repo = new DeltaFixture();
        await File.WriteAllTextAsync(Path.Combine(repo.Payments, "Policy.cs"), "class PaymentPolicy {}");
        var client = new RecordingClient { Respond = _ => Task.FromResult(RecordingClient.Verdict(false)) };
        var builder = repo.Builder(client)
            .WithCodebaseRoot("Source/Payments")
            .IncludeFile("Policy.cs")
            .WithAdditionalInstructions("First instruction.");

        if (roslyn)
            builder.WithRoslynTools();

        builder.WithAdditionalInstructions("Last instruction.");
        var patch = outside ? DeltaFixture.Patch("Source/Auth/Other.cs") : DeltaFixture.Patch();
        const string Requirement = "Check payments.";

        // Act.
        var before = await builder.Build().VerifyThat(Requirement);
        var delta = await builder.BuildForDeltaReview(patch).VerifyThat(Requirement);
        var after = await builder.Build().VerifyThat(Requirement);

        // Assert.
        before.Verdict.Should().Be(AiAssertionVerdict.Failed);
        after.Should().BeEquivalentTo(before);
        delta.Verdict.Should().Be(outside ? AiAssertionVerdict.Passed : AiAssertionVerdict.Failed);
        var requests = client.Requests;
        requests.Should().HaveCount(outside ? 2 : 3);
        requests[^1].Messages.Should().Equal(requests[0].Messages);
        requests[^1].Tools.Should().Equal(requests[0].Tools);
        requests[0].Messages[1].Content.Should().Contain("class PaymentPolicy").And.NotContain("Publish();");
        requests[0].Tools.Should().NotContain(tool => tool.Name == "read_delta");

        for (var index = 0; index < requests.Count; index++)
        {
            var request = requests[index];
            var prompt = request.Messages[0].Content;
            var isFull = index == 0 || index == requests.Count - 1;
            prompt.Should().Contain("You are a strict codebase assertion agent.").And.Contain("strict JSON");
            prompt.Contains("one concrete counterexample").Should().Be(isFull);
            prompt.Contains("Every evidence line range").Should().Be(isFull);
            prompt.Contains("in-scope change").Should().Be(!isFull);
            prompt.Contains("C# semantic navigation").Should().Be(roslyn);
            prompt.Should().Contain("First instruction.").And.EndWith("Last instruction.");
            request.Tools.Any(tool => tool.Name == "find_callers").Should().Be(roslyn);
            request.Tools.Any(tool => tool.Name == "read_delta").Should().Be(!isFull);
        }
    }

    [Fact]
    public async Task Building_a_delta_agent_keeps_the_builder_and_earlier_agents_independent()
    {
        // Arrange.
        using var repo = new DeltaFixture();
        var client = new RecordingClient(RecordingClient.Verdict(), RecordingClient.Verdict(), RecordingClient.Verdict());
        var builder = repo.Builder(client).WithAdditionalInstructions("Trace the transaction.");
        var first = builder.BuildForDeltaReview(DeltaFixture.Patch());
        var full = builder.Build();
        var second = builder.BuildForDeltaReview(DeltaFixture.Patch(added: "Validate();"));

        // Act.
        await first.VerifyThat("Only publish after commit.");
        await full.VerifyThat("Only publish after commit.");
        await second.VerifyThat("Only publish after commit.");

        // Assert.
        var requests = client.Requests;
        requests[0].Messages[1].Content.Should().Contain("+Publish();").And.NotContain("+Validate();");
        requests[2].Messages[1].Content.Should().Contain("+Validate();").And.NotContain("+Publish();");
        requests[0].Tools.Should().ContainSingle(tool => tool.Name == "read_delta");
        requests[1].Tools.Should().NotContain(tool => tool.Name == "read_delta");
        requests[1].Messages[0].Content.Should().Contain("one concrete counterexample").And.NotContain("in-scope change");
        requests[0].Messages[0].Content.Should().Contain("Do not lower your confidence").And.NotContain("one concrete counterexample");
        requests.All(request => request.Messages[0].Content.Contains("Trace the transaction.")).Should().BeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Existing_includes_and_Roslyn_use_the_same_root_in_both_modes(bool absolute)
    {
        // Arrange.
        using var repo = new DeltaFixture();
        await File.WriteAllTextAsync(Path.Combine(repo.Payments, "Policy.cs"), "class PaymentPolicy {}");
        await File.WriteAllTextAsync(Path.Combine(repo.Root, "rule.md"), "Check this policy.");
        var client = new RecordingClient(RecordingClient.Verdict(), RecordingClient.Verdict());

        var builder = repo.Builder(client)
            .WithCodebaseRoot(absolute ? repo.Payments : "Source/Payments")
            .IncludeFile("Policy.cs")
            .WithRoslynTools(settings => settings.WorkspacePath = "Payments.slnx");

        var full = builder.Build();
        var delta = builder.BuildForDeltaReview(DeltaFixture.Patch());

        // Act.
        await full.VerifyAgainstFile(Path.Combine(repo.Root, "rule.md"));
        await delta.VerifyAgainstFile(Path.Combine(repo.Root, "rule.md"));

        // Assert.
        var original = client.Requests[0];
        var review = client.Requests[1];
        original.Messages[1].Content.Should().Contain("class PaymentPolicy").And.Contain("Check this policy.");
        review.Messages[1].Content.Should().StartWith(original.Messages[1].Content).And.Contain("a/Order.cs");
        review.Tools.Select(tool => tool.Name).Should().Equal(original.Tools.Select(tool => tool.Name).Append("read_delta"));
    }

    [Fact]
    public async Task Nested_solution_restricts_both_provider_counts_and_model_requests_to_visible_files()
    {
        // Arrange.
        using var repo = new DeltaFixture();
        await File.WriteAllTextAsync(Path.Combine(repo.Payments, "Payments.slnx"), "<Solution />");
        var counts = new List<string>();

        var client = new RecordingClient(DeltaFixture.Read(), RecordingClient.Verdict())
        {
            Count = request =>
            {
                counts.Add(JsonSerializer.Serialize(request));

                return null;
            }
        };

        var diff = DeltaFixture.Patch("Source/PaymentsLegacy/Other.cs", "HiddenChange()") + DeltaFixture.Patch();
        var agent = new AiAssertionAgentBuilder(client, repo.Payments).WithExecutionTrace().BuildForDeltaReview(diff);

        // Act.
        var result = await agent.VerifyThat("Check local changes.");

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.Passed);
        counts.Should().NotBeEmpty();
        string.Join('\n', counts).Should().NotContain("HiddenChange").And.NotContain("PaymentsLegacy");
        result.ExecutionTrace!.ToJson().Should().NotContain("HiddenChange").And.NotContain("PaymentsLegacy");
        client.Requests[0].Messages[1].Content.Should().Contain("Excluded file changes: 1").And.Contain("a/Order.cs");
        client.Requests[1].Messages[^1].Content.Should().Contain("Publish();");
    }

    [Fact]
    public async Task File_review_snapshots_the_patch_once_and_reads_removed_lines_from_memory()
    {
        // Arrange.
        using var repo = new DeltaFixture();
        using var temp = new TemporaryDirectory();
        var path = temp.File("changes.patch");
        await File.WriteAllTextAsync(path, DeltaFixture.Patch());

        var client = new RecordingClient(
            DeltaFixture.Read(),
            RecordingClient.Verdict(false),
            DeltaFixture.Read(),
            RecordingClient.Verdict());

        var agent = repo.Builder(client).BuildForDeltaReviewFromFile(path);
        File.Delete(path);

        // Act.
        var first = await agent.VerifyThat("Do not remove the commit.");
        var second = await agent.VerifyThat("Check a different rule.");

        // Assert.
        first.Verdict.Should().Be(AiAssertionVerdict.Failed);
        second.Verdict.Should().Be(AiAssertionVerdict.Passed);
        client.Requests[1].Messages[^1].Content.Should().Contain("-Commit();");
        client.Requests[3].Messages[^1].Content.Should().Be(client.Requests[1].Messages[^1].Content);
    }

    [Fact]
    public async Task Character_offsets_select_distinct_cached_fragments()
    {
        // Arrange.
        using var repo = new DeltaFixture();
        var old = new string('x', 31_000) + "end-of-line";
        var diff = DeltaFixture.Patch().Replace("Commit();", old);

        var client = new RecordingClient(
            DeltaFixture.Read(),
            DeltaFixture.Read(callId: "tail", charOffset: 31_000),
            DeltaFixture.Read(callId: "tail-again", charOffset: 31_000),
            RecordingClient.Verdict());

        var agent = repo.Builder(client).WithExecutionTrace().BuildForDeltaReview(diff);

        // Act.
        var result = await agent.VerifyThat("Check the end of the removed line.");

        // Assert.
        var calls = result.ExecutionTrace!.Entries.OfType<AiAssertionToolExecutionTraceEntry>().ToArray();
        calls.Select(call => call.CacheHit).Should().Equal(false, false, true);
        calls[0].Result!.Value.GetProperty("content_truncated").GetBoolean().Should().BeTrue();
        calls[1].Result!.Value.GetProperty("content").GetString().Should().EndWith("-end-of-line");
    }

    [Fact]
    public async Task Changes_entirely_outside_the_selected_root_pass_without_any_provider_calls()
    {
        // Arrange.
        using var repo = new DeltaFixture();
        var counts = 0;

        var client = new RecordingClient
        {
            Count = _ =>
            {
                counts++;

                return null;
            }
        };

        var agent = repo.Builder(client)
            .WithCodebaseRoot(repo.Payments)
            .WithMinimumConfidence(1)
            .WithExecutionTrace()
            .BuildForDeltaReview(DeltaFixture.Patch("Source/Auth/Secret.cs"));

        // Act.
        var result = await agent.VerifyThat("Check payments.");

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.Passed);
        result.Confidence.Should().Be(1);
        result.Reason.Should().Contain("No changes");
        result.Evidence.Should().BeEmpty();
        result.MissingEvidence.Should().BeEmpty();
        counts.Should().Be(0);
        client.Requests.Should().BeEmpty();
        var decision = result.ExecutionTrace!.Entries.Single().Should().BeOfType<AiAssertionFinalVerdictTraceEntry>().Subject;
        decision.ModelVerdictReceived.Should().BeFalse();
        decision.Decision.Should().Be(AiAssertionFinalVerdictDecision.NoModelVerdict);
    }

    [Fact]
    public async Task Unchanged_files_in_scope_remain_available_to_investigate_a_change()
    {
        // Arrange.
        using var repo = new DeltaFixture();
        await File.WriteAllTextAsync(Path.Combine(repo.Payments, "Rules.cs"), "AlwaysCommitFirst();");

        var read = new AiModelResponse
        {
            ToolCalls =
            [
                new AiToolCall { Id = "1", Name = "read_file", ArgumentsJson = """{"path":"Rules.cs"}""" }
            ]
        };

        var client = new RecordingClient(read, RecordingClient.Verdict());
        var agent = repo.Builder(client).WithCodebaseRoot(repo.Payments).BuildForDeltaReview(DeltaFixture.Patch());

        // Act.
        await agent.VerifyThat("Check dependencies.");

        // Assert.
        client.Requests[1].Messages[^1].Content.Should().Contain("AlwaysCommitFirst();");
    }

    [Fact]
    public void Missing_or_empty_patches_are_configuration_errors()
    {
        // Arrange.
        using var repo = new DeltaFixture();
        var builder = repo.Builder(new RecordingClient());
        var empty = Path.Combine(repo.Root, "empty.patch");
        File.WriteAllText(empty, " ");

        // Act.
        var missing = () => builder.BuildForDeltaReviewFromFile(empty + ".missing");
        var blank = () => builder.BuildForDeltaReviewFromFile(empty);
        var nullText = () => builder.BuildForDeltaReview(null!);
        var noText = () => builder.BuildForDeltaReview("  ");

        // Assert.
        missing.Should().Throw<FileNotFoundException>();
        blank.Should().Throw<InvalidDataException>();
        nullText.Should().Throw<ArgumentNullException>();
        noText.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Solution_without_git_supports_only_full_reviews()
    {
        // Arrange.
        using var temp = new TemporaryDirectory();
        File.WriteAllText(temp.File("A.slnx"), "<Solution />");
        File.WriteAllText(temp.File("changes.patch"), DeltaFixture.Patch());
        var builder = new AiAssertionAgentBuilder(new RecordingClient(), temp.Path);

        // Act.
        var full = builder.Build();
        var fromFile = () => builder.BuildForDeltaReviewFromFile(temp.File("changes.patch"));
        var fromText = () => builder.BuildForDeltaReview(DeltaFixture.Patch());

        // Assert.
        full.Should().NotBeNull();
        fromFile.Should().Throw<InvalidOperationException>().WithMessage("*.git*");
        fromText.Should().Throw<InvalidOperationException>().WithMessage("*.git*");
    }
}
