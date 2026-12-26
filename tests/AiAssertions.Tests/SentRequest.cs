using System.Text.Json.Nodes;

namespace AiAssertions.Tests;

internal sealed record SentRequest(HttpMethod Method, string Path, string Headers, JsonObject Body);
