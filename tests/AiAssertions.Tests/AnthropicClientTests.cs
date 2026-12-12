using System.Net;
using System.Text;
using System.Text.Json;
using AiAssertions.Anthropic.Clients;
using AiAssertions.Anthropic.Configuration;
using AiAssertions.Core.Models;
using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests;

public sealed class AnthropicClientTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Requests_ShouldSendCustomModelIdAndIncludeCachedTokensInTotals(bool useTools)
    {
        const string responseJson = """
                                    {
                                      "model": "claude-test",
                                      "stop_reason": "end_turn",
                                      "content": [{"type":"text","text":"ok"}],
                                      "usage": {
                                        "input_tokens": 10,
                                        "cache_creation_input_tokens": 20,
                                        "cache_read_input_tokens": 30,
                                        "output_tokens": 5
                                      }
                                    }
                                    """;
        
        var handler = new StaticResponseHandler(responseJson);
        using var httpClient = new HttpClient(handler);

        httpClient.BaseAddress = new Uri("https://example.test/");

        var client = new AnthropicClient(httpClient, new AnthropicOptions
        {
            ApiKey = "test-key",
            Model = "custom-claude-model",
            Temperature = 0.25
        });

        AiChatMessage[] messages = [new() { Role = "user", Content = "hello" }];
        var metadata = useTools
            ? (await client.GetToolResponseAsync(new AiToolRequest { Messages = messages, Tools = [] })).Metadata
            : (await client.GetResponseAsync(new AiTextRequest { Messages = messages })).Metadata;

        using var body = JsonDocument.Parse(handler.RequestBody!);
        body.RootElement.GetProperty("model").GetString().Should().Be("custom-claude-model");
        metadata.Should().NotBeNull();
        metadata.RequestedModel.Should().Be("custom-claude-model");
        metadata.Usage.Should().BeEquivalentTo(new AiTokenUsage
        {
            PromptTokens = 60,
            CompletionTokens = 5,
            TotalTokens = 65,
            CachedTokens = 30
        });
    }

    private sealed class StaticResponseHandler(string responseJson) : HttpMessageHandler
    {
        internal string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            };
        }
    }
}
