
#requires -Version 7.3
[CmdletBinding()]
param([switch]$UseBuiltImages)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$fixture = @{ Container = $null }
Push-Location (Split-Path $PSScriptRoot)

try {
    . ./scripts/Use-LocalTools.ps1
    ./scripts/Initialize-Local.ps1
    if (-not $UseBuiltImages) {
        if (docker images -q --filter reference=hayyiz-filegdb:stage02) {
            docker compose build --build-arg GDAL_RUNTIME=hayyiz-filegdb:stage02 shapefile
        } else { docker compose build shapefile }
        docker compose build api
    }
    docker compose up --no-build -d shapefile
    & "$PSScriptRoot/Verify-Stage07.ps1" -BrowserOrigin {
        $settings = Get-Content .env -Raw | ConvertFrom-StringData
        $port = Get-LoopbackPort
        $fixture.Container = "hayyiz-stage16-$port"
        $original = $env:ConnectionStrings__Hayyiz
        try {
            $env:ConnectionStrings__Hayyiz = "Host=test-db;Database=$env:HAYYIZ_AUTH_TEST_DB;Username=hayyiz_api;Password=$($settings.DB_API_PASSWORD);Command Timeout=30"
            docker compose run --rm -d --no-deps --name $fixture.Container -p "127.0.0.1:${port}:8080" -e ConnectionStrings__Hayyiz -e Hayyiz__KeyDirectory=/tmp/hayyiz-stage16-keys api | Out-Null
        } finally {
            $env:ConnectionStrings__Hayyiz = $original
        }
        $origin = "http://127.0.0.1:$port"
        Wait-Http "$origin/api/v1/health"
        $origin
    } -AdditionalChecks {
        $env:HAYYIZ_STAGE16_CONTAINER = $fixture.Container
        python tests/shapefile_fixtures.py $env:HAYYIZ_AUTH_BROWSER_FIXTURES
        npm.cmd --prefix web run test:e2e -- tests/shapefile-import.spec.ts --workers=1
        $captures = New-Item -ItemType Directory -Force '.local/stage16-review'
        Get-ChildItem web/test-results -Filter 'shapefile-preview.png' -Recurse -File |
            Copy-Item -Destination $captures.FullName
        @'
DO $$
BEGIN
    IF to_regclass('gis.imp_survey_points_16') IS NULL THEN
        RAISE EXCEPTION 'Published physical table is missing';
    END IF;
    IF (SELECT count(*) FROM gis.imp_survey_points_16)<>2 THEN
        RAISE EXCEPTION 'Publication did not preserve the accepted point count';
    END IF;
    IF NOT EXISTS (SELECT FROM pg_indexes WHERE schemaname='gis' AND tablename='imp_survey_points_16'
        AND indexdef LIKE '%USING gist%') THEN RAISE EXCEPTION 'Published spatial index is missing'; END IF;
    IF has_schema_privilege('hayyiz_api','gis','CREATE') OR
        (SELECT rolcanlogin OR rolsuper FROM pg_roles WHERE rolname='hayyiz_import_publisher') THEN
        RAISE EXCEPTION 'The publisher or API has broader privileges than intended';
    END IF;
    IF NOT EXISTS (SELECT FROM catalog.feature_read WHERE layer_id='imp_survey_points_16'
        AND label='محطة المساحة') THEN RAISE EXCEPTION 'Published Arabic label is missing'; END IF;
END $$;
'@ | docker compose exec -T test-db psql -v ON_ERROR_STOP=1 -U probe_owner -d $env:HAYYIZ_AUTH_TEST_DB
        python tests/review_api.py
    }
} catch {
    if ($fixture.Container -and (docker ps -q --filter "name=^/$($fixture.Container)$")) {
        docker logs --tail 50 $fixture.Container
    }
    throw
} finally {
    Remove-Item Env:HAYYIZ_STAGE16_CONTAINER -ErrorAction SilentlyContinue
    if ($fixture.Container -and (docker ps -q --filter "name=^/$($fixture.Container)$")) {
        docker stop $fixture.Container | Out-Null
    }
    Pop-Location
}
