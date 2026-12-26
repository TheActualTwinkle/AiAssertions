# AiAssertions.Roslyn

**AiAssertions.Roslyn** adds C# code navigation to [AiAssertions](../../README.md).

The agent can find every implementation of an interface, see who calls a method and check where a type is used.

## Getting started

Install the package in your test project.

```shell
dotnet add package AiAssertions.Roslyn
```

Pass your model client to `AiAssertionAgent.CreateBuilder` and call `WithRoslynTools()`.

```csharp
using AiAssertions;
using AiAssertions.Roslyn;

var agent = AiAssertionAgent
    .CreateBuilder(client)
    .WithRoslynTools()
    .Build();

var result = await agent.VerifyThat(
    "Every implementation of IPasswordStore hashes passwords before storing them.");
```

In this example, the agent can use Roslyn to find the implementations of `IPasswordStore` and then read their source code to check how each one stores passwords.

## Including types

If you already know which types the agent should look at first, use `IncludeType`.

```csharp
var agent = AiAssertionAgent
    .CreateBuilder(client)
    .IncludeType<PasswordRegistrationService>()
    .IncludeType("MyApp.Security.PasswordValidator")
    .Build();

var result = await agent.VerifyThat("Passwords are validated before registration.");
```

Use `IncludeType<T>()` when your test project references the type.

You can also pass a name without referencing the type. `IncludeType("PasswordValidator")` matches both `PasswordValidator` and `PasswordValidator<T>` in any namespace.

For partial types, the agent looks for all files containing a declaration. It includes up to `20` files in the first request, with up to `30,000` characters per file.
It can still explore the rest of the codebase.

> [!NOTE]
> You can use `IncludeType` without calling `WithRoslynTools()`. Finding declarations only requires parsing C# files, so Roslyn doesn't load a workspace.

## Configuring Roslyn

By default, Roslyn looks for a solution or project under the codebase root. If your repository contains several solutions, you can select one explicitly.

```csharp
var agent = AiAssertionAgent
    .CreateBuilder(client)
    .WithCodebaseRoot("src")
    .WithRoslynTools(options =>
    {
        options.WorkspacePath = "MyProduct.slnx";
        options.ProjectPath = "MyProduct/MyProduct.csproj";
        options.TargetFramework = "net10.0";
    })
    .Build();
```

| Property          | Description                                                          | By Default               |
|-------------------|----------------------------------------------------------------------|--------------------------|
| `WorkspacePath`   | The `.slnx`, `.sln` or `.csproj` file to load.                       | Automatic discovery      |
| `ProjectPath`     | The C# project to use when resolving symbols and looking for usages. | Inferred from the symbol |
| `TargetFramework` | The target framework to use for a multi-targeted project.            | Automatic                |
| `IsolateProcess`  | Runs Roslyn in a separate worker process.                            | `true`                   |

Both paths are relative to the codebase root. You can also use absolute paths inside that root.

Use `ProjectPath` to distinguish projects with the same name, such as `App/Shared.csproj` and `Contracts/Shared.csproj`. Roslyn searches the selected or declaring project and the loaded C# projects that depend on it, directly or indirectly.

Roslyn loads the workspace on the first navigation call and reuses it for the rest of the assertion.

> [!NOTE]
> If the worker crashes, the agent receives a tool error and the test process keeps running. Set `IsolateProcess` to `false` only when you need to debug Roslyn in the test process.

## Available tools

`WithRoslynTools()` registers four tools and adds instructions on when to use them.

| Tool                   | Example                                                |
|------------------------|--------------------------------------------------------|
| `resolve_symbol`       | Which `IPasswordStore` does this requirement refer to? |
| `find_references`      | Where is `IPasswordStore` used?                        |
| `find_callers`         | Which methods call `IPasswordStore.SaveAsync`?         |
| `find_implementations` | Which classes implement `IPasswordStore`?              |

The agent calls `resolve_symbol` first and passes the resulting `symbol_id` to the other tools. This lets Roslyn distinguish symbols with the same name.

`find_implementations` also works with interface members and members that can be overridden.

## Workspace diagnostics

If the agent misses an implementation you expected it to find, enable execution tracing and check which workspace Roslyn loaded.

```csharp
var agent = AiAssertionAgent
    .CreateBuilder(client)
    .WithRoslynTools()
    .WithExecutionTrace()
    .Build();

var result = await agent.VerifyThat(
    "Every implementation of IPasswordStore hashes passwords before storing them.");

foreach (var call in result.ExecutionTrace!.Entries.OfType<AiAssertionToolExecutionTraceEntry>())
{
    if (call.Error is not null)
        Console.WriteLine(call.Error);

    if (call.Result is { ValueKind: System.Text.Json.JsonValueKind.Object } output &&
        output.TryGetProperty("workspace", out var workspace))
        Console.WriteLine(workspace);
}
```

Check `workspace.loaded_from` first. If Roslyn loaded the wrong solution or project, [configure the workspace](#configuring-roslyn) explicitly.

| `workspace.status` | What happened                                                       |
|--------------------|---------------------------------------------------------------------|
| `healthy`          | Roslyn loaded the workspace without failures or exclusions.         |
| `scope_restricted` | Roslyn excluded projects or source files outside the codebase root. |
| `degraded`         | Roslyn reported a failure while loading the workspace.              |

Exclusions don't increase `workspace.failure_count`. If both a failure and an exclusion occur, the status is `degraded` and `workspace.diagnostics` reports both.

For example, suppose you limit the agent to `App`, which references `Shared` outside the root. The agent can still verify how `App` calls a service.
If it needs the implementation in `Shared` to decide, the agent is instructed to return an inconclusive verdict. Check `result.MissingEvidence` when you get `NotDetermined`.

> [!IMPORTANT]
> When `results_complete` is `false`, an empty result doesn't prove that a symbol has no usages. If `resolve_symbol` finds no match, it reports `scope_restricted` or `workspace_degraded` depending on the workspace status.

Results can also span multiple pages. When `has_more` is `true`, the agent needs to read the next page before drawing conclusions about all matches.
