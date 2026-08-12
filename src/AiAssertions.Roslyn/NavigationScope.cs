using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace AiAssertions.Roslyn;

internal sealed record NavigationScope(
    ImmutableHashSet<Project> Projects,
    ImmutableHashSet<Document> Documents,
    string? ProjectPath,
    string? TargetFramework);
