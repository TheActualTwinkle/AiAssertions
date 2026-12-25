using AiAssertions.Core.Tools.Abstractions;
using AiAssertions.Roslyn;

namespace AiAssertions.Tests.Roslyn;

internal sealed class RoslynWorkspace : IAsyncDisposable
{
    private readonly TemporaryDirectory _directory;
    private readonly ToolExecutionContext _context;
    private readonly RoslynToolConfiguration _configuration;

    private RoslynWorkspace(TemporaryDirectory directory, RoslynToolConfiguration configuration)
    {
        _directory = directory;
        _context = new ToolExecutionContext(directory.Path, directory.Path);
        _configuration = configuration;
    }

    internal static RoslynWorkspace Open(
        string fixture,
        string? workspacePath = null,
        string? projectPath = null,
        bool isolateProcess = false)
    {
        var source = Path.Combine(AppContext.BaseDirectory, "Roslyn", "Fixtures", fixture);
        var directory = new TemporaryDirectory();

        try
        {
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var destination = directory.File(Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination);
            }

            var configuration = new RoslynToolConfiguration(
                workspacePath,
                projectPath,
                null,
                isolateProcess);

            return new RoslynWorkspace(directory, configuration);
        }
        catch
        {
            directory.Dispose();

            throw;
        }
    }

    internal async Task<SymbolResolution> ResolveAsync(
        string query,
        string? project = null,
        string? projectPath = null,
        string? targetFramework = null)
    {
        var tool = new ResolveSymbolTool(_configuration);

        var result = await tool.RunAsync(
            _context,
            new
            {
                query,
                project,
                project_path = projectPath,
                target_framework = targetFramework
            });

        var matches = result.GetProperty("matches")
            .EnumerateArray()
            .Select(match => new SymbolMatch(
                match.GetProperty("symbol_id").GetString()!,
                match.GetProperty("project_path").GetString()!,
                match.GetProperty("target_framework").GetString(),
                match.GetProperty("declarations")[0].GetProperty("file").GetString()!))
            .ToArray();

        return new SymbolResolution(result.GetProperty("status").GetString()!, matches);
    }

    internal async Task<string> ResolveSymbolAsync(string query, string? project = null)
    {
        var result = await ResolveAsync(query, project);

        return result.Matches.Single().Id;
    }

    internal async Task<CallerMatch[]> FindCallersAsync(string symbol)
    {
        var tool = new FindCallersTool(_configuration);
        var result = await tool.RunAsync(_context, new { symbol_id = symbol });

        return result.GetProperty("callers")
            .EnumerateArray()
            .Select(item => new CallerMatch(
                item.GetProperty("caller").GetProperty("display_name").GetString()!,
                item.GetProperty("is_direct").GetBoolean(),
                item.GetProperty("call_sites").GetArrayLength()))
            .ToArray();
    }

    internal async Task<string[]> FindImplementationsAsync(string symbol)
    {
        var tool = new FindImplementationsTool(_configuration);
        var result = await tool.RunAsync(_context, new { symbol_id = symbol });

        return result.GetProperty("implementations")
            .EnumerateArray()
            .Select(item => item.GetProperty("display_name").GetString()!)
            .ToArray();
    }

    internal async Task<string[]> FindReferencesAsync(string symbol)
    {
        var tool = new FindReferencesTool(_configuration);
        var result = await tool.RunAsync(_context, new { symbol_id = symbol });

        return result.GetProperty("references")
            .EnumerateArray()
            .Select(item => item.GetProperty("file").GetString()!)
            .ToArray();
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _context.DisposeAsync();
        }
        finally
        {
            _directory.Dispose();
        }
    }
}
