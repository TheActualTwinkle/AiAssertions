using AiAssertions.Core.Abstractions;
using AiAssertions.Core.Assertions;
using AiAssertions.Core.Models;

namespace AiAssertions.Core.Agent;

internal sealed class ModelExchangeClient(IAiModelClient client, AgentExecutionTraceRecorder? recorder = null)
{
    internal async Task<AiModelResponse> GetResponseAsync(
        AiModelRequest request,
        AiRequestTokenCount inputCount,
        CancellationToken cancellationToken)
    {
        var estimatedInputTokens = inputCount.TotalTokens;
        var activity = recorder?.Begin() ?? default;
        var requestMetadata = recorder is null ? null : client.RequestMetadata;
        var isSummary = request.Tools.Count == 0;

        var kind = isSummary ?
            AgentExecutionTraceEntryKind.ConversationCompactionModelExchange :
            AgentExecutionTraceEntryKind.ModelExchange;

        var name = isSummary ? "conversation_checkpoint" : "tool_iteration";

        AiModelResponse response;

        try
        {
            response = await client
                .GetResponseAsync(request, cancellationToken)
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            recorder?.Complete(
                activity,
                kind,
                name,
                new { request, requestMetadata, estimatedInputTokens, error = exception.ToString() });

            throw;
        }

        recorder?.Complete(
            activity,
            kind,
            name,
            new { request, requestMetadata, estimatedInputTokens, response });

        return response;
    }
}
