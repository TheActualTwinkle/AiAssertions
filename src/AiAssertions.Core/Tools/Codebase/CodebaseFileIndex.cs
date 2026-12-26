using System.ComponentModel;
using System.Diagnostics;

namespace AiAssertions.Core.Tools.Codebase;

internal sealed class CodebaseFileIndex
{
    private readonly string _root;
    private readonly string? _discoveredRoot;
    private readonly string _gitExecutable;
    private readonly Lock _syncRoot = new();
    private Task<IReadOnlyList<string>>? _files;
    private Task<IReadOnlyList<string>>? _filesIncludingIgnored;

    internal CodebaseFileIndex(string root, string? discoveredRoot = null, string gitExecutable = "git")
    {
        _root = Path.GetFullPath(root);
        _discoveredRoot = discoveredRoot;
        _gitExecutable = gitExecutable;
    }

    internal async Task<IReadOnlyList<string>> GetFilesAsync(
        string requestedRoot,
        CancellationToken cancellationToken,
        bool includeIgnored = false)
    {
        var root = PathSafety.ResolveInsideRoot(_root, requestedRoot);

        Task<IReadOnlyList<string>> files;

        lock (_syncRoot)
            files = includeIgnored ?
                _filesIncludingIgnored ??= BuildAsync(includeIgnored: true, cancellationToken) :
                _files ??= BuildAsync(includeIgnored: false, cancellationToken);

        try
        {
            var indexedFiles = await files.WaitAsync(cancellationToken).ConfigureAwait(false);

            if (GetPathComparer().Equals(root, _root))
                return indexedFiles;

            return indexedFiles
                .Where(path => PathSafety.IsInsideRoot(root, path))
                .ToArray();
        }
        catch
        {
            if (files.IsCanceled || files.IsFaulted)
                ClearFailedIndex(files, includeIgnored);

            throw;
        }
    }

    private void ClearFailedIndex(Task<IReadOnlyList<string>> files, bool includeIgnored)
    {
        lock (_syncRoot)
        {
            if (includeIgnored && ReferenceEquals(_filesIncludingIgnored, files))
                _filesIncludingIgnored = null;

            if (!includeIgnored && ReferenceEquals(_files, files))
                _files = null;
        }
    }

    private async Task<IReadOnlyList<string>> BuildAsync(bool includeIgnored, CancellationToken cancellationToken)
    {
        var gitFiles = await TryReadGitFilesAsync(includeIgnored, cancellationToken).ConfigureAwait(false);

        if (gitFiles is not null)
            return gitFiles;

        var gitIgnore = includeIgnored ? null : GitIgnoreMatcher.Load(_root, _discoveredRoot);
        var files = new List<string>();

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        foreach (var path in Directory.EnumerateFiles(_root, "*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var relativePath = Path.GetRelativePath(_root, path);

            if (!PathSafety.IsIgnoredPath(relativePath) && gitIgnore?.IsIgnored(path) != true)
                files.Add(Path.GetFullPath(path));
        }

        files.Sort(GetPathComparer());

        return files;
    }

    private async Task<IReadOnlyList<string>?> TryReadGitFilesAsync(
        bool includeIgnored,
        CancellationToken cancellationToken)
    {
        // Let git -C apply repository ignore rules even when the root is a subdirectory.
        var trackedFiles = await TryRunGitLsFilesAsync(
            ["--cached", "--recurse-submodules", "-z"],
            cancellationToken)
            .ConfigureAwait(false);

        if (trackedFiles is null)
            return null;

        var untrackedFiles = await TryRunGitLsFilesAsync(
            includeIgnored ? ["--others", "-z"] : ["--others", "--exclude-standard", "-z"],
            cancellationToken)
            .ConfigureAwait(false);

        if (untrackedFiles is null)
            return null;

        return trackedFiles
            .Concat(untrackedFiles)
            .Distinct(GetPathComparer())
            .Where(path => !PathSafety.IsIgnoredPath(path))
            .Select(path => Path.GetFullPath(path, _root))
            .Where(path => PathSafety.IsInsideRoot(_root, path))
            .Where(File.Exists)
            .Order(GetPathComparer())
            .ToArray();
    }

    private async Task<IReadOnlyList<string>?> TryRunGitLsFilesAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        using var process = new Process();

        process.StartInfo = new ProcessStartInfo
        {
            FileName = _gitExecutable,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        process.StartInfo.ArgumentList.Add("-C");
        process.StartInfo.ArgumentList.Add(_root);
        process.StartInfo.ArgumentList.Add("ls-files");

        foreach (var argument in arguments)
            process.StartInfo.ArgumentList.Add(argument);

        try
        {
            if (!process.Start())
                return null;

            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);

            await Task.WhenAll(
                outputTask,
                errorTask,
                process.WaitForExitAsync(cancellationToken)).ConfigureAwait(false);

            if (process.ExitCode != 0)
                return null;

            return outputTask.Result
                .Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }
        catch (Win32Exception)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
    }

    private static StringComparer GetPathComparer() =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
        }
    }

}
