using System.Text.Json;
using AiAssertions.Core.Abstractions;
using AiAssertions.Core.Agent;
using AiAssertions.Core.Assertions;
using AiAssertions.Core.Clients;
using AiAssertions.Core.Models;
using AiAssertions.Core.Tools.Abstractions;
using AiAssertions.Core.Tools.Codebase;

namespace AiAssertions;

/// <summary>
/// Runs independent checks using a fixed configuration.
/// </summary>
public sealed class AiAssertionAgent
{
    private static readonly JsonSerializerOptions ExecutionTraceJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IAiModelClient _client;
    private readonly CodebaseAssertionOptions _options;
    private readonly IReadOnlyList<IAiTool> _tools;

    internal AiAssertionAgent(IAiModelClient client, CodebaseAssertionOptions options, IReadOnlyList<IAiTool> tools)
    {
        _client = client;
        _options = options;
        _tools = tools;
    }

    /// <summary>
    /// Starts configuring an agent for the supplied model.
    /// </summary>
    public static AiAssertionAgentBuilder CreateBuilder(IAiModelClient client) =>
        new(client ?? throw new ArgumentNullException(nameof(client)));

    /// <summary>
    /// Checks a natural-language requirement against the current codebase.
    /// </summary>
    public Task<AiAssertionResult> VerifyThat(string requirement, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requirement);

        return ExecuteAsync(requirement, _options.Timeout, cancellationToken);
    }

    /// <summary>
    /// Reads a .txt or .md requirement relative to the working directory or at an absolute path.
    /// </summary>
    public Task<AiAssertionResult> VerifyAgainstFile(string path, CancellationToken cancellationToken = default) =>
        VerifyFromSourceAsync(path, ReadRequirementFileAsync, cancellationToken);

    /// <summary>
    /// Downloads a requirement from an absolute HTTP or HTTPS URL within the check timeout.
    /// </summary>
    public Task<AiAssertionResult> VerifyAgainstUrl(string url, CancellationToken cancellationToken = default) =>
        VerifyFromSourceAsync(url, ReadRequirementUrlAsync, cancellationToken);

    private async Task<AiAssertionResult> VerifyFromSourceAsync(
        string source,
        Func<string, CancellationToken, Task<string>> read,
        CancellationToken cancellationToken)
    {
        var startedAtUtc = DateTimeOffset.UtcNow;
        var startedTimestamp = TimeProvider.System.GetTimestamp();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        timeoutCts.CancelAfter(_options.Timeout);

        string requirement;

        try
        {
            requirement = await read(source, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (
            !cancellationToken.IsCancellationRequested &&
            timeoutCts.IsCancellationRequested)
        {
            return CreateTimeoutResult(_options.Timeout, startedAtUtc);
        }

        var remainingTimeout = _options.Timeout - TimeProvider.System.GetElapsedTime(startedTimestamp);

        if (remainingTimeout <= TimeSpan.Zero)
            return CreateTimeoutResult(_options.Timeout, startedAtUtc);

        return await ExecuteAsync(requirement, remainingTimeout, cancellationToken).ConfigureAwait(false);
    }

    private async Task<AiAssertionResult> ExecuteAsync(
        string requirement,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var tools = DefaultCodebaseTools.Create().Concat(_tools);
        var engine = new CodebaseAssertionEngine(_client, tools, _options with { Timeout = timeout });
        var result = await engine.EvaluateAsync(requirement, cancellationToken).ConfigureAwait(false);

        return ToResult(result);
    }

    private AiAssertionResult ToResult(AgentResult result)
    {
        var verdict = ToVerdict(result);
        var reason = result.Reason;

        if (verdict == AiAssertionVerdict.NotDetermined && result.IsConclusive)
            reason = $"Model confidence {result.Confidence:0.00} is below the configured minimum. {reason}";

        return new AiAssertionResult
        {
            Verdict = verdict,
            Confidence = result.Confidence,
            Reason = reason,
            Evidence = result.Evidence
                .Select(evidence => new AiAssertionEvidence
                {
                    File = evidence.File,
                    StartLine = evidence.StartLine,
                    EndLine = evidence.EndLine,
                    Description = evidence.Description
                })
                .ToArray(),
            MissingEvidence = result.MissingEvidence
                .Select(evidence => new AiAssertionMissingEvidence
                {
                    Description = evidence.Description,
                    ExpectedLocation = evidence.ExpectedLocation
                })
                .ToArray(),
            ExecutionTrace = result.ExecutionTrace is null ?
                null :
                ToExecutionTrace(result.ExecutionTrace, result, verdict, reason)
        };
    }

    private AiAssertionResult CreateTimeoutResult(TimeSpan timeout, DateTimeOffset startedAtUtc)
    {
        var completedAtUtc = DateTimeOffset.UtcNow;

        var result = new AgentResult
        {
            Passed = false,
            Confidence = 0,
            Reason = $"Timed out after {timeout}.",
            Evidence = [],
            MissingEvidence = [],
            IsConclusive = false,
            ExecutionTrace = _options.ExecutionTraceEnabled ?
                new AgentExecutionTrace
                {
                    StartedAtUtc = startedAtUtc,
                    CompletedAtUtc = completedAtUtc,
                    Duration = completedAtUtc - startedAtUtc,
                    Entries = []
                } :
                null
        };

        return ToResult(result);
    }

    private static async Task<string> ReadRequirementFileAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var extension = Path.GetExtension(path);

        if (!extension.Equals(".txt", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".md", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Requirement file must have .txt or .md extension.", nameof(path));

        var fullPath = Path.GetFullPath(path);

        if (!File.Exists(fullPath))
            throw new FileNotFoundException("Requirement file was not found.", fullPath);

        var requirement = await File.ReadAllTextAsync(fullPath, cancellationToken).ConfigureAwait(false);

        ArgumentException.ThrowIfNullOrWhiteSpace(requirement, nameof(path));

        return requirement;
    }

    private static async Task<string> ReadRequirementUrlAsync(string url, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (!uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Requirement URL must be an absolute HTTP or HTTPS URL.", nameof(url));

        using var response = await ProviderHttp.Shared
            .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        response.EnsureSuccessStatusCode();

        var requirement = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        ArgumentException.ThrowIfNullOrWhiteSpace(requirement, nameof(url));

        return requirement;
    }

    private AiAssertionVerdict ToVerdict(AgentResult result)
    {
        if (!result.IsConclusive)
            return AiAssertionVerdict.NotDetermined;

        if (result.Passed)
            return result.Confidence >= _options.MinimumPassedConfidence ?
                AiAssertionVerdict.Passed :
                AiAssertionVerdict.NotDetermined;

        return result.Confidence >= _options.MinimumFailedConfidence ?
            AiAssertionVerdict.Failed :
            AiAssertionVerdict.NotDetermined;
    }

    private static AiAssertionExecutionTraceEntry ToExecutionTraceEntry(AgentExecutionTraceEntry entry)
    {
        using var document = JsonDocument.Parse(entry.PayloadJson);
        var payload = document.RootElement;

        return entry.Kind switch
        {
            AgentExecutionTraceEntryKind.ModelExchange => CreateModelExchangeTraceEntry(entry, payload),
            AgentExecutionTraceEntryKind.ConversationCompactionModelExchange =>
                CreateCompactionModelExchangeTraceEntry(entry, payload),
            AgentExecutionTraceEntryKind.ConversationCompaction =>
                CreateConversationCompactionTraceEntry(entry, payload),
            AgentExecutionTraceEntryKind.ToolExecution => CreateToolExecutionTraceEntry(entry, payload),
            AgentExecutionTraceEntryKind.ModelVerdictReceived =>
                CreateModelVerdictReceivedTraceEntry(entry, payload),
            _ => throw new ArgumentOutOfRangeException(nameof(entry), entry.Kind, "Unknown execution trace entry kind.")
        };
    }

    private AiAssertionExecutionTrace ToExecutionTrace(
        AgentExecutionTrace trace,
        AgentResult result,
        AiAssertionVerdict verdict,
        string reason)
    {
        var entries = trace.Entries.Select(ToExecutionTraceEntry).ToList();
        var completedAtUtc = DateTimeOffset.UtcNow;

        var modelVerdictReceived = trace.Entries.Any(
            entry => entry.Kind == AgentExecutionTraceEntryKind.ModelVerdictReceived);

        double? appliedConfidenceThreshold = modelVerdictReceived && result.IsConclusive ?
            result.Passed ? _options.MinimumPassedConfidence : _options.MinimumFailedConfidence :
            null;

        var decision = GetFinalVerdictDecision(modelVerdictReceived, result.IsConclusive, verdict);

        entries.Add(new AiAssertionFinalVerdictTraceEntry
        {
            Sequence = entries.Count + 1,
            StartedAtUtc = completedAtUtc,
            Duration = TimeSpan.Zero,
            Verdict = verdict,
            Confidence = result.Confidence,
            ModelVerdictReceived = modelVerdictReceived,
            ModelPassed = modelVerdictReceived ? result.Passed : null,
            ModelIsConclusive = modelVerdictReceived ? result.IsConclusive : null,
            AppliedConfidenceThreshold = appliedConfidenceThreshold,
            Decision = decision,
            Reason = reason
        });

        return new AiAssertionExecutionTrace
        {
            StartedAtUtc = trace.StartedAtUtc,
            CompletedAtUtc = completedAtUtc,
            Duration = completedAtUtc - trace.StartedAtUtc,
            Entries = entries
        };
    }

    private static AiAssertionFinalVerdictDecision GetFinalVerdictDecision(
        bool modelVerdictReceived,
        bool modelIsConclusive,
        AiAssertionVerdict verdict)
    {
        if (!modelVerdictReceived)
            return AiAssertionFinalVerdictDecision.NoModelVerdict;

        if (!modelIsConclusive)
            return AiAssertionFinalVerdictDecision.ModelInconclusive;

        return verdict == AiAssertionVerdict.NotDetermined ?
            AiAssertionFinalVerdictDecision.BelowConfidenceThreshold :
            AiAssertionFinalVerdictDecision.Accepted;
    }

    private static AiAssertionModelExchangeTraceEntry CreateModelExchangeTraceEntry(
        AgentExecutionTraceEntry entry,
        JsonElement payload) =>
        new()
        {
            Sequence = entry.Sequence,
            StartedAtUtc = entry.StartedAtUtc,
            Duration = entry.Duration,
            EstimatedInputTokens = payload.GetProperty("estimatedInputTokens").GetInt64(),
            Request = DeserializeRequiredTraceProperty<AiModelRequest>(payload, "request"),
            RequestMetadata = DeserializeOptionalTraceProperty<AiModelRequestMetadata>(payload, "requestMetadata"),
            Response = DeserializeOptionalTraceProperty<AiModelResponse>(payload, "response"),
            Error = GetOptionalTraceString(payload, "error")
        };

    private static AiAssertionCompactionModelExchangeTraceEntry CreateCompactionModelExchangeTraceEntry(
        AgentExecutionTraceEntry entry,
        JsonElement payload) =>
        new()
        {
            Sequence = entry.Sequence,
            StartedAtUtc = entry.StartedAtUtc,
            Duration = entry.Duration,
            EstimatedInputTokens = payload.GetProperty("estimatedInputTokens").GetInt64(),
            Request = DeserializeRequiredTraceProperty<AiModelRequest>(payload, "request"),
            RequestMetadata = DeserializeOptionalTraceProperty<AiModelRequestMetadata>(payload, "requestMetadata"),
            Response = DeserializeOptionalTraceProperty<AiModelResponse>(payload, "response"),
            Error = GetOptionalTraceString(payload, "error")
        };

    private static AiAssertionConversationCompactionTraceEntry CreateConversationCompactionTraceEntry(
        AgentExecutionTraceEntry entry,
        JsonElement payload) =>
        new()
        {
            Sequence = entry.Sequence,
            StartedAtUtc = entry.StartedAtUtc,
            Duration = entry.Duration,
            Iteration = payload.GetProperty("iteration").GetInt32(),
            Revision = payload.GetProperty("revision").GetInt32(),
            CompactedThroughMessageIndex = payload.GetProperty("compacted_through_message_index").GetInt32(),
            RemovedMessageCount = payload.GetProperty("removed_message_count").GetInt32(),
            SemanticSummary = GetRequiredTraceString(payload, "semantic_summary")
        };

    private static AiAssertionToolExecutionTraceEntry CreateToolExecutionTraceEntry(
        AgentExecutionTraceEntry entry,
        JsonElement payload) =>
        new()
        {
            Sequence = entry.Sequence,
            StartedAtUtc = entry.StartedAtUtc,
            Duration = entry.Duration,
            ToolCallId = GetRequiredTraceString(payload, "tool_call_id"),
            ToolName = entry.Name,
            Arguments = payload.GetProperty("arguments").Clone(),
            Result = GetOptionalTraceElement(payload, "result"),
            CacheHit = payload.TryGetProperty("cache_hit", out var cacheHit) && cacheHit.GetBoolean(),
            Error = GetOptionalTraceString(payload, "error")
        };

    private static AiAssertionModelVerdictReceivedTraceEntry CreateModelVerdictReceivedTraceEntry(
        AgentExecutionTraceEntry entry,
        JsonElement payload) =>
        new()
        {
            Sequence = entry.Sequence,
            StartedAtUtc = entry.StartedAtUtc,
            Duration = entry.Duration,
            Passed = payload.GetProperty("passed").GetBoolean(),
            Confidence = payload.GetProperty("confidence").GetDouble(),
            IsConclusive = payload.GetProperty("isConclusive").GetBoolean(),
            Reason = GetRequiredTraceString(payload, "reason"),
            ParsingError = GetOptionalTraceString(payload, "parsingError")
        };

    private static T DeserializeRequiredTraceProperty<T>(JsonElement payload, string propertyName)
        where T : class =>
        payload.GetProperty(propertyName).Deserialize<T>(ExecutionTraceJsonOptions)
        ?? throw new JsonException($"Execution trace property '{propertyName}' was null.");

    private static T? DeserializeOptionalTraceProperty<T>(JsonElement payload, string propertyName)
        where T : class =>
        payload.TryGetProperty(propertyName, out var value) && value.ValueKind != JsonValueKind.Null ?
            value.Deserialize<T>(ExecutionTraceJsonOptions) :
            null;

    private static JsonElement? GetOptionalTraceElement(JsonElement payload, string propertyName) =>
        payload.TryGetProperty(propertyName, out var value) && value.ValueKind != JsonValueKind.Null ?
            value.Clone() :
            null;

    private static string GetRequiredTraceString(JsonElement payload, string propertyName) =>
        payload.GetProperty(propertyName).GetString()
        ?? throw new JsonException($"Execution trace property '{propertyName}' was null.");

    private static string? GetOptionalTraceString(JsonElement payload, string propertyName) =>
        payload.TryGetProperty(propertyName, out var value) && value.ValueKind != JsonValueKind.Null ?
            value.GetString() :
            null;
}
