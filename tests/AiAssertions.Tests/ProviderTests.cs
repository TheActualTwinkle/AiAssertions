using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using AiAssertions.Anthropic;
using AiAssertions.Core.Abstractions;
using AiAssertions.Core.Models;
using AiAssertions.DeepSeek;
using AiAssertions.Gemini;
using AiAssertions.Grok;
using AiAssertions.OpenAi;
using AiAssertions.OpenRouter;
using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests;

public sealed class ProviderTests
{
    private const string ChatText = """{"choices":[{"message":{"content":"ok"}}]}""";

    private const string ChatTool = """
        {"choices":[{"message":{"tool_calls":[{"id":"id","function":{"name":"read","arguments":"{}"}}]}}]}
        """;

    public static TheoryData<string, string, string> Providers => new()
    {
        { "DeepSeek", ChatText, ChatTool },
        { "OpenAi", ChatText, ChatTool },
        { "OpenRouter", ChatText, ChatTool },
        { "Grok", ChatText, ChatTool },
        {
            "Anthropic",
            """{"content":[{"type":"text","text":"ok"}]}""",
            """{"content":[{"type":"tool_use","id":"id","name":"read","input":{}}]}"""
        },
        {
            "Gemini",
            """{"candidates":[{"content":{"parts":[{"text":"ok"}]}}]}""",
            """{"candidates":[{"content":{"parts":[{"functionCall":{"name":"read","args":{}}}]}}]}"""
        }
    };

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Providers_send_tools_only_for_requests_that_use_them(
        string provider,
        string textResponse,
        string toolResponse)
    {
        // Arrange.
        var handler = new ModelHandler(HttpStatusCode.OK, textResponse, toolResponse);
        using var http = new HttpClient(handler);
        var client = CreateClient(provider, http);
        var request = CreateToolRequest();

        // Act.
        var text = await client.GetResponseAsync(request with { Tools = [] });
        var call = await client.GetResponseAsync(request);

        // Assert.
        text.Content.Should().Be("ok");
        text.ToolCalls.Should().BeEmpty();
        call.ToolCalls.Should().ContainSingle().Which.Name.Should().Be("read");
        handler.Requests.Should().HaveCount(2);
        handler.Requests[0].Body.ContainsKey("tools").Should().BeFalse();
        handler.Requests[1].Body["tools"]!.ToJsonString().Should().Contain("read");
        handler.Requests.Should().OnlyContain(item => item.Method == HttpMethod.Post);
        http.DefaultRequestHeaders.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task Providers_return_tool_results_to_the_model_before_the_verdict(
        string provider,
        string textResponse,
        string toolResponse)
    {
        // Arrange.
        var tool = new CountingTool();
        var call = toolResponse.Replace("read", tool.Name);
        var verdict = VerdictResponse(textResponse);
        var handler = CreateConversation(call, verdict);
        using var http = new HttpClient(handler);

        var agent = AiAssertionAgent
            .CreateBuilder(CreateClient(provider, http))
            .WithTools([tool])
            .Build();

        // Act.
        var result = await agent.VerifyThat("Check the counter.");

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.Passed);
        tool.Executions.Should().Be(1);
        var body = handler.Requests.Last().Body;
        var history = (body["messages"] ?? body["contents"])!.AsArray();
        history[^2]!.ToJsonString().Should().Contain("counting");
        history[^1]!.ToJsonString().Should().Contain("value");
    }

    [Fact]
    public async Task DeepSeek_receives_previous_reasoning_without_exposing_it_in_the_trace()
    {
        // Arrange.
        const string call = """
            {
              "choices": [{"message": {
                "reasoning_content": "private reasoning",
                "tool_calls": [{"id":"id","function":{"name":"counting","arguments":"{}"}}]
              }}]
            }
            """;

        var verdict = VerdictResponse(ChatText);
        var handler = CreateConversation(call, verdict);
        using var http = new HttpClient(handler);

        var agent = AiAssertionAgent
            .CreateBuilder(CreateClient("DeepSeek", http))
            .WithTools([new CountingTool()])
            .WithExecutionTrace()
            .Build();

        // Act.
        var result = await agent.VerifyThat("Check the counter.");

        // Assert.
        var history = handler.Requests.Last().Body["messages"]!.AsArray();
        history[^2]!["reasoning_content"]!.GetValue<string>().Should().Be("private reasoning");
        result.ExecutionTrace!.ToJson().Should().NotContain("private reasoning");
    }

    [Fact]
    public async Task Long_DeepSeek_reasoning_uses_context_space_without_entering_the_summary()
    {
        // Arrange.
        var reasoning = "private reasoning " + new string('x', 21_000);

        var call = $$$"""
            {"choices":[{"message":{
              "reasoning_content":"{{{reasoning}}}",
              "tool_calls":[{"id":"id","function":{"name":"counting","arguments":"{}"}}]
            }}]}
            """;

        var summary = ChatText.Replace("ok", "The counter returned 1.");
        var handler = new ModelHandler(HttpStatusCode.OK, call, summary, VerdictResponse(ChatText));
        using var http = new HttpClient(handler);

        var agent = AiAssertionAgent
            .CreateBuilder(CreateClient("DeepSeek", http))
            .WithTools([new CountingTool()])
            .WithExecutionTrace()
            .Build();

        // Act.
        var result = await agent.VerifyThat("Check the counter.");

        // Assert.
        result.Verdict.Should().Be(AiAssertionVerdict.Passed);
        handler.Requests.Should().HaveCount(3);
        handler.Requests[1].Body["messages"]!.ToJsonString().Should().NotContain("private reasoning");
        handler.Requests[2].Body["messages"]!.ToJsonString().Should().Contain("The counter returned 1.");
        result.ExecutionTrace!.ToJson().Should().NotContain("private reasoning");
    }

    [Fact]
    public async Task Gemini_keeps_signatures_on_the_original_parts_of_parallel_calls()
    {
        // Arrange.
        const string call = """
            {"candidates":[{"content":{"parts":[
              {"text":"private reasoning","thought":true},
              {"functionCall":{"name":"counting","args":{"n":1}},"thoughtSignature":"opaque-signature"},
              {"functionCall":{"name":"counting","args":{"n":2}}}
            ]}}]}
            """;

        const string verdict = """
            {"candidates":[{"content":{"parts":[
              {"text":"private reasoning","thought":true},
              {"text":"{\"passed\":true,\"confidence\":1,\"reason\":\"verified\"}"}
            ]}}]}
            """;

        var handler = CreateConversation(call, verdict);
        using var http = new HttpClient(handler);

        var agent = AiAssertionAgent
            .CreateBuilder(CreateClient("Gemini", http))
            .WithTools([new CountingTool()])
            .WithExecutionTrace()
            .Build();

        // Act.
        var result = await agent.VerifyThat("Check both counters.");

        // Assert.
        var expected = JsonNode.Parse(call)!["candidates"]![0]!["content"]!["parts"];
        var counted = handler.Requests[^2].Body["generateContentRequest"]!["contents"]!.AsArray();
        var sent = handler.Requests.Last().Body["contents"]!.AsArray();
        JsonNode.DeepEquals(counted[^2]!["parts"], expected).Should().BeTrue();
        JsonNode.DeepEquals(sent[^2]!["parts"], expected).Should().BeTrue();
        sent[^1]!["parts"]!.AsArray().Should().HaveCount(2);
        result.Verdict.Should().Be(AiAssertionVerdict.Passed);
        result.ExecutionTrace!.ToJson().Should().NotContain("opaque-signature").And.NotContain("private reasoning");
    }

    [Theory]
    [InlineData("OpenAi", """{"code":"context_length_exceeded"}""")]
    [InlineData("DeepSeek", """{"message":"This model's maximum context length is 128000 tokens."}""")]
    [InlineData("Grok", """{"message":"Prompt length exceeds the context window"}""")]
    [InlineData("OpenRouter", """{"message":"This endpoint's maximum context length is 8192 tokens"}""")]
    [InlineData("Anthropic", """{"message":"prompt is too long: 5000 tokens > 4096 maximum"}""")]
    [InlineData("Gemini", """{"message":"The input token count (9000) exceeds the maximum number of tokens allowed (8000)."}""")]
    public async Task Providers_report_rejected_context_sizes_to_the_agent(string provider, string error)
    {
        // Arrange.
        var handler = new ModelHandler(HttpStatusCode.BadRequest, $$"""{"error":{{error}} }""");
        using var http = new HttpClient(handler);
        var client = CreateClient(provider, http);

        // Act.
        var send = () => client.GetResponseAsync(CreateToolRequest());

        // Assert.
        await send.Should().ThrowAsync<ContextWindowExceededException>();
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Unrelated_http_errors_are_not_retried(HttpStatusCode status)
    {
        // Arrange.
        var handler = new ModelHandler(status, """{"error":{"message":"Other failure"}}""");
        using var http = new HttpClient(handler);
        var agent = AiAssertionAgent.CreateBuilder(CreateClient("DeepSeek", http)).Build();

        // Act.
        var check = () => agent.VerifyThat("requirement");

        // Assert.
        await check.Should().ThrowAsync<HttpRequestException>().Where(exception => exception.StatusCode == status);
        handler.Requests.Should().ContainSingle();
    }

    [Theory]
    [InlineData("Anthropic", "count_tokens", true)]
    [InlineData("Gemini", "countTokens", false)]
    public async Task Server_counts_include_the_tool_schema(string provider, string path, bool estimate)
    {
        // Arrange.
        var handler = new ModelHandler(HttpStatusCode.OK, """{"totalTokens":128,"input_tokens":128}""");
        using var http = new HttpClient(handler);
        var client = CreateClient(provider, http);

        // Act.
        var count = await client.CountTokensAsync(CreateToolRequest());

        // Assert.
        count!.TotalTokens.Should().Be(128);
        count.IsEstimate.Should().Be(estimate);
        var request = handler.Requests.Should().ContainSingle().Which;
        request.Path.Should().EndWith(path);
        request.Body.ToJsonString().Should().Contain("read");
        request.Headers.Should().Contain("test-key");
    }

    [Fact]
    public async Task Shared_transports_keep_model_credentials_separate()
    {
        // Arrange.
        var handler = new ModelHandler(HttpStatusCode.OK, ChatText, ChatText);
        using var http = new HttpClient(handler);
        var first = CreateClient("OpenAi", http, "first-key");
        var second = CreateClient("OpenAi", http, "second-key");

        // Act.
        await Task.WhenAll(first.GetResponseAsync(CreateToolRequest()), second.GetResponseAsync(CreateToolRequest()));

        // Assert.
        handler.Requests
            .Select(item => item.Headers)
            .Should()
            .BeEquivalentTo(
                "Authorization: Bearer first-key",
                "Authorization: Bearer second-key");
    }

    [Fact]
    public async Task Anthropic_usage_includes_cached_and_new_input_tokens()
    {
        // Arrange.
        const string response = """
            {
              "model": "claude-test",
              "content": [{"type":"text","text":"ok"}],
              "usage": {
                "input_tokens": 10,
                "cache_creation_input_tokens": 20,
                "cache_read_input_tokens": 30,
                "output_tokens": 5
              }
            }
            """;

        using var http = new HttpClient(new ModelHandler(HttpStatusCode.OK, response));
        var client = CreateClient("Anthropic", http);
        var request = new AiModelRequest { Messages = [new() { Role = "user", Content = "hello" }] };

        // Act.
        var result = await client.GetResponseAsync(request);

        // Assert.
        result.Metadata!.Usage
            .Should()
            .BeEquivalentTo(new AiTokenUsage
            {
                PromptTokens = 60,
                CompletionTokens = 5,
                TotalTokens = 65,
                CachedTokens = 30
            });
    }

    private static string VerdictResponse(string response) =>
        response.Replace(JsonSerializer.Serialize("ok"), JsonSerializer.Serialize(RecordingClient.Verdict().Content));

    private static ModelHandler CreateConversation(string call, string verdict) =>
        new(HttpStatusCode.OK, call, verdict)
        {
            TokenCountResponse = """{"totalTokens":6000,"input_tokens":6000}"""
        };

    private static AiModelRequest CreateToolRequest() =>
        new()
        {
            Messages = [new AiChatMessage { Role = "user", Content = "request" }],
            Tools = [new AiToolDefinition { Name = "read", Description = "Read", ParametersJsonSchema = "{}" }]
        };

    private static IAiModelClient CreateClient(string provider, HttpClient http, string key = "test-key") =>
        provider switch
        {
            "OpenAi" => new OpenAiClient { Http = http, Model = "test", ApiKey = key, ContextWindowTokens = 8000 },
            "DeepSeek" => new DeepSeekClient { Http = http, Model = "test", ApiKey = key, ContextWindowTokens = 8000 },
            "Grok" => new GrokClient { Http = http, Model = "test", ApiKey = key, ContextWindowTokens = 8000 },
            "Gemini" => new GeminiClient { Http = http, Model = "test", ApiKey = key, ContextWindowTokens = 8000 },
            "Anthropic" => new AnthropicClient { Http = http, Model = "test", ApiKey = key, ContextWindowTokens = 8000 },
            "OpenRouter" => new OpenRouterClient { Http = http, Model = "test", ApiKey = key, ContextWindowTokens = 8000 },
            _ => throw new ArgumentOutOfRangeException(nameof(provider))
        };
}
