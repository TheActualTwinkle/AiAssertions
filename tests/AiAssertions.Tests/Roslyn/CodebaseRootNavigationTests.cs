using System.Text.Json;
using AiAssertions.Core.Models;
using AiAssertions.Core.Tools.Abstractions;
using AiAssertions.Roslyn;
using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests.Roslyn;

public sealed class CodebaseRootNavigationTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Local_evidence_can_settle_a_requirement_in_a_restricted_workspace(bool isolateProcess, bool passed)
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        await CreateProjectsAsync(directory);
        var client = new RecordingClient(Resolve("Service"), RecordingClient.Verdict(passed));
        var agent = CreateAgent(directory, client, isolateProcess);

        // Act.
        var verdict = await agent.VerifyThat("Check the local service.");

        // Assert.
        verdict.Verdict.Should().Be(passed ? AiAssertionVerdict.Passed : AiAssertionVerdict.Failed);
        var result = ReadResolution(client);
        result.GetProperty("status").GetString().Should().Be("resolved");
        result.GetProperty("results_complete").GetBoolean().Should().BeFalse();
        var workspace = result.GetProperty("workspace");
        workspace.GetProperty("loaded_from").GetString().Should().Be("App.csproj");
        workspace.GetProperty("project_count").GetInt32().Should().Be(1);
        workspace.GetProperty("status").GetString().Should().Be("scope_restricted");
        workspace.GetProperty("failure_count").GetInt32().Should().Be(0);
        workspace.GetProperty("results_complete").GetBoolean().Should().BeFalse();
        var match = result.GetProperty("matches").EnumerateArray().Should().ContainSingle().Which;
        match.GetProperty("display_name").GetString().Should().Be("App.Service");
        match.GetProperty("declarations")[0].GetProperty("file").GetString().Should().Be("Service.cs");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_required_external_symbol_can_be_reported_as_missing_evidence(bool isolateProcess)
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        await CreateProjectsAsync(directory);

        var client = new RecordingClient(
            Resolve("Shared.Service"),
            new AiModelResponse
            {
                Content = """
                    {
                      "passed": false,
                      "is_conclusive": false,
                      "confidence": 0,
                      "reason": "The shared service is outside the root.",
                      "evidence": [],
                      "missing_evidence": [
                        { "description": "Implementation of Shared.Service", "expected_location": "Shared" }
                      ]
                    }
                    """
            });

        var agent = CreateAgent(directory, client, isolateProcess);

        // Act.
        var verdict = await agent.VerifyThat("Check how Shared.Service handles payments.");

        // Assert.
        var prompt = client.Requests.First().Messages[0].Content;
        prompt.Should().Contain("scope_restricted").And.Contain("is_conclusive=false").And.Contain("missing_evidence");
        var result = ReadResolution(client);
        result.GetProperty("status").GetString().Should().Be("scope_restricted");
        result.GetProperty("matches").GetArrayLength().Should().Be(0);
        result.GetProperty("next_action").GetString().Should().Contain("missing_evidence");
        var diagnostics = result.GetProperty("workspace").GetProperty("diagnostics").ToString();
        diagnostics.Should().Contain("outside the codebase root").And.NotContain("Shared.csproj").And.NotContain("Linked.cs");
        verdict.Verdict.Should().Be(AiAssertionVerdict.NotDetermined);
        var missing = verdict.MissingEvidence.Should().ContainSingle().Which;
        missing.Description.Should().Be("Implementation of Shared.Service");
        missing.ExpectedLocation.Should().Be("Shared");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task All_navigation_tools_mark_restricted_results_as_incomplete(bool isolateProcess)
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        await CreateProjectsAsync(directory);
        await using var context = new ToolExecutionContext(directory.Path, directory.File("App"));
        var configuration = new RoslynToolConfiguration(null, null, null, isolateProcess);
        var resolution = await new ResolveSymbolTool(configuration).RunAsync(context, new { query = "App.IStore.Save" });
        var arguments = new { symbol_id = resolution.GetProperty("matches")[0].GetProperty("symbol_id").GetString() };

        // Act.
        var callers = await new FindCallersTool(configuration).RunAsync(context, arguments);
        var references = await new FindReferencesTool(configuration).RunAsync(context, arguments);
        var implementations = await new FindImplementationsTool(configuration).RunAsync(context, arguments);

        // Assert.
        foreach (var result in new[] { callers, references, implementations })
        {
            result.GetProperty("results_complete").GetBoolean().Should().BeFalse();
            var workspace = result.GetProperty("workspace");
            workspace.GetProperty("status").GetString().Should().Be("scope_restricted");
            workspace.GetProperty("results_complete").GetBoolean().Should().BeFalse();
        }
    }

    private static AiAssertionAgent CreateAgent(TemporaryDirectory directory, RecordingClient client, bool isolateProcess) =>
        new AiAssertionAgentBuilder(client, directory.Path)
            .WithCodebaseRoot("App")
            .WithRoslynTools(options => options.IsolateProcess = isolateProcess)
            .Build();

    private static AiModelResponse Resolve(string query) =>
        new()
        {
            ToolCalls =
            [
                new AiToolCall
                {
                    Id = "resolve",
                    Name = "resolve_symbol",
                    ArgumentsJson = JsonSerializer.Serialize(new { query })
                }
            ]
        };

    private static JsonElement ReadResolution(RecordingClient client)
    {
        var message = client.Requests.Last().Messages.Single(item => item.ToolCallId == "resolve");

        return JsonSerializer.Deserialize<JsonElement>(message.Content);
    }

    private static async Task CreateProjectsAsync(TemporaryDirectory directory)
    {
        await File.WriteAllTextAsync(directory.File("Outer.slnx"), "<Solution />");
        Directory.CreateDirectory(directory.File("App"));
        Directory.CreateDirectory(directory.File("Shared"));
        await File.WriteAllTextAsync(directory.File("App/Service.cs"), "namespace App; public class Service;");
        await File.WriteAllTextAsync(directory.File("App/IStore.cs"), "namespace App; public interface IStore { void Save(); }");
        await File.WriteAllTextAsync(directory.File("Linked.cs"), "namespace Linked; public class Service;");
        await File.WriteAllTextAsync(directory.File("Shared/Service.cs"), "namespace Shared; public class Service;");

        await File.WriteAllTextAsync(
            directory.File("Shared/Shared.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """);

        await File.WriteAllTextAsync(
            directory.File("App/App.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../Shared/Shared.csproj" />
                <Compile Include="../Linked.cs" Link="Linked.cs" />
              </ItemGroup>
            </Project>
            """);
    }
}
