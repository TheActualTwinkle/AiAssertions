# Custom model clients

Implement `IAiModelClient` to use your own model provider with AiAssertions.

## Getting started

```csharp
using AiAssertions.Core.Abstractions;
using AiAssertions.Core.Models;

public sealed class CustomClient : IAiModelClient
{
    public required int ContextWindowTokens { get; init; }

    public int? MaxInputTokens { get; init; }

    public Task<AiModelResponse> GetResponseAsync(
        AiModelRequest request,
        CancellationToken cancellationToken = default)
    {
        // Send the request to your model provider
        // and return the response.

        throw new NotImplementedException();
    }
}
```

Implement `GetResponseAsync` using your provider's API or SDK.

```csharp
using AiAssertions;

var client = new CustomClient
{
    ContextWindowTokens = 128_000
};

var agent = AiAssertionAgent.CreateBuilder(client).Build();

var result = await agent.VerifyThat("Students cannot change marks.");
```

## Implementing IAiModelClient

Only `ContextWindowTokens` and `GetResponseAsync` are required.

| Member                | Description                                                                    | Required | Default        |
|-----------------------|--------------------------------------------------------------------------------|----------|----------------|
| `ContextWindowTokens` | The model's combined input and output token limit.                             | Yes      | -              |
| `MaxInputTokens`      | An additional [input limit](#context-window-and-token-limits) per request.     | No       | `null`         |
| `RequestMetadata`     | The provider, requested model and temperature recorded in the execution trace. | No       | `null`         |
| `GetResponseAsync`    | Sends a request to the model and returns its response.                         | Yes      | -              |
| `CountTokensAsync`    | [Counts input tokens](#counting-tokens) before sending a request.              | No       | Returns `null` |

## Handling requests

The agent calls `GetResponseAsync` both to check the requirement and to summarize earlier parts of the conversation.

Send `request.Messages` in order. Preserve each message's role and content, including any assistant tool calls and their
JSON arguments. Match each tool result to the original call using `ToolCallId`.

| Request                        | What to send                       | What to return                                                  |
|--------------------------------|------------------------------------|-----------------------------------------------------------------|
| `request.Tools` contains tools | Messages and the available tools.  | [Tool calls](#tool-calls) or a [final verdict](#final-verdict). |
| `request.Tools` is empty       | Messages only. Omit tool settings. | A [plain-text summary](#conversation-summary).                  |

Map each tool's `Name`, `Description` and `ParametersJsonSchema` to your provider's tool format. Pass the cancellation
token to the provider on every call.

## Returning responses

### Tool calls

If the model asks to read a file, return the call with the ID, name and arguments supplied by the provider. For example,
a request to inspect the marks controller might look like this.

```csharp
return new AiModelResponse
{
    ToolCalls =
    [
        new AiToolCall
        {
            Id = "call_1",
            Name = "read_file",
            ArgumentsJson = """{"path":"samples/AiAssertions.Sample/SampleCode/School/MarksController.cs"}"""
        }
    ]
};
```

> [!IMPORTANT]
> AiAssertions executes tool calls locally. Return all calls from the model in `ToolCalls`. The agent adds the results
to the conversation and calls your client again.

### Final verdict

When the model returns a verdict, put its JSON in `Content` and leave `ToolCalls` empty.

```csharp
return new AiModelResponse { Content = finalJson };
```

The agent's system prompt asks the model for the following JSON format.

```json
{
  "passed": false,
  "confidence": 0.98,
  "is_conclusive": true,
  "reason": "Students can update their own marks.",
  "evidence": [
    {
      "file": "samples/AiAssertions.Sample/SampleCode/School/MarksController.cs",
      "start_line": 5,
      "end_line": 11,
      "description": "UpdateOwnMarkAsync accepts updates when the student IDs match."
    }
  ],
  "missing_evidence": [
    {
      "description": "No teacher or administrator permission check was found.",
      "expected_location": "MarksController.UpdateOwnMarkAsync"
    }
  ]
}
```

AiAssertions parses the verdict and applies the [confidence thresholds](../README.md#verdict) configured on the agent.

### Conversation summary

When `request.Tools` is empty, the agent needs a summary of earlier findings to make room for more evidence. Return the
model's plain text in `Content`.

```csharp
return new AiModelResponse { Content = summaryText };
```

If your provider supports a JSON response mode, leave it off for summary requests.

## Context window and token limits

Set `ContextWindowTokens` to the size of your model's context window. You can also set `MaxInputTokens` to limit the
input for a single request. Both values must be positive when supplied.

```csharp
var client = new CustomClient
{
    ContextWindowTokens = 128_000,
    MaxInputTokens = 32_000
};
```

The agent reserves about 10% of the context window for output. With a window of `128,000` tokens, that leaves `115,200`
for input. In this example, the lower limit of `32,000` becomes the input budget.

An exact count above the budget blocks generation. A local or provider estimate above the window budget alone can still
go through. An explicit `MaxInputTokens` limit applies even to estimates.

## Counting tokens

If your provider can count input tokens before generation, implement `CountTokensAsync`. Include all messages, tool
calls, results and any tool definitions in the count.

For example, add this method to `CustomClient` if your provider's `CountInputTokensAsync` returns an exact count for the
same request you send to the model.

```csharp
public async Task<AiRequestTokenCount?> CountTokensAsync(
    AiModelRequest request,
    CancellationToken cancellationToken = default)
{
    var inputTokens = await CountInputTokensAsync(request, cancellationToken);

    return new AiRequestTokenCount
    {
        TotalTokens = inputTokens,
        IsEstimate = false
    };
}
```

| Return value         | How the agent uses it                                                                  |
|----------------------|----------------------------------------------------------------------------------------|
| `null`               | Falls back to a local estimate.                                                        |
| `IsEstimate = true`  | Uses the supplied count as an estimate. This is the default for `AiRequestTokenCount`. |
| `IsEstimate = false` | Uses the supplied count as an exact measurement.                                       |

If counting fails, the agent falls back to a local estimate. Cancellation still stops the assertion.

## How token estimation works

On the first request, the agent tries `CountTokensAsync`. If the count is unavailable, it estimates the size of the
messages and tool definitions from their UTF-8 byte lengths. The estimate accounts for indentation, numbered source
lines, tool calls and the overhead of each message.

On later turns, the agent can reuse the [input usage](#reporting-token-usage) from the previous response. For example,
if the provider reported `10,000` input tokens and the new messages add an estimated `1,200`, the next estimate is
`11,200`. The agent already counted the tools in the original `10,000`.

If usage is missing, the agent can reuse an exact count from `CountTokensAsync` or an earlier confirmed count for the
unchanged part of the conversation. Changing that history or the tool definitions invalidates the saved count.

As the conversation grows, the agent uses two thresholds. Both are percentages of
the [input budget](#context-window-and-token-limits).

| Threshold | What happens with a `32,000` token budget                                                                                                         |
|-----------|---------------------------------------------------------------------------------------------------------------------------------------------------|
| 80%       | At `25,600` tokens, the agent asks the client to count again instead of relying on the previous count plus an estimate.                           |
| 90%       | At `28,800` tokens, the agent tries to summarize earlier tool exchanges. It keeps the shorter history only if it saves space and fits the limits. |

Summary requests have their own token counts. Their usage doesn't replace the count for the main conversation.

## Reporting token usage

If your provider reports usage after generation, include it in `AiModelResponse.Metadata`. You can do this even if your
client doesn't implement `CountTokensAsync`.

```csharp
return new AiModelResponse
{
    Content = finalJson,
    Metadata = new AiModelResponseMetadata
    {
        Provider = "MyProvider",
        RequestedModel = "my-model",
        Temperature = 0,
        Usage = new AiTokenUsage
        {
            PromptTokens = 10_000,
            CachedTokens = 2_000,
            CompletionTokens = 250,
            TotalTokens = 10_250
        }
    }
};
```

| Property           | Description                                                |
|--------------------|------------------------------------------------------------|
| `PromptTokens`     | All input tokens for this request, including cached input. |
| `CachedTokens`     | Input tokens served from the provider's cache.             |
| `CompletionTokens` | Output tokens reported by the provider.                    |
| `ReasoningTokens`  | Tokens the provider reports separately for reasoning.      |
| `TotalTokens`      | The provider's total token count for the request.          |

In this example, `2,000` of the `10,000` input tokens came from the cache. Adding them again would overcount the input.

> [!IMPORTANT]
> Report usage for the current request only. Leave unknown fields `null`. If the provider only reports a combined total
or cumulative usage, leave `PromptTokens` unset.

## Inspecting token estimates

Enable execution tracing to compare the count used before each request with the input usage reported by the provider.

```csharp
var agent = AiAssertionAgent
    .CreateBuilder(client)
    .WithExecutionTrace()
    .Build();

var result = await agent.VerifyThat("Students cannot change marks.");

foreach (var entry in result.ExecutionTrace!.Entries.OfType<AiAssertionExchangeTraceEntry>())
{
    Console.WriteLine($"Estimated: {entry.EstimatedInputTokens}");
    Console.WriteLine($"Actual: {entry.ActualInputTokens}");
    Console.WriteLine($"Error (%): {entry.EstimationErrorPercent:F1}");
}
```

| Property                 | Description                                                                                  |
|--------------------------|----------------------------------------------------------------------------------------------|
| `EstimatedInputTokens`   | The final count used before sending the request, even if the client supplied an exact count. |
| `ActualInputTokens`      | The value of `Metadata.Usage.PromptTokens`, or `null` if unavailable.                        |
| `EstimationErrorPercent` | The difference between the two counts as a percentage of the actual input.                   |

For `10,000` actual input tokens, an estimate of `11,000` gives `+10%` and an estimate of `9,000` gives `-10%`. If the
actual count is missing or zero, `EstimationErrorPercent` is `null`.

## Handling errors

Throw `ContextWindowExceededException` only when the provider confirms that the request exceeded the context window.

The agent can retry once in the same iteration if it can keep the evidence in a smaller request. If the initial messages
and tools alone exceed the window, or the retry also exceeds it, the assertion returns `NotDetermined`.

Propagate cancellation, network errors and other provider failures separately. They don't trigger a context window
retry.

## Examples

The [Anthropic](../src/AiAssertions.Anthropic/AnthropicClient.cs)
and [Gemini](../src/AiAssertions.Gemini/GeminiClient.cs) clients implement `CountTokensAsync`.

The [OpenAI](../src/AiAssertions.OpenAi/OpenAiClient.cs) and [DeepSeek](../src/AiAssertions.DeepSeek/DeepSeekClient.cs)
clients use the default counter and report usage through response metadata.
