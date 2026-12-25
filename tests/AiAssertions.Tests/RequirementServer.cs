using System.Net;
using System.Net.Sockets;
using System.Text;

namespace AiAssertions.Tests;

internal sealed class RequirementServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _response;

    private RequirementServer(string? requirement)
    {
        _listener.Start();
        var endpoint = (IPEndPoint)_listener.LocalEndpoint;
        Url = $"http://127.0.0.1:{endpoint.Port}/requirement.md";
        _response = RespondAsync(requirement, _stop.Token);
    }

    internal string Url { get; }

    internal static RequirementServer Serving(string requirement) =>
        new(requirement);

    internal static RequirementServer Stalled() =>
        new(null);

    private async Task RespondAsync(string? requirement, CancellationToken cancellationToken)
    {
        using var connection = await _listener.AcceptTcpClientAsync(cancellationToken);
        await using var stream = connection.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);

        while (await reader.ReadLineAsync(cancellationToken) is { Length: > 0 })
        {
        }

        var body = Encoding.UTF8.GetBytes(requirement ?? " ");

        var headers = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 200 OK\r\nContent-Type: text/markdown; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");

        await stream.WriteAsync(headers, cancellationToken);

        if (requirement is null)
            await Task.Delay(Timeout.Infinite, cancellationToken);
        else
            await stream.WriteAsync(body, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();

        try
        {
            await _response;
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
        finally
        {
            _listener.Dispose();
            _stop.Dispose();
        }
    }
}
