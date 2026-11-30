# Git Commit Conventions

::: tip In Short
Code, comments, and documentation are written in Chinese; **Git commit messages are always in English**, following the Conventional Commits format: `type(scope): subject`.
:::

## Why Commit Messages Are in English While Code Comments Are in Chinese

The two serve different audiences. Source code and documentation are written for the maintainers working inside the repository, where Chinese makes internal collaboration faster and clearer. Commit history is public-facing: TenonAdmin ships as NuGet packages for all .NET developers, so `git log` is read by external contributors, downstream consumers, and automated tooling that generates release notes or evaluates semantic versions. Writing every commit message in English keeps that history readable by everyone and reliably parseable by tools.

## Format

```text
type(scope): subject

[optional body explaining motivation or impact, not restating the diff]
```

- `type`: A fixed vocabulary listed below.
- `scope`: Optional. Marks the affected area (module name, package name, or directory). Omit it when a change cuts across areas or has no single clear scope.
- `subject`: Imperative mood, starting with a lowercase letter, no trailing period, stating what changed in a single sentence.

## Allowed `type` Values

Distilled from the repository's real commit history—pick the closest semantic match rather than inventing new types:

| type | Used for |
|---|---|
| `feat` | New features |
| `fix` | Bug fixes |
| `docs` | Documentation-only changes (README, design docs, comment translation, etc.) |
| `refactor` | Internal refactoring that does not alter external behavior |
| `test` | Adding or updating tests |
| `build` | Build outputs and packaging metadata (such as template package icons or READMEs) |
| `ci` | CI/CD pipelines and release workflows |
| `chore` | Maintenance tasks: dependency bumps, ignore rules, regenerated artifacts—nothing affecting features or external behavior |

When you are unsure which type fits, ask what a user can observe: choose `feat` for a new capability, `fix` for corrected behavior, and `refactor` when internal structure changes while external behavior stays the same. Use `test` for test-only changes, `docs` for documentation-only changes, and `build` or `ci` for build mechanics and CI configuration. Do not pick a type purely by file extension: fixing a factual mistake in docs is still `docs`, whereas fixing a defect in a build script is `build` or `fix` depending on the primary intent of the commit.

## Real Examples (from This Repository's History)

```text
fix(web,backend): gate every action button by button-level permission
fix(web): hide permission-gated buttons for users without access
feat: demo mode — block write operations for showcase deployments
feat(notice): targeted delivery + rich notification bell
feat(menu): app-scoped permission-route picker + menu UX cleanup
refactor(web): fold the repeated paged-list mapping into two helpers
test: backfill CRUD/endpoint coverage for untested service areas
build(templates): add package icon and readme to the template package
ci(release): fix OIDC username typo (hu531035580 -> hu53135580)
docs: sync READMEs to zh-CN baseline, log 0.1.0 features
```

Key takeaways:

- `scope` can name a single module (`web`, `notice`, `menu`) or a comma-separated list (`web,backend`). When a change genuinely spans both sides, list both rather than forcing it into one.
- Omit `scope` and write `type: subject` directly when there is no single clear scope or the change is repository-wide (such as translating docs across the repo or adding a cross-cutting capability).
- `subject` may use dashes, colons, or parentheses for brief clarification, but it should still read as a single sentence rather than multiple compound sentences.

## When to Write a Body

Add a body only when a one-line `subject` cannot capture the **motivation** or **impact** of the change, for example:

- A fix addresses a subtle security issue and needs to explain the trigger conditions and blast radius.
- A change spans coordinated updates across layers (such as frontend/backend field renames or configuration migrations) where future maintainers need the rationale behind the decision.

Do not restate the diff—the diff already shows which lines changed. Use the body for context that cannot be inferred from the diff alone. Routine small changes such as style tweaks or single bug fixes do not need a body; a clear `subject` line is enough.

## Common Mistakes

::: warning What to Avoid
- Writing commit messages in Chinese (even when code comments are in Chinese, commits must be in English).
- Capitalizing the first letter of `subject` or ending it with a period (follow Conventional Commits: lowercase start, no trailing period).
- Packing unrelated changes into a single commit under a vague `type` (such as combining a `feat` and an unrelated `fix`). Split them into separate commits by intent.
- Using invented `type` values absent from the repository's history (such as `update` or `change`). Those cases are already covered by `feat`, `fix`, and `refactor`; extra words only fragment the history.
:::
