#requires -Version 7.3
[CmdletBinding()]
param([string]$DwgFixtureDirectory = '.local/stage17-fixtures', [switch]$WithEditorRegressions)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$fixture = @{ Container = $null }
Push-Location (Split-Path $PSScriptRoot)

try {
    . ./scripts/Use-LocalTools.ps1
    ./scripts/Initialize-Local.ps1
    $env:HAYYIZ_STAGE17_DWG_FIXTURES = (Resolve-Path -LiteralPath $DwgFixtureDirectory).Path
    $hashes = @{
        'line_r2000.dwg' = 'F1936CCC5E26DD1AAE3F6A26BF5803BDF53D8E0B24F8C18BF3FB96FC540918E0'
        'AC1018_signature.dwg' = '611DE124ABD60357EF46D4E7F9E9B2CA368D9FCE12B3C9AD3F2A649D8B46B819'
    }
    foreach ($name in $hashes.Keys) {
        $path = Join-Path $env:HAYYIZ_STAGE17_DWG_FIXTURES $name
        if ((Get-FileHash -LiteralPath $path).Hash -ne $hashes[$name]) {
            throw "Unexpected GDAL fixture bytes for $name. See docs/phase-17.md."
        }
    }
    docker compose up --no-build -d shapefile
    & "$PSScriptRoot/Verify-Stage07.ps1" -BrowserOrigin {
        $settings = Get-Content .env -Raw | ConvertFrom-StringData
        $port = Get-LoopbackPort
        $fixture.Container = "hayyiz-stage17-$port"
        $original = $env:ConnectionStrings__Hayyiz
        try {
            $env:ConnectionStrings__Hayyiz = "Host=test-db;Database=$env:HAYYIZ_AUTH_TEST_DB;Username=hayyiz_api;Password=$($settings.DB_API_PASSWORD)"
            docker compose run --rm -d --no-deps --name $fixture.Container -p "127.0.0.1:${port}:8080" -e ConnectionStrings__Hayyiz -e Hayyiz__KeyDirectory=/tmp/hayyiz-stage17-keys api | Out-Null
        } finally {
            $env:ConnectionStrings__Hayyiz = $original
        }
        $origin = "http://127.0.0.1:$port"
        Wait-Http "$origin/api/v1/health"
        $origin
    } -AdditionalChecks {
        if ($WithEditorRegressions) {
            npm.cmd --prefix web run test:e2e -- tests/editor-workbench.spec.ts --workers=2
        }
        $env:HAYYIZ_STAGE17_DISPOSABLE = '1'
        npm.cmd --prefix web run test:e2e -- tests/cad-reference.spec.ts --workers=1
        $captures = New-Item -ItemType Directory -Force '.local/stage17-review'
        Get-ChildItem web/test-results -Filter 'cad-reshape-*.png' -Recurse -File |
            Copy-Item -Force -Destination $captures.FullName
    }
} catch {
    if ($fixture.Container -and (docker ps -q --filter "name=^/$($fixture.Container)$")) {
        docker logs --tail 40 $fixture.Container
    }
    throw
} finally {
    Remove-Item Env:HAYYIZ_STAGE17_DISPOSABLE,Env:HAYYIZ_STAGE17_DWG_FIXTURES -ErrorAction SilentlyContinue
    if ($fixture.Container -and (docker ps -q --filter "name=^/$($fixture.Container)$")) {
        docker stop $fixture.Container | Out-Null
    }
    Pop-Location
}
