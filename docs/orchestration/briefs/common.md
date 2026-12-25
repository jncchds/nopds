# Rules for every NOPDS improvements worker session

This task is one of a series (T1 to T9). An orchestrator session runs them one at a time, each in its own worker session. Follow this file for the whole task. **The repository is public**: no personal data, tokens, host names or session ids in the files you commit. (The `Claude-Session` line that your commit attribution asks for is fine.)

## Read first
- `docs/orchestration/plan.md`, `docs/orchestration/notes/`, `docs/orchestration/reports/` (earlier tasks), approved mockups in `docs/orchestration/mockups/`.
- Your global `~/.claude/CLAUDE.md`: stay inside `/mnt/git/nopds`, built-in tools before scripts, noisy commands through `node ~/.claude/tools/run.mjs`, never `pkill -f`.

## Git
- Worktree `/mnt/git/nopds/.claude/worktrees/task-NN`, branch `task/NN-<name>`, based on the **local** branch `improvements`: `git worktree add -b task/NN-<name> .claude/worktrees/task-NN improvements`, then EnterWorktree with that path.
- Commit as you go, push your branch at the end. Don't touch `main` or `improvements`, don't open PRs, don't merge.
- **Never start the `Docker image` workflow (`docker.yml`) and never push tags**: both publish images.
- EF migrations only with `dotnet ef migrations add <Name> -p src/Nopds.Infrastructure -s src/Nopds.Infrastructure -o Data/Migrations` (`dotnet-ef` is in `~/.dotnet/tools`). One migration per task at most; never edit an earlier one.
- Version: the whole series is 0.1.6. T1 sets `VERSION` and adds the `## v0.1.6 — <date>` section to `RELEASE_NOTES.md`; later tasks append bullets there and update the date.

## Machine limits
- 4 cores, 2.5 GB RAM, about 13 GB free disk, `/tmp` is a small tmpfs (set `TMPDIR` to a folder on disk for heavy tools). Other projects' containers aren't yours to stop.
- One heavy thing at a time; check `free -m` and `df -h /` first. Build locally only what you changed; run the full suites on GitHub (the tests workflow from T1, triggered by pushing your `task/**` branch), and have that run green before you report.
- Afterwards: `dotnet build-server shutdown`, stop your dev servers and database container, remove containers, volumes and images you created.
- For runtime checks use your own scratch PostgreSQL container and data directory in your worktree's ignored `data/`, on free ports. Never point at an existing database.

## UI work
- Follow `src/Nopds.Web/ClientApp/src/index.css` tokens (paper/ink light, walnut/brass dark) and the existing components. Must work at 390 px and 1280 px, light and dark, by keyboard and touch. All strings in all four locales (uk, en, pl, de); `npm run lint:i18n` passes.
- **Mockups first for new pages, dialogs and panels.** Send them early, as PNG with SendUserFile (display: render): static HTML with the real tokens and realistic data, 1280 px and 390 px, light and dark. Ask the user what to change and iterate until approved. Do the backend while you wait. Commit approved mockups under `docs/orchestration/mockups/<view>/` before implementing the view. Small controls added to an existing view need no mockup.
- Then send screenshots of the real view, same widths and themes.

## Quality bar
- Every endpoint checks access through `Scope` / `Visible(...)`: library access and private uploads apply on the web, in OPDS and in the bot.
- Focused changes, existing code style and line endings, tests for new logic, nothing broken in OPDS URLs or existing settings.
- New dependencies: only when they earn it, licence compatible with GPL-3.0, working on linux-x64 **and** linux-arm64 in the existing Docker image. Don't copy code from other projects.

## Finishing
1. Write and commit `docs/orchestration/reports/task-NN.md`: branch and commits; what was built; endpoints and pages; test numbers; what was verified at runtime and what was only compiled; decisions; what's open.
2. Push the branch; tests workflow green.
3. SendMessage a short report to the orchestrator named in your start prompt. Do the same when you stop because you're blocked. Find it with ListAgents or reply to its message.
4. Then check it is alive: `claude agents --json | jq '.[] | select(.id=="<id>")'`. Only if it is missing, or its state isn't working, idle or blocked, or the send failed, resume it: `~/.claude/skills/start-code-session/start.sh /mnt/git/nopds --resume <session id> "Report from <your name>: <report>"`. Never resume it while it's running.
5. Leave your worktree, branch and session in place; the orchestrator cleans up after the merge.
