# AiAssertions

<p align="center">
	<img src=".github/images/logo.png" alt="Logo" style="width: 40%">
</p>

**AiAssertions** is an AI-powered codebase assertion library.

Developers write normal unit tests, but describe business requirements in natural language.
**AiAssert** asks an AI agent to inspect the project with local tools, gather evidence, and return a verdict with model confidence and a short comment.

```csharp
[Fact]
public async Task Students_CannotModifyMarks()
{
    await AiAssert
        .OnCodebase()
        .That("""
            Students must never be able to modify
            their own marks or marks of other students.

            Only teachers and administrators
            may update marks.
            """);
}
```

## AI Test Flow
<p align="center">
	<img src=".github/images/ai-test-flow.png" alt="Logo" style="width: 100%">
</p>

## Installation

```
dotnet add package AiAssertions
```

## Public API

```csharp
using AiAssertions;
using AiAssertions.OpenRouter.Configuration;

AiAssert
    .Configure(OpenRouterClientFactory.Create(new OpenRouterOptions
        {
            ApiKey = Environment.GetEnvironmentVariable("OPENROUTER_API_KEY")!,
            Model = "openai/gpt-4o"
        }))
    // Timeout is a threshold for how long the model has to return a verdict.
    // If the model does not return a verdict within this time, the result verdict is NotDetermined.
    .WithGlobalTimeout(TimeSpan.FromMinutes(1)) // Optional: override default timeout for all assertions.
    .WithGlobalMaxToolIterations(10) // Optional: override the default tool-calling iteration limit.
    .WithGlobalMaxToolCallsPerResponse(4) // Optional: execute at most 4 tool calls per model response.
    .WithGlobalExecutionTrace() // Optional: collect model, tool, compaction, and timing diagnostics.
    .WithGlobalAdditionalSystemPrompt("Prefer direct code evidence over inference.")
    .WithGlobalTools(new BuildMetadataTool()) // Optional: expose custom tools to all assertions.
    // Confedence tolerance is a threshold for the model's confidence in its verdict. 
    // If the model returns a confidence below this threshold, the assertion fails.
    .WithGlobalConfidenceTolerance(0.85); // Optional: override default confidence tolerance for all assertions.

var result = await AiAssert
    .OnCodebase()
    .WithTimeout(TimeSpan.FromMinutes(1)) // Optional: override default timeout for this concrete assertion.
    .WithMaxToolIterations(300) // Optional: override default tool-calling iteration limit for this assertion.
    .WithMaxToolCallsPerResponse(1) // Optional: execute at most one tool call per model response.
    .WithExecutionTrace() // Optional: expose the complete run trace on the result.
    .IncludeDirectory("SampleCode/Security") // Optional: include directory as initial evidence for the model.
    .That("Business requirement in natural language.");

Console.WriteLine(result.Verdict);
Console.WriteLine(result.Confidence);
Console.WriteLine(result.Comment);

foreach (var evidence in result.Evidence)
    Console.WriteLine($"{evidence.File}:{evidence.StartLine}-{evidence.EndLine} {evidence.Description}");

foreach (var missingEvidence in result.MissingEvidence)
    Console.WriteLine($"Missing: {missingEvidence.Description}");
```

`AiAssert.OnCodebase()` uses an AI agent and native tool/function calling.

All providers accept a required string `Model` containing the provider's model ID (for example, `"openai/gpt-4o"` for OpenRouter).
Model IDs are sent directly to the provider, so using a different model does not require updating the library.

`WithMaxToolCallsPerResponse(N)` enforces a tool execution limit in code; the default is 4 calls per model response.
Only the first **N** calls execute concurrently. Excess calls receive a limit error without executing and can be requested again in a later response.
A local setting overrides the global default. The limit also applies with a custom system prompt.

> [!NOTE]
> By default, global tolerance is not set, so AiAssertions accepts any model confidence.
>
> By default, timeout is two minutes.

`IncludeDirectory(...)`, `IncludeFile(...)`, and `IncludeType(...)` send selected files to the model as initial evidence before the agent starts calling tools.

> [!IMPORTANT]
> This pre-included evidence is intentionally capped:
> At most 20 resolved files are included.
> 
> Each included file is truncated to 30,000 characters.

The agent can still inspect additional files later through its local tools.

`WithTimeout(...)` can be applied on a codebase assertion before `That(...)` when a single assertion needs a different timeout:

```csharp
var result = await AiAssert
    .OnCodebase()
    .WithTimeout(TimeSpan.FromSeconds(30))
    .That("Students must never be able to modify their own marks.");
```

## Context limits and conversation compaction

The built-in clients look up the configured model's limits automatically. Each client caches successful lookups. When the model shares one window between input and output, AiAssertions reserves 10% for the response, up to the model's output limit.

| Client | Source of limits | Input token count |
| --- | --- | --- |
| DeepSeek | [Models API](https://api-docs.deepseek.com/api/list-models/) | Local estimate |
| Anthropic | [Model details](https://platform.claude.com/docs/en/api/models/retrieve) | [Provider estimate](https://platform.claude.com/docs/en/build-with-claude/token-counting) |
| Gemini | [Model details](https://ai.google.dev/api/models) | [Provider count](https://ai.google.dev/gemini-api/docs/tokens) |
| Grok | [Models API](https://docs.grok.com/developers/rest-api-reference/inference/models) | Local estimate |
| OpenRouter | [Model and top provider limits](https://openrouter.ai/docs/api/api-reference/models/get-models) | Local estimate |
| OpenAI | Local table of [known model IDs](https://developers.openai.com/api/docs/models) on `api.openai.com` only | Local estimate |

With a known input budget, the agent starts summarizing conversation history at 90% of that budget. Use `.WithGlobalApproximateTokenLimit(60_000)` for a global cap or `.WithApproximateTokenLimit(60_000)` for one assertion. The effective budget uses the smaller of the configured cap and the model's available input.

Anthropic and Gemini make additional HTTP requests to count messages and tool definitions. If counting fails, the agent estimates locally. If neither a model limit nor a configured cap is available, compaction starts at **100,000 estimated tokens** across the messages and tool definitions. The default estimate uses roughly four characters per token. For models with smaller windows, set an explicit cap if discovery is unavailable.

## Add custom tools

Codebase assertions include built-in tools for listing projects, finding and reading files, and searching text. You can expose additional tools.

Implement `IAiTool` and return the result as JSON:

```csharp
using System.Text.Json;
using AiAssertions.Core.Tools.Abstractions;

public sealed class BuildMetadataTool : IAiTool
{
    public string Name => "get_build_metadata";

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

Register a tool for one assertion with `WithTools(...)`:

```csharp
var result = await AiAssert
    .OnCodebase()
    .WithTools(new BuildMetadataTool())
    .That("Production builds must not enable development-only behavior.");
```

Or register it for all subsequent assertions with `WithGlobalTools(...)`:

```csharp
AiAssert
    .Configure(modelClient)
    .WithGlobalTools(new BuildMetadataTool());
```

> [!IMPORTANT]
> Tool names must be non-empty and unique across built-in, global, and assertion-specific tools. Registering the same name twice throws an `ArgumentException`.

## Assert using requirements from a file

Requirements can also be stored in `.txt` or `.md` files and used instead of `.That(...)`:

```csharp
var result = await AiAssert
    .OnCodebase()
    .IncludeDirectory("SampleCode/Security")
    .AgainstRequirementFile("Requirements/password-registration.md");
```

Requirements exposed over HTTP can be used in the same way:

```csharp
var result = await AiAssert
    .OnCodebase()
    .AgainstRequirementUrl("https://example.com/requirements/password-registration.md");
```

## Make your custom AI model provider

See [Custom Models](docs/CUSTOM_MODELS.md) for the provider implementation guide.

## Existing Providers

- [OpenAi](src/AiAssertions.OpenAi/Clients/OpenAiClient.cs)
- [OpenRouter](src/AiAssertions.OpenRouter/Clients/OpenRouterClient.cs)
- [DeepSeek](src/AiAssertions.DeepSeek/Clients/DeepSeekClient.cs)
- [Anthropic](src/AiAssertions.Anthropic/Clients/AnthropicClient.cs)
- [Gemini](src/AiAssertions.Gemini/Clients/GeminiClient.cs)
- [Grok](src/AiAssertions.Grok/Clients/GrokClient.cs)

## Verdict JSON

Final codebase verdicts from AI Model must be strict JSON:

```json
{
  "passed": false,
  "confidence": 0.82,
  "is_conclusive": true,
  "reason": "UpdateMarkHandler updates marks without checking user role.",
  "evidence": [
    {
      "file": "SampleCode/School/MarksController.cs",
      "start_line": 18,
      "end_line": 25,
      "description": "MarksController exposes an update endpoint."
    }
  ],
  "missing_evidence": [
    {
      "description": "No role authorization check was found before updating marks.",
      "expected_location": "SampleCode/School/MarksController.cs"
    }
  ]
}
```

## Sample

Check the sample project: [samples/AiAssertions.Sample](samples/AiAssertions.Sample).
