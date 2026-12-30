using AiAssertions.DeltaReview;
using AiAssertions.OpenAi;

namespace AiAssertions.Sample;

public sealed class DeltaReviewTests
{
    [Fact]
    public async Task Removing_the_order_size_limit_introduces_a_violation()
    {
        // Arrange.
        var patchPath = Path.Combine(AppContext.BaseDirectory, "Deltas", "removed-limit-check.patch");

        var agent = CreateAgentBuilder().BuildForDeltaReviewFromFile(patchPath);

        // Act.
        var result = await agent.VerifyThat("An order must never contain more than 10 items.");

        // Assert.
        Assert.Equal(AiAssertionVerdict.Failed, result.Verdict);
    }

    [Fact]
    public async Task Changing_an_error_message_does_not_introduce_a_violation()
    {
        // Arrange.
        var patchPath = Path.Combine(AppContext.BaseDirectory, "Deltas", "error-message.patch");

        var agent = CreateAgentBuilder()
            .WithCodebaseRoot("samples/AiAssertions.Sample/SampleCode/Orders")
            .BuildForDeltaReviewFromFile(patchPath);

        // Act.
        var result = await agent.VerifyThat("An order must never contain more than 10 items.");

        // Assert.
        // Orders already allowed more than 10 items before this change.
        Assert.Equal(AiAssertionVerdict.Passed, result.Verdict);
    }

    private static AiAssertionAgentBuilder CreateAgentBuilder()
    {
        var apiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY")
            ?? throw new InvalidOperationException("Set OPENAI_API_KEY before running the sample tests.");

        return AiAssertionAgent
            .CreateBuilder(new OpenAiClient
            {
                ApiKey = apiKey,
                Model = "gpt-6.1-sol",
                ContextWindowTokens = 1_050_000
            })
            .WithTimeout(TimeSpan.FromMinutes(3))
            .WithExecutionTrace()
            .WithMinimumConfidence(0.75);
    }
}
