#requires -Version 7.3
[CmdletBinding()]
param([switch]$InstallDevelopment)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

& "$PSScriptRoot/Verify-Stage07.ps1" -InstallDevelopment:$InstallDevelopment -AdditionalChecks {
    try {
        python tests/spatial_api.py
    } catch {
        $apiLog = Join-Path $env:HAYYIZ_DEMO_CREDENTIALS_DIR 'api.log'
        Select-String -LiteralPath $apiLog -Pattern 'Exception:|SqlState:' |
            Select-Object -Last 12 -ExpandProperty Line | Write-Host
        throw
    }
}
