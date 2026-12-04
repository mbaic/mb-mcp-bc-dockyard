# Release checklist

## Before going public

The repository stays private until everything is production-ready and tested. Complete every item first.

- [ ] Full-history secret scan is clean (`secret-scan` job green; run gitleaks locally over all branches and tags as well).
- [ ] No internal names, customer names, hostnames or local paths in docs, code, workflow files or git history. If history contains any, rewrite or start a clean history before publishing.
- [ ] A licence file is chosen and committed (OSI-approved), and dependency licences are checked (plan 13.7).
- [ ] `README.md` is complete (what, prerequisites, install, register via Copilot CLI, tool list, safety model, fallbacks, limitations).
- [ ] `SECURITY.md` is accurate, and **private vulnerability reporting** is enabled in the repository settings.
- [ ] Branch protection for `main` is enabled (see `docs/security.md`): no pull request required, all CI status checks required, no force pushes.
- [ ] **Secret scanning and push protection** are enabled.
- [ ] Make the repository public, then confirm the GHAS-gated workflows run and are green: **CodeQL** and **dependency review** (they switch on automatically for public repositories).
- [ ] Dependabot alerts and security updates are enabled; no open high or critical alerts.
- [ ] Manual testing checklist (`docs/testing-checklist.md`) executed or explicitly marked pending.

## Release

- [ ] `CHANGELOG.md` updated, SemVer version set.
- [ ] CI green on `main` (all jobs, net11.0 and net10.0, PowerShell 7.6 and 5.1).
- [ ] Package id and publishing target (NuGet.org or a private feed) decided; `.mcp/server.json` name/version correct; `dotnet tool install -g BcDockyard.Mcp` and `copilot mcp add bc-dockyard -- bc-dockyard` verified from the published package.
- [ ] Release build is deterministic; SBOM (CycloneDX or Microsoft.Sbom.Tool) and SHA-256 checksums are attached to the release, together with the nupkg and the self-contained zip `bc-dockyard-win-x64.zip` (plan 13.7, 8.1).
- [ ] Code signing: optional for v1; document the decision.
