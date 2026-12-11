# Exact versions and hashes pinned for CI (supply-chain control, see docs/security.md).
# Refresh deliberately: the weekly contract-drift workflow reports when BcContainerHelper moves.
@{
    Pester            = '6.2.0'
    PSScriptAnalyzer  = '1.25.0'
    BcContainerHelper = '6.1.21'
    Gitleaks          = @{
        Version = '8.30.1'
        Asset   = 'gitleaks_8.30.1_windows_x64.zip'
        # SHA-256 from the official gitleaks_8.30.1_checksums.txt of the release
        Sha256  = 'd29144deff3a68aa93ced33dddf84b7fdc26070add4aa0f4513094c8332afc4e'
    }
    # SBOM generator, a .NET tool installed from the verified nupkg (release workflow only)
    CycloneDX         = @{
        Version = '6.3.2'
        Asset   = 'cyclonedx.6.3.2.nupkg'
        Url     = 'https://api.nuget.org/v3-flatcontainer/cyclonedx/6.3.2/cyclonedx.6.3.2.nupkg'
        # SHA-256 of the nupkg, computed when the pin was set
        Sha256  = '1a51084e0c0c1765c6f5d5651485dab6c35bc4c2a222f3eea16f6a55fb1abb35'
    }
}
