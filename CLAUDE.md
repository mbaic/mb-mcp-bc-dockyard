# bc-dockyard agent instructions

C# MCP server (.NET 10) that wraps BcContainerHelper through a non-interactive PowerShell child process, for GitHub Copilot.

## Source of truth

- `docs/requirements.md`: scope, excluded operations, production-readiness rules. Do not improvise scope; if it conflicts with reality, stop and ask.
- `docs/decisions.md`: numbered decisions (D1..). Record verified API findings here before relying on them. Never guess API names (MCP C# SDK, .NET, BcContainerHelper).
- `docs/tools.md`, `docs/security.md`, `docs/testing-checklist.md`: tool surface, security model, manual real-container checklist.
- `reference/Admin.Containers.AsMenu.ps1` is read-only reference logic. Port from it, never modify it, never `git add` it.

## Build and test

```powershell
dotnet restore --locked-mode
dotnet build -c Release --no-restore -p:BcDockyardTestHooks=true   # test hooks: only test builds, never pack/release (D60)
dotnet test -c Release --no-build
./.github/scripts/Invoke-PesterSuite.ps1 -Suite unit -ResultPath ./pester.xml   # run on Windows PowerShell 5.1
```

CI (`.github/workflows/ci.yml`) runs the same on windows-latest with Windows PowerShell 5.1, plus PSScriptAnalyzer, gitleaks, CodeQL. `-Suite contract` checks BcContainerHelper's surface (`contract-drift.yml`). Re-run only failed tests.

## Hard rules

- Stdout belongs to the MCP SDK. Nothing else writes to it; log to stderr. PowerShell runs only as a child process.
- Never implement an excluded operation (see requirements.md), not even as a stub.
- Mutating tools and previews require server-enforced container selection (`list_containers`, show the numbered list, ask the user, pass `selectionId` and the verbatim answer). Never pick a container yourself. Read-only tools may take names or `all` (D53).
- PowerShell stays 5.1-compatible, saved as UTF-8 with BOM, CRLF in the working tree.
- Simplicity first: no new parameters, settings or mechanisms unless they clearly serve the user. Small single-purpose functions; comments explain why.
- Lockfiles (`packages.lock.json`) are committed; dependency bumps regenerate them.

## Line endings and files

- `.gitattributes`: `*.ps1 *.psm1 *.psd1 *.cs` are `eol=crlf` in the working tree and LF in the blob; everything else is `text=auto`. Do not fight it.
- To normalize a file, do it once with a small python script (read bytes, replace `\r\n` with `\n`, then re-encode as needed). Never chain `sed` edits: a second pass produces `\r\r\n`.
- Check a BOM with `head -c3 file | xxd`; `.ps1/.psm1/.psd1` must start with `EF BB BF`.
- Never `git add` `reference/` or any `bin/` or `obj/`. Stage files by name, not `git add -A`.
- Gitleaks scans every branch and all history: no secret-looking strings in fixtures or tests, not even fake ones. Build fake values at runtime or use obvious placeholders.

## Workflow

- No pull requests. Work on a feature branch, push, wait for all CI checks green, squash, fast-forward `main` (fetch first). The next step starts from updated `main`. `main` is protected: required checks, no force pushes.
- Before each phase, list ambiguities and wait for the owner's answer.
- Each change ends with green local tests and green CI. Report concisely: result first, then test results and open questions.
