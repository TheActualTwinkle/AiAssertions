# AiAssertions.Roslyn

Roslyn-powered semantic navigation tools for `AiAssertions` codebase agents.

## Installation

```shell
dotnet add package AiAssertions.Roslyn
```

## Usage

Enable Roslyn tools for one assertion:

```csharp
using AiAssertions.Roslyn;

var result = await AiAssert
    .OnCodebase()
    .WithRoslynTools()
    .That("Every implementation of IPasswordStore hashes passwords before persisting them.");
```

Or enable them globally:

```csharp
AiAssert
    .Configure(modelClient)
    .WithGlobalRoslynTools();
```

For repositories with multiple solutions or projects, select the workspace explicitly:

```csharp
var result = await AiAssert
    .OnCodebase()
    .WithRoslynTools(options =>
        options.WorkspacePath = "src/MyProduct.slnx")
    .That("Every implementation of IPasswordStore hashes passwords before persisting them.");
```

`WorkspacePath` accepts a `.slnx`, `.sln`, or `.csproj` path inside the codebase root. When omitted, the package automatically discovers a workspace. The selected workspace is loaded lazily and reused for the assertion run.

Large or multi-targeted solutions can also select an exact source project and target framework:

```csharp
var result = await AiAssert
    .OnCodebase()
    .WithRoslynTools(options =>
    {
        options.WorkspacePath = "src/MyProduct.slnx";
        options.ProjectPath = "src/MyProduct/MyProduct.csproj";
        options.TargetFramework = "net10.0";
    })
    .That("Every override of MessageHandler.HandleAsync preserves cancellation.");
```

`ProjectPath` distinguishes projects that have the same display name, such as `ref` and `src` projects. `TargetFramework` selects one multi-targeted variant. Navigation is scoped to the selected or declaring project and projects that transitively depend on it instead of scanning every document in the solution.

Roslyn runs in an isolated worker process by default. A compiler crash terminates the worker and is reported as a tool error without terminating the assertion process. `IsolateProcess = false` is available for controlled diagnostics, but is not recommended for normal test runs.

## Tools

| Tool | Purpose |
| --- | --- |
| `resolve_symbol` | Resolves a C# type or member to an exact project-aware `symbol_id`. |
| `find_references` | Finds semantic source references to the resolved symbol. |
| `find_callers` | Finds symbols and source locations that call the resolved member. |
| `find_implementations` | Finds implementations of interfaces, interface members, and overridable members. |

`WithRoslynTools()` and `WithGlobalRoslynTools()` also append system instructions describing when and how the model should use these tools. e includes workspace health. `workspace.status = "degraded"` or `results_complete = false` means empty or exhaustive results must not be treated as proof until the project/TFM scope or workspace diagnostics are addressed.