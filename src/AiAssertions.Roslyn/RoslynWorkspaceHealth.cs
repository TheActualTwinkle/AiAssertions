using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;

namespace AiAssertions.Roslyn;

internal sealed class RoslynWorkspaceHealth
{
    private const int MaximumDiagnostics = 20;
    private const string ScopeDiagnostic = "Some projects or source files were excluded because they are outside the codebase root.";
    private readonly ConcurrentQueue<string> _diagnostics = new();
    private int _diagnosticCount;
    private int _failureCount;

    internal bool IsScopeRestricted { get; private set; }

    internal IReadOnlyList<string> Diagnostics => IsScopeRestricted ?
        [ScopeDiagnostic, .. _diagnostics.Take(MaximumDiagnostics - 1)] :
        _diagnostics.ToArray();

    internal int FailureCount => Volatile.Read(ref _failureCount);

    internal bool ResultsComplete => FailureCount == 0 && !IsScopeRestricted;

    internal string Status => FailureCount switch
    {
        > 0 => "degraded",
        _ when IsScopeRestricted => "scope_restricted",
        _ => "healthy"
    };

    internal void RestrictScope() =>
        IsScopeRestricted = true;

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
