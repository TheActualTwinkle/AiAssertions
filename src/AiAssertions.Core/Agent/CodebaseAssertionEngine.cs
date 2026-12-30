using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AiAssertions.Core.Abstractions;
using AiAssertions.Core.Assertions;
using AiAssertions.Core.Models;
using AiAssertions.Core.Tools.Abstractions;
using AiAssertions.Core.Tools.Codebase;

namespace AiAssertions.Core.Agent;

internal sealed class CodebaseAssertionEngine
{
    private readonly IAiModelClient _client;
    private readonly CodebaseAssertionOptions _options;
    private readonly IReadOnlyDictionary<string, IAiTool> _toolsByName;
    private readonly IReadOnlyList<AiToolDefinition> _toolDefinitions;

    internal CodebaseAssertionEngine(
        IAiModelClient client,
        IEnumerable<IAiTool>? tools = null,
        CodebaseAssertionOptions? options = null)
    {
        _client = client;
        var availableTools = (tools ?? DefaultCodebaseTools.Create()).ToArray();
        _toolsByName = availableTools.ToDictionary(tool => tool.Name, StringComparer.Ordinal);

        _toolDefinitions = availableTools
            .Select(tool => new AiToolDefinition
            {
                Name = tool.Name,
                Description = tool.Description,
                ParametersJsonSchema = tool.ParametersJsonSchema
            })
            .ToArray();

        _options = options ?? new CodebaseAssertionOptions();
    }

    internal async Task<AgentResult> EvaluateAsync(string requirement, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requirement);

        var traceRecorder = _options.ExecutionTraceEnabled ?
            new AgentExecutionTraceRecorder() :
            null;

        var client = new ModelExchangeClient(_client, traceRecorder);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        if (_options.Timeout > TimeSpan.Zero)
            timeoutCts.CancelAfter(_options.Timeout);

        AgentResult result;

        try
        {
            result = await EvaluateCoreAsync(
                requirement,
                client,
                traceRecorder,
                timeoutCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (
            !cancellationToken.IsCancellationRequested &&
            _options.Timeout > TimeSpan.Zero &&
            timeoutCts.IsCancellationRequested)
        {
            result = new AgentResult
            {
                Passed = false,
                Confidence = 0,
                Reason = $"Timed out after {_options.Timeout}.",
                Evidence = [],
                MissingEvidence = [],
                IsConclusive = false
            };
        }

        if (traceRecorder is null)
            return result;

        return result with { ExecutionTrace = traceRecorder.Snapshot() };
    }

    private async Task<AgentResult> EvaluateCoreAsync(
        string requirement,
        ModelExchangeClient client,
        AgentExecutionTraceRecorder? traceRecorder,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_options.PrecomputedResult is { } result)
            return result;

        var workingDirectory = _options.WorkingDirectory ?? Directory.GetCurrentDirectory();
        var (root, discoveredRoot) = _options.ResolvedRoot ??
            PathSafety.ResolveCodebaseRoot(workingDirectory, _options.CodebaseRoot);

        var context = new ToolExecutionContext(workingDirectory, root, discoveredRoot);

        try
        {
            return await RunCheckAsync(requirement, client, traceRecorder, context, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            // Cleanup continues even if a tool factory ignores the assertion deadline.
            await context.DisposeAsync().AsTask().WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<AgentResult> RunCheckAsync(
        string requirement,
        ModelExchangeClient client,
        AgentExecutionTraceRecorder? traceRecorder,
        ToolExecutionContext context,
        CancellationToken cancellationToken)
    {
        var userMessage = await BuildUserMessageAsync(requirement, context.CodebaseRoot, cancellationToken)
            .ConfigureAwait(false);

        var messages = new List<AiChatMessage>
        {
            new()
            {
                Role = "system",
                Content = BuildSystemPrompt()
            },
            new()
            {
                Role = "user",
                Content = userMessage
            }
        };

        var conversationCheckpoint = new CodebaseConversationCheckpoint();
        var variants = _options.ContextVariants;
        var contextBudget = new CodebaseContextBudget(_client, _toolDefinitions, variants.Count > 0);
        AssertionContextSelection? selection = null;

        if (variants.Count > 0)
        {
            selection = new AssertionContextSelection(variants, userMessage);
            var error = await selection.PrepareAsync(messages, contextBudget, cancellationToken).ConfigureAwait(false);

            if (error is not null)
                return new AgentResult { IsConclusive = false, Reason = error };
        }

        for (var step = 0; step < _options.MaxIterations; step++)
        {
            var (response, failure) = await RunIterationAsync(
                client,
                messages,
                conversationCheckpoint,
                contextBudget,
                selection,
                traceRecorder,
                step + 1,
                cancellationToken)
                .ConfigureAwait(false);

            if (response is null)
                return new AgentResult { IsConclusive = false, Reason = failure! };

            if (response.ToolCalls.Count == 0)
            {
                if (string.IsNullOrWhiteSpace(response.Content))
                    return new AgentResult
                    {
                        Passed = false,
                        Confidence = 0,
                        Reason = "The model returned neither a verdict nor a tool call.",
                        Evidence = [],
                        MissingEvidence = [],
                        IsConclusive = false
                    };

                var result = AssertionJson.ParseVerdict(response.Content);

                traceRecorder?.Record(
                    AgentExecutionTraceEntryKind.ModelVerdictReceived,
                    "model_verdict",
                    new
                    {
                        result.Passed,
                        result.Confidence,
                        result.IsConclusive,
                        result.Reason,
                        result.ParsingError
                    });

                return result;
            }

            messages.Add(new AiChatMessage
            {
                Role = "assistant",
                Content = response.Content ?? string.Empty,
                ToolCalls = response.ToolCalls,
                Continuation = response.Continuation
            });

            var executions = response.ToolCalls.Select((call, index) =>
                ExecuteToolCallAsync(call, index, context, traceRecorder, cancellationToken));

            var toolMessages = await Task.WhenAll(executions).ConfigureAwait(false);

            messages.AddRange(toolMessages);
        }

        var recentMessages = new StringBuilder();

        foreach (var message in messages.TakeLast(8))
        {
            recentMessages.AppendLine(message.Role);
            recentMessages.AppendLine(message.Content);
        }

        return new AgentResult
        {
            Passed = false,
            Confidence = 0,
            Reason = $"Exceeded {_options.MaxIterations} iterations.",
            Evidence = [],
            MissingEvidence =
            [
                new AgentMissingEvidence
                {
                    Description = "The model did not reach a verdict before the iteration limit.",
                    ExpectedLocation = recentMessages.ToString()
                }
            ],
            IsConclusive = false
        };
    }

    private async Task<(AiModelResponse? Response, string? Failure)> RunIterationAsync(
        ModelExchangeClient client,
        List<AiChatMessage> messages,
        CodebaseConversationCheckpoint conversationCheckpoint,
        CodebaseContextBudget contextBudget,
        AssertionContextSelection? selection,
        AgentExecutionTraceRecorder? traceRecorder,
        int iteration,
        CancellationToken cancellationToken)
    {
        RequestSize? rejectedSize = null;

        async Task<bool> TryReduceContextAsync(IReadOnlyList<AiChatMessage> current)
        {
            if (selection is null)
                return false;

            var smaller = await selection.TryReduceAsync(current, contextBudget, cancellationToken).ConfigureAwait(false);

            if (smaller is null)
                return false;

            messages[1] = smaller[1];
            rejectedSize = null;

            return true;
        }

        while (true)
        {
            var compactionActivity = traceRecorder?.Begin();
            var previousRevision = conversationCheckpoint.Revision;

            var requestMessages = await CodebaseConversationCompactor
                .BuildRequestMessagesAsync(
                    messages,
                    client,
                    conversationCheckpoint,
                    _options,
                    contextBudget,
                    cancellationToken,
                    rejectedSize,
                    selection)
                .ConfigureAwait(false);

            var compactedThroughMessageIndex = conversationCheckpoint.CompactedThroughMessageIndex;

            var removedMessageCount = compactedThroughMessageIndex - 2;

            if (conversationCheckpoint.Revision != previousRevision)
            {
                messages[1] = requestMessages[1];
                conversationCheckpoint.UpdateHistory(messages, requestMessages);
            }

            if (traceRecorder is not null &&
                compactionActivity is not null &&
                conversationCheckpoint.Revision != previousRevision)
                traceRecorder.Complete(
                    compactionActivity.Value,
                    AgentExecutionTraceEntryKind.ConversationCompaction,
                    $"revision_{conversationCheckpoint.Revision}",
                    new
                    {
                        iteration,
                        revision = conversationCheckpoint.Revision,
                        compacted_through_message_index = compactedThroughMessageIndex,
                        removed_message_count = removedMessageCount,
                        semantic_summary = conversationCheckpoint.SemanticSummary
                    });

            if (rejectedSize.HasValue && requestMessages.Count <= 2)
                return (null, "The model context window was exceeded and no smaller request retained evidence.");

            var count = await contextBudget.CountAsync(requestMessages, true, cancellationToken).ConfigureAwait(false);

            if (contextBudget.BlocksGeneration(count))
            {
                if (await TryReduceContextAsync(requestMessages).ConfigureAwait(false))
                    continue;

                var limit = count.IsEstimate && selection is null ? _client.MaxInputTokens : contextBudget.MaxInputTokens;
                var source = count.IsEstimate ? "Estimated" : "Confirmed";

                return (null, $"{source} input token count {count.TotalTokens} exceeds the limit of {limit}.");
            }

            var request = new AiModelRequest { Messages = requestMessages, Tools = _toolDefinitions };

            try
            {
                var response = await client
                    .GetResponseAsync(request, count, cancellationToken)
                    .ConfigureAwait(false);

                contextBudget.RecordUsage(requestMessages, response);

                return (response, null);
            }
            catch (ContextWindowExceededException)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (await TryReduceContextAsync(requestMessages).ConfigureAwait(false))
                    continue;

                if (rejectedSize.HasValue)
                    return (null, "The model context window was exceeded again after compaction.");

                if (requestMessages.Count <= 2)
                    return (null, "The required messages and tools exceed the model context window.");

                rejectedSize = await contextBudget
                    .MeasureAsync(requestMessages, cancellationToken)
                    .ConfigureAwait(false);

                contextBudget.Reset();
            }
        }
    }

    private string BuildSystemPrompt() =>
        string.IsNullOrWhiteSpace(_options.AdditionalInstructions) ?
            _options.SystemPrompt :
            SystemPromptParts.Join(_options.SystemPrompt, _options.AdditionalInstructions);

    private async Task<string> BuildUserMessageAsync(
        string requirement,
        string codebaseRoot,
        CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();

        builder.AppendLine("Requirement:");
        builder.AppendLine(requirement.Trim());
        builder.AppendLine();
        builder.AppendLine("Execution context:");
        builder.AppendLine("```json");
        builder.AppendLine(JsonSerializer.Serialize(new { codebase_root = codebaseRoot }, AssertionJson.Options));
        builder.AppendLine("```");

        var includedEvidence = await ReadIncludedEvidenceAsync(codebaseRoot, cancellationToken).ConfigureAwait(false);

        if (includedEvidence.Length <= 0)
            return builder.ToString();

        builder.AppendLine();
        builder.AppendLine("Pre-included code evidence:");
        builder.Append(includedEvidence);

        return builder.ToString();
    }

    private async Task<string> ReadIncludedEvidenceAsync(string codebaseRoot, CancellationToken cancellationToken)
    {
        var files = ResolveIncludedFiles(codebaseRoot, cancellationToken).Take(20).ToArray();

        if (files.Length == 0)
            return string.Empty;

        var builder = new StringBuilder();

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var text = await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false);

            if (text.Length > 30_000)
                text = text[..30_000];

            builder.AppendLine($"File: {PathSafety.GetPortableRelativePath(codebaseRoot, file)}");
            builder.AppendLine($"```{GetMarkdownLanguage(file)}");
            builder.AppendLine(text);
            builder.AppendLine("```");
        }

        return builder.ToString();
    }

    private static string GetMarkdownLanguage(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".cs" => "csharp",
            ".fs" => "fsharp",
            ".vb" => "vbnet",
            ".js" => "javascript",
            ".jsx" => "jsx",
            ".ts" => "typescript",
            ".tsx" => "tsx",
            ".java" => "java",
            ".kt" => "kotlin",
            ".py" => "python",
            ".go" => "go",
            ".rs" => "rust",
            ".php" => "php",
            ".rb" => "ruby",
            ".swift" => "swift",
            ".sql" => "sql",
            ".json" => "json",
            ".xml" => "xml",
            ".xaml" => "xml",
            ".yaml" or ".yml" => "yaml",
            ".html" or ".htm" => "html",
            ".css" => "css",
            ".scss" => "scss",
            ".sh" => "bash",
            ".ps1" => "powershell",
            ".md" => "markdown",
            ".csproj" or ".fsproj" or ".vbproj" or ".props" or ".targets" => "xml",
            _ => string.Empty
        };

    private IEnumerable<string> ResolveIncludedFiles(string root, CancellationToken cancellationToken)
    {
        var files = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var include in _options.IncludedPaths)
        {
            if (_options.CodebaseRoot is null && !PathSafety.IsWithinDirectory(root, Path.GetFullPath(include, root)))
                continue;

            var path = PathSafety.ResolveInsideRoot(root, include);

            if (File.Exists(path))
                files.Add(path);
            else if (Directory.Exists(path))
                files.UnionWith(EnumerateSourceFiles(path, cancellationToken));
        }

        if (_options.SourceFilter is { } matches)
            foreach (var file in EnumerateSourceFiles(root, cancellationToken))
                if (!files.Contains(file) && matches(File.ReadAllText(file), cancellationToken))
                    files.Add(file);

        return files;
    }

    private static IEnumerable<string> EnumerateSourceFiles(string path, CancellationToken cancellationToken)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        var separator = Path.DirectorySeparatorChar;
        var bin = $"{separator}bin{separator}";
        var obj = $"{separator}obj{separator}";

        foreach (var file in Directory.EnumerateFiles(path, "*.cs", options))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (file.Contains(bin, StringComparison.Ordinal) || file.Contains(obj, StringComparison.Ordinal))
                continue;

            yield return file;
        }
    }

    private static async Task<string> ExecuteToolAsync(
        IAiTool tool,
        string argumentsJson,
        ToolExecutionContext context,
        CancellationToken cancellationToken)
    {
        try
        {
            return await tool
                .ExecuteAsync(argumentsJson, context, cancellationToken)
                .AsTask()
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return JsonSerializer.Serialize(new { error = ex.Message }, AssertionJson.Options);
        }
    }

    private async Task<AiChatMessage> ExecuteToolCallAsync(
        AiToolCall call,
        int responseCallIndex,
        ToolExecutionContext context,
        AgentExecutionTraceRecorder? traceRecorder,
        CancellationToken cancellationToken)
    {
        var activity = traceRecorder?.Begin();
        string content;
        var cacheHit = false;

        try
        {
            var limit = _options.MaxToolCallsPerIteration;

            if (responseCallIndex >= limit)
                content = JsonSerializer.Serialize(
                    new
                    {
                        error = $"Tool call skipped. The limit is {limit} calls per iteration. " +
                            "Request this call again in a later iteration if still needed."
                    },
                    AssertionJson.Options);
            else if (_toolsByName.TryGetValue(call.Name, out var tool))
            {
                var cacheKey = CreateToolCacheKey(call);

                var cachedResult = await context
                    .GetOrAddToolResultAsync(
                        cacheKey,
                        () => ExecuteToolAsync(tool, call.ArgumentsJson, context, cancellationToken),
                        IsSuccessfulToolResult)
                    .WaitAsync(cancellationToken)
                    .ConfigureAwait(false);

                cacheHit = cachedResult.CacheHit;
                content = cacheHit ? MarkToolResultAsCached(cachedResult.Content) : cachedResult.Content;
            }
            else
                content = JsonSerializer.Serialize(
                    new { error = $"Unknown tool '{call.Name}'." },
                    AssertionJson.Options);
        }
        catch (Exception exception)
        {
            if (traceRecorder is not null && activity is not null)
                traceRecorder.Complete(
                    activity.Value,
                    AgentExecutionTraceEntryKind.ToolExecution,
                    call.Name,
                    new
                    {
                        tool_call_id = call.Id,
                        arguments = ParseTraceJson(call.ArgumentsJson),
                        error = exception.ToString()
                    });

            throw;
        }

        if (traceRecorder is not null && activity is not null)
            traceRecorder.Complete(
                activity.Value,
                AgentExecutionTraceEntryKind.ToolExecution,
                call.Name,
                new
                {
                    tool_call_id = call.Id,
                    arguments = ParseTraceJson(call.ArgumentsJson),
                    result = ParseTraceJson(content),
                    cache_hit = cacheHit
                });

        return new AiChatMessage
        {
            Role = "tool",
            Content = content,
            Name = call.Name,
            ToolCallId = call.Id
        };
    }

    private static string CreateToolCacheKey(AiToolCall call) =>
        string.Concat(call.Name, "\n", AssertionJson.CanonicalizeToolArguments(call.ArgumentsJson));

    private static JsonNode ParseTraceJson(string json)
    {
        try
        {
            return JsonNode.Parse(json) ?? JsonValue.Create(json);
        }
        catch (JsonException)
        {
            return JsonValue.Create(json);
        }
    }

    private static bool IsSuccessfulToolResult(string content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);

            return document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("error", out _);
        }
        catch (JsonException)
        {
            return true;
        }
    }

    private static string MarkToolResultAsCached(string content)
    {
        try
        {
            var node = JsonNode.Parse(content);

            if (node is JsonObject result)
            {
                result["cached"] = true;

                return result.ToJsonString(AssertionJson.Options);
            }

            return JsonSerializer.Serialize(new { cached = true, result = node }, AssertionJson.Options);
        }
        catch (JsonException)
        {
            return JsonSerializer.Serialize(new { cached = true, result = content }, AssertionJson.Options);
        }
    }
}
