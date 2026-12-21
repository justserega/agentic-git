# Agit

**Agit** (*Agentic Git*) is a fast, worktree-first desktop Git client built with **Avalonia 12 (Fluent 2)** and **.NET 10** for parallel AI-agent and multi-worktree development workflows.

## Features

- **Worktree-first workspace** — open multiple repositories as tabs and monitor all active worktrees (`main` + linked worktrees) with live dirty, incoming (`↓`), and outgoing (`↑`) badges.
- **Local branches & worktree actions** — inspect any local branch without switching, or right-click to `Checkout` / `Merge` into a chosen worktree, `Pull`, `Push`, or delete branches.
- **Incoming & outgoing commits** — dedicated `Upcoming` incoming commits table, highlighted unpushed outgoing commits, compact branch/merge graph, and full commit details modal (author vs committer, cherry-pick origin, trailers, branches).
- **Non-blocking & lightweight** — async Git CLI execution (`GIT_OPTIONAL_LOCKS=0` on read-only commands so it never blocks active coding agents), file tree view, and virtualized live diff viewer.
- **Quick actions** — one-click Terminal, Explorer, and VS Code launchers, single-instance window activation, Light & Dark Fluent 2 themes.

## Build & Run

Requirements: [.NET 10 SDK](https://dotnet.microsoft.com/) and `git` in `PATH`.

```powershell
dotnet run --project src/Agit/Agit.csproj
```

Release build:

```powershell
dotnet build src/Agit/Agit.csproj -c Release
```

Run tests:

```powershell
dotnet test tests/Agit.Tests/Agit.Tests.csproj
```
