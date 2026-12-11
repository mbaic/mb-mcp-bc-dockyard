# Security policy

BC Dockyard is a local MCP server that can stop, restart and change apps in Business Central Docker containers, so security reports are taken seriously.

## Reporting a vulnerability

Please **do not open a public issue** for security problems.

Use GitHub's private vulnerability reporting: open the repository's **Security** tab, choose **Report a vulnerability**, and describe the issue, the affected version and how to reproduce it. If that option is not available yet, contact the repository owner through GitHub and ask for a private channel; do not post details publicly.

You can expect an acknowledgement within a few days. Fixes are released as a new patch version and listed in `CHANGELOG.md`.

## Supported versions

Only the latest released version is supported. There is no release yet (pre-1.0 development).

## Scope notes

- The server uses stdio only and has no network listener.
- Intended trust model and mitigations: see `docs/security.md`.
- Out of scope: vulnerabilities in Docker, BcContainerHelper, PowerShell, .NET or Business Central themselves (report those to their vendors).
