# Agit

**Agit** (*Agentic Git*) is a worktree-first desktop Git client for **Windows and macOS**, built for parallel AI-agent development.

![Agit screenshot](docs/screenshot.jpg)

## Why Agit?

Traditional Git clients are built around a single working directory: one repository tab, one checked-out branch, one set of local changes.

That workflow breaks down when AI coding agents work in parallel across multiple **Git worktrees**. While several agents are editing different worktrees at the same time, you need to:

- **Switch between worktrees instantly** and see what is changing in each one at a glance.
- **Inspect unmaterialized branches** — browse commits, changed files, and diffs on local and remote branches that aren't checked out anywhere, without touching or disrupting any active worktree.
- **Coordinate work across worktrees** — track incoming and outgoing commits, pull or push branches, merge or checkout into a specific worktree, or spin up a new worktree on demand.

Agit puts worktrees and branches front and center so you can supervise parallel work without constantly switching folders or interrupting running agents.

## Focused on Review

You may notice that Agit intentionally omits some classic Git client features — such as manual staging, committing, or interactive rebase. In an agentic workflow, AI agents handle those routine Git operations themselves; Agit is focused on helping you **review their changes quickly and clearly** across every worktree and branch.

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

Installers & auto-update packages ([Velopack](https://velopack.io/)):

```powershell
# Windows (win-x64)
dotnet tool install -g vpk
.\scripts\pack-windows.ps1
```

```bash
# macOS (osx-arm64 / osx-x64)
dotnet tool install -g vpk
./scripts/pack-macos.sh
```

Tagging a release (`git tag v0.2.0 && git push origin v0.2.0`) runs the GitHub Actions workflow to build Windows (`win-x64`) and macOS (`osx-arm64` & `osx-x64`) installers + delta updates and publish them together into a single GitHub Release, which installed copies of Agit check automatically on startup.

## Download

Prebuilt installers for **Windows** and **macOS** are available on the [GitHub Releases](https://github.com/justserega/agentic-git/releases) page.

## Code Signing Policy

Free code signing for Windows builds is provided by [SignPath.io](https://signpath.io/), certificate by [SignPath Foundation](https://signpath.org/). See [CODE-SIGNING-POLICY.md](CODE-SIGNING-POLICY.md) for details on team roles, build provenance, and privacy.

## License

MIT — see [LICENSE](LICENSE).
