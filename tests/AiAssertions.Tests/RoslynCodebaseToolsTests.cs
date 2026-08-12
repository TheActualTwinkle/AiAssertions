using System.Text.Json;
using AiAssertions.Core.Tools.Abstractions;
using AiAssertions.Roslyn;
using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests;

public sealed class RoslynCodebaseToolsTests
{
    [Fact]
    public async Task RoslynTools_ShouldResolveAndNavigateAcrossAProject()
    {
        using var directory = new CodebaseToolsTestTemporaryDirectory();
        await File.WriteAllTextAsync(directory.File("Navigation.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(directory.File("IWorker.cs"),
            """
            namespace Navigation;
            public interface IWorker
            {
                void Work();
            }
            """);
        await File.WriteAllTextAsync(directory.File("Worker.cs"),
            """
            namespace Navigation;
            public sealed class Worker : IWorker
            {
                public void Work() { }
            }
            """);
        await File.WriteAllTextAsync(directory.File("Caller.cs"),
            """
            namespace Navigation;
            public sealed class Caller
            {
                public void Run(IWorker worker) => worker.Work();
            }
            """);
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        var resolvedJson = await new ResolveSymbolTool().ExecuteAsync(
            """{"query":"Navigation.IWorker.Work"}""",
            context);
        using var resolved = JsonDocument.Parse(resolvedJson);
        var match = resolved.RootElement.GetProperty("matches")[0];
        var symbolId = match.GetProperty("symbol_id").GetString();

        symbolId.Should().NotBeNullOrWhiteSpace();
        match.GetProperty("declarations")[0].GetProperty("file").GetString().Should().Be("IWorker.cs");
        resolved.RootElement.GetProperty("results_complete").GetBoolean().Should().BeTrue();
        resolved.RootElement.GetProperty("workspace")
            .GetProperty("status").GetString().Should().Be("healthy");

        var arguments = JsonSerializer.Serialize(new { symbol_id = symbolId });
        var referencesJson = await new FindReferencesTool().ExecuteAsync(arguments, context);
        var callersJson = await new FindCallersTool().ExecuteAsync(arguments, context);
        var implementationsJson = await new FindImplementationsTool().ExecuteAsync(arguments, context);

        referencesJson.Should().Contain("Caller.cs");
        callersJson.Should().Contain("Navigation.Caller.Run");
        implementationsJson.Should().Contain("Navigation.Worker.Work");
        using var callers = JsonDocument.Parse(callersJson);
        callers.RootElement.GetProperty("scope")
            .GetProperty("project_count").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task FindCallers_ShouldDeduplicateMultiTargetProjectVariants()
    {
        using var directory = new CodebaseToolsTestTemporaryDirectory();
        await File.WriteAllTextAsync(directory.File("Navigation.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks>net8.0;net10.0</TargetFrameworks>
              </PropertyGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(directory.File("Navigation.cs"),
            """
            namespace Navigation;
            public interface IWorker
            {
                void Work();
            }
            public sealed class Worker : IWorker
            {
                public void Work() { }
            }
            public sealed class Caller
            {
                public void Run(IWorker worker) => worker.Work();
            }
            """);
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        var resolvedJson = await new ResolveSymbolTool().ExecuteAsync(
            """{"query":"Navigation.IWorker.Work","project":"Navigation(net10.0)"}""",
            context);
        using var resolved = JsonDocument.Parse(resolvedJson);
        var symbolId = resolved.RootElement.GetProperty("matches")[0].GetProperty("symbol_id").GetString();

        var callersJson = await new FindCallersTool().ExecuteAsync(
            JsonSerializer.Serialize(new { symbol_id = symbolId }),
            context);
        var referencesJson = await new FindReferencesTool().ExecuteAsync(
            JsonSerializer.Serialize(new { symbol_id = symbolId }),
            context);
        var implementationsJson = await new FindImplementationsTool().ExecuteAsync(
            JsonSerializer.Serialize(new { symbol_id = symbolId }),
            context);
        using var callers = JsonDocument.Parse(callersJson);
        using var references = JsonDocument.Parse(referencesJson);
        using var implementations = JsonDocument.Parse(implementationsJson);

        symbolId.Should().StartWith("rs1:");
        callers.RootElement.GetProperty("returned_count").GetInt32().Should().Be(1);
        var caller = callers.RootElement.GetProperty("callers")[0];
        caller.GetProperty("is_direct").GetBoolean().Should().BeTrue();
        caller.GetProperty("call_sites").GetArrayLength().Should().Be(1);
        references.RootElement.GetProperty("returned_count").GetInt32().Should().Be(1);
        implementations.RootElement.GetProperty("returned_count").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task ResolveSymbol_ShouldUseExactProjectPathAndTargetFramework()
    {
        using var directory = new CodebaseToolsTestTemporaryDirectory();
        Directory.CreateDirectory(directory.File("ref"));
        Directory.CreateDirectory(directory.File("src"));
        WriteMultiTargetProject(directory, "ref", "public static string Origin => \"ref\";");
        WriteMultiTargetProject(directory, "src", "public static string Origin => \"src\";");
        await File.WriteAllTextAsync(directory.File("Navigation.slnx"),
            """
            <Solution>
              <Folder Name="/ref/"><Project Path="ref/Shared.csproj" /></Folder>
              <Folder Name="/src/"><Project Path="src/Shared.csproj" /></Folder>
            </Solution>
            """);
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        var resultJson = await new ResolveSymbolTool("Navigation.slnx").ExecuteAsync(
            """{"query":"Shared.Target","kind":"class","project_path":"src/Shared.csproj","target_framework":"net10.0"}""",
            context);
        using var result = JsonDocument.Parse(resultJson);
        var matches = result.RootElement.GetProperty("matches");
        matches.GetArrayLength().Should().Be(1);
        var match = matches[0];

        result.RootElement.GetProperty("status").GetString().Should().Be("resolved");
        match.GetProperty("project_path").GetString().Should().Be("src/Shared.csproj");
        match.GetProperty("target_framework").GetString().Should().Be("net10.0");
        match.GetProperty("declarations")[0].GetProperty("file").GetString().Should().Be("src/Target.cs");
    }

    [Fact]
    public async Task FindImplementations_ShouldIncludeAbstractMemberOverrides()
    {
        using var directory = new CodebaseToolsTestTemporaryDirectory();
        await File.WriteAllTextAsync(directory.File("Navigation.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(directory.File("Navigation.cs"),
            """
            namespace Navigation;
            public abstract class BaseWorker
            {
                public abstract void Work();
            }
            public sealed class Worker : BaseWorker
            {
                public override void Work() { }
            }
            """);
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        var resolvedJson = await new ResolveSymbolTool().ExecuteAsync(
            """{"query":"Navigation.BaseWorker.Work","kind":"method"}""",
            context);
        using var resolved = JsonDocument.Parse(resolvedJson);
        var symbolId = resolved.RootElement.GetProperty("matches")[0].GetProperty("symbol_id").GetString();
        var implementationsJson = await new FindImplementationsTool().ExecuteAsync(
            JsonSerializer.Serialize(new { symbol_id = symbolId }),
            context);
        using var implementations = JsonDocument.Parse(implementationsJson);

        implementations.RootElement.GetProperty("returned_count").GetInt32().Should().Be(1);
        implementations.RootElement.GetProperty("implementations")[0]
            .GetProperty("display_name").GetString().Should().Be("Navigation.Worker.Work()");
    }

    [Fact]
    public async Task FindCallers_ShouldIncludeTransitivelyDependentProjectsWithinScope()
    {
        using var directory = new CodebaseToolsTestTemporaryDirectory();
        Directory.CreateDirectory(directory.File("Contracts"));
        Directory.CreateDirectory(directory.File("App"));
        await File.WriteAllTextAsync(directory.File("Contracts/Contracts.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(directory.File("Contracts/IWorker.cs"),
            "namespace Contracts; public interface IWorker { void Work(); }");
        await File.WriteAllTextAsync(directory.File("App/App.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><ProjectReference Include="../Contracts/Contracts.csproj" /></ItemGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(directory.File("App/Caller.cs"),
            "namespace App; public sealed class Caller { public void Run(Contracts.IWorker worker) => worker.Work(); }");
        await File.WriteAllTextAsync(directory.File("Navigation.slnx"),
            """
            <Solution>
              <Project Path="Contracts/Contracts.csproj" />
              <Project Path="App/App.csproj" />
            </Solution>
            """);
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        var resolvedJson = await new ResolveSymbolTool("Navigation.slnx").ExecuteAsync(
            """{"query":"Contracts.IWorker.Work","kind":"method"}""",
            context);
        using var resolved = JsonDocument.Parse(resolvedJson);
        var symbolId = resolved.RootElement.GetProperty("matches")[0].GetProperty("symbol_id").GetString();
        var callersJson = await new FindCallersTool("Navigation.slnx").ExecuteAsync(
            JsonSerializer.Serialize(new { symbol_id = symbolId }),
            context);
        using var callers = JsonDocument.Parse(callersJson);

        callers.RootElement.GetProperty("callers")[0]
            .GetProperty("caller")
            .GetProperty("display_name").GetString().Should().Contain("App.Caller.Run");
        callers.RootElement.GetProperty("scope")
            .GetProperty("project_count").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task FindCallers_ShouldIncludeDependentProjectsWithDifferentTargetFrameworks()
    {
        using var directory = new CodebaseToolsTestTemporaryDirectory();
        Directory.CreateDirectory(directory.File("Contracts"));
        Directory.CreateDirectory(directory.File("App"));
        await File.WriteAllTextAsync(directory.File("Contracts/Contracts.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(directory.File("Contracts/IWorker.cs"),
            "namespace Contracts; public interface IWorker { void Work(); }");
        await File.WriteAllTextAsync(directory.File("App/App.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><ProjectReference Include="../Contracts/Contracts.csproj" /></ItemGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(directory.File("App/Caller.cs"),
            "namespace App; public sealed class Caller { public void Run(Contracts.IWorker worker) => worker.Work(); }");
        await File.WriteAllTextAsync(directory.File("Navigation.slnx"),
            """
            <Solution>
              <Project Path="Contracts/Contracts.csproj" />
              <Project Path="App/App.csproj" />
            </Solution>
            """);
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        var resolvedJson = await new ResolveSymbolTool("Navigation.slnx").ExecuteAsync(
            """{"query":"Contracts.IWorker.Work","kind":"method"}""",
            context);
        using var resolved = JsonDocument.Parse(resolvedJson);
        var symbolId = resolved.RootElement.GetProperty("matches")[0].GetProperty("symbol_id").GetString();
        var callersJson = await new FindCallersTool("Navigation.slnx").ExecuteAsync(
            JsonSerializer.Serialize(new { symbol_id = symbolId }),
            context);
        using var callers = JsonDocument.Parse(callersJson);

        callers.RootElement.GetProperty("callers")[0]
            .GetProperty("caller")
            .GetProperty("display_name").GetString().Should().Contain("App.Caller.Run");
        callers.RootElement.GetProperty("scope")
            .GetProperty("project_count").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task IsolatedWorker_ShouldResolveSymbolWithoutRunningRoslynInTestProcess()
    {
        using var directory = new CodebaseToolsTestTemporaryDirectory();
        WriteProject(directory, "Navigation", "Caller");
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);
        var configuration = new RoslynToolConfiguration(
            "Navigation/Navigation.csproj",
            null,
            "net10.0",
            IsolateProcess: true);

        var resultJson = await new ResolveSymbolTool(configuration).ExecuteAsync(
            """{"query":"Shared.Target","kind":"class"}""",
            context);
        using var result = JsonDocument.Parse(resultJson);

        result.RootElement.GetProperty("status").GetString().Should().Be("resolved");
        result.RootElement.GetProperty("matches")[0]
            .GetProperty("project_path").GetString().Should().Be("Navigation/Navigation.csproj");
    }

    [Fact]
    public async Task IsolatedWorker_WhenWorkerTerminates_ShouldNotTerminateTestProcess()
    {
        using var directory = new CodebaseToolsTestTemporaryDirectory();
        WriteProject(directory, "Navigation", "Caller");
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);
        var configuration = new RoslynToolConfiguration(
            "Navigation/Navigation.csproj",
            null,
            null,
            IsolateProcess: true);
        var worker = await RoslynWorkerClientState.GetAsync(context, configuration, CancellationToken.None);
        var processField = typeof(RoslynWorkerClientState).GetField(
            "_process",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        var process = (System.Diagnostics.Process)processField!.GetValue(worker)!;
        process.Kill(entireProcessTree: true);
        await process.WaitForExitAsync();

        var act = async () => await worker.ExecuteAsync(
            "resolve_symbol",
            """{"query":"Shared.Target"}""",
            CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*worker terminated unexpectedly*");
    }

    [Fact]
    public async Task SymbolHandle_ShouldPreserveSelectedProjectWhenDocumentationIdsCollide()
    {
        using var directory = new CodebaseToolsTestTemporaryDirectory();
        WriteProject(directory, "First", "FirstCaller");
        WriteProject(directory, "Second", "SecondCaller");
        await File.WriteAllTextAsync(directory.File("Navigation.slnx"),
            """
            <Solution>
              <Project Path="First/First.csproj" />
              <Project Path="Second/Second.csproj" />
            </Solution>
            """);
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        var ambiguousJson = await new ResolveSymbolTool().ExecuteAsync(
            """{"query":"Shared.Target.Run","max_results":1}""",
            context);
        using var ambiguous = JsonDocument.Parse(ambiguousJson);
        ambiguous.RootElement.GetProperty("status").GetString().Should().Be("ambiguous");
        ambiguous.RootElement.GetProperty("total_matches").GetInt32().Should().Be(2);
        ambiguous.RootElement.GetProperty("returned_count").GetInt32().Should().Be(1);
        ambiguous.RootElement.TryGetProperty("has_more", out _).Should().BeFalse();
        ambiguous.RootElement.TryGetProperty("is_truncated", out _).Should().BeFalse();
        ambiguous.RootElement.TryGetProperty("refinement_required", out _).Should().BeFalse();
        ambiguous.RootElement.GetProperty("next_action").GetString().Should().Contain(
            "Call resolve_symbol again");

        var resolvedJson = await new ResolveSymbolTool().ExecuteAsync(
            """{"query":"Shared.Target.Run","project":"Second"}""",
            context);
        using var resolved = JsonDocument.Parse(resolvedJson);
        var match = resolved.RootElement.GetProperty("matches")[0];
        var symbolId = match.GetProperty("symbol_id").GetString();

        symbolId.Should().StartWith("rs1:");
        match.GetProperty("project").GetString().Should().Be("Second");

        var callersJson = await new FindCallersTool().ExecuteAsync(
            JsonSerializer.Serialize(new { symbol_id = symbolId }),
            context);
        callersJson.Should().Contain("SecondCaller");
        callersJson.Should().NotContain("FirstCaller");

        var roundTripJson = await new ResolveSymbolTool().ExecuteAsync(
            JsonSerializer.Serialize(new { query = symbolId }),
            context);
        using var roundTrip = JsonDocument.Parse(roundTripJson);
        roundTrip.RootElement.GetProperty("matches")[0]
            .GetProperty("project").GetString().Should().Be("Second");
        roundTrip.RootElement.GetProperty("status").GetString().Should().Be("resolved");
        roundTrip.RootElement.GetProperty("total_matches").GetInt32().Should().Be(1);
        roundTrip.RootElement.GetProperty("next_action").GetString().Should().Contain(
            "Pass the returned symbol_id unchanged");

        var notFoundJson = await new ResolveSymbolTool().ExecuteAsync(
            """{"query":"Shared.DoesNotExist"}""",
            context);
        using var notFound = JsonDocument.Parse(notFoundJson);
        notFound.RootElement.GetProperty("status").GetString().Should().Be("not_found");
        notFound.RootElement.GetProperty("total_matches").GetInt32().Should().Be(0);
        notFound.RootElement.GetProperty("next_action").GetString().Should().Contain(
            "Use text search");
    }

    [Fact]
    public async Task ExplicitWorkspacePath_ShouldLoadRequestedNestedProject()
    {
        using var directory = new CodebaseToolsTestTemporaryDirectory();
        WriteProject(directory, "First", "FirstCaller");
        WriteProject(directory, "Second", "SecondCaller");
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        var resolvedJson = await new ResolveSymbolTool("Second/Second.csproj").ExecuteAsync(
            """{"query":"Shared.SecondCaller"}""",
            context);
        using var resolved = JsonDocument.Parse(resolvedJson);

        resolved.RootElement.GetProperty("matches").GetArrayLength().Should().Be(1);
        resolved.RootElement.GetProperty("workspace")
            .GetProperty("loaded_from").GetString().Should().Be("Second/Second.csproj");
    }

    [Fact]
    public async Task ExplicitWorkspacePath_WhenOutsideCodebase_ShouldBeRejected()
    {
        using var directory = new CodebaseToolsTestTemporaryDirectory();
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);

        var act = async () => await new ResolveSymbolTool("../Outside.csproj").ExecuteAsync(
            """{"query":"Anything"}""",
            context);

        await act.Should().ThrowAsync<ArgumentException>()
            .WithParameterName("workspacePath");
    }

    [Fact]
    public async Task ProjectPath_WhenOutsideCodebase_ShouldBeRejected()
    {
        using var directory = new CodebaseToolsTestTemporaryDirectory();
        await File.WriteAllTextAsync(directory.File("Navigation.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        await using var context = new ToolExecutionContext(directory.Path, directory.Path);
        var configuration = new RoslynToolConfiguration(
            "Navigation.csproj",
            "../Outside.csproj",
            null,
            IsolateProcess: false);

        var act = async () => await new ResolveSymbolTool(configuration).ExecuteAsync(
            """{"query":"Anything"}""",
            context);

        await act.Should().ThrowAsync<ArgumentException>()
            .WithParameterName("projectPath");
    }

    [Fact]
    public async Task WithRoslynTools_ShouldExposeAllNavigationToolsToTheModel()
    {
        var client = new RecordingToolCallingClient(new AiAssertions.Core.Models.AiToolResponse
        {
            Content = """{"passed":true,"confidence":1,"is_conclusive":true,"reason":"ok","evidence":[],"missing_evidence":[]}""",
            ToolCalls = []
        });

        await new CodebaseAssertion(client, new AiAssertDefaults())
            .WithRoslynTools(options => options.WorkspacePath = "AiAssertions.slnx")
            .That("requirement");

        client.Requests.Should().ContainSingle();
        client.Requests[0].Tools.Select(tool => tool.Name).Should().Contain(
            "resolve_symbol",
            "find_references",
            "find_callers",
            "find_implementations");
        client.Requests[0].Messages[0].Content.Should().Contain(
            "C# semantic navigation is available through resolve_symbol");
        client.Requests[0].Messages[0].Content.Should().Contain(
            "you MUST use semantic navigation as the final proof");
    }

    [Fact]
    public async Task WithGlobalRoslynTools_ShouldExposeNavigationToolsToSubsequentAssertions()
    {
        var defaults = new AiAssertDefaults();
        var configuration = new AiAssertConfiguration(
            () => defaults,
            value => defaults = value);
        var client = new RecordingToolCallingClient(new AiAssertions.Core.Models.AiToolResponse
        {
            Content = """{"passed":true,"confidence":1,"is_conclusive":true,"reason":"ok","evidence":[],"missing_evidence":[]}""",
            ToolCalls = []
        });

        var result = configuration
            .WithGlobalSystemPrompt("custom protocol")
            .WithGlobalAdditionalSystemPrompt("consumer instructions")
            .WithGlobalRoslynTools();
        await new CodebaseAssertion(client, defaults).That("requirement");

        result.Should().BeSameAs(configuration);
        client.Requests[0].Tools.Select(tool => tool.Name).Should().Contain(
            "resolve_symbol",
            "find_references",
            "find_callers",
            "find_implementations");
        defaults.AdditionalTools.Should().HaveCount(4);

        var systemPrompt = client.Requests[0].Messages[0].Content;
        systemPrompt.Should().StartWith(
            $"custom protocol{Environment.NewLine}{Environment.NewLine}consumer instructions");
        systemPrompt.Split(
                "C# semantic navigation is available through resolve_symbol",
                StringSplitOptions.None)
            .Should().HaveCount(2, "the Roslyn prompt must be appended exactly once");
    }

    [Fact]
    public void WithGlobalRoslynTools_WhenCalledTwice_ShouldThrow()
    {
        var defaults = new AiAssertDefaults();
        var configuration = new AiAssertConfiguration(
            () => defaults,
            value => defaults = value);
        configuration.WithGlobalRoslynTools();

        var act = () => configuration.WithGlobalRoslynTools();

        act.Should().Throw<ArgumentException>()
            .WithParameterName("tools")
            .WithMessage("*'resolve_symbol' is already configured*");
    }

    [Fact]
    public void WithGlobalRoslynTools_WhenWorkspaceChanges_ShouldRejectSecondRegistration()
    {
        var defaults = new AiAssertDefaults();
        var configuration = new AiAssertConfiguration(
            () => defaults,
            value => defaults = value);
        configuration.WithGlobalRoslynTools(options => options.WorkspacePath = "First.slnx");

        var act = () => configuration.WithGlobalRoslynTools(
            options => options.WorkspacePath = "Second.slnx");

        act.Should().Throw<ArgumentException>()
            .WithParameterName("tools")
            .WithMessage("*'resolve_symbol' is already configured*");
    }

    [Fact]
    public void WithRoslynTools_WhenCalledTwice_ShouldThrow()
    {
        var client = new RecordingToolCallingClient(new AiAssertions.Core.Models.AiToolResponse
        {
            Content = """{"passed":true,"confidence":1,"is_conclusive":true,"reason":"ok","evidence":[],"missing_evidence":[]}""",
            ToolCalls = []
        });
        var assertion = new CodebaseAssertion(client, new AiAssertDefaults()).WithRoslynTools();

        var act = () => assertion.WithRoslynTools();

        act.Should().Throw<ArgumentException>()
            .WithParameterName("tools")
            .WithMessage("*'resolve_symbol' is already configured*");
    }

    [Fact]
    public void WithRoslynTools_WhenGloballyConfigured_ShouldThrow()
    {
        var defaults = new AiAssertDefaults();
        var configuration = new AiAssertConfiguration(
            () => defaults,
            value => defaults = value);
        configuration.WithGlobalRoslynTools();
        var client = new RecordingToolCallingClient(new AiAssertions.Core.Models.AiToolResponse
        {
            Content = """{"passed":true,"confidence":1,"is_conclusive":true,"reason":"ok","evidence":[],"missing_evidence":[]}""",
            ToolCalls = []
        });
        var assertion = new CodebaseAssertion(client, defaults);

        var act = () => assertion.WithRoslynTools();

        act.Should().Throw<ArgumentException>()
            .WithParameterName("tools")
            .WithMessage("*'resolve_symbol' is already configured*");
    }

    private static void WriteProject(
        CodebaseToolsTestTemporaryDirectory directory,
        string projectName,
        string callerName)
    {
        Directory.CreateDirectory(directory.File(projectName));
        File.WriteAllText(directory.File($"{projectName}/{projectName}.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """);
        File.WriteAllText(directory.File($"{projectName}/Navigation.cs"),
            $$"""
            namespace Shared;
            public static class Target
            {
                public static void Run() { }
            }
            public sealed class {{callerName}}
            {
                public void Call() => Target.Run();
            }
            """);
    }

    private static void WriteMultiTargetProject(
        CodebaseToolsTestTemporaryDirectory directory,
        string folder,
        string body)
    {
        File.WriteAllText(directory.File($"{folder}/Shared.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFrameworks>net8.0;net10.0</TargetFrameworks></PropertyGroup>
            </Project>
            """);
        File.WriteAllText(directory.File($"{folder}/Target.cs"),
            $$"""
            namespace Shared;
            public sealed class Target
            {
                {{body}}
            }
            """);
    }
}
