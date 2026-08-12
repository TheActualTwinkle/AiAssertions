using System.Net;
using System.Net.Sockets;
using System.Text;
using AiAssertions.Core.Models;
using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests;

public sealed class RequirementSourceTests
{
    [Fact]
    public async Task AgainstRequirementUrl_ShouldDownloadRequirementAndEvaluateIt()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        var server = ServeRequirementAsync(listener, "Requirement from URL");
        var client = new RecordingToolCallingClient(VerdictResponse());

        var result = await new CodebaseAssertion(client, new AiAssertDefaults())
            .AgainstRequirementUrl($"http://127.0.0.1:{endpoint.Port}/requirement.md");
        await server;

        result.Verdict.Should().Be(CodebaseAssertionVerdict.Passed);
        client.Requests[0].Messages.Should().Contain(message => message.Content.Contains("Requirement from URL"));
    }

    [Fact]
    public async Task AgainstRequirementUrl_WhenDownloadExceedsAssertionTimeout_ShouldReturnTimeoutResult()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        var server = ServeStalledRequirementAsync(listener);
        var client = new RecordingToolCallingClient(VerdictResponse());

        var result = await new CodebaseAssertion(client, new AiAssertDefaults())
            .WithTimeout(TimeSpan.FromMilliseconds(100))
            .WithExecutionTrace()
            .AgainstRequirementUrl($"http://127.0.0.1:{endpoint.Port}/requirement.md");
        await server.WaitAsync(TimeSpan.FromSeconds(5));

        result.Verdict.Should().Be(CodebaseAssertionVerdict.NotDetermined);
        result.Confidence.Should().Be(0);
        result.Comment.Should().Contain("Timed out after");
        result.ExecutionTrace.Should().NotBeNull();
        result.ExecutionTrace!.Entries.Should().ContainSingle()
            .Which.Should().BeOfType<CodebaseAssertionFinalVerdictTraceEntry>();
        client.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task AgainstRequirementUrl_WhenCallerCancelsDownload_ShouldPropagateCancellation()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        var server = ServeStalledRequirementAsync(listener);
        var client = new RecordingToolCallingClient(VerdictResponse());
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var act = () => new CodebaseAssertion(client, new AiAssertDefaults())
            .WithTimeout(TimeSpan.FromSeconds(5))
            .AgainstRequirementUrl(
                $"http://127.0.0.1:{endpoint.Port}/requirement.md",
                cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        await server.WaitAsync(TimeSpan.FromSeconds(5));
        client.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("requirement.md")]
    [InlineData("file:///tmp/requirement.md")]
    [InlineData("ftp://example.com/requirement.txt")]
    public async Task AgainstRequirementUrl_WhenUrlIsNotAbsoluteHttp_ShouldRejectIt(string url)
    {
        var client = new RecordingToolCallingClient(VerdictResponse());
        var action = () => new CodebaseAssertion(client, new AiAssertDefaults()).AgainstRequirementUrl(url);

        await action.Should().ThrowAsync<ArgumentException>().WithParameterName("url");
    }

    private static async Task ServeRequirementAsync(TcpListener listener, string requirement)
    {
        using var connection = await listener.AcceptTcpClientAsync();
        await using var stream = connection.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);

        while (await reader.ReadLineAsync() is { Length: > 0 })
        {
        }

        var body = Encoding.UTF8.GetBytes(requirement);
        var headers = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 200 OK\r\nContent-Type: text/markdown; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(headers);
        await stream.WriteAsync(body);
    }

    private static async Task ServeStalledRequirementAsync(TcpListener listener)
    {
        using var connection = await listener.AcceptTcpClientAsync();
        await using var stream = connection.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);

        while (await reader.ReadLineAsync() is { Length: > 0 })
        {
        }

        var headers = Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: 1\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(headers);
        await stream.FlushAsync();

        var buffer = new byte[1];
        try
        {
            await stream.ReadExactlyAsync(buffer);
        }
        catch (EndOfStreamException)
        {
        }
    }

    private static AiToolResponse VerdictResponse() => new()
    {
        Content = """{"passed":true,"confidence":1,"is_conclusive":true,"reason":"ok","evidence":[],"missing_evidence":[]}""",
        ToolCalls = []
    };
}
