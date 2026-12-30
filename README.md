# AiAssertions

<p align="center">
	<img src=".github/images/logo.png" alt="Logo" style="width: 40%">
</p>

**AiAssertions** is an AI-powered codebase assertion library.

Write a test in plain language. An agent inspects the codebase with local tools and returns a verdict, confidence, reasoning and evidence.

https://github.com/user-attachments/assets/8d694440-d61f-4c9c-a937-d924a6112ccc

## Getting started

Install the library in your test project.

```shell
dotnet add package AiAssertions
dotnet add package AiAssertions.OpenAi
```

Set `OPENAI_API_KEY` in the environment. Use the context window of the model you select.

```csharp
using AiAssertions;
using AiAssertions.OpenAi;
using Xunit;

public sealed class SecurityTests
{
    [Fact]
    public async Task Passwords_are_hashed_before_storage()
    {
        var client = new OpenAiClient
        {
            ApiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY")
                ?? throw new InvalidOperationException("Set OPENAI_API_KEY before running the test."),
            Model = "gpt-6.1-sol",
            ContextWindowTokens = 1_050_000
        };

        var agent = AiAssertionAgent.CreateBuilder(client).Build();

        var result = await agent.VerifyThat("Passwords must be hashed before they are stored.");

        Assert.Equal(AiAssertionVerdict.Passed, result.Verdict);
    }
}
```

> [!IMPORTANT]
> The tools run locally, but the agent sends information about your project to the model provider.

## Configuring the agent

Pass your model client to `AiAssertionAgent.CreateBuilder`. All other settings are optional.

```csharp
var agent = AiAssertionAgent
    .CreateBuilder(client)
    .WithTimeout(TimeSpan.FromMinutes(5))
    .WithMinimumConfidence(passed: 0.9, failed: 0.8)
    .WithMaxIterations(50)
    .WithExecutionTrace()
    .IncludeDirectory("src/Security")
    .WithAdditionalInstructions("Check whether passwords are logged before hashing.")
    .Build();
```

| Method                                                   | Description                                                                                   | By Default          |
|----------------------------------------------------------|-----------------------------------------------------------------------------------------------|---------------------|
| `WithTimeout(timeout)`                                   | Sets the timeout for a single assertion, including the time it takes to load the requirement. | 2 minutes           |
| `WithMinimumConfidence(minimumConfidence)`               | Sets the same confidence threshold for passing and failing verdicts.                          | `0`                 |
| `WithMinimumConfidence(passed, failed)`                  | Sets separate thresholds for passing and failing verdicts.                                    | `0`, `0`            |
| `WithMaxIterations(maxIterations)`                       | Limits the number of model turns, including the final verdict.                                | `300`               |
| `WithMaxToolCallsPerIteration(maxToolCallsPerIteration)` | Limits the number of tool calls the agent executes per turn.                                  | `4`                 |
| `WithExecutionTrace()`                                   | Enables [execution tracing](#execution-trace).                                                | Disabled            |
| `WithoutExecutionTrace()`                                | Disables [execution tracing](#execution-trace).                                               | Disabled            |
| `WithTools(tools)`                                       | Registers additional tools.                                                                   | Built-in tools only |
| `WithAdditionalInstructions(instructions)`               | Appends instructions to the system prompt.                                                    | None                |
| `WithCodebaseRoot(path)`                                 | Limits initial evidence and built-in file tools to one directory.                             | Automatic discovery |
| `IncludeFile(path)`                                      | Gives the model a file as initial evidence.                                                   | None                |
| `IncludeDirectory(path)`                                 | Recursively includes C# files as initial evidence.                                            | None                |

`IncludeFile` and `IncludeDirectory` resolve relative paths from the codebase root. The agent includes up to `20` files in the first request,
with up to `30,000` characters per file. It can still explore the rest of the codebase.

> [!NOTE]
> You can reuse the same agent for multiple assertions. Each assertion starts a new conversation.

## Specifying requirements

You can write a requirement directly in your test, read it from a file or download it from a URL.

```csharp
await agent.VerifyThat("Students cannot change marks.");
```

```csharp
await agent.VerifyAgainstFile("Requirements/security.md");
```

Requirement files **must** have a `.txt` or `.md` extension. Relative paths are resolved against the current working directory.

```csharp
await agent.VerifyAgainstUrl("https://example.org/requirements/security.txt");
```

URLs **must** be absolute HTTP or HTTPS URLs.

## Understanding the assertion result

All three [methods](#specifying-requirements) return a `Task<AiAssertionResult>`.

```csharp
var result = await agent.VerifyThat("Students cannot change marks.");
```

| Property          | Description                                                                                   |
|-------------------|-----------------------------------------------------------------------------------------------|
| `Verdict`         | The final [verdict](#verdict) of the assertion. `Passed`/`Failed`/`NotDetermined`             |
| `Confidence`      | How confident the model is in its conclusion, from `0` to `1`.                                |
| `Reason`          | Why the assertion passed, failed or could not be decided.                                     |
| `Evidence`        | Parts of the code that support the model's conclusion.                                        |
| `MissingEvidence` | Evidence the model looked for but could not find.                                             |
| `ExecutionTrace`  | The execution history of the assertion, or `null` if [tracing](#execution-trace) is disabled. |

### Verdict

There are three possible verdicts.

- `Passed` means the model has determined that the code satisfies the requirement.
- `Failed` means the model has determined that the code violates the requirement.
- `NotDetermined` means the agent could not determine whether the requirement is satisfied.

You can get `NotDetermined` if the model needs more evidence, the assertion times out or the agent runs out of iterations.

You also get `NotDetermined` if the model's confidence falls below the threshold you set for its verdict. For example,
with `.WithMinimumConfidence(passed: 0.9, failed: 0.8)` the same confidence of `0.85` is enough to fail the assertion
but too low to pass it.

| Model verdict | Minimum confidence set | Confidence | Final verdict   |
|---------------|------------------------|------------|-----------------|
| `Passed`      | `0.9`                  | `0.95`     | `Passed`        |
| `Passed`      | `0.9`                  | `0.85`     | `NotDetermined` |
| `Failed`      | `0.8`                  | `0.85`     | `Failed`        |
| `Failed`      | `0.8`                  | `0.75`     | `NotDetermined` |

Confidence equal to the threshold is enough to accept the verdict.

### Evidence

Each entry in `Evidence` points to a file and explains which lines support the verdict.

```csharp
foreach (var evidence in result.Evidence)
{
    Console.WriteLine($"{evidence.File}:{evidence.StartLine}-{evidence.EndLine}");
    Console.WriteLine(evidence.Description);
}
```

For the marks test in the [sample project](samples/AiAssertions.Sample), you might see something like this.

```text
samples/AiAssertions.Sample/SampleCode/School/MarksController.cs:5-11
UpdateOwnMarkAsync allows students to change their own marks. It only rejects updates to another student's marks.
```

Each entry in `MissingEvidence` describes what the model could not find (`Description`) and where it expected to find it (`ExpectedLocation`). The location can be `null`.

### Execution trace

Enable tracing to see how the agent reached its conclusion.

```csharp
var agent = AiAssertionAgent
    .CreateBuilder(client)
    .WithExecutionTrace()
    .Build();

var result = await agent.VerifyThat("Students cannot change marks.");

Console.WriteLine(result.ExecutionTrace?.ToJson());
```

The trace records model requests and responses, tool calls and their results, conversation compaction and the final verdict decision.

> [!NOTE]
> Execution traces may contain source code, prompts and other sensitive information.

## Implementing custom tools

Implement `IAiTool` to create your own tool. Describe its arguments in `ParametersJsonSchema` and return the result as JSON from `ExecuteAsync`.

`ToolExecutionContext` gives you access to the working directory and the codebase root.

```csharp
using System.Text.Json;
using AiAssertions.Core.Tools.Abstractions;

public sealed class BuildMetadataTool : IAiTool
{
    public string Name =>
        "get_build_metadata";

    public string Description =>
        "Returns the current build environment and repository root.";

    public string ParametersJsonSchema =>
        """{"type":"object","additionalProperties":false}""";

    public ValueTask<string> ExecuteAsync(
        string argumentsJson,
        ToolExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var result = JsonSerializer.Serialize(new
        {
            environment = Environment.GetEnvironmentVariable("BUILD_ENVIRONMENT") ?? "local",
            codebase_root = context.CodebaseRoot
        });

        return ValueTask.FromResult(result);
    }
}
```

Then register the tool with the builder.

```csharp
var agent = AiAssertionAgent
    .CreateBuilder(client)
    .WithTools([new BuildMetadataTool()])
    .Build();

var result = await agent.VerifyThat("Production builds must disable development-only behavior.");
```

> [!IMPORTANT]
> Tool names must be non-empty and unique across built-in and custom tools.

## Model providers

Out of the box the library supports the following model providers.

- [AiAssertions.OpenAi](src/AiAssertions.OpenAi/OpenAiClient.cs)
- [AiAssertions.OpenRouter](src/AiAssertions.OpenRouter/OpenRouterClient.cs)
- [AiAssertions.DeepSeek](src/AiAssertions.DeepSeek/DeepSeekClient.cs)
- [AiAssertions.Anthropic](src/AiAssertions.Anthropic/AnthropicClient.cs)
- [AiAssertions.Gemini](src/AiAssertions.Gemini/GeminiClient.cs)
- [AiAssertions.Grok](src/AiAssertions.Grok/GrokClient.cs)

See [Custom models docs](docs/CUSTOM_MODELS.md) to implement your own client.

## Sample

- [BasicTests](samples/AiAssertions.Sample/BasicTests.cs) demonstrates basic requirement checks.
- [RoslynTests](samples/AiAssertions.Sample/RoslynTests.cs) uses Roslyn for semantic code analysis.
- [DeltaReviewTests](samples/AiAssertions.Sample/DeltaReviewTests.cs) checks whether a patch (`git diff`) introduces a requirement violation.
