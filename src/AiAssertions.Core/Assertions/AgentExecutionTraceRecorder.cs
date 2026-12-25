using System.Diagnostics;
using System.Text.Json;

namespace AiAssertions.Core.Assertions;

internal sealed class AgentExecutionTraceRecorder
{
    private readonly List<AgentExecutionTraceEntry> _entries = [];
    private readonly object _syncRoot = new();
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
    private int _sequence;

    internal AgentExecutionTraceRecorder() =>
        StartedAtUtc = DateTimeOffset.UtcNow;

    internal DateTimeOffset StartedAtUtc { get; }

    internal AgentExecutionTraceActivity Begin() =>
        new(
            Interlocked.Increment(ref _sequence),
            DateTimeOffset.UtcNow,
            Stopwatch.GetTimestamp());

    internal void Complete(
        AgentExecutionTraceActivity activity,
        AgentExecutionTraceEntryKind kind,
        string name,
        object payload)
    {
        var entry = new AgentExecutionTraceEntry
        {
            Sequence = activity.Sequence,
            StartedAtUtc = activity.StartedAtUtc,
            Duration = Stopwatch.GetElapsedTime(activity.StartedTimestamp),
            Kind = kind,
            Name = name,
            PayloadJson = JsonSerializer.Serialize(payload, AssertionJson.Options)
        };

        lock (_syncRoot)
            _entries.Add(entry);
    }

    internal void Record(AgentExecutionTraceEntryKind kind, string name, object payload)
    {
        var activity = Begin();
        Complete(activity, kind, name, payload);
    }

    internal AgentExecutionTrace Snapshot()
    {
        _stopwatch.Stop();
        var completedAtUtc = DateTimeOffset.UtcNow;
        AgentExecutionTraceEntry[] entries;

        lock (_syncRoot)
            entries = _entries
                .OrderBy(entry => entry.Sequence)
                .Select((entry, index) => entry with { Sequence = index + 1 })
                .ToArray();

        return new AgentExecutionTrace
        {
            StartedAtUtc = StartedAtUtc,
            CompletedAtUtc = completedAtUtc,
            Duration = _stopwatch.Elapsed,
            Entries = entries
        };
    }
}
