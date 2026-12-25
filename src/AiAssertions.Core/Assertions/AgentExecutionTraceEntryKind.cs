namespace AiAssertions.Core.Assertions;

internal enum AgentExecutionTraceEntryKind
{
    ModelExchange,
    ConversationCompactionModelExchange,
    ConversationCompaction,
    ToolExecution,
    ModelVerdictReceived
}
