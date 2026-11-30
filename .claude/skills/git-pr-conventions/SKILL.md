---
name: git-pr-conventions
description: Apply this repository's conventions when naming branches, writing commits, and drafting pull-request titles and English descriptions.
---

# Git, Commit, and Pull Request Conventions

Use this skill when creating or reviewing a branch name, commit message, pull-request title, or pull-request description for ticketing-platform.

This skill defines naming and writing conventions. It does not by itself authorize creating commits, pushing branches, or opening pull requests. Perform those mutations only when the user explicitly asks for them.

## Repository conventions

The repository history establishes these patterns:

- Feature branches use `feat/<kebab-case-name>` (for example `feat/auth-cookie-sessions`); `feature/` is not the usual prefix.
- Commit subjects use Conventional Commits with lowercase types, for example `feat: add users crud with roles` and `chore: initial structure of project`.
- Optional commit scopes appear in lowercase, for example `feat(auth): ...`.
- Earlier PR titles mirrored a commit (`feat: ...`). Use the normalized PR format below for new PRs.

## Branch names

Use this shape:

```text
<type>/<short-kebab-case-name>
```

Choose the prefix from the primary purpose of the work:

| Work | Branch prefix | Example |
| --- | --- | --- |
| New product capability | `feat/` | `feat/auth-cookie-sessions` |
| Bug correction | `fix/` | `fix/session-expiration` |
| Maintenance, dependencies, or tooling | `chore/` | `chore/update-dependencies` |
| Internal restructuring | `refactor/` | `refactor/user-repository` |
| Performance improvement | `perf/` | `perf/session-lookup` |
| Documentation | `docs/` | `docs/agents-guide` |
| Tests only | `test/` | `test/auth-controller` |
| CI workflow changes | `ci/` | `ci/dotnet-build` |

Keep the name lowercase, concise, and separated with hyphens. Describe the outcome or area, not a sentence. Use one branch for one coherent change. If the user asks to create the branch, use `git switch -c <branch-name>` after confirming the intended base; otherwise provide the proposed name without changing Git state.

## Commit messages

Use this shape:

```text
<type>(<optional-scope>): <imperative subject>
```

Rules:

- Write the entire commit message in lowercase, including the type, scope, and acronyms (for example, `api` and `crud`), with no period at the end.
- Write the subject in English and limit the entire commit message to six words maximum, counting the type/scope prefix as one word.
- Start with a concrete imperative verb such as `add`, `fix`, `update`, `extract`, `optimize`, `remove`, or `restore`.
- Keep one logical change per commit. Use a scope only when it makes the affected area clearer.
- Do not use vague subjects such as `changes`, `adjustments`, or `updates` without saying what changed.
- Never add `Co-Authored-By` or any AI attribution trailer.

Use these types:

| Type | Use for |
| --- | --- |
| `feat` | A new user-visible capability or behavior |
| `fix` | A correction to incorrect behavior |
| `chore` | Dependencies, maintenance, generated files, or tooling |
| `refactor` | Internal restructuring without changing behavior |
| `perf` | A performance improvement |
| `docs` | Documentation-only changes |
| `style` | Formatting without behavior changes |
| `test` | Tests or test infrastructure without product changes |
| `ci` | Continuous-integration workflow changes |
| `revert` | Reverting an earlier change |

Examples:

```text
feat: add cookie auth sessions
fix: revoke sessions on delete
chore: update ef core packages
refactor: extract email normalizer
perf: cache active sessions
docs: add agents guide
feat(auth): add logout endpoint
revert: restore users endpoint
```

## Pull-request titles

Use this shape for new PRs:

```text
<Kind> - <imperative summary>
```

The kind is written in English and title-cased, while the summary uses concise sentence case. Map the branch or primary commit type as follows:

| Commit/branch type | PR kind |
| --- | --- |
| `feat` | `Feature` |
| `fix` | `Fix` |
| `chore` | `Chore` |
| `refactor` | `Refactor` |
| `perf` | `Performance` |
| `docs` | `Docs` |
| `style` | `Style` |
| `test` | `Test` |
| `ci` | `CI` |
| `revert` | `Revert` |

Keep the summary imperative, specific, and free of a trailing period. Prefer one primary outcome per PR. Examples:

```text
Feature - Add cookie login with revocable sessions
Fix - Revoke sessions on user delete
Chore - Update EF Core packages
Refactor - Extract email normalizer
Docs - Add agents guide and skills
```

## Pull-request descriptions

Write the description in English. Keep the content factual and use bullets for both the change summary and validation. Never add an AI attribution line. Start from this template:

```markdown
## What was done

- <Completed change>
- <Completed change>

## Validation

- `<command>` — <passed, failed, or not run with a reason>
- `<command>` — <passed, failed, or not run with a reason>
```

For any change to source code, run this validation sequence from the repository root:

```text
dotnet build
dotnet test
```

When the change adds a migration, also run `dotnet ef database update` against the local database (`docker compose up -d` first). When it adds or changes endpoints, list the manual checks that were done (Postman folder or curl flow) with their real outcome.

List each command that was actually run and include its result. Never mark a validation command as passed based only on expectation or a previous run. If a check was not run, say so explicitly instead of presenting the PR as fully validated. Documentation-only changes need no build or tests; say so in the Validation section.

## Working sequence

When preparing a change:

1. Inspect `git status --short --branch` and the diff before choosing a name or writing a summary.
2. Select the branch prefix from the primary purpose and use a concise kebab-case name.
3. Keep each commit atomic and format its subject using Conventional Commits.
4. Run the repository-required validation and record real results in the PR body.
5. Draft the PR title with the `Kind - Summary` format and the body with `What was done` and `Validation` sections.
6. Push or open the PR only when explicitly requested; do not claim that an external action happened if it was only drafted.
