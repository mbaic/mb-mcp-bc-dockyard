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

A manual **dry run** (Actions, Release, Run workflow, `dry_run` true) builds all assets and uploads them as the artifact `release-assets-dry-run` without a release or tag; use it to check the pipeline at any time.

The release is a **GitHub release only** (nupkg, zip, SBOM, checksums). Nothing is published to nuget.org while the repository is private. The workflow `.github/workflows/release.yml` runs when a `v*` tag is pushed; it never creates a tag itself.

**Gate: do not tag until the owner's real-container test (`docs/testing-checklist.md`, sections 1 to 5) has passed and its findings are fixed.**

1. [ ] Manual test passed; the results table is filled in and its findings are recorded in `docs/decisions.md` (per-client elicitation behaviour, `type` written by `copilot mcp add`, app-info property names).
2. [ ] `CHANGELOG.md`: move `[Unreleased]` entries under the new version and date.
3. [ ] Set the version to the release version (for example `0.1.0`) in **both** `src/BcDockyard.Mcp/BcDockyard.Mcp.csproj` (`Version`) and `src/BcDockyard.Mcp/.mcp/server.json` (`version`). The release script refuses to run if they differ from the tag.
4. [ ] Push to `main`; CI green on all jobs (net10.0, Windows PowerShell 5.1).
5. [ ] Create and push the tag `vX.Y.Z` on that commit (`git tag vX.Y.Z; git push origin vX.Y.Z`). A version with a hyphen (`0.1.0-rc.1`) becomes a pre-release.
6. [ ] Release workflow green. The release contains: `BcDockyard.Mcp.<version>.nupkg`, `bc-dockyard-win-x64.zip` (with `skills\bc-dockyard`), `bc-dockyard.cdx.json` (CycloneDX SBOM) and `SHA256SUMS.txt`.
7. [ ] Verify on a clean machine: download the assets, check `SHA256SUMS.txt` (`Get-FileHash`), then `dotnet tool install -g BcDockyard.Mcp --add-source <folder>` and `copilot mcp add bc-dockyard -- bc-dockyard`; also start the zip's `BcDockyard.Mcp.exe` once.
8. [ ] Code signing: not part of v1 (decision: unsigned binaries, checksums and SBOM instead); revisit before a public release.
9. [ ] Bump the version on `main` to the next preview (`X.Y.(Z+1)-preview.1`) in both files.

Refreshing the pinned SBOM tool (`CycloneDX` in `.github/pins.psd1`): download the new nupkg, compute its SHA-256, update version, URL and hash together.

Refreshing the pinned PowerShell (`PowerShell` in `.github/pins.psd1`): take the version from the PowerShell release notes and the MSI's SHA-256 from that release's `hashes.sha256`, update version, asset and hash together. CI also requires a valid Microsoft signature on the MSI.
