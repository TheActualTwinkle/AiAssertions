using AiAssertions.Core.Abstractions;
using AiAssertions.Core.Models;

namespace AiAssertions.Tests;

internal sealed class HangingClient : IAiModelClient
{
    public int ContextWindowTokens { get; init; } = 128_000;

    public int? MaxInputTokens { get; init; }

    public AiModelRequestMetadata? RequestMetadata { get; init; } = new()
    {
        Provider = "Test",
        RequestedModel = "hanging-model",
        Temperature = 0.5
    };

    public Task<AiModelResponse> GetResponseAsync(
        AiModelRequest request,
        CancellationToken cancellationToken = default) =>
        new TaskCompletionSource<AiModelResponse>(TaskCreationOptions.RunContinuationsAsynchronously).Task;
}
