using AiAssertions.Core.Models;

namespace AiAssertions.OpenAi.Clients;

internal static class OpenAiModelLimits
{
    // https://developers.openai.com/api/docs/models
    internal static AiModelContextLimits? Get(string model) => model switch
    {
        "gpt-4o-2024-05-13" => Limits(128_000, 4_096),

        "gpt-4o" or "gpt-4o-2024-08-06" or "gpt-4o-2024-11-20" or
        "gpt-4o-mini" or "gpt-4o-mini-2024-07-18" => Limits(128_000, 16_384),

        "gpt-4.1" or "gpt-4.1-2025-04-14" or
        "gpt-4.1-mini" or "gpt-4.1-mini-2025-04-14" or
        "gpt-4.1-nano" or "gpt-4.1-nano-2025-04-14" => Limits(1_047_576, 32_768),

        "gpt-5" or "gpt-5-2025-08-07" or
        "gpt-5-mini" or "gpt-5-mini-2025-08-07" or
        "gpt-5-nano" or "gpt-5-nano-2025-08-07" or
        "gpt-5.1" or "gpt-5.1-2025-11-13" or
        "gpt-5.2" or "gpt-5.2-2025-12-11" or
        "gpt-5.4-mini" or "gpt-5.4-mini-2026-03-17" or
        "gpt-5.4-nano" or "gpt-5.4-nano-2026-03-17" => Limits(400_000, 128_000),

        "gpt-5.4" or "gpt-5.4-2026-03-05" or
        "gpt-5.5" or "gpt-5.5-2026-04-23" => Limits(1_050_000, 128_000),

        _ => null
    };

    private static AiModelContextLimits Limits(long window, long output) => new()
    {
        ContextWindowTokens = window,
        MaxOutputTokens = output
    };
}
