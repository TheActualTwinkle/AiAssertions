namespace AiAssertions.Tests;

internal sealed class DisposableToolState : IAsyncDisposable
{
    internal int Disposals { get; private set; }

    public ValueTask DisposeAsync()
    {
        Disposals++;

        return ValueTask.CompletedTask;
    }
}
