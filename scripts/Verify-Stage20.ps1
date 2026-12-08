#requires -Version 7.3
[CmdletBinding()]
param([switch]$RestoreOnly)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
$run = [Guid]::NewGuid().ToString('N')
$state = @{ Restore = $null; Upgrade = $null; Api = $null; ServerArchive = $null }
Push-Location $root

function Read-ReleaseSnapshot([string]$Database) {
    if ($Database -notmatch '^acud_(auth_test|release_restore|release_upgrade)_[0-9a-f]{32}$') {
        throw "Unexpected release fixture database: $Database"
    }
    $json = Get-Content -LiteralPath 'tests/release-snapshot.sql' -Raw |
        docker compose exec -T test-db psql -U probe_owner -d $Database -At -v ON_ERROR_STOP=1
    $snapshot = $json | ConvertFrom-Json
    if (-not $snapshot.geometry.ewkb -or $snapshot.document_versions.Count -ne 2 -or -not $snapshot.message.content) {
        throw 'The release snapshot must contain geometry, two document versions and an attached message.'
    }
    foreach ($item in $snapshot.document_versions + @($snapshot.message)) {
        if ($item.content -ne $item.stored) { throw 'A stored attachment hash differs from its bytes.' }
    }
    return $json
}

function Test-ReleaseUpgrade {
    $state.Upgrade = "acud_release_upgrade_$run"
    docker compose exec -T test-db createdb -U probe_owner $state.Upgrade
    docker compose exec -T test-db psql -U probe_owner -d $state.Upgrade -v ON_ERROR_STOP=1 -c 'CREATE EXTENSION postgis'
    $source = $env:ACUD_AUTH_TEST_DB
    $apiConnection = $env:ConnectionStrings__ACUD
    $owner = $env:ACUD_MIGRATION_CONNECTION
    $seedConnection = $env:ACUD_SEED_CONNECTION
    $credentials = $env:ACUD_DEMO_CREDENTIALS_DIR
    $efLogging = $env:Logging__LogLevel__Microsoft__EntityFrameworkCore
    $upgradeCredentials = New-Item -ItemType Directory -Force ".local/demo-credentials/upgrade-$run"
    try {
        $env:ACUD_MIGRATION_CONNECTION = $owner.Replace("Database=$source;", "Database=$($state.Upgrade);")
        $env:ACUD_SEED_CONNECTION = $seedConnection.Replace("Database=$source;", "Database=$($state.Upgrade);")
        $env:ACUD_DEMO_CREDENTIALS_DIR = $upgradeCredentials.FullName
        $env:ConnectionStrings__ACUD = $env:ACUD_MIGRATION_CONNECTION
        $env:Logging__LogLevel__Microsoft__EntityFrameworkCore = 'Warning'
        dotnet ef database update 20261201130000_DirectMessages --no-build --project src/ACUD.Data --startup-project src/ACUD.Api
        Get-Content -LiteralPath 'src/ACUD.Data/Schema/demo-privileges.sql' -Raw |
            docker compose exec -T test-db psql -U probe_owner -d $state.Upgrade -v ON_ERROR_STOP=1
        $env:ACUD_LEGACY_RELEASE_FIXTURES = '1'
        try {
            dotnet $releaseSeed accounts provision --if-missing
            dotnet $releaseSeed seed --profile small
        } finally {
            Remove-Item Env:ACUD_LEGACY_RELEASE_FIXTURES -ErrorAction SilentlyContinue
        }
        $before = Read-ReleaseSnapshot $state.Upgrade
        dotnet $releaseSeed prepare
        $after = Read-ReleaseSnapshot $state.Upgrade
        if ($before -cne $after) { throw 'Upgrade changed a reference geometry, document version or chat attachment.' }
        $applied = docker compose exec -T test-db psql -U probe_owner -d $state.Upgrade -At -v ON_ERROR_STOP=1 -c "SELECT to_regclass('catalog.map_revision') IS NOT NULL"
        if ($applied.Trim() -ne 't') { throw 'The final map migration was not applied.' }
        Write-Host 'Upgrade from DirectMessages preserved the release snapshot.'
    } finally {
        $env:ACUD_MIGRATION_CONNECTION = $owner
        $env:ACUD_SEED_CONNECTION = $seedConnection
        $env:ACUD_DEMO_CREDENTIALS_DIR = $credentials
        $env:ConnectionStrings__ACUD = $apiConnection
        $env:Logging__LogLevel__Microsoft__EntityFrameworkCore = $efLogging
        $loginFile = Join-Path $upgradeCredentials.FullName 'demo-logins.txt'
        if (Test-Path -LiteralPath $loginFile) { Remove-Item -LiteralPath $loginFile }
    }
}

try {
    . ./scripts/Use-LocalTools.ps1
    ./scripts/Initialize-Local.ps1
    docker compose up --no-build -d pdf shapefile
    dotnet tool restore
    $releaseSeed = 'src/ACUD.Seed/bin/Debug/net11.0/ACUD.Seed.dll'
    $artifacts = New-Item -ItemType Directory -Force '.local/stage20-review'
    if (-not $RestoreOnly) {
        npm.cmd --prefix web ci --no-audit --no-fund
        npm.cmd --prefix web run build
        ./scripts/Verify-Stage04.ps1
        ./scripts/Verify-Stage06.ps1
    }

    & "$PSScriptRoot/Verify-Stage07.ps1" -BrowserOrigin {
        Test-ReleaseUpgrade | Out-Host

        $source = $env:ACUD_AUTH_TEST_DB
        $before = Read-ReleaseSnapshot $source
        $state.Restore = "acud_release_restore_$run"
        $state.ServerArchive = "/tmp/acud-stage20-$run.dump"
        docker compose exec -T test-db pg_dump -U probe_owner -Fc -f $state.ServerArchive $source
        docker compose exec -T test-db createdb -U probe_owner $state.Restore
        docker compose exec -T test-db pg_restore -U probe_owner --exit-on-error --no-owner -d $state.Restore $state.ServerArchive
        $after = Read-ReleaseSnapshot $state.Restore
        if ($before -cne $after) { throw 'Restored geometry, old document hashes or message attachment differ.' }
        $after | Set-Content -LiteralPath (Join-Path $artifacts.FullName 'restore-verification.json') -Encoding utf8NoBOM
        Write-Host 'PostGIS restore preserved the geometry, document versions and attached message.'

        $port = Get-LoopbackPort
        $origin = "http://127.0.0.1:$port"
        $connection = $env:ConnectionStrings__ACUD
        $state.Api = "acud-stage20-$port"
        try {
            $env:ConnectionStrings__ACUD = $connection.Replace('Host=127.0.0.1;Port=55439;', 'Host=test-db;').Replace("Database=$source;", "Database=$($state.Restore);")
            $bind = "127.0.0.1:" + $port + ":8080"
            $isolatedEnv = @('-e', 'ConnectionStrings__ACUD', '-e', 'ACUD__KeyDirectory=/tmp/acud-stage20-keys',
                '-e', 'ACUD__Storage__FileRoots__local-development__Path=/tmp/acud-stage20-mirror',
                '-e', 'ACUD__Storage__FileRoots__local-development__Identity=acud-stage20-test')
            docker compose run --rm -d --no-deps --name $state.Api -p $bind @isolatedEnv api | Out-Null
            docker exec $state.Api sh -c 'umask 077; mkdir /tmp/acud-stage20-mirror; echo acud-stage20-test > /tmp/acud-stage20-mirror/.acud-root'
        } finally { $env:ConnectionStrings__ACUD = $connection }
        Wait-Http "$origin/api/v1/health"
        $origin
    } -AdditionalChecks {
        docker compose port db 5432
        try {
            $env:ACUD_STAGE20_RESTORE = '1'
            npm.cmd --prefix web run test:e2e -- tests/release-restore.spec.ts tests/role-workspaces.spec.ts --workers=1
        } finally { Remove-Item Env:ACUD_STAGE20_RESTORE -ErrorAction SilentlyContinue }
        npm.cmd --prefix web run test:e2e -- tests/review-administration.spec.ts tests/office-workbench.spec.ts --grep 'clerk attaches|a chosen sheet match|admin creates an account|Office finds MU-20' --workers=1
    }

    if (-not $RestoreOnly) {
        ./scripts/Verify-Stage16.ps1 -UseBuiltImages
        ./scripts/Verify-Stage17.ps1 -WithEditorRegressions
        ./scripts/Verify-Stage18.ps1
    }
} finally {
    if ($state.Api -and (docker ps -q --filter "name=^/$($state.Api)$")) {
        docker stop $state.Api | Out-Null
    }
    if ($state.ServerArchive) { docker compose exec -T test-db rm -f -- $state.ServerArchive }
    foreach ($database in @($state.Restore,$state.Upgrade)) {
        if ($database -and $database -match '^acud_release_(restore|upgrade)_[0-9a-f]{32}$') {
            docker compose exec -T test-db dropdb -U probe_owner --if-exists --force $database
        }
    }
    Pop-Location
}
