namespace AiAssertions.Roslyn;

internal static class SymbolNavigationSchema
{
    internal const string Value = """{"type":"object","required":["symbol_id"],"properties":{"symbol_id":{"type":"string","description":"Exact opaque project-aware symbol ID returned by resolve_symbol. Pass it unchanged."},"project_path":{"type":"string","description":"Optional exact .csproj path limiting the navigation scope. Prefer a path returned by resolve_symbol."},"target_framework":{"type":"string","description":"Optional target framework limiting multi-targeted project variants, such as net10.0."},"max_results":{"type":"integer","description":"Maximum results per page. Defaults to 50 and is limited to 200."},"offset":{"type":"integer","description":"Zero-based result offset. Use next_offset from the previous response."}}}""";
}
