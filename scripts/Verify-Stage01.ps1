#requires -Version 7.3
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
Push-Location $root
try {
    . ./scripts/Use-LocalTools.ps1
    ./scripts/Initialize-Local.ps1
    docker info --format '{{.ServerVersion}}'
    docker compose --profile verify up -d --wait db test-db

    dotnet tool restore
    dotnet clean Hayyiz.sln --verbosity quiet
    dotnet restore Hayyiz.sln --locked-mode
    dotnet build Hayyiz.sln --no-restore

    $settings = Get-Content .env -Raw | ConvertFrom-StringData
    $env:HAYYIZ_TEST_CONNECTION = "Host=127.0.0.1;Port=55439;Database=hayyiz_spatial_test;Username=probe_owner;Password=$($settings.DB_TEST_PASSWORD)"
    $env:HAYYIZ_PROBE_PHASE = 'both'
    dotnet test Hayyiz.sln --no-build
    $env:HAYYIZ_PROBE_ID = [guid]::NewGuid().ToString()
    $env:HAYYIZ_PROBE_PHASE = 'write'
    dotnet test Hayyiz.sln --no-build --filter 'FullyQualifiedName~MetricRectangleSurvivesRoundTrip'
    docker compose restart test-db
    docker compose --profile verify up -d --wait test-db
    $env:HAYYIZ_PROBE_PHASE = 'read'
    dotnet test Hayyiz.sln --no-build --filter 'FullyQualifiedName~MetricRectangleSurvivesRoundTrip'

    npm.cmd --prefix web ci --no-audit --no-fund
    npm.cmd --prefix web run build
    docker compose up --build -d --wait
    $healthUrl = 'http://127.0.0.1:5080/api/v1/health'
    $ready = $false
    for ($i = 0; $i -lt 30; $i++) {
        try { $ready = (Invoke-RestMethod $healthUrl -TimeoutSec 4).status -eq 'ready' } catch { $ready = $false }
        if ($ready) { break }
        Start-Sleep -Seconds 1
    }
    if (-not $ready) { throw 'The API did not become ready.' }
    $spec = Invoke-RestMethod 'http://127.0.0.1:5080/openapi/v1.json'
    if (-not $spec.paths.'/api/v1/health'.get) { throw 'The health controller is missing from OpenAPI.' }
    $geom = Invoke-RestMethod 'http://127.0.0.1:5080/api/v1/system/reference-geometry'
    if ($geom.srid -ne 22992 -or $geom.areaSquareMetres -ne 2400) { throw 'Unexpected reference geometry.' }
    docker compose port db 5432
    docker compose exec -T db psql -U hayyiz_owner -d hayyiz -Atc 'SELECT version(), postgis_full_version()'
    $canCreate = docker compose exec -T db psql -U hayyiz_api -d hayyiz -Atc "SELECT has_schema_privilege(current_user, 'public', 'CREATE')"
    if ($canCreate.Trim() -ne 'f') { throw 'The runtime login can create tables.' }
    npm.cmd --prefix web run test:e2e
} finally {
    Remove-Item Env:HAYYIZ_TEST_CONNECTION,Env:HAYYIZ_PROBE_ID,Env:HAYYIZ_PROBE_PHASE -ErrorAction SilentlyContinue
    Pop-Location
}
