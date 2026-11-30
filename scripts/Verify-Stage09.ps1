#requires -Version 7.3
[CmdletBinding()]
param([switch]$InstallDevelopment)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$commandLogLevel = 'Logging__LogLevel__Microsoft__EntityFrameworkCore__Database__Command'
$previousLogLevel = [Environment]::GetEnvironmentVariable($commandLogLevel)
[Environment]::SetEnvironmentVariable($commandLogLevel, 'Information')
try {
    & "$PSScriptRoot/Verify-Stage07.ps1" -InstallDevelopment:$InstallDevelopment -AdditionalChecks {
        try {
            python tests/stage09/documents_api.py
        } catch {
            $apiLog = Join-Path $env:HAYYIZ_DEMO_CREDENTIALS_DIR 'api.log'
            Select-String -LiteralPath $apiLog -Pattern 'Exception:|SqlState:' |
                Select-Object -Last 10 -ExpandProperty Line | Write-Host
            throw
        }
    }
} finally {
    [Environment]::SetEnvironmentVariable($commandLogLevel, $previousLogLevel)
}
