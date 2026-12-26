using System.Collections.Concurrent;
using AiAssertions.Core.Abstractions;
using AiAssertions.Core.Models;

namespace AiAssertions.Tests;

internal sealed class RecordingClient(params AiModelResponse[] responses) : IAiModelClient
{
    private readonly ConcurrentQueue<AiModelResponse> _responses = new(responses);
    private readonly ConcurrentQueue<AiModelRequest> _requests = new();

    public int ContextWindowTokens { get; init; } = 128_000;

    public int? MaxInputTokens { get; init; }

    internal string? Summary { get; init; }

    internal Func<AiModelRequest, Task<AiModelResponse>>? Respond { get; init; }

    internal Func<AiModelRequest, AiRequestTokenCount?>? Count { get; init; }

    public AiModelRequestMetadata? RequestMetadata { get; init; } = new()
    {
        Provider = "Test",
        RequestedModel = "test-model",
        Temperature = 0.25
    };

    internal IReadOnlyList<AiModelRequest> Requests => _requests.ToArray();

    public Task<AiRequestTokenCount?> CountTokensAsync(
        AiModelRequest request,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Count?.Invoke(request));

    public Task<AiModelResponse> GetResponseAsync(
        AiModelRequest request,
        CancellationToken cancellationToken = default)
    {
        _requests.Enqueue(request);

        if (request.Tools.Count == 0 && Summary is not null)
            return Task.FromResult(new AiModelResponse { Content = Summary });

        if (Respond is not null)
            return Respond(request);

        if (!_responses.TryDequeue(out var response))
            throw new InvalidOperationException("Unexpected model request.");

        return Task.FromResult(response);
    }

    internal static AiModelResponse Verdict(bool passed = true, double confidence = 1) =>
        new()
        {
            Content = System.Text.Json.JsonSerializer.Serialize(new
            {
                passed,
                confidence,
                reason = "verified",
                is_conclusive = true,
                evidence = Array.Empty<object>(),
                missing_evidence = Array.Empty<object>()
            })
        };

    internal static AiModelResponse Call(string name, string id = "call-1") =>
        new()
        {
            ToolCalls = [new AiToolCall { Id = id, Name = name, ArgumentsJson = "{}" }]
        };
}
