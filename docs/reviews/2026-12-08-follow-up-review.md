# bc-dockyard: follow-up verification review

**Date:** 2026-12-08 · **Baseline:** `b3fd2af` · **Target (assumed):** `fd78961` (tip of `claude/stoic-keller-7ppjj1` = `2e11e12` "Apply 2026-12-07 review…" + `fd78961` README rewrite)
**Scope:** review only. No repository file was changed.

> **Input gaps (read first).**
> 1. `docs/reviews/2026-12-07-code-review.md` is **not in the repository** (only the 2026-12-05 review is). The 2026-12-05 review reuses the same ID letters with different meanings (its C1 = install TOCTOU; the new code's "C1" = cross-process locking), so it cannot stand in. Only IDs that the fix commit itself annotates in code or tests (W1, W6, C1, C3, C6, C9, C10, M5, P4, K1) plus S1–S4, §13 and §14 (defined by the prompt and D59) can be traced. Every other ID is marked **Not assessable** below. Nothing was guessed.
> 2. `<TARGET_REF>` was not filled in. I used the branch tip `fd78961`. Its CI is green.

---

## 1. Verdict

**Request changes.** The fixes are real and mostly well tested: one target framework, a 5.1-only host, cross-process file locks, stage cleanup, a walk cap, and safe hint text. But the headline host-safety control is defeated by design. One undocumented environment variable both turns off the elevation refusal **and** redirects the PowerShell executable (N1). That is exactly the redirect that decision 2 rejects. Two more problems were introduced: the 5.1-only switch now inherits PowerShell 7's `PSModulePath` (N2), and the server instructions still tell every client that restart and stop accept several containers or `all` (N3). §14 (`setup`/`check`/`uninstall`) was not implemented; D59 defers it.

**Safety contract:** I can't confirm the §0 sentence, because its text is in the missing review and no "safety contract" wording exists in README or `docs/`. The "100 %" wording is gone (0 hits). The elevation part of any such contract is **not** backed today: the refusal can be switched off (N1), and its only test is a source-text grep.

---

## 2. Findings status

"Test" means a test that would fail if the change were removed. I read each test body.

| ID | Status | Evidence | Note |
|---|---|---|---|
| **W1** elevated server | **Partly fixed** | `src/BcDockyard.Mcp/Program.cs:11-19`; test `SourceRulesTests.The_server_refuses_to_run_elevated` (`tests/…/SourceRulesTests.cs:36-43`) | The test only greps `Program.cs` for `WindowsBuiltInRole.Administrator` and `return 3;`, so no behaviour is tested. `BCDOCKYARD_TESTONLY_POWERSHELL_PATH` skips the check (N1). |
| W2–W5, W7 | Not assessable | none | Review text missing. |
| **W6** stage folders left behind | **Fixed** (new issue N6) | `Security/TempFiles.cs:237-267`; `TempFilesTests.Stale_stage_folders_are_removed_and_fresh_ones_stay`, `A_stale_stage_link_is_not_followed_or_deleted` | Behaviour tests. The link test silently returns when symlinks can't be made (`:196-199`). On the elevated CI runner it runs. |
| **C1** cross-process locking / audit | **Fixed** (new issues N4, N5) | `Concurrency/ContainerLocks.cs:52-89`; `ContainerLocksTests.A_second_process_holding_the_same_container_is_reported_as_busy_in_another_session`, `The_file_lock_is_released_with_the_lease`; `AuditLogTests.Two_writers_can_append_to_the_same_daily_file_at_once` | Two `ContainerLocks` over one folder fail without the file lock. A real test. |
| C2, C4, C5, C7, C8, C11, C12 | Not assessable | none | Review text missing. |
| **C3** form failure must not fall back to agent names | **Fixed** | `Selection/ContainerSelectionService.cs` (diff +11/−); `ContainerSelectionServiceTests.A_form_that_cannot_be_shown_closes_the_selection_instead_of_using_the_agents_names` (`:112-124`), `A_protocol_error_from_the_form_also_closes_the_selection` | Behaviour test. |
| **C6** probe with different policy than runner | **Fixed** | `PowerShell/PowerShellHostResolver.cs:154-162, 194-198`; `PowerShellHostResolverTests.The_probe_uses_the_same_policy_arguments_as_the_runner` | Behaviour test (fake launcher records the arguments). |
| **C9** `IsPathRooted` accepts drive-relative paths | **Fixed** | `Options/ServerOptions.cs:89,104,113,128`; `ServerOptionsTests.Paths_must_be_fully_qualified` | |
| **C10** ACL set through a link | **Fixed** | `TempFiles.cs:166-170`; `TempFilesTests.A_link_in_place_of_the_temp_folder_is_refused` | Same silent-skip caveat as W6. |
| M1–M4, M6, M7 | Not assessable | none | |
| **M5** validator regex drift | **Fixed** | `SourceRulesTests.PowerShell_ValidatePattern_regexes_equal_the_server_validators` | |
| P1–P3, P5 | Not assessable | none | |
| **P4** slot wait counted in timeout | **Fixed** | `PowerShellRunner.cs:150-170`; `PowerShellProcessExecutorTests.Waiting_for_a_free_slot_does_not_use_up_the_timeout` (`:170-181`) | `[PowerShellFact]`: runs only where a PowerShell exists (CI). |
| Q1–Q5, I1–I5 | Not assessable | none | |
| **K1** runnable script in the skill | **Fixed** | `skills/bc-dockyard/SKILL.md` (no fenced block); `SkillDocumentTests.The_skill_never_ships_a_runnable_script` (`:60-68`) | |
| K2–K9 | Not assessable as IDs | see §8 below | The prompt's skill checks are done in §8. |
| **S1** one target, `RollForward=Major` | **Fixed** | `Directory.Build.props:5`; `src/BcDockyard.Mcp/BcDockyard.Mcp.csproj:8`; `global.json` 10.0.100; 0 `net11` hits | No test asserts `RollForward`. Acceptable: it's build config. |
| **S2** Windows PowerShell 5.1 only, fixed path | **Partly fixed / regressed** | `PowerShellHostResolver.cs:174-183`; `ServerOptionsTests.The_removed_PowerShell_mode_settings_are_ignored` | The fixed path is correct, but a test-only variable redirects it (N1), and the 5.1 child inherits PowerShell 7 module paths (N2). |
| **S3** forms-only choice and confirmation | **Blocked on verification** | `docs/testing-checklist.md:108-118`: all per-client form rows are empty; D59 says "Not applied: S3" | As instructed, not counted as a defect. The chat path is still live (`Tools/AppTools.cs:198`, `Plans/PlanStore.cs:128`). |
| **S4** one container per state-changing call | **Partly fixed** | Tools: `Tools/JobTools.cs:37-53` (single `container`); requirements.md §3 updated | The server instructions still say restart and stop take several or all (`Hosting/ServerComposition.cs:28`), and a `selectionId` is reusable for 10 min, so "you choose each time" isn't enforced (N3). No test pins single-container behaviour in the instructions. |
| **§13** lean README with "Why this project exists" | **Partly fixed** | `README.md:7-19` has "Problem" and "Why this matters" | Content is present, but the heading isn't the agreed one. 160 lines. The VS Code registration section is outdated (N7). |
| **§14** three-step install via `setup`/`check`/`uninstall` | **Not fixed** | D59: "Not applied: … a setup/check/uninstall subcommand set"; `README.md:87` "Deferred" | This conflicts with accepted decision 5. D59 records a deferral, not a Won't fix. See Open questions. |

**Changes in the diff not tied to an ID** (for you to map against the review): Full Language mode probe (`PowerShellHostResolver.cs:160`); Microsoft apps skipped in the install preview (`Private/Plans.ps1:219-224`) and `installedPublisher` refused in the invariants (`:441`); walk cap of 20,000 entries (`Plans.ps1:5,148-156`); hint text no longer tells the agent to elevate or install (`Private/Common.ps1:59,84`) with a Pester test (`Helpers.Tests.ps1:97`); companies endpoint removed from `get_api_access_info`; safe BcContainerHelper update script (`docs/bccontainerhelper.md:11-20`).

---

## 3. New findings (most severe first)

### N1 🔴 A test-only variable turns off the elevation refusal and redirects PowerShell
- **Location:** `src/BcDockyard.Mcp/Program.cs:11-13`, `src/BcDockyard.Mcp/Options/ServerOptions.cs:103-107`, used at `PowerShell/PowerShellRunner.cs:49-50`.
- **Failure scenario:** Any process running as the user can write `HKCU\Environment\BCDOCKYARD_TESTONLY_POWERSHELL_PATH = C:\Users\me\AppData\Local\x\evil.exe`; no admin needed. The next time the user starts VS Code or a terminal "as administrator" (the case W1 exists for), the server skips the elevation check, because the variable is set, and runs `evil.exe` elevated as its PowerShell host. That is the user-to-admin escalation W1 was meant to close, reachable through one user-level write. Without elevation it's still an undocumented host redirect, which decision 2 rules out ("no `BCDOCKYARD_POWERSHELL`"); only the name changed.
- **Fix (sketch):** never let an environment variable affect the elevation check. Move the host override behind a compile-time switch that release builds never set:
  ```xml
  <!-- tests/…csproj or a Test configuration only -->
  <DefineConstants Condition="'$(BcDockyardTestHooks)'=='true'">$(DefineConstants);TEST_HOOKS</DefineConstants>
  ```
  `#if TEST_HOOKS` around the variable read in `ServerOptions` and around the bypass in `Program.cs`. CI runs `dotnet test -p:BcDockyardTestHooks=true`, while `dotnet pack` and `release.yml` don't. Add a pack-time check (`Test-ToolPackage.ps1`) that the shipped DLL doesn't contain the string `BCDOCKYARD_TESTONLY_POWERSHELL_PATH`.

### N2 🟠 The 5.1 child inherits PowerShell 7's `PSModulePath`, so which BcContainerHelper loads depends on how the client was started
- **Location:** `PowerShell/PowerShellRunner.cs:187-207` and `PowerShell/PowerShellHostResolver.cs:22-35`: `ProcessStartInfo` passes the server's environment through unchanged.
- **Source (verified, Microsoft Learn, *about_PSModulePath*, "Starting Windows PowerShell from PowerShell 7"):** pwsh 7 removes its own module paths only for `powershell.exe` processes it starts **directly**. A Windows PowerShell started through an intermediate process keeps the PS7 paths, and they come before the Windows PowerShell paths. Here the intermediate processes are Node (Copilot CLI), VS Code and this .NET server.
- **Failure scenario:** a user runs `copilot` or `code .` from a pwsh 7 terminal (Windows Terminal's default for many developers), and has BcContainerHelper installed in pwsh 7's CurrentUser scope. That is likely, since the project preferred pwsh 7 until D59. The server's `powershell.exe` then loads BcContainerHelper from `Documents\PowerShell\Modules`, not from the 5.1 install that `docs/bccontainerhelper.md` manages. The same machine loads different versions depending on how the client was launched, and the update script's `Get-InstalledModule … | Uninstall-Module` (5.1) never sees or removes that copy. Microsoft documents a worse case (core modules resolving to PS7 copies, giving `CommandNotFoundException`). **Unverified here:** CI's `dotnet test` step uses the default `pwsh` shell (`.github/workflows/ci.yml:98`) and passes, so the core cmdlets this project uses seem to survive. The BcContainerHelper shadowing is the concrete risk.
- **Fix (sketch):** do what pwsh itself does. Remove the PS7 entries before the child starts, in both `ProcessStartInfo` builders:
  ```csharp
  var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
  var pf   = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
  string[] ps7 = { Path.Combine(docs, "PowerShell", "Modules"), Path.Combine(pf, "PowerShell", "Modules"), Path.Combine(pf, "PowerShell", "7", "Modules") };
  info.Environment["PSModulePath"] = string.Join(';', (info.Environment["PSModulePath"] ?? "")
      .Split(';', StringSplitOptions.RemoveEmptyEntries)
      .Where(p => !ps7.Contains(p.TrimEnd('\\'), StringComparer.OrdinalIgnoreCase)));
  ```
  This keeps the test harness's stub-module entry (`Support/ServerHarness.cs:45`). Add a unit test with a fake PS7-style `PSModulePath`.

### N3 🟠 The server instructions contradict S4, and a `selectionId` is reusable
- **Location:** `Hosting/ServerComposition.cs:28` ("Several containers or all are allowed for status, logs, event log, apps, **restart and stop**"); `Selection/SelectionStore.cs:52-71` (lookup never consumes the snapshot); `README.md:69` ("you choose each time").
- **Failure scenario:** the user says "restart all my containers". The initialize-time instructions, which every client gets, say `all` is allowed for restart. The agent calls `list_containers` once, then calls `restart_container` for each name with the same `selectionId`. The server accepts every call because the snapshot is valid for 10 minutes. The result is N restarts from one list, with no per-container choice, which is what S4 meant to prevent. The tool descriptions say "one container", but the instructions say the opposite, so the model gets conflicting guidance.
- **Fix (sketch):** (a) change line 28 to "…for status, logs, event log and apps. Restart, stop, preview, install and uninstall take one container; call `list_containers` again for each." (b) In `ContainerSelectionService.ResolveAsync`, when `multi == false` and the caller is a state-changing tool, remove the snapshot after a successful resolve (single use). Add a test: a second `restart_container` with the same `selectionId` gets "unknown".

### N4 🟡 A lock-file error leaks the in-process lock until restart
- **Location:** `Concurrency/ContainerLocks.cs:46-58` sets `_owners` **before** the file loop; `:85-88` catches only `IOException`. `Jobs/JobManager.cs:118-125` catches `UnauthorizedAccessException` without releasing.
- **Failure scenario:** the lock folder has a bad ACL (copied profile, redirected `%LOCALAPPDATA%`). Or the open hits a file that another instance is deleting (`DeleteOnClose`; on Windows a delete-pending file fails with access denied, so `UnauthorizedAccessException`; **unverified** whether .NET maps that exact case this way). `TryLockFile` throws, `_owners[name]` stays set, and the files already opened stay open. The first call returns "lock folder cannot be used". Every later call returns "Container 'bcdev' is busy with job 3f…" for a job that never existed, and tells the agent to poll it. That holds until the server restarts.
- **Fix (sketch):** wrap the file loop in `try { … } catch { dispose files; Release(names, owner); throw; }`, or take the file locks first and the in-memory owners second. Add a test with a lock folder that's actually a file, then a second acquire that succeeds.

### N5 🟡 The lock folder follows `BCDOCKYARD_DATA_PATH`, so instances with different values don't serialize
- **Location:** `Hosting/ServerComposition.cs:60`; `docs/configuration.md:13` (documents DATA_PATH as the audit folder only).
- **Failure scenario:** the Copilot CLI entry sets `BCDOCKYARD_DATA_PATH=D:\bcd` and the VS Code entry doesn't. Both servers lock in different folders, and both restart or install on `bcdev` at the same time. The "lock across instances" guarantee only holds by convention.
- **Fix:** derive the lock folder from `%LOCALAPPDATA%` only, not from the setting. Better: drop `BCDOCKYARD_DATA_PATH` altogether (it also helps the settings target, §5).

### N6 🟡 Stage cleanup can delete a running install's stage
- **Location:** `Security/TempFiles.cs:159` (fixed 1 h) and `:249`; `Options/ServerOptions.cs:77` (`BCDOCKYARD_JOB_TIMEOUT_SECONDS` up to 86,400).
- **Failure scenario:** a user raises the job timeout to 3 h for a large dependency install. 70 minutes in, they open a second VS Code window, and its server start runs `CleanStale`. The stage folder's last write time is over an hour old (it was written at the start), so it's deleted while `Publish-BcContainerApp` is still working through it. The job fails partway: some apps published, the rest missing.
- **Fix:** `StaleAfter = max(1 h, JobTimeout + 10 min)`, or have the child hold an exclusive handle on a `stage-*/.lock` file and skip folders whose lock can't be opened.

### N7 🟡 The README's VS Code registration uses the deprecated format and contradicts current VS Code behaviour
- **Location:** `README.md:117-123`; `docs/requirements.md:10` says the opposite ("registered once … so VS Code, Copilot CLI and the Copilot app share it").
- **Source (verified, Context7 `/microsoft/vscode-docs`, `docs/agents/reference/mcp-configuration.md`, release notes v1.140):** VS Code's Copilot harness reads `$COPILOT_HOME/mcp-config.json` or `~/.copilot/mcp-config.json` (`mcpServers` format) directly. The profile `mcp.json` `servers` format is marked **deprecated**, and "the harness doesn't read those files directly" (it only forwards eligible entries). A workspace-root `.mcp.json` is also read (experimental setting). The README only warns about `.vscode/mcp.json`.
- **Failure scenario:** a user follows the README, adds the deprecated `servers` entry **and** runs `copilot mcp add`. VS Code may then show two `bc-dockyard` servers, or ignore the one the README recommends. A repo's `.mcp.json` isn't mentioned as a risk.
- **Fix:** make `copilot mcp add` the single registration for all three clients. Confirm it on the machine and record it in `testing-checklist.md`. Mention `.mcp.json` next to `.vscode/mcp.json`. This alone removes one install step.

### N8 🟡 The README install commands fail or are undefined as written
- **Location:** `README.md:100` (no `--prerelease`, while the only version is `0.1.0-preview.1`), `README.md:129-131` (`Copy-Item skills\bc-dockyard` from an unspecified folder).
- **Failure scenario:** copied literally, `dotnet tool install -g BcDockyard.Mcp --add-source <folder>` finds no stable version and fails. The `--prerelease` note sits in the next paragraph. A `dotnet tool` user has no `skills\` folder: the skill is shipped in the zip only (`.github/scripts/New-ReleaseAssets.ps1:40-43`), and `Test-ToolPackage.ps1` checks `ps/` but not the skill.
- **Fix:** put `--prerelease` in the command while the version is a preview, and say "from the unzipped release folder" for the skill (or ship the skill as its own release asset).

### N9 ⚪ Leftovers of removed paths and stale wording (consistency sweep)
Hits outside CHANGELOG and D-records:

| Location | Leftover |
|---|---|
| `src/BcDockyard/Invoke-BcDockyardOperation.ps1:5` | "pwsh 7.x, fallback Windows PowerShell 5.1" |
| `src/BcDockyard/Private/Plans.ps1:52-53` | "may run on different hosts (fallback policy)" |
| `docs/testing-checklist.md:11` | ".NET SDK 10 or 11" |
| `docs/testing-checklist.md:82` | read-only status "must still call `list_containers`" (contradicts D53) |
| `docs/testing-checklist.md:125` | "does not load in PowerShell 7 or 5.1 … in both" |
| `tests/BcDockyard.Tests/BcContainerHelper.Contract.Tests.ps1:2`, `Docker.Tests.ps1:2`, `.github/scripts/Test-PowerShellStatic.ps1:2` | "PowerShell 7 / 7.6" |
| `src/BcDockyard.Mcp/Tools/JobTools.cs:13-14`, `ContainerTools.cs:14`, `Concurrency/ContainerLocks.cs:13` | multi-container restart/stop, "every container tool needs its selectionId" |
| `docs/configuration.md:3` | only `~/.copilot/mcp-config.json` (vs README's VS Code section) |
| `docs/configuration.md:13` | DATA_PATH described as the audit folder only (it also holds locks) |
| `skills/bc-dockyard/SKILL.md:81, 119` | update steps are "in the bc-dockyard README on the release page". They're in `docs/bccontainerhelper.md`, and README isn't a release asset. |
| `src/BcDockyard/Public/Get-BcDockyardApiInfo.ps1:54` | "-SkipCertificateCheck (PowerShell 7)": user-facing and acceptable, listed for completeness |

No hits for `net11`, `BCDOCKYARD_POWERSHELL` (outside a negative test), `BCDOCKYARD_DATA_DIR` (outside a negative test), `100 %`. `confirmBy`/`"chat"` are still live by design while S3 is blocked. `-Scope CurrentUser` appears only in the CI helper `Install-PinnedModule.ps1`.

### N10 ⚪ The elevation test doesn't test behaviour
`SourceRulesTests.cs:36-43` only checks that two strings exist. **Fix:** move the check into `static bool ShouldRefuse(Func<string,string?> env, bool isAdmin)` and unit-test it, including "the test variable does not bypass it in release builds" once N1 is fixed.

### N11 ⚪ `SkillDocumentTests` doesn't assert the safety rules the prompt requires
It doesn't check the elevation rule (SKILL.md:13), what `-Fix` grants (:89), the form-retry cap (:27, :61) or the single-container rule (:49). **Fix:** four `Assert.Contains`-style anchors.

### N12 ⚪ The walk cap counts after each directory is read in full
`Private/Plans.ps1:151-156`: `Get-ChildItem` reads a directory completely before `$visited` is checked, so one flat folder with 10⁶ entries is still read in full. It's bounded by the preview timeout (120 s). **Fix:** use `[IO.Directory]::EnumerateFileSystemEntries` (streaming) or leave it as is and document it.

---

## 4. Host-touch inventory (rebuilt from code)

All run as the interactive user. "Elevated" is meant to be impossible (W1), but see N1.

| # | Action | Where | Started by | Bounds |
|---|---|---|---|---|
| 1 | Elevation check, exit 3 | `Program.cs:11-19` | server | Skipped when `BCDOCKYARD_TESTONLY_POWERSHELL_PATH` is set (N1) |
| 2 | Start `powershell.exe` (probe) | `PowerShellHostResolver.cs:22-35, 174-198` | server | Path from `SpecialFolder.Windows` + `System32\WindowsPowerShell\v1.0`; cwd = install folder; `-NoProfile -ExecutionPolicy Bypass`; 90 s; kill tree. Environment inherited (N2) |
| 3 | Start `powershell.exe -File <ModulePath>\Invoke-BcDockyardOperation.ps1` | `PowerShellRunner.cs:187-207` | server | Allowlist of 12 operations (`Invoke-BcDockyardOperation.ps1:30-45`); `MaxParallel` (1-16); timeout per call or job; kill tree; stdin request; result file ≤ 8 MB. `ModulePath` can be set via `BCDOCKYARD_MODULE_PATH` (absolute; user-level redirect, accepted) |
| 4 | Start `docker.exe` (early check) | `ServerOptions.cs:110-125` → `DockerLocator` | server | `BCDOCKYARD_DOCKER_PATH`, else first `docker.exe` on an **absolute** PATH entry; a user-writable PATH entry earlier in PATH can redirect it (documented, `docs/security.md:73`) |
| 5 | `docker` via PATH, BcContainerHelper (start, stop, restart, publish, install, uninstall, unpublish) | PS module | child | Allowlist, one container per job (tools), per-container locks, plan fingerprint, no Microsoft apps, no data deletion |
| 6 | Create `%TEMP%\bc-dockyard`, **rewrite its ACL** (protected, user-only) on every start | `TempFiles.cs:162-202` | server | Refuses a reparse point at that path |
| 7 | Write and delete `bcdockyard-*.json` result files | `PowerShellRunner.cs:186, 255`; `TempFiles.cs:207-235` | server/child | Deleted in `finally`; stale files (>1 h) deleted at start |
| 8 | Create `stage-<guid>\<n>\*.app` copies, then delete them | `Plans.ps1:77-101`; `Invoke-BcDockyardInstall.ps1:33-56` | child | ≤ 50 files, ≤ 512 MB each, ≤ 2 GB total; `Directory.Delete` doesn't follow junctions |
| 9 | Delete stale `stage-*` folders | `TempFiles.cs:239-267` | server, at start | Age > 1 h (N6), skips reparse points, prefix-matched only |
| 10 | Create `locks\<sha16>.lock` (`DeleteOnClose`, exclusive) | `ContainerLocks.cs:77-88` | server | Under `BCDOCKYARD_DATA_PATH` (N5); released by the OS when the process dies |
| 11 | Append and delete `audit\audit-YYYYMMDD.jsonl` | `AuditLog.cs:32, 117-150` | server | Redacted; 30-day retention; files matching the pattern only |
| 12 | Read: folder walk for `.app` files | `Plans.ps1:144-165` | child | Local drive only, no UNC or network, no links, ≤ 20,000 entries (N12), skips `.alpackages` |

**Checks requested by the prompt:**

| Check | Result |
|---|---|
| Elevation refused by server and every subcommand | Server: yes, but bypassable (N1). Subcommands: none exist (§14 not built). |
| No downloads or elevation hints aimed at the agent | Pass. Hints and skill address the user (`Common.ps1:59,84`; SKILL.md:13,81,89; test `Helpers.Tests.ps1:97`). README/docs elevation steps are for the user, which is expected. |
| Safe BcContainerHelper update steps | Pass. `docs/bccontainerhelper.md:11-20`: `$ErrorActionPreference='Stop'`, empty-version guard, install before removal, keep filter. Doesn't touch PS7-scope copies (see N2). Documentation only, no test. |
| Stage cleanup and walk cap | Pass with N6 and N12. |
| Lock across instances | Pass with N4 and N5. |
| Fixed PowerShell path | Path is fixed (not PATH, not a user folder), but redirectable via the test-only variable (N1). Module resolution follows the inherited `PSModulePath` (N2). |

---

## 5. Metrics

| Metric | Before (`b3fd2af`) | After (`fd78961`) | Target | Note |
|---|---|---|---|---|
| Lines prod / test (`*.cs *.ps1 *.psm1 *.psd1`, excl. `reference/`, lock files; tests = `tests/`) | 6,720 / 7,156 | **6,490 / 7,223** | 5,000–5,400 / 5,300–5,800 | Prod −230 (−3.4 %); ~1,100–1,500 above target. Largest: `JobManager.cs` 516 (D59 kept its multi-step loop "to limit churn"), `Plans.ps1` 514, `PowerShellRunner.cs` 504, `AppTools.cs` 407. Prod includes `.github/scripts/*.ps1`. |
| CI matrix legs | 2 TFMs × 2 shells | **1** (`ci.yml`: no matrix, windows-latest, 5.1) | 1 | ✓ |
| User settings | 9+ | **7** documented (`docs/configuration.md:7-13`) + 2 undocumented test-only | 3 | ✗ See Open questions. |
| Paths to choose a container | n/a | **3**: form; `selectionId` + names; names/`all` without selection (read-only, D53) | 1 | Read-only names are accepted (D53); for state changes it's form or `selectionId` (2). |
| Confirmation paths | n/a | **3**: form; chat; form→chat downgrade (`PlanStore.cs:128`) | 1 | Blocked on S3 verification. |
| Install steps (README, clean Win 11) | — | **6** + 2 elevated prerequisites | 3 (2 via nuget.org) | See §7. |

New parameters, settings or abstractions that don't clearly serve the user: `BCDOCKYARD_TESTONLY_POWERSHELL_PATH` (N1), and `BCDOCKYARD_DATA_PATH` now also controls lock placement (N5). No new tool parameters.

---

## 6. Install as a user (README literally, clean Windows 11)

| # | Step | Issue |
|---|---|---|
| P1 | Install BcContainerHelper in Windows PowerShell 5.1, **as administrator** (`docs/bccontainerhelper.md:9-20`) | Needs elevation. On a clean Win 11, PowerShellGet 1.0.0.1 has to bootstrap the NuGet provider; whether `-Force` covers that without a prompt is **unverified**. |
| P2 | `Check-BcContainerHelperPermissions -Fix`, **elevated** | Needs elevation; grants and risks are documented (`docs/bccontainerhelper.md:28-36`). |
| P3 | .NET SDK 10+ (or the zip) | Listed. |
| 1 | Download the release, verify `SHA256SUMS.txt` | No command shown for the verification (`Get-FileHash` is the obvious one). |
| 2 | `dotnet tool install -g … --add-source <folder>` | Fails without `--prerelease` (N8). |
| 3 | `copilot mcp add bc-dockyard -- bc-dockyard` | Needs Copilot CLI, which isn't listed under "Before you start". |
| 4 | VS Code registration | Deprecated format; probably unnecessary (N7). |
| 5 | Copy the skill (×2 with Claude Code) | Source folder undefined for the tool route (N8). |
| 6 | Restart the clients | — |

Update and uninstall are documented (`README.md:136-139`). Uninstall is manual and has five parts. With N7 fixed (one `copilot mcp add`) and the skill in a known place, the flow becomes **install → register → copy skill** (3 steps) without any new subcommand.

---

## 7. Skill (`skills/bc-dockyard/SKILL.md`) checks

| Check | Result | Test? |
|---|---|---|
| No fenced `powershell` / `ps1` block | ✓ (no fenced blocks at all) | ✓ `SkillDocumentTests.cs:66` |
| Elevation rule | ✓ `:13`, `:91` | ✗ (N11) |
| What `-Fix` grants | ✓ `:89`: "Docker and hosts-file access, which equals administrator rights" (shorter than the doc; acceptable) | ✗ |
| Cap on form retries | ✓ `:27` "call the tool again once"; `:61` "once more; if it fails again, stop" | ✗ |
| Matches S3 | Consistent with the current (unchanged) form/chat state | n/a |
| Matches S4 | ✓ `:39-40, :49` | ✗ |
| ≤ 250 lines | ✓ 119 | ✓ `:56` |
| No repository paths | ✓ | ✓ `:55` (but `:81` points to "README on the release page", N9) |

---

## 8. Build and CI (`gh api`, REST)

**`fd78961`** (CI run 48039051442, push, **success**):

| Check | Conclusion |
|---|---|
| dotnet | success |
| pester (Windows PowerShell 5.1) | success |
| contract | success |
| powershell-static | success |
| secret-scan (gitleaks, full history) | success |
| CodeQL `analyze (…)` | **skipped** (repo private, no GHAS) |

**`2e11e12`**: same set, all success, CodeQL skipped; Dependabot runs succeeded.

Not run here: no .NET or Pester run in this Linux container, as instructed. `[PowerShellFact]` tests run only where a PowerShell exists (CI).

---

## 9. Verification

**Verified, and how**
- Code and tests: read directly at `fd78961`; `git diff b3fd2af..fd78961`.
- CI: `gh api repos/…/commits/<sha>/check-runs` and `actions/runs?head_sha=`.
- Line counts: `git ls-files` filtered and `wc -l`, at both commits.
- PSModulePath behaviour (N2): Microsoft Learn, *about_PSModulePath* (powershell-7.6), section "Starting Windows PowerShell from PowerShell 7".
- VS Code config files and keys (N7): Context7 `/microsoft/vscode-docs` (`docs/agents/reference/mcp-configuration.md`, `api/extension-guides/ai/mcp.md`, release notes v1.140).

**Unverified, and how you can check it on your machine**

| Item | How to check |
|---|---|
| N1 bypass | In an **elevated** pwsh, run `$env:BCDOCKYARD_TESTONLY_POWERSHELL_PATH="$env:windir\System32\WindowsPowerShell\v1.0\powershell.exe"; bc-dockyard`. Expected today: it starts (no exit 3). |
| N2 | Install a different BcContainerHelper version in pwsh 7 (`Install-Module BcContainerHelper -Scope CurrentUser`). Start `copilot` once from pwsh 7 and once from cmd or the Start menu. Compare the stderr line `PowerShell host: …; BcContainerHelper <ver>`. |
| `WindowsPrincipal.IsInRole(Administrator)` returns false for a UAC-filtered admin token and true when elevated | Run `bc-dockyard` normal vs elevated (without the variable); expect exit 3 only when elevated. |
| `SpecialFolder.Windows` can't be redirected by environment variables | Start the server with `SystemRoot`/`windir` overridden in its `env` block, then check the logged host path. |
| N4 exception type on a delete-pending lock file | Two servers, a tight loop of `stop_container` on one container; look for "busy with job" naming an unknown job. |
| Client form support (S3) | `docs/testing-checklist.md` §"Results to record", rows 2-5. |
| VS Code reads `~/.copilot/mcp-config.json` | After only `copilot mcp add`, VS Code: *Chat: Open Customizations → MCP Servers*, then make one tool call. |
| NuGet provider bootstrap with `Install-Module -Force` on clean 5.1 | Fresh Windows 11 VM, elevated 5.1, run `docs/bccontainerhelper.md:11-20`. |

---

## 10. Open questions (your decisions)

1. **Missing review file and target.** Commit `docs/reviews/2026-12-07-code-review.md` and confirm `<TARGET_REF>`. 40-odd IDs stay "Not assessable" until then. *Recommendation:* do it, then re-run only step 2 of the method against this report.
2. **§14 vs decision 5.** D59 defers `setup`/`check`/`uninstall`; decision 5 accepted it. *Recommendation:* if the manual test confirms VS Code reads `~/.copilot/mcp-config.json` (N7), don't build the subcommands (YAGNI). `copilot mcp add` already writes the client config with merge semantics you don't have to own. Record that as a Won't-fix D-record. Ship the skill as a release asset so install is 3 steps.
3. **Settings 7 → 3.** *Recommendation:* keep `BCDOCKYARD_DOCKER_PATH`, `BCDOCKYARD_JOB_TIMEOUT_SECONDS`, `BCDOCKYARD_LOG_LEVEL`. Drop `MODULE_PATH` (redirect surface; the install folder is fixed), `DATA_PATH` (fixes N5), `MAX_PARALLEL` and `TIMEOUT_SECONDS` (fixed values; no user story needs them).
4. **Enforcing S4 server-side.** Making `selectionId` single-use for state-changing tools (N3b) is a behaviour change, not a re-argument of S4. *Recommendation:* yes. It's the only thing that makes "you choose each time" true without forms.

---

## 11. Prioritised action list

1. **N1:** remove the environment-variable bypass of the elevation check and the host redirect from release builds; add a pack-time string check. Make the elevation check unit-testable (N10).
2. **N2:** remove PS7 module paths from the child's `PSModulePath` in both `ProcessStartInfo` builders; add a test.
3. **N3:** fix the server instructions (`ServerComposition.cs:28`); make `selectionId` single-use for state-changing tools; add a test.
4. **N4:** release in-process owners and opened files on any lock-file exception; add a test.
5. **N5 + settings:** fix the lock folder to `%LOCALAPPDATA%\bc-dockyard\locks`; decide on the settings cut (Q3).
6. **N6:** tie the stage stale age to `JobTimeout`, or lock-file the stage.
7. **N7 + N8:** README: single `copilot mcp add` registration after the manual check, `--prerelease` in the command, skill source location, `.mcp.json` warning; align `docs/requirements.md:10`.
8. **N9:** sweep the stale text listed; fix SKILL.md:81/119 to point to the real update steps.
9. **N11:** add skill assertions for the elevation rule, `-Fix` grants, retry cap and the single-container rule.
10. Run the manual checklist (records S3 and N7), then decide Q2.
