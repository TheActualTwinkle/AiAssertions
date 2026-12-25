using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace AiAssertions.Tests;

internal sealed class ModelHandler(HttpStatusCode status, params string[] responses) : HttpMessageHandler
{
    private readonly Queue<string> _responses = new(responses);

    internal string? TokenCountResponse { get; init; }

    internal List<SentRequest> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var json = await request.Content!.ReadAsStringAsync(cancellationToken);

        var sent = new SentRequest(
            request.Method,
            request.RequestUri!.AbsolutePath,
            request.Headers.ToString().Trim(),
            JsonNode.Parse(json)!.AsObject());

        lock (Requests)
        {
            Requests.Add(sent);

            var counting = sent.Path.EndsWith("countTokens", StringComparison.Ordinal) ||
                sent.Path.EndsWith("count_tokens", StringComparison.Ordinal);

            var response = counting && TokenCountResponse is not null ? TokenCountResponse : _responses.Dequeue();

            return new HttpResponseMessage(status)
            {
                Content = new StringContent(response, Encoding.UTF8, "application/json")
            };
        }
    }
}
