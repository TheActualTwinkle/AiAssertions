using System.Collections.Concurrent;
using AiAssertions.Core.Tools.Codebase;

namespace AiAssertions.Core.Tools.Abstractions;

/// <summary>
/// Provides contextual information for local tool execution.
/// </summary>
public sealed class ToolExecutionContext : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _toolResults = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<object>>> _states = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="ToolExecutionContext"/> class.
    /// </summary>
    /// <param name="workingDirectory">The working directory used as the tool execution base.</param>
    /// <param name="codebaseRoot">The optional root used to build the shared file index.</param>
    public ToolExecutionContext(string workingDirectory, string? codebaseRoot = null)
    {
        WorkingDirectory = Path.GetFullPath(workingDirectory);
        CodebaseRoot = Path.GetFullPath(codebaseRoot ?? WorkingDirectory);
        FileIndex = new CodebaseFileIndex(CodebaseRoot);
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
    /// <param name="factory">Creates the state when it is first requested.</param>
    /// <param name="cancellationToken">A token used to cancel state creation.</param>
    /// <returns>The shared state instance.</returns>
    public async ValueTask<T> GetOrAddStateAsync<T>(
        string key,
        Func<CancellationToken, ValueTask<T>> factory,
        CancellationToken cancellationToken = default)
        where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(factory);

        var cacheKey = $"{typeof(T).AssemblyQualifiedName}:{key}";
        var candidate = new Lazy<Task<object>>(
            async () => await factory(cancellationToken).ConfigureAwait(false),
            LazyThreadSafetyMode.ExecutionAndPublication);
        var cached = _states.GetOrAdd(cacheKey, candidate);

        try
        {
            return (T)await cached.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _states.TryRemove(new KeyValuePair<string, Lazy<Task<object>>>(cacheKey, cached));
            throw;
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        var states = _states.Values
            .Where(state => state.IsValueCreated && state.Value.IsCompletedSuccessfully)
            .Select(state => state.Value.Result)
            .Distinct(ReferenceEqualityComparer.Instance)
            .ToArray();

        foreach (var state in states)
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
