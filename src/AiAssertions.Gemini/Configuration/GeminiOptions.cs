namespace AiAssertions.Gemini.Configuration;

/// <summary>
/// Configures the Gemini client.
/// </summary>
public sealed class GeminiOptions
{
    /// <summary>
    /// Gets the base endpoint for the Gemini API.
    /// </summary>
    public Uri Endpoint { get; init; } = new("https://generativelanguage.googleapis.com/v1beta/");

    /// <summary>
    /// Gets the provider model ID sent directly in text and tool-calling requests.
    /// </summary>
    public required string Model { get; init; }

    /// <summary>
    /// Gets the API key used for Gemini authentication.
    /// </summary>
    public required string ApiKey { get; init; }

    /// <summary>
    /// Gets the sampling temperature sent to the model.
    /// </summary>
    public double Temperature { get; init; }
}
