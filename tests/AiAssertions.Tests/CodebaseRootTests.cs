using System.Text.Json;
using AiAssertions.Core.Models;
using AiAssertions.Roslyn;
using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests;

public sealed class CodebaseRootTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void The_configured_root_must_be_nonempty(string? path)
    {
        // Arrange.
        var builder = AiAssertionAgent.CreateBuilder(new RecordingClient());

        // Act.
        var configure = () => builder.WithCodebaseRoot(path!);

        // Assert.
        configure.Should().Throw<ArgumentException>().WithParameterName("path");
    }

    [Fact]
    public async Task Each_agent_keeps_its_own_root_relative_to_the_discovered_solution()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        await File.WriteAllTextAsync(directory.File("Shop.slnx"), "<Solution />");
        var workingDirectory = Directory.CreateDirectory(directory.File("tests/bin/Debug/net10.0"));
        var payments = Directory.CreateDirectory(directory.File("src/Payments"));
        var orders = Directory.CreateDirectory(directory.File("src/Orders"));
        var client = new RecordingClient(RecordingClient.Verdict(), RecordingClient.Verdict(), RecordingClient.Verdict());
        var builder = new AiAssertionAgentBuilder(client, workingDirectory.FullName);
        var all = builder.Build();
        var first = builder.WithCodebaseRoot("src/Payments/").Build();
        var second = builder.WithCodebaseRoot("src/Orders").Build();

        // Act.
        await all.VerifyThat("Check the solution.");
        await first.VerifyThat("Check payments.");
        await second.VerifyThat("Check orders.");

        // Assert.
        client.Requests.Select(ReadRoot).Should().Equal(directory.Path, payments.FullName, orders.FullName);
    }

    [Fact]
    public async Task A_missing_root_never_falls_back_to_another_directory()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        var workingDirectory = Directory.CreateDirectory(directory.File("tests"));
        Directory.CreateDirectory(directory.File("tests/src"));
        await File.WriteAllTextAsync(directory.File("Shop.slnx"), "<Solution />");
        var client = new RecordingClient();
        var agent = new AiAssertionAgentBuilder(client, workingDirectory.FullName).WithCodebaseRoot("src").Build();

        // Act.
        var verify = () => agent.VerifyThat("Check payments.");

        // Assert.
        await verify.Should().ThrowAsync<DirectoryNotFoundException>();
        client.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_relative_root_must_stay_inside_the_discovered_directory()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        var client = new RecordingClient();
        var agent = new AiAssertionAgentBuilder(client, directory.Path).WithCodebaseRoot("..").Build();

        // Act.
        var verify = () => agent.VerifyThat("Check payments.");

        // Assert.
        await verify.Should().ThrowAsync<InvalidOperationException>();
        client.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_relative_root_cannot_follow_a_link_outside_the_solution()
    {
        // Arrange.
        if (OperatingSystem.IsWindows())
            return;

        using var solution = new TemporaryDirectory();
        using var outside = new TemporaryDirectory();
        await File.WriteAllTextAsync(solution.File("Shop.slnx"), "<Solution />");
        Directory.CreateDirectory(outside.File("Payments"));
        Directory.CreateSymbolicLink(solution.File("src"), outside.Path);
        var client = new RecordingClient();
        var agent = new AiAssertionAgentBuilder(client, solution.Path).WithCodebaseRoot("src/Payments").Build();

        // Act.
        var verify = () => agent.VerifyThat("Check payments.");

        // Assert.
        await verify.Should().ThrowAsync<InvalidOperationException>();
        client.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task An_absolute_root_selects_an_independent_tree_and_keeps_requirement_paths_unchanged()
    {
        // Arrange.
        using var tests = new TemporaryDirectory();
        using var source = new TemporaryDirectory();
        await File.WriteAllTextAsync(tests.File("policy.md"), "Check payment security.");
        await File.WriteAllTextAsync(tests.File("Info.txt"), "Other project");
        await File.WriteAllTextAsync(source.File("Info.txt"), "Selected project");
        var client = new RecordingClient(RecordingClient.Verdict());

        var agent = new AiAssertionAgentBuilder(client, tests.Path)
            .WithCodebaseRoot(source.Path)
            .IncludeFile("Info.txt")
            .Build();

        // Act.
        await agent.VerifyAgainstFile(tests.File("policy.md"));

        // Assert.
        var request = client.Requests.Single();
        ReadRoot(request).Should().Be(source.Path);
        request.Messages[1].Content.Should().Contain("Check payment security.")
            .And.Contain("Selected project").And.NotContain("Other project");
    }

    [Fact]
    public async Task All_initial_evidence_uses_the_final_root_regardless_of_configuration_order()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        Directory.CreateDirectory(directory.File("src/Models"));
        await File.WriteAllTextAsync(directory.File("src/Notes.md"), "Payment rules");
        await File.WriteAllTextAsync(directory.File("src/Models/Order.cs"), "class Order;");
        await File.WriteAllTextAsync(directory.File("src/Payment.cs"), "partial class Payment;");
        await File.WriteAllTextAsync(directory.File("Other.cs"), "partial class Payment { int outside; }");
        var client = new RecordingClient(RecordingClient.Verdict());

        var agent = new AiAssertionAgentBuilder(client, directory.Path)
            .IncludeFile("Notes.md")
            .IncludeType("Payment")
            .WithCodebaseRoot("src")
            .IncludeDirectory("Models")
            .Build();

        // Act.
        await agent.VerifyThat("Check payments.");

        // Assert.
        var evidence = client.Requests.Single().Messages[1].Content;
        evidence.Should().Contain("File: Notes.md").And.Contain("File: Models/Order.cs")
            .And.Contain("File: Payment.cs").And.NotContain("outside");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Explicit_evidence_outside_the_selected_root_fails_before_the_first_request(bool file)
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        Directory.CreateDirectory(directory.File("src"));
        await File.WriteAllTextAsync(directory.File("Other.cs"), "class Other;");
        var client = new RecordingClient();
        var builder = new AiAssertionAgentBuilder(client, directory.Path).WithCodebaseRoot("src");
        var agent = (file ? builder.IncludeFile("../Other.cs") : builder.IncludeDirectory(directory.Path)).Build();

        // Act.
        var verify = () => agent.VerifyThat("Check payments.");

        // Assert.
        await verify.Should().ThrowAsync<InvalidOperationException>();
        client.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_model_cannot_widen_the_root_to_retrieve_a_sibling_file()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        Directory.CreateDirectory(directory.File("src"));
        await File.WriteAllTextAsync(directory.File("Other.cs"), "private content");
        await File.WriteAllTextAsync(directory.File("src/Inside.cs"), "public content");

        var client = new RecordingClient(
            new AiModelResponse
            {
                ToolCalls =
                [
                    new AiToolCall { Id = "inside", Name = "read_file", ArgumentsJson = """{"path":"Inside.cs"}""" },
                    new AiToolCall
                    {
                        Id = "outside",
                        Name = "read_file",
                        ArgumentsJson = JsonSerializer.Serialize(new { root = directory.Path, path = "Other.cs" })
                    }
                ]
            },
            RecordingClient.Verdict());

        var agent = new AiAssertionAgentBuilder(client, directory.Path).WithCodebaseRoot("src").Build();

        // Act.
        await agent.VerifyThat("Check payments.");

        // Assert.
        var messages = client.Requests.Last().Messages;
        messages.Single(message => message.ToolCallId == "inside").Content.Should().Contain("public content");
        messages.Single(message => message.ToolCallId == "outside").Content.Should().Contain("error");
        messages.Should().NotContain(message => message.Content.Contains("private content"));
    }

    private static string ReadRoot(AiModelRequest request)
    {
        var json = request.Messages[1].Content.Split("```json")[1].Split("```")[0];

        return JsonSerializer.Deserialize<JsonElement>(json).GetProperty("codebase_root").GetString()!;
    }
}
