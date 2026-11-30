#requires -Version 7.3
[CmdletBinding()]
param([switch]$InstallDevelopment)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Push-Location (Split-Path $PSScriptRoot)
try {
    . ./scripts/Use-LocalTools.ps1
    ./scripts/Initialize-Local.ps1
    docker compose up --build -d --wait pdf
    docker compose build api
    & "$PSScriptRoot/Verify-Stage07.ps1" -InstallDevelopment:$InstallDevelopment -AdditionalChecks {
        $initial = $env:ConnectionStrings__Hayyiz
        $settings = Get-Content .env -Raw | ConvertFrom-StringData
        $env:ConnectionStrings__Hayyiz = "Host=test-db;Database=$env:HAYYIZ_AUTH_TEST_DB;Username=hayyiz_api;Password=$($settings.DB_API_PASSWORD)"
        $port = Get-LoopbackPort
        $name = "hayyiz-stage08-$port"
        $env:HAYYIZ_EXPORT_TEST_ORIGIN = "http://127.0.0.1:$port"
        try {
            docker compose run --rm -d --no-deps --name $name -p "127.0.0.1:${port}:8080" -e ConnectionStrings__Hayyiz api | Out-Null
            Wait-Http "$env:HAYYIZ_EXPORT_TEST_ORIGIN/api/v1/health"
            python tests/stage08/parcel_api.py
        } catch {
            docker logs --tail 45 $name
            throw
        } finally {
            docker stop $name | Out-Null
            $env:ConnectionStrings__Hayyiz = $initial
            Remove-Item Env:HAYYIZ_EXPORT_TEST_ORIGIN -ErrorAction SilentlyContinue
        }
    }
} finally { Pop-Location }
