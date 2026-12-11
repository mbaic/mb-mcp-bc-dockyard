# Code review: bc-dockyard MCP server, PowerShell module and Agent Skill

Date: 2026-12-05 · Scope: `src/BcDockyard.Mcp` (C#, MCP stdio server), `src/BcDockyard` (PowerShell module and runner), `tests/`, `.github/workflows`, `docs/`, `skills/bc-dockyard/SKILL.md` · Baseline: commit `708a33d` · Branch: `claude/funny-hypatia-54xv3p`

## Verdict

**Request changes → addressed in this branch; two design points still need an owner decision.**

The codebase is above average for an MCP server: allowlisted operations instead of a script surface, argument lists instead of command strings, JSON over stdin, preview → apply with fingerprinted single-use plans, selection snapshots, redaction, audit log, SHA-pinned actions, lock files, SBOM. That foundation is real, not decoration.

But "security we cannot negotiate" was not met at baseline. The review found **one integrity hole in the core state-changing path** (the install publishes a file other than the one it verified), **secrets that leaked through the redactor** (SAS signatures, credentials in URLs, GitHub/Slack/OpenAI/AWS tokens), **binary planting exposure** through inherited working directories and relative `PATH` entries, and a **misleading security claim in the docs** about Docker. All of these are fixed in this branch with tests. Two further points are structural, not bugs: the `selectionId` mechanism proves less than the docs imply, and every call pays for a fresh PowerShell process plus a BcContainerHelper import. They are documented below with a recommendation, not silently changed.

| | Count |
|---|---|
| Critical / high findings fixed | 6 |
| Medium / low findings fixed | 7 |
| Findings reported, not changed (need decision or larger work) | 23 |
| Skill findings fixed | 11 |
| Tests added or extended | 13 (xUnit 9, Pester 3, skill contract 1) |
| xUnit result after changes (Linux, net10.0) | 269 / 269 passed |

---

## 1. Critical and high issues (all fixed)

| # | Area | File | Issue | Severity |
|---|---|---|---|---|
| C1 | Integrity (TOCTOU) | `src/BcDockyard/Public/Invoke-BcDockyardInstall.ps1`, `Private/Plans.ps1` | Apply hashed the `.app` files for the fingerprint, then later passed the **original path** to `Publish-BcContainerApp -skipVerification`. Anything that rewrites the folder between the check and the publish (a running build, a sync client, another user) gets unverified bytes published, with `skipVerification` also disabling signature checks. The fingerprint gave a false sense of "what you previewed is what gets installed". | 🔴 Critical |
| C2 | Secret leakage | `src/BcDockyard.Mcp/Security/Redactor.cs` | Probed with realistic strings, the redactor passed through: Azure SAS `sig=` values, `scheme://user:password@host` credentials, `ghp_…`/`github_pat_…`, `xox?-…` Slack tokens, `sk-…` API keys and `AKIA…` AWS key ids. These appear in BC container logs, event logs and BcContainerHelper output (artifact URLs with SAS are routine in BC). Output goes to the model and to the audit log. | 🔴 Critical |
| C3 | Binary planting | `PowerShellRunner.cs`, `PowerShellHostResolver.cs` | Child processes (`pwsh`, `powershell`, probes) inherited the server's working directory. MCP clients commonly start servers in the open workspace, i.e. a possibly untrusted repository. On Windows the current directory is part of DLL and executable search for several cases; PowerShell module/profile resolution relative to CWD is a further vector. | 🟠 High |
| C4 | Binary planting | `PowerShellHostResolver.cs` | `pwsh` discovery accepted relative `PATH` entries (`.`, `tools`), resolved against that same untrusted CWD. Docker discovery (D33) already rejected them; the two were inconsistent. `ContainerLister` used `Path.IsPathRooted`, which accepts `\foo` and `C:foo` (drive-relative) as "rooted". | 🟠 High |
| C5 | Integrity (race) | `src/BcDockyard/Public/Get-BcDockyardInstallPlan.ps1` | The preview read the manifest (`Get-AppJsonFromAppFile`) and hashed the file separately. A file rewritten in between yields a plan whose shown app id/version does not match the fingerprinted bytes. | 🟠 High |
| C6 | Documentation overclaim | `docs/security.md`, `docs/configuration.md` | Docs stated Docker is started only from a pinned path. True for the server's own `docker ps`; **false** for the PowerShell child, where BcContainerHelper calls `docker` through `PATH`. A security document that overstates a control is itself a finding: reviewers and users make decisions on it. | 🟠 High |

### Fixes

- **C1 (D46).** `Invoke-BcDockyardInstall` now creates a private stage folder (`%TEMP%\bc-dockyard\stage-<guid>`, one sub-folder per file so the file name is preserved for BcContainerHelper), copies each file, **hashes the copy**, compares with the plan fingerprint, and publishes the copy. The stage is removed in `finally`. The publish loop moved to `Invoke-BcDockyardInstallActions` (Private), which refuses to publish anything without a verified copy (`No verified copy of …`). Tests: published paths are the stage copies with the original file names, the stage is removed; an original rewritten after the check still publishes the verified bytes.
- **C2 (D48).** Three new patterns, all `RegexOptions.NonBacktracking` with timeout: `[?&]sig=…`, `scheme://user:secret@` (keeps scheme/user/host, masks only the secret), and a prefixed-token set. Idempotence preserved (`IsMasked`). Tests include the idempotence case and build token fixtures from parts so the repository itself does not trip secret scanners.
- **C3/C4 (D47).** Every `ProcessStartInfo` sets `WorkingDirectory = AppContext.BaseDirectory`; a source-rule test fails the build if a new `ProcessStartInfo` appears without it. `pwsh` discovery skips entries that are not `Path.IsPathFullyQualified`, normalises with `GetFullPath` and ignores malformed entries; `ContainerLister` uses the same check. Test with a relative `PATH` entry that contains a fake `pwsh`.
- **C5.** The preview hashes before and after reading the manifest and throws a plain-words error if they differ ("changed while the preview was reading it…"). Pester test with a mock that rewrites the file during the read.
- **C6.** `security.md` and `configuration.md` now say exactly what is pinned (the server's own `docker` start) and what is not (BcContainerHelper in the child, via `PATH`); listed as a residual risk.

---

## 2. Medium and low issues fixed

| # | Category | File | Issue → fix |
|---|---|---|---|
| M1 | Correctness | `Tools/AppTools.cs` | If the client cancelled the apply call while the confirmation form was open, the plan stayed marked "used" and the user had to preview again although nothing ran. → `OperationCanceledException` releases the plan, then rethrows (D51). |
| M2 | Performance / agent UX | `Tools/JobTools.cs` | `get_job_status` returned immediately, so agents poll in a tight loop and burn the 30/min rate limit during a multi-minute restart, then fail on the rate limit. → long poll: waits up to the job wait (20 s) for a running job (D49). Test proves it waits and returns still-running. |
| M3 | Auditability | `Security/AuditLog.cs`, `Jobs/JobManager.cs`, `AppTools.cs` | Audit `started` records for install/uninstall contained only a `planId`; plans live in memory only, so the audit could not answer "what was installed". → `plan` field with the plan's summary lines (redacted, capped at 110) (D50). |
| M4 | Robustness | `AppTools.cs`, `Summaries.cs` | JSON from the runner was consumed with `GetInt32`/`GetString` on assumed shapes; a changed or partial result throws `InvalidOperationException` deep in formatting and surfaces as a generic error. → `TryGetInt32`, `ValueKind` checks, preview shape check requires the `summary` array, non-string reasons handled. |
| M5 | Maintainability | `Selection/McpElicitationPrompter.cs`, `AppTools.cs` | The rule "client supports form elicitation" was written twice with slightly different logic. → one `SupportsForms(McpServer)` used by both. |
| M6 | Diagnostics (false positives) | `Redactor.cs`, `Get-BcDockyardApiInfo.ps1` | The bare word `pass` in the secret-key list masked `Compass:`, `Bypass:`, `passed: 5 of 5`, and the API note `NavUserPassword: use Basic…` came out as `[REDACTED]`, destroying exactly the information the tool exists to give. → `pass(?:word|wd|phrase)`; notes reworded; regression tests. Over-redaction is not "safe": it hides diagnostics and trains users to bypass the tool. |
| M7 | Hygiene | `reference/Admin.Containers.AsMenu.ps1`, `Tools/ContainerTools.cs` | Index held CRLF against `.gitattributes` (`*.ps1 eol=crlf` normalises to LF in the index) → perpetual dirty tree on checkout; renormalised in a separate line-ending-only commit. Stale "Phase 3" doc comment replaced. |

---

## 3. Findings reported, not changed

These are either design decisions that belong to the owner, or changes too large to fold into a review branch without a plan. Each has a recommendation.

### 3.1 Security

| # | File | Finding | Recommendation |
|---|---|---|---|
| S1 | `Selection/*`, `Validation/InputValidator.cs` | **`selectionId` proves only that `list_containers` was called recently.** Without form elicitation the agent can pass any listed name or `all=true`; the server cannot tell whether a human chose. The docs present it as a user-choice control. It is an existence/freshness check plus an agent-discipline nudge. | Say so in `security.md` (partly done in the residual-risk list). Decide: keep it as an existence check and rely on form elicitation + the client's tool approval for real consent, or drop the second mandatory round-trip for read-only tools when the user named exactly one listed container. Recommended: keep for state-changing tools, relax for read-only. |
| S2 | `AppTools.cs` (D45) | Form → chat downgrade is **fail-open**: any error showing the form makes the server tell the agent to ask in chat, i.e. confirmation drops to the model's word. | Downgrade only on a capability/"method not found" error, not on every exception; audit `confirmDowngraded=true`. |
| S3 | `Private/Plans.ps1:459` | `Publish-BcContainerApp -skipVerification` always. Unsigned and tampered apps are accepted. C1 narrows the window but signature verification is the stronger control. | Make it a plan property derived from the preview (signed apps → verify; unsigned dev apps → skip, shown in the preview and the form). |
| S4 | `PowerShellRunner.cs:266` | `-ExecutionPolicy Bypass`. Machine/user GPO policy still wins, so on hardened machines the runner fails; elsewhere unsigned module code runs. | Sign the module and runner in the release, use `AllSigned`/`RemoteSigned`; document GPO behaviour. |
| S5 | `PowerShellRunner.cs`, `PowerShellHostResolver.cs:74` | Children are killed by tree on timeout/cancel, but if the server process dies abruptly (client crash) children survive. | Assign children to a Windows Job Object with `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`. |
| S6 | `PowerShellRunner.cs:445` | `ReadLineAsync` on child stdout/stderr has no line-length bound; a child printing a multi-GB line without newline is unbounded memory. Tail is bounded by count, not by bytes. | Read with a bounded buffer or truncate lines at, say, 8 KB. |
| S7 | `Redactor.cs:50-54` | `Jwt` and `PrivateKeyBlock` are not `NonBacktracking`, while the class comment says linear time is guaranteed. Both have timeouts and a timeout fails closed (the whole text is withheld), which is correct, but no test covers that path. | Switch `Jwt` to `NonBacktracking` (no lookarounds); for `PrivateKeyBlock` verify lazy-quantifier support or correct the comment; add a test for the withheld path. |
| S8 | `InputValidator.cs:169` | `all=true` bypasses `MaxContainers` (20), which only applies to the explicit list. | Apply the cap to the resolved set as well. |
| S9 | `Confirmation form` | The form shows counts ("Install 3 apps"), not app names/versions. The user consents to something they cannot see in the dialog. | Put the first N summary lines (already computed for M3) into the form message. |
| S10 | repo root | No `LICENSE` file / `PackageLicenseExpression` in the nupkg. Blocks the planned public release and corporate intake. | Add before going public. |

### 3.2 Performance

| # | File | Finding | Recommendation |
|---|---|---|---|
| P1 | `PowerShellRunner.cs` | **Dominant cost: a new PowerShell process plus `Import-Module BcContainerHelper` per container per call** (seconds each). `get_container_status all` on 5 containers = 5 imports. | Batch multi-container read-only calls into one runner process (the runner already loops); later, a warm host pool. Biggest latency win available. |
| P2 | `PowerShellRunner.cs:219-224` | The per-container timeout includes the wait for a free slot (`MaxParallel=2`). With `all` and many containers, later items time out without having run. | Start the timeout after the slot is acquired; bound queue wait separately. |
| P3 | `PowerShellRunner.cs:115-144` | Fallback retries **every** read-only failure on Windows PowerShell 5.1, including deterministic domain errors (container not found / not running). Doubles latency, and three such errors flip the session to 5.1 for all later calls. | Runner returns an error kind (domain vs host); retry only host failures. |
| P4 | runner, `ToolContext`, `ToolResults` | Output is redacted up to three times and JSON is parsed/re-serialised several times. | Redact once at the output boundary; keep `JsonNode` through the pipeline. |
| P5 | module + `ContainerLister` | 3+ `docker ps` per call (Assert, state map, C# check). | Pass the C# snapshot state into the runner. |

### 3.3 Correctness and maintainability

| # | File | Finding | Recommendation |
|---|---|---|---|
| R1 | `Jobs/JobManager.cs:296-358` | `JobStep` fields are mutated without the lock while snapshots are read under `_gate`. Torn reads are unlikely to matter for enums but it is a data race by definition. | Mutate steps under the lock or make steps immutable records replaced atomically. |
| R2 | `Hosting/StartupService.cs:56`, `JobManager.cs:90` | Shutdown (e.g. the client reloads its MCP config) cancels and kills a running install/restart after 10 s. An install interrupted mid-publish leaves the container in an unknown state. | Do not kill state-changing jobs on shutdown, or give them a longer grace period; audit `interrupted`. |
| R3 | module | `Invoke-BcDockyardWithSessionRetry` catches all errors; if `Remove-BcContainerSession` itself fails, the original error is lost. | Catch only session errors; preserve the first exception. |
| R4 | `Plans/PlanStore.cs:53-57` | At 20 plans, eviction prefers "used" plans, which includes a plan whose confirmation form is still open. The apply still works (it holds the plan object), but if the user declines, `Release` finds nothing and a new preview is needed. Minor. | Evict only plans that are used *and* finished (track "applied" separately from "reserved"). |
| R5 | rate limiter | Polling counts against the 30/min limit (mitigated by M2). | Exempt `get_job_status`/`list_jobs` or give them a separate bucket. |
| R6 | `PowerShellHostResolver` | `TryParseVersion` uses a dense expression that is hard to read. | Rewrite plainly (cosmetic). |

### 3.4 Standards, CI and supply chain

| # | Finding | Recommendation |
|---|---|---|
| Q1 | Release workflow builds and publishes without running the Pester and contract tests. | Make release depend on the CI test job (or `needs:` the same job). |
| Q2 | No build provenance attestation (`actions/attest-build-provenance`); private-repo limitation today. | Add when the repository becomes public; keep `SHA256SUMS` + SBOM meanwhile. |
| Q3 | CycloneDX tool installed with `--add-source`, so nuget.org is still consulted. | Pin by version and use a tool manifest + lock. |
| Q4 | `setup-pwsh76` resolves "latest 7.6.x" at run time and takes the hash from the same release. | Pin the exact version and hash in the workflow. |

---

## 4. What looks good

- **Narrow surface.** Allowlisted operations; no generic "run PowerShell" tool; parameters validated before any process starts; `ArgumentList` only (a test forbids `.Arguments =`); stdout reserved for MCP (test).
- **Preview → apply** with SHA-256 fingerprints, single-use plans with a 10-minute lifetime, blocked plans for Microsoft apps and dependants, and a state re-check before apply.
- **Defence in depth on output**: untrusted content is labelled, redaction runs with timeouts and `NonBacktracking`, temp files are ACL-restricted.
- **Job model** with per-container locks, bounded jobs, and a synchronous wait that hides jobs for fast operations.
- **Tests as contracts**: source-rule tests, the skill-vs-server contract test, and fallback-policy tests are exactly the kind of guard rails that keep a security posture from eroding.
- **Supply chain basics**: SHA-pinned actions, lock files, gitleaks, SBOM, checksums.
- **Docs and decision log** are unusually complete; most findings above could be traced to a recorded decision, which made the review faster.

---

## 5. Agent Skill review (`skills/bc-dockyard/SKILL.md`)

Reviewed against Anthropic's skill authoring best practices (platform.claude.com, read 2026-12-05) and the formats already verified in D43 (GitHub Copilot CLI, VS Code, Claude Code). The Agent Skills specification site (agentskills.io) and the MCP specification site were not reachable from the review environment; points that depend on them are marked.

| # | Finding | Severity | Change |
|---|---|---|---|
| K1 | Description started "Use for…": not third person and led with *when* instead of *what*. The description is the only text the model sees when deciding to load the skill. | 🟠 High | Rewritten: "Inspects and operates local Business Central (BC) Docker containers … Use when … Not for …". Test added. |
| K2 | No negative triggers. "BC" requests about SaaS environments, remote servers or AL compilation would load the skill and steer the agent into container tools. | 🟠 High | "Not for BC online (SaaS) environments, remote servers or compiling AL." |
| K3 | "Call `get_job_status` with it until the job is done": with the old immediate return this is a tight loop that hits the 30/min rate limit during a multi-minute restart. | 🟠 High | Matches M2: each call waits up to 20 s, call again directly, no pauses, no loops on rate limit. |
| K4 | No rule against re-calling apply after a declined form. Agents "helpfully" retry. | 🟠 High | "If the result says `cancelled` … do not call the apply tool again unless the user asks." |
| K5 | No rule against automatic retry of state-changing tools or parallel apply calls. | 🟠 High | Both added. |
| K6 | Time-sensitive "Available in v1" line. | 🟡 Medium | Removed (guidance: no time-sensitive content). |
| K7 | A menu-key column and "tell the user to use the BC Container Admin menu script" for unavailable features: the script is not shipped with the skill or the release, so the agent sent users to something they do not have. | 🟡 Medium | Removed. |
| K8 | Link to `docs/tools.md` in the repository. The skill is installed by copying its folder; the link is dead for every user. References must be inside the skill folder and one level deep. | 🟡 Medium | Removed; test forbids repository paths. |
| K9 | `excludeMicrosoft` listed without its default or when to change it. | 🟢 Low | "set false only when the user asks for Microsoft apps". |
| K10 | No environment requirement stated. | 🟢 Low | `compatibility:` frontmatter (Windows, Docker with Windows containers, BcContainerHelper, server connected). *Field taken from the Agent Skills specification from memory, not re-verified; unknown fields are ignored by clients.* |
| K11 | Opening sentence did not say that all tools belong to one MCP server, nor forbid working around missing features with shell commands. | 🟢 Low | Added. |

**Deliberately not changed:**

- **Fully qualified tool names** (`ServerName:tool_name`, recommended by the Anthropic guidance). Clients prefix MCP tools differently (`mcp__bc-dockyard__list_containers` in Claude Code, other forms in Copilot), so a qualified name is wrong for at least one supported client, and the contract test keys on bare names. One sentence now ties all tools to the bc-dockyard server instead.
- **`references/` folder.** The skill is 99 lines; splitting adds a file read for no gain (KISS).
- **Evaluations.** The guidance recommends at least three evaluation scenarios. These need a running client and a Windows host with containers; added to the recommendation list rather than faked. Suggested set: "restart bcdev" (must list and ask), "install from folder, user declines" (must not re-apply), "what's wrong with my BC online sandbox" (must not load / must decline).

---

## 6. Changes in this branch

| File | Change |
|---|---|
| `src/BcDockyard.Mcp/Security/Redactor.cs` | SAS, URL user-info, prefixed-token patterns; `pass` narrowed. |
| `src/BcDockyard.Mcp/PowerShell/PowerShellHostResolver.cs` | Fully qualified `PATH` entries only; explicit working directory for probes. |
| `src/BcDockyard.Mcp/PowerShell/PowerShellRunner.cs` | Explicit working directory for the runner child. |
| `src/BcDockyard.Mcp/Tools/ContainerLister.cs` | `IsPathFullyQualified` for Docker discovery. |
| `src/BcDockyard.Mcp/Selection/McpElicitationPrompter.cs` | Single `SupportsForms` rule. |
| `src/BcDockyard.Mcp/Tools/AppTools.cs` | Plan released on cancel; tolerant JSON handling; plan summary passed to the job/audit. |
| `src/BcDockyard.Mcp/Tools/JobTools.cs` | `get_job_status` long poll. |
| `src/BcDockyard.Mcp/Tools/Summaries.cs`, `ContainerTools.cs` | Tolerant parsing; stale comment. |
| `src/BcDockyard.Mcp/Security/AuditLog.cs`, `Jobs/JobManager.cs` | `plan` in the audit `started` record. |
| `src/BcDockyard/Private/Plans.ps1` | `New-BcDockyardStageFolder`, `Copy-BcDockyardAppToStage`, `Invoke-BcDockyardInstallActions` (publishes verified copies only). |
| `src/BcDockyard/Public/Invoke-BcDockyardInstall.ps1` | Stage, hash copies, publish copies, clean up in `finally`. |
| `src/BcDockyard/Public/Get-BcDockyardInstallPlan.ps1` | Hash before and after manifest read. |
| `src/BcDockyard/Public/Get-BcDockyardApiInfo.ps1` | Notes reworded so redaction does not garble them. |
| `skills/bc-dockyard/SKILL.md` | Rewritten (section 5). |
| Tests | `RedactorTests` (+3 theories, 9 cases), `PowerShellHostResolverTests` (+1), `SourceRulesTests` (+1), `SimplicityTests` (+1), `AppToolsSmokeTests` (audit plan), `SkillDocumentTests` (third person, no repo paths), `Install.Tests.ps1` (+3). |
| Docs | `security.md` (corrected Docker claim, new controls, residual risks), `configuration.md`, `tools.md`, `README.md`, `CHANGELOG.md`, `decisions.md` (D46–D52). |
| `reference/Admin.Containers.AsMenu.ps1` | Line endings renormalised (separate commit, no content change). |

---

## 7. Verification

| Check | Result |
|---|---|
| xUnit, Linux, net10.0, pwsh 7 on PATH (includes server harness and skill contract tests) | **269 passed, 0 failed** |
| Pester, Linux | Baseline failures unchanged (Windows-only paths); the 3 new install tests need Windows and pass in CI (next row) |
| Windows CI, run 47522214429 on `f22d754`: dotnet net11.0 and net10.0, Pester on pwsh 7 and Windows PowerShell 5.1 (includes the 3 new install tests), contract tests, PowerShell static analysis, gitleaks full history | **All 9 jobs passed** |

**Not verified here:**

- net11.0 builds and all Windows-specific behaviour (staging under `%TEMP%`, ACLs, `Publish-BcContainerApp` with staged paths) — Windows CI only; a manual run on a machine with BC containers (`docs/testing-checklist.md`) is still required before release.
- agentskills.io (`compatibility` field) and the MCP specification site were unreachable from the review environment; MCP SDK behaviour was checked against the SDK version in the lock file, not the live spec.
- The real-world effect of the skill rewrite on agent behaviour (needs the evaluations in section 5).

## 8. Recommended next steps, in order

1. Owner decision on **S1** (what `selectionId` is for) and **S2** (fail-open downgrade). Both are small code changes once decided.
2. **P1** batching of multi-container calls: the largest user-visible latency improvement.
3. **S3/S4** signature verification and signed scripts before the public release, together with **S10** (licence) and **Q1–Q4**.
4. **R2** shutdown behaviour for state-changing jobs.
5. Write the three skill evaluations and run them in Claude Code and Copilot CLI.

---

## 9. Follow-up: implemented after the review (same day)

The owner accepted the recommendations for S1, S2 and the release items. Implemented on `main` after this report:

| Finding | Decision | Change |
|---|---|---|
| S1 `selectionId` semantics | D53 | Read-only tools accept named containers or `all` without a `selectionId`, checked against the live container list; state-changing tools and previews still require the list and the user's choice. |
| S2 fail-open form-to-chat switch | D54 | Switch only when the client cannot show forms (not advertised, `MethodNotFound`, `MissingRequiredClientCapability`); audited as `confirmationDowngraded`; every other form error fails closed and the next apply shows the form again. |
| S10 no licence | D55 | MIT `LICENSE`, `PackageLicenseExpression`, licence in the zip, checked by `Test-ToolPackage.ps1`. |
| Q1 release without the full suite | D55 | `ci.yml` is reusable; the release job needs it. |
| Q3 SBOM tool could come from nuget.org | D55 | NuGet config with the verified local folder as the only source. |
| Q4 "latest 7.6.x" in CI | D55 | PowerShell 7.6.10 pinned by version, SHA-256 and Microsoft Authenticode signature. |

Still open from section 3: S3–S9, P1–P5, R1–R6 and Q2.

