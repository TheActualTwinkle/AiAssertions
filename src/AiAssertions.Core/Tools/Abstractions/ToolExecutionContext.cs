using System.Collections.Concurrent;
using AiAssertions.Core.Tools.Codebase;

namespace AiAssertions.Core.Tools.Abstractions;

/// <summary>
/// Provides contextual information for local tool execution.
/// </summary>
public sealed class ToolExecutionContext : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _toolResults = new(StringComparer.Ordinal);
    private readonly Dictionary<(Type Type, string Key), Task<object>> _states = [];
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Lock _gate = new();
    private Task? _disposal;

    /// <summary>
    /// Initializes a new instance of the <see cref="ToolExecutionContext"/> class.
    /// </summary>
    /// <param name="workingDirectory">The working directory used as the tool execution base.</param>
    /// <param name="codebaseRoot">The optional root used to build the shared file index.</param>
    public ToolExecutionContext(string workingDirectory, string? codebaseRoot = null)
        : this(workingDirectory, codebaseRoot, null)
    {
    }

    internal ToolExecutionContext(string workingDirectory, string? codebaseRoot, string? discoveredRoot)
    {
        WorkingDirectory = Path.GetFullPath(workingDirectory);
        CodebaseRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(codebaseRoot ?? WorkingDirectory));
        FileIndex = new CodebaseFileIndex(CodebaseRoot, discoveredRoot);
    }

    /// <summary>
    /// Gets the normalized working directory used by tools.
    /// </summary>
    public string WorkingDirectory { get; }

    /// <summary>
    /// Gets the normalized codebase root that tools must stay within.
    /// </summary>
    public string CodebaseRoot { get; }

    internal CodebaseFileIndex FileIndex { get; }

    /// <summary>
    /// Gets or creates state shared by tools for the lifetime of one assertion run.
    /// </summary>
    /// <typeparam name="T">The reference type of the shared state.</typeparam>
    /// <param name="key">A key unique within the state type.</param>
    /// <param name="factory">Creates shared state using the lifetime token of this context.</param>
    /// <param name="cancellationToken">Cancels only this caller's wait.</param>
    /// <returns>The shared state instance.</returns>
    public async ValueTask<T> GetOrAddStateAsync<T>(
        string key,
        Func<CancellationToken, ValueTask<T>> factory,
        CancellationToken cancellationToken = default)
        where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(factory);

        cancellationToken.ThrowIfCancellationRequested();

        var cacheKey = (typeof(T), key);
        Task<object> state;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposal is not null, this);

            if (!_states.TryGetValue(cacheKey, out state!))
            {
                state = CreateStateAsync(cacheKey, factory);
                _states.Add(cacheKey, state);
            }
        }

        return (T)await state.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<object> CreateStateAsync<T>(
        (Type Type, string Key) key,
        Func<CancellationToken, ValueTask<T>> factory)
        where T : class
    {
        // Publish the shared task before invoking user code outside the lock.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

        try
        {
            return await factory(_lifetime.Token).ConfigureAwait(false);
        }
        catch
        {
            lock (_gate)
                _states.Remove(key);

            throw;
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        lock (_gate)
            return new ValueTask(_disposal ??= DisposeStatesAsync(_states.Values.ToArray()));
    }

    private async Task DisposeStatesAsync(Task<object>[] states)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

        using var lifetime = _lifetime;

        var cancellation = lifetime.CancelAsync();
        var disposed = new ConcurrentDictionary<object, byte>(ReferenceEqualityComparer.Instance);
        var cleanup = states.Select(state => DisposeStateAsync(state, disposed));

        await Task.WhenAll(cleanup.Append(cancellation)).ConfigureAwait(false);
    }

    private static async Task DisposeStateAsync(
        Task<object> creation,
        ConcurrentDictionary<object, byte> disposed)
    {
        // Creation failures already belong to the tool that requested the state.
        await ((Task)creation).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        if (!creation.IsCompletedSuccessfully || !disposed.TryAdd(creation.Result, 0))
            return;

        var state = creation.Result;

        if (state is IAsyncDisposable asyncDisposable)
            await asyncDisposable.DisposeAsync().ConfigureAwait(false);
        else if (state is IDisposable disposable)
            disposable.Dispose();
    }

    internal async Task<ToolExecutionCacheResult> GetOrAddToolResultAsync(
        string key,
        Func<Task<string>> valueFactory,
        Func<string, bool>? shouldCache = null)
    {
        var candidate = new Lazy<Task<string>>(valueFactory, LazyThreadSafetyMode.ExecutionAndPublication);
        var cached = _toolResults.GetOrAdd(key, candidate);

        try
        {
            var content = await cached.Value.ConfigureAwait(false);
            var cacheable = shouldCache?.Invoke(content) ?? true;

            if (!cacheable)
                _toolResults.TryRemove(new KeyValuePair<string, Lazy<Task<string>>>(key, cached));

            return new ToolExecutionCacheResult(
                content,
                cacheable && !ReferenceEquals(candidate, cached));
        }
        catch
        {
            _toolResults.TryRemove(new KeyValuePair<string, Lazy<Task<string>>>(key, cached));
            throw;
        }
    }
}
