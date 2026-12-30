using AiAssertions.Core.Abstractions;
using AiAssertions.Core.Agent;
using AiAssertions.Core.Clients;
using AiAssertions.Core.Tools.Abstractions;
using AiAssertions.Core.Tools.Codebase;

namespace AiAssertions;

/// <summary>
/// Collects settings for an agent. Each build snapshots the current settings.
/// </summary>
public sealed class AiAssertionAgentBuilder
{
    private readonly IAiModelClient _client;
    private readonly List<IAiTool> _tools = [];
    private readonly HashSet<string> _sourceSelectors = new(StringComparer.Ordinal);

    private CodebaseAssertionOptions _options;

    internal AiAssertionAgentBuilder(IAiModelClient client, string? workingDirectory = null)
    {
        _client = client;
        _options = new CodebaseAssertionOptions { WorkingDirectory = workingDirectory };
    }

    /// <summary>
    /// Limits initial evidence and built-in file tools to the specified directory.
    /// </summary>
    /// <remarks>
    /// Relative paths are resolved inside the automatically discovered codebase root.
    /// Absolute paths select a directory directly. Requirement file paths are unaffected.
    /// </remarks>
    public AiAssertionAgentBuilder WithCodebaseRoot(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        _options = _options with { CodebaseRoot = path };

        return this;
    }

    /// <summary>
    /// Sets the overall check timeout. The default is two minutes.
    /// </summary>
    public AiAssertionAgentBuilder WithTimeout(TimeSpan timeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(timeout, TimeSpan.FromMilliseconds(uint.MaxValue - 1));

        _options = _options with { Timeout = timeout };

        return this;
    }

    /// <summary>
    /// Sets the minimum confidence for both conclusive verdicts.
    /// </summary>
    public AiAssertionAgentBuilder WithMinimumConfidence(double minimumConfidence) =>
        WithMinimumConfidence(minimumConfidence, minimumConfidence);

    /// <summary>
    /// Sets separate inclusive thresholds for passing and failing verdicts.
    /// </summary>
    public AiAssertionAgentBuilder WithMinimumConfidence(double passed, double failed)
    {
        if (passed is not (>= 0 and <= 1))
            throw new ArgumentOutOfRangeException(nameof(passed));

        if (failed is not (>= 0 and <= 1))
            throw new ArgumentOutOfRangeException(nameof(failed));

        _options = _options with { MinimumPassedConfidence = passed, MinimumFailedConfidence = failed };

        return this;
    }

    /// <summary>
    /// Limits the main model turns, including the final verdict. Defaults to 300.
    /// </summary>
    public AiAssertionAgentBuilder WithMaxIterations(int maxIterations)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxIterations);

        _options = _options with { MaxIterations = maxIterations };

        return this;
    }

    /// <summary>
    /// Limits executed tool calls per turn. Excess calls receive a limit error. Defaults to four.
    /// </summary>
    public AiAssertionAgentBuilder WithMaxToolCallsPerIteration(int maxToolCallsPerIteration)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxToolCallsPerIteration);

        _options = _options with { MaxToolCallsPerIteration = maxToolCallsPerIteration };

        return this;
    }

    /// <summary>
    /// Records model and tool exchanges, which may contain sensitive project data.
    /// </summary>
    public AiAssertionAgentBuilder WithExecutionTrace()
    {
        _options = _options with { ExecutionTraceEnabled = true };

        return this;
    }

    /// <summary>
    /// Disables execution traces. This is the default.
    /// </summary>
    public AiAssertionAgentBuilder WithoutExecutionTrace()
    {
        _options = _options with { ExecutionTraceEnabled = false };

        return this;
    }

    /// <summary>
    /// Registers additional tools with unique names. Tool instances are shared by checks.
    /// </summary>
    public AiAssertionAgentBuilder WithTools(params IAiTool[] tools)
    {
        ArgumentNullException.ThrowIfNull(tools);

        ValidateAdditionalTools(tools);
        _tools.AddRange(tools);

        return this;
    }

    private void ValidateAdditionalTools(IAiTool[] tools)
    {
        var names = DefaultCodebaseTools
            .Create()
            .Concat(_tools)
            .Select(tool => tool.Name)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var tool in tools)
        {
            if (string.IsNullOrWhiteSpace(tool.Name))
                throw new ArgumentException("Tools must have a name.", nameof(tools));

            if (!names.Add(tool.Name))
                throw new ArgumentException($"A tool named '{tool.Name}' is already configured.", nameof(tools));
        }
    }

    /// <summary>
    /// Appends instructions to the built-in system prompt in registration order.
    /// </summary>
    public AiAssertionAgentBuilder WithAdditionalInstructions(string instructions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instructions);

        var previous = _options.AdditionalInstructions;

        var prompt = previous is null ?
            instructions.Trim() :
            string.Concat(previous, Environment.NewLine, Environment.NewLine, instructions.Trim());

        _options = _options with { AdditionalInstructions = prompt };

        return this;
    }

    /// <summary>
    /// Recursively includes C# files as initial evidence, subject to size and file count limits.
    /// </summary>
    /// <remarks>
    /// The agent can still explore the rest of the codebase.
    /// </remarks>
    public AiAssertionAgentBuilder IncludeDirectory(string path) =>
        IncludePath(path);

    /// <summary>
    /// Includes a file as initial evidence.
    /// </summary>
    public AiAssertionAgentBuilder IncludeFile(string path) =>
        IncludePath(path);

    /// <summary>
    /// Validates the client and builds a reusable agent with the current configuration.
    /// </summary>
    public AiAssertionAgent Build()
    {
        ValidateClient();

        return new AiAssertionAgent(_client, _options, _tools.ToArray());
    }

    // Extensions that prepare evidence at build time need the same root for every subsequent check.
    internal AiAssertionAgent BuildWithContext(
        Func<CodebaseAssertionOptions, string, int, (CodebaseAssertionOptions Options, IAiTool[] Tools)> prepare)
    {
        ValidateClient();

        var workingDirectory = _options.WorkingDirectory ?? Directory.GetCurrentDirectory();
        var resolved = PathSafety.ResolveCodebaseRoot(workingDirectory, _options.CodebaseRoot);
        var snapshot = _options with { WorkingDirectory = workingDirectory, ResolvedRoot = resolved };
        var (options, tools) = prepare(snapshot, resolved.Root, _client.ContextWindowTokens);

        ValidateAdditionalTools(tools);

        return new AiAssertionAgent(_client, options, [.. _tools, .. tools]);
    }

    private void ValidateClient()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_client.ContextWindowTokens);

        if (_client.MaxInputTokens is <= 0)
            throw new ArgumentOutOfRangeException(nameof(_client.MaxInputTokens));

        if (_client is IProviderConfiguration provider)
            provider.Validate();
    }

    internal AiAssertionAgentBuilder IncludeSources(
        string selector,
        Func<IReadOnlySet<string>, string, CancellationToken, bool> matches)
    {
        _sourceSelectors.Add(selector);
        var selectors = _sourceSelectors.ToHashSet(StringComparer.Ordinal);

        _options = _options with
        {
            SourceFilter = (source, token) => matches(selectors, source, token)
        };

        return this;
    }

    private AiAssertionAgentBuilder IncludePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        _options = _options with { IncludedPaths = [.. _options.IncludedPaths, path] };

        return this;
    }
}
