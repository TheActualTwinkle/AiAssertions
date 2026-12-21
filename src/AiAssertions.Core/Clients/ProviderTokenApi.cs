using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AiAssertions.Core.Models;

namespace AiAssertions.Core.Clients;

internal sealed class ProviderTokenApi(HttpClient httpClient)
{
    private readonly Lock _syncRoot = new();
    private Task<AiModelContextLimits?>? _discovery;

    internal async Task<AiModelContextLimits?> GetLimitsAsync(
        string path,
        Func<JsonObject, AiModelContextLimits?> readLimits,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Task<AiModelContextLimits?> discovery;
        lock (_syncRoot)
        {
            if (_discovery is null || DiscoveryFailed(_discovery))
                _discovery = DiscoverAsync(path, readLimits, cancellationToken);

            discovery = _discovery;
        }

        try
        {
            return await discovery.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The caller that started discovery canceled its own assertion.
            return null;
        }
    }

    private static bool DiscoveryFailed(Task<AiModelContextLimits?> discovery) =>
        discovery.IsCompleted && (!discovery.IsCompletedSuccessfully || discovery.Result is null);

    private async Task<AiModelContextLimits?> DiscoverAsync(
        string path,
        Func<JsonObject, AiModelContextLimits?> readLimits,
        CancellationToken cancellationToken)
    {
        var response = await TrySendAsync(path, null, cancellationToken).ConfigureAwait(false);
        var limits = response is null ? null : readLimits(response);

        return limits is { MaxInputTokens: > 0 } or { ContextWindowTokens: > 0 } ? limits : null;
    }

    internal async Task<AiRequestTokenCount?> CountAsync(
        string path,
        JsonObject body,
        string countProperty,
        bool isEstimate,
        CancellationToken cancellationToken)
    {
        var response = await TrySendAsync(path, body, cancellationToken).ConfigureAwait(false);
        if (response?[countProperty] is not JsonValue value || !value.TryGetValue<long>(out var count) || count < 0)
            return null;

        return new AiRequestTokenCount { TotalTokens = count, IsEstimate = isEstimate };
    }

    private async Task<JsonObject?> TrySendAsync(string path, JsonObject? body, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, path);
            if (body is not null)
                request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;

            var content = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            return await JsonNode.ParseAsync(content, cancellationToken: cancellationToken).ConfigureAwait(false) as JsonObject;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            return null;
        }
    }

    internal static JsonObject? FindModel(JsonObject response, string modelId)
    {
        if (response["data"] is not JsonArray models)
            return null;

        return models.OfType<JsonObject>().FirstOrDefault(model =>
            model["id"] is JsonValue id && id.TryGetValue<string>(out var name) && name == modelId);
    }

    internal static long? ReadLimit(JsonNode? value) =>
        value is JsonValue number && number.TryGetValue<long>(out var limit) && limit > 0 ? limit : null;
}
