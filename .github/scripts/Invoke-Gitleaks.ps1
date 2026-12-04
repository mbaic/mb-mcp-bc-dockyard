# Downloads the pinned gitleaks release, verifies its SHA-256, and scans the full git history.
# Findings fail the job (exit code 1). Findings are redacted in the log.
[CmdletBinding()]
param([string] $Root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path)

$ErrorActionPreference = 'Stop'
$pin = (Import-PowerShellDataFile (Join-Path $PSScriptRoot '..\pins.psd1')).Gitleaks

$zip = Join-Path $env:RUNNER_TEMP $pin.Asset
$url = "https://github.com/gitleaks/gitleaks/releases/download/v$($pin.Version)/$($pin.Asset)"
for ($attempt = 1; $attempt -le 4; $attempt++) {
    try { Invoke-WebRequest -Uri $url -OutFile $zip; break }
    catch {
        if ($attempt -eq 4) { throw }
        Write-Host "Download failed (attempt $attempt): $($_.Exception.Message). Retrying."
        Start-Sleep -Seconds (5 * $attempt)
    }
}

$actual = (Get-FileHash -Path $zip -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actual -ne $pin.Sha256.ToLowerInvariant()) {
    throw "SHA-256 mismatch for $($pin.Asset): expected $($pin.Sha256), got $actual."
}

$dir = Join-Path $env:RUNNER_TEMP 'gitleaks'
Expand-Archive -Path $zip -DestinationPath $dir -Force
Write-Host "gitleaks $($pin.Version) verified; scanning full history."

& (Join-Path $dir 'gitleaks.exe') git --redact --no-banner --verbose --exit-code 1 $Root
if ($LASTEXITCODE -ne 0) { throw "gitleaks reported findings or failed (exit code $LASTEXITCODE)." }
