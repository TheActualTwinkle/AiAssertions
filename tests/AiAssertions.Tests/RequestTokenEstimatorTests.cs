using AiAssertions.Core.Agent;
using AiAssertions.Core.Models;
using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests;

public sealed class RequestTokenEstimatorTests
{
    [Theory]
    [InlineData("Café résumé naïve")]
    [InlineData("∑ ≤ ∞ ≈")]
    [InlineData("🗂️📄🗂️📄")]
    public void Multibyte_text_costs_more_than_the_same_length_of_ascii(string text)
    {
        // Arrange.
        var ascii = UserMessage(new string('a', text.Length));
        var unicode = UserMessage(text);

        // Act.
        var estimate = RequestTokenEstimator.EstimateMessage(unicode);

        // Assert.
        estimate.Should().BeGreaterThan(RequestTokenEstimator.EstimateMessage(ascii));
    }

    [Fact]
    public void Code_indentation_costs_less_than_the_same_length_of_source_text()
    {
        // Arrange.
        var indented = UserMessage(string.Concat(Enumerable.Repeat("                return value;\n", 100)));
        var dense = UserMessage(indented.Content.Replace("                ", "if (item.Ready) "));

        // Act.
        var estimate = RequestTokenEstimator.EstimateMessage(indented);

        // Assert.
        estimate.Should().BeLessThan(RequestTokenEstimator.EstimateMessage(dense));
    }

    [Fact]
    public void Numbered_source_lines_keep_their_formatting_cost_in_a_summary()
    {
        // Arrange.
        var source = string.Join(@"\n", Enumerable.Range(100, 400).Select(line => $"{line}:     return value;"));
        var summary = UserMessage(source);
        var plain = UserMessage(source.Replace(':', '-'));

        // Act.
        var estimate = RequestTokenEstimator.EstimateMessage(summary);

        // Assert.
        estimate.Should().BeGreaterThan(RequestTokenEstimator.EstimateMessage(plain));
    }

    private static AiChatMessage UserMessage(string content) =>
        new() { Role = "user", Content = content };
}
