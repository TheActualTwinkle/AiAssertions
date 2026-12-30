namespace AiAssertions.Core.Agent;

internal static class DefaultSystemPrompt
{
    internal static readonly string Text = SystemPromptParts.Join(
        SystemPromptParts.CommonInstructions,
        SystemPromptParts.FullInstructions,
        SystemPromptParts.ResponseInstructions,
        SystemPromptParts.FullEvidenceInstructions,
        SystemPromptParts.ResponseFormat);
}
