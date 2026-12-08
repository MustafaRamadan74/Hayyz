#requires -Version 7.3
[CmdletBinding()]
param([switch]$InstallDevelopment)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$fixture = @{ Container = $null }
Push-Location (Split-Path $PSScriptRoot)

try {
    . ./scripts/Use-LocalTools.ps1
    ./scripts/Initialize-Local.ps1
    docker compose up -d --wait pdf
    docker compose --parallel 1 build api
    & "$PSScriptRoot/Verify-Stage07.ps1" -InstallDevelopment:$InstallDevelopment -BrowserOrigin {
        $settings = Get-Content .env -Raw | ConvertFrom-StringData
        $port = Get-LoopbackPort
        $fixture.Container = "acud-stage13-$port"
        $original = $env:ConnectionStrings__ACUD
        try {
            $env:ConnectionStrings__ACUD = "Host=test-db;Database=$env:ACUD_AUTH_TEST_DB;Username=hayyiz_api;Password=$($settings.DB_API_PASSWORD)"
            docker compose run --rm -d --no-deps --name $fixture.Container -p "127.0.0.1:${port}:8080" -e ConnectionStrings__ACUD api | Out-Null
        } finally {
            $env:ConnectionStrings__ACUD = $original
        }
        $origin = "http://127.0.0.1:$port"
        Wait-Http "$origin/api/v1/health"
        $origin
    } -AdditionalChecks {
        npm.cmd --prefix web run test:e2e -- tests/office-workbench.spec.ts --workers=1
    }
} finally {
    if ($fixture.Container -and (docker ps -q --filter "name=^/$($fixture.Container)$")) {
        docker stop $fixture.Container | Out-Null
    }
    Pop-Location
}
