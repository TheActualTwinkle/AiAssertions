using AiAssertions.OpenAi;
using AiAssertions.Roslyn;
using AiAssertions.Sample.SampleCode.School;
using AiAssertions.Sample.SampleCode.Security;

namespace AiAssertions.Sample;

public sealed class RoslynTests
{
    [Fact]
    public async Task All_callers_forward_cancellation_tokens_to_repositories()
    {
        // Arrange.
        var agent = CreateAgentBuilder()
            .IncludeType<MarksRepository>()
            .IncludeType<UserRepository>()
            .Build();

        // Act.
        var result = await agent.VerifyThat("""
            Every caller of MarksRepository.UpdateAsync or UserRepository.SaveAsync
            must pass its own CancellationToken to the repository method.
            """);

        // Assert.
        Assert.Equal(AiAssertionVerdict.Passed, result.Verdict);
    }

    [Fact]
    public async Task Marks_are_updated_only_through_the_controller()
    {
        // Arrange.
        var agent = CreateAgentBuilder()
            .IncludeType<MarksRepository>()
            .Build();

        // Act.
        var result = await agent.VerifyThat("Only MarksController may call MarksRepository.UpdateAsync.");

        // Assert.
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
            .WithRoslynTools()
            .WithTimeout(TimeSpan.FromMinutes(3))
            .WithExecutionTrace()
            .WithMinimumConfidence(0.75);
    }
}
