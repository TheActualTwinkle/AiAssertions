namespace AiAssertions.Core.Abstractions;

/// <summary>
/// Signals that the model rejected a request because its context window was exceeded.
/// </summary>
public sealed class ContextWindowExceededException(string message, Exception? innerException = null)
    : Exception(message, innerException);
