# AiAssertions.DeltaReview

**AiAssertions.DeltaReview** checks whether a pull request introduces a violation of a requirement or makes an existing violation worse.

## Getting started

Install the package in your test project and use your existing model client.

```shell
dotnet add package AiAssertions.DeltaReview
```

Generate a patch from the common ancestor of the branches to the commit you are testing.

```shell
git diff origin/main...HEAD > ../changes.patch
```

Build an agent from the patch file.

```csharp
using AiAssertions;
using AiAssertions.DeltaReview;

var agent = AiAssertionAgent
    .CreateBuilder(client)
    .BuildForDeltaReviewFromFile("../changes.patch");

var result = await agent.VerifyThat("Students must never be able to modify their own marks.");
```

If you already have the Git diff as a string, use `BuildForDeltaReview(diff)`.

You can reuse the agent for multiple requirements against the same checkout.

**Suppose the application already lets students edit their own marks.**

| What the PR changes                                       | Full review | Delta review |
|-----------------------------------------------------------|-------------|--------------|
| Changes some other aspect, not related to marks           | Failed      | Passed       |
| Lets students edit marks through another endpoint         | Failed      | Failed       |
| Removes the last way for students to edit their own marks | Passed      | Passed       |

> [!NOTE]
> Delta review only evaluates changes within the configured codebase root. If no changes fall within that scope, the assertion passes without calling the model.

## Performance

In our benchmarks, Delta review was up to **12× faster** than full review and used **94% fewer tokens**.

See [Benchmarks](docs/BENCHMARKS.md) for the methodology and detailed results.
