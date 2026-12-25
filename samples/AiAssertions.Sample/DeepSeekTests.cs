using AiAssertions.DeepSeek;
using AiAssertions.Roslyn;

namespace AiAssertions.Sample;

public sealed class DeepSeekTests
{
    [Fact]
    public async Task Passwords_are_never_stored_or_logged_in_plain_text()
    {
        // Arrange.
        var agent = CreateAgentBuilder().Build();

        // Act.
        var result = await agent.VerifyAgainstFile("Requirements/password-registration.md");

        // Assert.
        Assert.Equal(AiAssertionVerdict.Passed, result.Verdict);
    }

    [Fact]
    public async Task Students_should_not_modify_their_own_marks()
    {
        // Arrange.
        var agent = CreateAgentBuilder()
            .WithTimeout(TimeSpan.FromMinutes(1))
            .Build();

        // Act.
        var result = await agent.VerifyThat("""
            In the sample marks code, students must never be able to modify their own marks
            or marks of other students. Only teachers and administrators may update marks.
            """);

        // Assert.
        // This example intentionally fails because the sample allows students to change their marks.
        Assert.Equal(AiAssertionVerdict.Passed, result.Verdict);
    }

    private static AiAssertionAgentBuilder CreateAgentBuilder()
    {
        var apiKey = Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY")
            ?? throw new InvalidOperationException("Set DEEPSEEK_API_KEY before running DeepSeek sample tests.");

        return AiAssertionAgent
            .CreateBuilder(new DeepSeekClient
            {
                ApiKey = apiKey,
                Model = "deepseek-v4-pro",
                ContextWindowTokens = 1_000_000
            })
            .WithTimeout(TimeSpan.FromMinutes(3))
            .WithRoslynTools()
            .WithExecutionTrace()
            .WithMinimumConfidence(0.75);
    }
}
