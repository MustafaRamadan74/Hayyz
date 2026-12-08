#requires -Version 7.3
[CmdletBinding()]
param([switch]$InstallDevelopment, [scriptblock]$AfterDatabaseTests)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Push-Location (Split-Path $PSScriptRoot)
try {
    . ./scripts/Use-LocalTools.ps1
    ./scripts/Initialize-Local.ps1
    docker compose --profile verify up -d --wait db test-db
    dotnet tool restore
    dotnet restore ACUD.sln --locked-mode
    dotnet build ACUD.sln --no-restore

    $settings = Get-Content .env -Raw | ConvertFrom-StringData
    $testDb = "acud_review_test_$([Guid]::NewGuid().ToString('N'))"
    docker compose exec -T test-db createdb -U probe_owner $testDb
    try {
        docker compose exec -T test-db psql -U probe_owner -d $testDb -v ON_ERROR_STOP=1 -c 'CREATE EXTENSION postgis'
        $env:ConnectionStrings__ACUD = "Host=127.0.0.1;Port=55439;Database=$testDb;Username=probe_owner;Password=$($settings.DB_TEST_PASSWORD)"
        $env:ACUD_REVIEW_TEST_CONNECTION = $env:ConnectionStrings__ACUD
        $env:ACUD_TEST_CONNECTION = "Host=127.0.0.1;Port=55439;Database=hayyiz_spatial_test;Username=probe_owner;Password=$($settings.DB_TEST_PASSWORD)"
        dotnet ef database update --no-build --project src/ACUD.Data --startup-project src/ACUD.Api
        dotnet test ACUD.sln --no-build
        if ($AfterDatabaseTests) { & $AfterDatabaseTests $testDb }
    } finally {
        docker compose exec -T test-db dropdb -U probe_owner --force $testDb
    }
    if ($InstallDevelopment) {
        $env:ConnectionStrings__ACUD = "Host=127.0.0.1;Port=5439;Database=hayyiz;Username=hayyiz_owner;Password=$($settings.DB_OWNER_PASSWORD)"
        dotnet ef database update --no-build --project src/ACUD.Data --startup-project src/ACUD.Api
        docker compose up --build -d --wait api
        for ($attempt = 0; $attempt -lt 20; $attempt++) {
            try { $health = Invoke-RestMethod 'http://127.0.0.1:5080/api/v1/health'; if ($health.status -eq 'ready') { break } }
            catch { Start-Sleep -Seconds 1 }
        }
        if ($health.status -ne 'ready') { throw 'The API did not become ready.' }
        npm.cmd --prefix web run test:e2e
    }
} finally {
    Remove-Item Env:ConnectionStrings__ACUD,Env:ACUD_REVIEW_TEST_CONNECTION,Env:ACUD_TEST_CONNECTION -ErrorAction SilentlyContinue
    Pop-Location
}
