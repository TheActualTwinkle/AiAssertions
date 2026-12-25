using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;

namespace AiAssertions.Roslyn;

internal sealed class RoslynWorkspaceHealth
{
    private const int MaximumDiagnostics = 20;
    private readonly ConcurrentQueue<string> _diagnostics = new();
    private int _diagnosticCount;
    private int _failureCount;

    internal IReadOnlyList<string> Diagnostics => _diagnostics.ToArray();

    internal int FailureCount => Volatile.Read(ref _failureCount);

    internal void Report(WorkspaceDiagnostic diagnostic)
    {
        if (diagnostic.Kind == WorkspaceDiagnosticKind.Failure)
            Interlocked.Increment(ref _failureCount);

        Add(diagnostic.Message);
    }

    internal void Add(string message)
    {
        if (Interlocked.Increment(ref _diagnosticCount) <= MaximumDiagnostics)
            _diagnostics.Enqueue(message);
    }
}
