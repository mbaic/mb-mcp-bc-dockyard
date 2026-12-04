BeforeAll {
    . (Join-Path $PSScriptRoot 'TestHelpers.ps1')
}

Describe 'BcDockyard module skeleton' {
    It 'has a valid manifest' {
        { Test-ModuleManifest -Path (Join-Path $script:ModuleRoot 'BcDockyard.psd1') -ErrorAction Stop } | Should -Not -Throw
    }
}
