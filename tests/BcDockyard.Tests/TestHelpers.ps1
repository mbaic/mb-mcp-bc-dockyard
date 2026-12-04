# Shared helpers for the BcDockyard Pester tests (stubs for BcContainerHelper and docker are added in Phase 1).
$script:RepoRoot = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$script:ModuleRoot = Join-Path $script:RepoRoot 'src\BcDockyard'
