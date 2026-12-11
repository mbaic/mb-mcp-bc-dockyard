# BcDockyard module: non-interactive BcContainerHelper operations for the bc-dockyard MCP server.
# Must stay Windows PowerShell 5.1 compatible (no ternary, no ??, no -Parallel).
# Strict mode is off on purpose: BcContainerHelper objects have optional properties.
Set-StrictMode -Off

# Private helpers first, then the exported functions (one file per function).
# The exported names are listed in BcDockyard.psd1 (FunctionsToExport).
foreach ($folder in 'Private', 'Public') {
    $files = Get-ChildItem -Path (Join-Path $PSScriptRoot $folder) -Filter '*.ps1' -File | Sort-Object -Property Name
    foreach ($file in $files) {
        . $file.FullName
    }
}
