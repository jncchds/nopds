---
name: improvements-orchestration
description: "NOPDS improvements series (T1-T9, v0.1.6): orchestrator ids, user decisions, progress of tasks"
metadata:
  type: feedback
---

Run with the `orchestrate-tasks` skill. Docs in `docs/orchestration/` on branch `improvements` (worktree `.claude/worktrees/v0.2-series`), draft PR #2 to main; never merge it.

**User's decisions (2026-12-25):** build everything on the improvement list; Send to Kindle is available only when mail settings are filled in.
**Why:** the user asked to "orchestrate this dev and do everything".
**How to apply:** one worker per task, in the order of plan.md; briefs written when each task starts. Related: [[nopds-versioning]], [[run-mjs-output-condenser]]

## Progress
- 2026-12-25: plan, common.md and T1 brief pushed; draft PR #2 opened.
- 2026-12-25: T1 started, branch task/01-reading-fixes.
- 2026-12-25: T1 merged (18a7c43), PR tests run in `.github/workflows/tests.yml`. Real KOReader not tried. For T6: MOBI with one huge section opens slowly (11-40 s). For T9: npm reports 17 advisories (2 critical).
- Disk is tight (5 GB free on 2026-12-25; acopy's e2e stack was running): check df before each task.
- 2026-12-25: T2 started.
- 2026-12-25: T2 merged (fecfb7e). For T4: every change of title, authors or series must set Book.SearchText with SearchWords.TextOf. Migration takes ~2 min on 500k books. Telegram bot only compiled.
- 2026-12-25: T3 started.
- 2026-12-25: T3 merged (9f6ed4c). Docker image not built and PDFium not loaded in the runtime image: T9 must check that for amd64 and arm64 in CI without publishing, before the PR is ready. Reader is split into ReaderFrame, useReaderProgress and two readers (T6 builds on it).
- 2026-12-25: T4 started. It waits for the user's OK on the edit form mockup.
- 2026-12-25: T4 merged (47104bf); the user liked the edit form mockup. Edits live in table book_edits and <DataDir>/custom-covers: T9's backup section needs both. External converters that read FB2 etc. directly don't get edits.
- 2026-12-25: T5 started. It waits for the user's OK on a mockup.
- 2026-12-25: T5 merged (e314b0d); the user approved the mockup ("Yes, build it"). ReadingState.Finished only means the position is the end; use BookStatus. The bot's "want to read" button and the file size alignment on list cards were not seen running: T9 looks at both.
- 2026-12-25: T6 started. It waits for the user's OK on a mockup.
- 2026-12-25: T6 worker hit the usage limit at 14:17, respawned at 14:35. User decided: no Readest check or KOReader plugin in this series ("not for now").
- 2026-12-25: T6 merged (618eac8); the user approved the mockup ("Yes, build it"). HTML pages now carry a Content-Security-Policy (SecurityHeaders.cs): nothing from other origins, no inline scripts. Not tried: real phones (long press), Safari, Firefox, CBZ, DOCX and right-to-left books in the reader: T9 opens the last three.
- 2026-12-25: T7 started. It waits for the user's OK on a mockup.
- 2026-12-25: T7 scope grew: the user asked for a Google account (OAuth) as an alternative to SMTP settings ("yes, I want Google OAuth as alternative to SMTP settings"). T8 uses Nopds.Mail (Mailer.Available / Mailer.SendAsync) for both ways.
- 2026-12-25: T7 merged (31f4633); the user approved both mockups. For T9: backup docs must name the Data Protection keys too (without them the mail password and Google connection must be entered again). Not tried: real Google, Gmail, Amazon, Telegram; the steps are in the README.
- 2026-12-25: T8 started. It waits for the user's OK on a mockup.
- 2026-12-25: T8 merged (b80c7a2); the user approved the mockup. Mails about new books need the library's address (PublicUrl) in the mail settings, also with SMTP. Not tried: real Telegram and mail servers.
- 2026-12-25: T9 (last task) started. After its merge: put docs/orchestration/pr-description.md on PR #2, tell the user, and mark the PR ready only when they say so.
- 2026-12-26: T9 merged (318d9ff): the series is complete. PR #2 has the description and stays a draft until the user says "ready"; merging it to main publishes 0.1.6. Open question to the user: soft delete on by default for new libraries (T9 and the orchestrator recommend yes).
