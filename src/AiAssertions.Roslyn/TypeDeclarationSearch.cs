using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AiAssertions.Roslyn;

internal static class TypeDeclarationSearch
{
    internal static bool Matches(IReadOnlySet<string> names, string source, CancellationToken cancellationToken)
    {
        var tree = CSharpSyntaxTree.ParseText(source, cancellationToken: cancellationToken);
        var root = tree.GetCompilationUnitRoot(cancellationToken);

        var declarations = root
            .DescendantNodes(node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax)
            .Where(node => node is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax);

        foreach (var declaration in declarations)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (MatchesDeclaration(names, declaration))
                return true;
        }

        return false;
    }

    private static bool MatchesDeclaration(IReadOnlySet<string> names, SyntaxNode declaration)
    {
        var (name, metadataName) = GetNames(declaration);

        if (names.Contains(name) || names.Contains(metadataName))
            return true;

        var ancestors = declaration.Ancestors().Reverse().ToArray();

        var namespaces = ancestors
            .OfType<BaseNamespaceDeclarationSyntax>()
            .Select(scope => string.Concat(scope.Name.DescendantTokens().Select(token => token.ValueText)));

        var prefix = string.Join('.', namespaces);

        if (prefix.Length > 0)
            prefix += ".";

        var types = ancestors
            .OfType<TypeDeclarationSyntax>()
            .Select(GetNames)
            .Append((Name: name, MetadataName: metadataName))
            .ToArray();

        var qualifiedName = prefix + string.Join('.', types.Select(type => type.Name));
        var reflectionName = prefix + string.Join('+', types.Select(type => type.MetadataName));

        return names.Contains(qualifiedName) || names.Contains(reflectionName) || names.Contains($"global::{reflectionName}");
    }

    private static (string Name, string MetadataName) GetNames(SyntaxNode declaration)
    {
        var (name, arity) = declaration switch
        {
            TypeDeclarationSyntax type => (type.Identifier.ValueText, type.Arity),
            EnumDeclarationSyntax enumeration => (enumeration.Identifier.ValueText, 0),
            DelegateDeclarationSyntax signature => (signature.Identifier.ValueText, signature.Arity),
            _ => throw new ArgumentOutOfRangeException(nameof(declaration))
        };

        return (name, arity == 0 ? name : $"{name}`{arity}");
    }
}
