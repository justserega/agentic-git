# Agit

**Agit** (*Agentic Git*) is a worktree-first desktop Git client built for parallel AI-agent development.

## Why Agit?

Traditional Git clients are built around a single working directory: one repository tab, one checked-out branch, one set of local changes.

That workflow breaks down when AI coding agents work in parallel across multiple **Git worktrees**. While several agents are editing different worktrees at the same time, you need to:

- **Switch between worktrees instantly** and see what is changing in each one at a glance.
- **Inspect unmaterialized branches** — browse commits, changed files, and diffs on local and remote branches that aren't checked out anywhere, without touching or disrupting any active worktree.
- **Coordinate work across worktrees** — track incoming and outgoing commits, pull or push branches, merge or checkout into a specific worktree, or spin up a new worktree on demand.

Agit puts worktrees and branches front and center so you can supervise parallel work without constantly switching folders or interrupting running agents.

## Highlights

- **Multi-worktree overview** — open multiple repositories as tabs and switch between `main` and linked worktrees with live uncommitted, incoming (`↓`), and outgoing (`↑`) indicators.
- **Unmaterialized local & remote branches** — inspect any local or remote branch's commit graph, commit details, file tree, and diffs without checking it out.
- **Branch & worktree actions** — create local tracking branches without creating a worktree, open any branch in a new worktree, checkout or merge into a chosen worktree, pull (merge or rebase), push, lock, or remove worktrees.
- **Upcoming & outgoing commits** — dedicated `Upcoming` view for incoming changes, highlighted unpushed commits, and fast commit search (`Ctrl+F`).
- **Quick launchers & themes** — jump straight into Terminal, Explorer, or VS Code for any worktree, with Light and Dark themes.

## Build & Run

Requirements: [.NET 10 SDK](https://dotnet.microsoft.com/) and `git` in `PATH`.

```powershell
dotnet run --project src/Agit/Agit.csproj
```

Release build:

```powershell
dotnet build src/Agit/Agit.csproj -c Release
```
