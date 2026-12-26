using AiAssertions.Roslyn;
using FluentAssertions;
using Xunit;

namespace AiAssertions.Tests.Roslyn;

public sealed class IncludeTypeTests
{
    [Theory]
    [InlineData("class Service { }")]
    [InlineData("interface Service<T> { }")]
    [InlineData("struct Service { }")]
    [InlineData("record Service(int Id);")]
    [InlineData("using record = System.Int32; class Other { record Service; }")]
    [InlineData("record class Service;")]
    [InlineData("record struct Service;")]
    [InlineData("enum Service { First }")]
    [InlineData("delegate void Service<T>(T value);")]
    [InlineData("partial class /* description */\n@Service { }")]
    public void Simple_names_match_declarations_of_any_arity(string declaration)
    {
        // Arrange.
        var names = new HashSet<string> { "Service" };

        // Act.
        var included = TypeDeclarationSearch.Matches(names, declaration, CancellationToken.None);

        // Assert.
        included.Should().BeTrue();
    }

    [Theory]
    [InlineData("#region class Service\n#endregion")]
    [InlineData("#if false\nclass Service {}\n#endif")]
    [InlineData("using record = System.Int32; class Other { @record Service; }")]
    [InlineData("class ServiceBuilder { } // class Service")]
    [InlineData("class Other { string Name = \"record Service\"; }")]
    [InlineData("/* interface Service */")]
    public void Mentions_outside_active_type_declarations_are_ignored(string source)
    {
        // Arrange.
        var names = new HashSet<string> { "Service" };

        // Act.
        var included = TypeDeclarationSearch.Matches(names, source, CancellationToken.None);

        // Assert.
        included.Should().BeFalse();
    }

    [Fact]
    public async Task Qualified_names_include_all_parts_of_the_requested_nested_type()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        await WriteSourceAsync(directory, "First", "namespace App; partial class Box { partial class Item; }");
        await WriteSourceAsync(directory, "Second", "namespace App { partial class Box { partial class Item; } }");
        await WriteSourceAsync(directory, "Other", "namespace Other; class Box { class Item; }");
        var client = new RecordingClient(RecordingClient.Verdict());

        var agent = new AiAssertionAgentBuilder(client, directory.Path)
            .IncludeType("App.Box.Item")
            .Build();

        // Act.
        await agent.VerifyThat("Inspect the item.");

        // Assert.
        var evidence = client.Requests.Single().Messages[1].Content;
        evidence.Should().Contain("First.cs").And.Contain("Second.cs").And.NotContain("Other.cs");
    }

    [Fact]
    public async Task Generic_types_match_their_namespace_containing_type_and_arity_without_navigation_tools()
    {
        // Arrange.
        using var directory = new TemporaryDirectory();
        const string scope = "namespace System.Collections.Generic;";
        await WriteSourceAsync(directory, "Match", $"{scope} class Dictionary<K, V> {{ public class KeyCollection; }}");
        await WriteSourceAsync(directory, "OtherArity", $"{scope} class Dictionary<K> {{ public class KeyCollection; }}");
        await WriteSourceAsync(directory, "OtherOwner", $"{scope} class Map<K, V> {{ public class KeyCollection; }}");
        await WriteSourceAsync(directory, "OtherNamespace", "namespace App; class Dictionary<K, V> { class KeyCollection; }");
        await WriteSourceAsync(directory, "Service", "class Service;");
        var client = new RecordingClient(RecordingClient.Verdict());

        var agent = new AiAssertionAgentBuilder(client, directory.Path)
            .IncludeType<Dictionary<int, string>.KeyCollection>()
            .IncludeType("Service")
            .Build();

        // Act.
        await agent.VerifyThat("Inspect both types.");

        // Assert.
        var request = client.Requests.Single();
        request.Messages[1].Content.Should().Contain("Match.cs").And.Contain("Service.cs").And.NotContain("Other");
        request.Tools.Should().NotContain(tool => tool.Name == "resolve_symbol");
    }

    private static Task WriteSourceAsync(TemporaryDirectory directory, string name, string source) =>
        File.WriteAllTextAsync(directory.File($"{name}.cs"), source);
}
