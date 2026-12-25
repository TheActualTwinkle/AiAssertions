using AiAssertions.Core.Tools.Abstractions;
using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests;

public sealed class ToolStateTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancelling_one_waiter_keeps_the_shared_state_available(bool cancelFirst)
    {
        // Arrange.
        await using var context = new ToolExecutionContext(".");
        using var cancellation = new CancellationTokenSource();
        var creation = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;

        async ValueTask<string> CreateAsync(CancellationToken token)
        {
            Interlocked.Increment(ref attempts);

            return await creation.Task.WaitAsync(token);
        }

        var first = context.GetOrAddStateAsync("index", CreateAsync, cancelFirst ? cancellation.Token : default);
        var second = context.GetOrAddStateAsync("index", CreateAsync, cancelFirst ? default : cancellation.Token);

        // Act.
        cancellation.Cancel();
        var error = await Record.ExceptionAsync(() => (cancelFirst ? first : second).AsTask());
        creation.SetResult("ready");
        var remaining = await (cancelFirst ? second : first);
        var cached = await context.GetOrAddStateAsync("index", CreateAsync);

        // Assert.
        error.Should().BeAssignableTo<OperationCanceledException>();
        remaining.Should().Be("ready");
        cached.Should().Be("ready");
        attempts.Should().Be(1);
    }

    [Fact]
    public async Task Failed_initialization_can_be_retried()
    {
        // Arrange.
        await using var context = new ToolExecutionContext(".");

        var first = () => context
            .GetOrAddStateAsync<string>("index", _ => throw new InvalidOperationException())
            .AsTask();

        await first.Should().ThrowAsync<InvalidOperationException>();

        // Act.
        var state = await context.GetOrAddStateAsync("index", _ => ValueTask.FromResult("ready"));

        // Assert.
        state.Should().Be("ready");
    }

    [Fact]
    public async Task Resources_created_during_shutdown_are_disposed_once()
    {
        // Arrange.
        var context = new ToolExecutionContext(".");
        var resource = new DisposableToolState();
        var creation = new TaskCompletionSource<DisposableToolState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = context.GetOrAddStateAsync("index", _ => new ValueTask<DisposableToolState>(creation.Task));

        // Act.
        var disposal = context.DisposeAsync();
        creation.SetResult(resource);
        await pending;
        await disposal;
        await context.DisposeAsync();

        // Assert.
        resource.Disposals.Should().Be(1);
    }

    [Fact]
    public async Task Disposed_contexts_reject_new_state()
    {
        // Arrange.
        var context = new ToolExecutionContext(".");
        await context.DisposeAsync();

        // Act.
        var create = () => context.GetOrAddStateAsync("index", _ => ValueTask.FromResult("new")).AsTask();

        // Assert.
        await create.Should().ThrowAsync<ObjectDisposedException>();
    }
}
