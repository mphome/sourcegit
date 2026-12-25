# AGENTS.md

Rules for AI agents working in this repository.

## Project

This is a personal fork of [SourceGit](https://github.com/sourcegit-org/sourcegit) that adds Subversion support. One application must open both Git repositories and SVN working copies, each in its own tab.

- The SVN work is not contributed upstream.
- The fork regularly merges upstream releases. Keeping those merges cheap is a primary design constraint.
- Current goal, scope and status: `SVN-PLAN.md`. Read it before starting work, and update its status section when a step is finished.
- Branches and upstream updates: `FORK-WORKFLOW.ru.md`.

## Branches

- `svn` is the product branch. All SVN work happens here.
- `master` is an exact copy of `upstream/master`. Never commit to it.
- `fix/...` branches hold single fixes for upstream and start from `upstream/develop`. They must not contain SVN code.
- Never rebase or force push `svn`. Never push to `upstream`.
- Commit or push only when the user asks.

## Public repository

This fork is public. Never put the following into code, tests, documentation or commit messages:

- credentials, tokens, internal server names or repository URLs;
- names, paths, code or data from the user's work projects;
- output captured from a real working copy.

Write test fixtures by hand, with invented names such as `src/app.txt` and `https://svn.example.com/repo`.

## Isolation from upstream code

- Put SVN code in new files with the `Svn` prefix, under the existing folders (`src/Commands/Svn/`, `src/Models/Svn/`, `src/ViewModels/Svn/`, `src/Views/Svn/`).
- In upstream files, add only short hooks that call SVN code. Do not reformat, rename, move or clean up upstream code.
- Do not change `Repository`, `WorkingCopy` or `Histories` view models and views for SVN needs.
- Do not introduce a common Git/SVN provider abstraction. Share the display models and controls, not the version-control logic.
- Before finishing, review the list of touched upstream files and justify each one:

  ```powershell
  git diff --stat --diff-filter=MDR upstream/master
  ```

## SVN semantics

- SVN is the authority for SVN behavior. Do not force Git concepts onto it.
- A changelist is not a staging area. A file belongs to at most one changelist, and a commit takes its current content. Never present changelists as staged or unstaged changes.
- LazySVN2, the user's earlier terminal client, is the behavior reference. Ask the user for the checkout path. Port its rules, not its UI structure.
- Run `svn` with `--non-interactive`. Use `--xml` wherever the command supports it; never parse localized text output when XML is available.
- Pass arguments through `ProcessStartInfo.ArgumentList`, not a concatenated string. Put `--` before paths, and escape a path containing `@` with a trailing `@`. Exception: `svn diff` takes the path unescaped, see `SVN-PLAN.md`.
- Do not run commands that change a working copy or a repository unless the current step in `SVN-PLAN.md` includes them.
- Test write commands only against a disposable local repository created with `svnadmin create`. Never test them against the user's working copies.

## Code

- .NET 10, Avalonia 11, CommunityToolkit.Mvvm. Follow `.editorconfig` and the style of neighbouring files.
- English for identifiers and code comments.
- XAML uses compiled bindings: set `x:DataType` on every view and data template.
- Release builds use Native AOT and trimming. Avoid reflection-based code such as `XmlSerializer`; use `XmlReader` or `XDocument`.
- Run `svn` off the UI thread and update bound properties through `Dispatcher.UIThread`.
- Reuse existing theme resources and controls instead of adding new styles.
- Prefer simple, explicit code. Do not add abstractions for later stages.

## Build and checks

From the repository root:

```powershell
git submodule update --init --recursive
dotnet build src/SourceGit.csproj
dotnet run --project src/SourceGit.csproj
```

- Upstream has no test project. SVN parsers must have tests in this fork's own test project.
- A successful build is not proof that the UI works. State clearly what was checked in the running application and what was not.
- The user checks the UI. Do not use computer use or take screenshots; finish with a short manual checklist instead.
- After changing an upstream file, check that an ordinary Git repository still opens and shows its changes.

## Working with the user

- Reply in the language of the user's request. Keep technical terms in English.
- The user is an experienced .NET developer but new to Avalonia and to maintaining forks. Explain decisions in those areas briefly.
- Give context, an example and options with every question.
- Keep one short plan. Update `SVN-PLAN.md` instead of creating new plan or status files.
