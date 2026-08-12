namespace AiAssertions.Roslyn;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args is [RoslynWorkerHost.WorkerArgument])
            return await RoslynWorkerHost.RunAsync(CancellationToken.None).ConfigureAwait(false);

        await Console.Error.WriteLineAsync("AiAssertions.Roslyn is a library. Its executable entry point is reserved for the isolated worker process.");
        
        return 2;
    }
}
