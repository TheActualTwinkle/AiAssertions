using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AiAssertions.Core.Tools.Abstractions;

namespace AiAssertions.Roslyn;

internal sealed class RoslynWorkerClientState : IAsyncDisposable
{
    private const int MaximumCapturedStandardErrorCharacters = 16_384;
    private readonly Process _process;
    private readonly StreamWriter _input;
    private readonly StreamReader _output;
    private readonly RoslynToolConfiguration _configuration;
    private readonly string _codebaseRoot;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly StringBuilder _standardError = new();
    private readonly Task _standardErrorPump;
    private long _nextRequestId;
    private bool _disposed;

    private RoslynWorkerClientState(
        Process process,
        RoslynToolConfiguration configuration,
        string codebaseRoot)
    {
        _process = process;
        _input = process.StandardInput;
        _output = process.StandardOutput;
        _configuration = configuration;
        _codebaseRoot = codebaseRoot;
        _standardErrorPump = PumpStandardErrorAsync(process.StandardError);
    }

    internal static ValueTask<RoslynWorkerClientState> GetAsync(
        ToolExecutionContext context,
        RoslynToolConfiguration configuration,
        CancellationToken cancellationToken) =>
        context.GetOrAddStateAsync(
            $"roslyn-worker:{configuration.Identity}",
            _ => new ValueTask<RoslynWorkerClientState>(Start(configuration, context.CodebaseRoot)),
            cancellationToken);

    internal async ValueTask<string> ExecuteAsync(
        string toolName,
        string argumentsJson,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            ThrowIfExited();
            var requestId = Interlocked.Increment(ref _nextRequestId);

            var request = new RoslynWorkerRequest
            {
                Id = requestId,
                Tool = toolName,
                ArgumentsJson = argumentsJson,
                CodebaseRoot = _codebaseRoot,
                WorkspacePath = _configuration.WorkspacePath,
                ProjectPath = _configuration.ProjectPath,
                TargetFramework = _configuration.TargetFramework
            };

            await _input
                .WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), cancellationToken)
                .ConfigureAwait(false);

            await _input.FlushAsync(cancellationToken).ConfigureAwait(false);

            var responseLine = await _output.ReadLineAsync(cancellationToken).ConfigureAwait(false);

            if (responseLine is null)
                throw CreateTerminatedException();

            var response = JsonSerializer.Deserialize<RoslynWorkerResponse>(responseLine)
                ?? throw new InvalidOperationException("Roslyn worker returned an unreadable response.");

            if (response.Id != requestId)
                throw new InvalidOperationException("Roslyn worker returned a response for a different request.");

            if (response.Error is not null)
                throw new InvalidOperationException(response.Error);

            return response.ResultJson
                ?? throw new InvalidOperationException("Roslyn worker returned no result.");
        }
        catch (OperationCanceledException)
        {
            TerminateWorker();
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;

        _disposed = true;
        TerminateWorker();

        try
        {
            await _process.WaitForExitAsync().ConfigureAwait(false);
            await _standardErrorPump.ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            _gate.Dispose();
            _process.Dispose();
        }
    }

    private static RoslynWorkerClientState Start(
        RoslynToolConfiguration configuration,
        string codebaseRoot)
    {
        var assemblyPath = typeof(RoslynWorkerClientState).Assembly.Location;

        var startInfo = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            WorkingDirectory = codebaseRoot,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        startInfo.ArgumentList.Add(assemblyPath);
        startInfo.ArgumentList.Add(RoslynWorkerHost.WorkerArgument);

        var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start the AiAssertions.Roslyn worker process.");

        return new RoslynWorkerClientState(process, configuration, codebaseRoot);
    }

    private async Task PumpStandardErrorAsync(StreamReader reader)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            lock (_standardError)
            {
                if (_standardError.Length >= MaximumCapturedStandardErrorCharacters)
                    continue;

                var remaining = MaximumCapturedStandardErrorCharacters - _standardError.Length;
                _standardError.AppendLine(line.Length <= remaining ? line : line[..remaining]);
            }
    }

    private void ThrowIfExited()
    {
        if (_process.HasExited)
            throw CreateTerminatedException();
    }

    private InvalidOperationException CreateTerminatedException()
    {
        string details;

        lock (_standardError)
            details = _standardError.ToString().Trim();

        var exitCode = _process.HasExited ? _process.ExitCode.ToString() : "unknown";

        return new InvalidOperationException(
            $"AiAssertions.Roslyn worker terminated unexpectedly (exit code {exitCode})."
            + (details.Length == 0 ? string.Empty : $" Worker stderr: {details}"));
    }

    private void TerminateWorker()
    {
        try
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
    }
}
