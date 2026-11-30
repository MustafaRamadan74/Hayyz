#requires -Version 7.3
[CmdletBinding()]
param([switch]$InstallDevelopment)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

& "$PSScriptRoot/Verify-Stage07.ps1" -InstallDevelopment:$InstallDevelopment -AdditionalChecks {
    npm.cmd --prefix web run test:e2e -- tests/role-workspaces.spec.ts --workers=2
}
