using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AiAssertions.Core.Abstractions;
using AiAssertions.Core.Models;

namespace AiAssertions.Core.Clients;

internal static class ProviderHttp
{
    internal static HttpClient Shared { get; } = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        UseCookies = false
    })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    internal static void Validate(string model, string apiKey, Uri endpoint, string path = "/")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        ArgumentNullException.ThrowIfNull(endpoint);

        if (!endpoint.IsAbsoluteUri || endpoint.Scheme is not ("https" or "http"))
            throw new ArgumentException("Expected an absolute HTTP or HTTPS endpoint.", nameof(endpoint));

        ArgumentException.ThrowIfNullOrWhiteSpace(path);
    }

    internal static async Task<JsonNode> SendAsync(
        HttpClient http,
        Uri uri,
        JsonObject body,
        Action<HttpRequestMessage> configureHeaders,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, uri);
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        configureHeaders(request);

        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var content = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        if (response.IsSuccessStatusCode)
            return JsonNode.Parse(content) ?? throw new InvalidOperationException("The model returned empty JSON.");

        var invalidInput = response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity
            or HttpStatusCode.RequestEntityTooLarge;

        if (invalidInput && IsContextOverflow(content))
            throw new ContextWindowExceededException("The model rejected the request because it exceeded the context window.");

        throw new HttpRequestException(
            $"Model endpoint returned {(int)response.StatusCode}: {content}",
            null,
            response.StatusCode);
    }

    private static bool IsContextOverflow(string content)
    {
        try
        {
            var root = JsonNode.Parse(content) as JsonObject;
            var error = root?["error"] as JsonObject ?? root;
            var code = error?["code"]?.ToString();
            var message = error?["message"]?.ToString() ?? root?["error"]?.ToString() ?? string.Empty;

            return code is "context_length_exceeded" or "context_window_exceeded" or "input_too_long" ||
                error?["type"]?.ToString() == "context_length_exceeded" ||
                message.Contains("maximum prompt length", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("maximum context length", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("context window exceeded", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("exceeds the context window", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("prompt is too long", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("prompt length exceeds", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("exceeds the maximum number of tokens allowed", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static async Task<AiRequestTokenCount?> CountAsync(
        HttpClient http,
        Uri uri,
        JsonObject body,
        Action<HttpRequestMessage> configureHeaders,
        string countProperty,
        bool isEstimate,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await SendAsync(http, uri, body, configureHeaders, cancellationToken).ConfigureAwait(false);

            if (result is JsonObject json && json[countProperty] is JsonValue value &&
                value.TryGetValue<long>(out var count) && count >= 0)
                return new AiRequestTokenCount { TotalTokens = count, IsEstimate = isEstimate };
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
            exception is HttpRequestException or JsonException or IOException or OperationCanceledException)
        {
            // Counting is optional. Generation errors propagate separately.
        }

        return null;
    }
}
