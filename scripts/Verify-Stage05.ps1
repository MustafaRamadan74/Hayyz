#requires -Version 7.3
[CmdletBinding()]
param([switch]$InstallDevelopment)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

& "$PSScriptRoot/Verify-Stage04.ps1" -InstallDevelopment:$InstallDevelopment -AfterDatabaseTests {
    param($database)
    if ($database -notmatch '^hayyiz_review_test_[0-9a-f]{32}$') { throw 'Expected disposable test database.' }
    Get-Content -Raw ./tests/stage05/staging-before.sql |
        docker compose exec -T test-db psql -v ON_ERROR_STOP=1 -U probe_owner -d $database
    docker compose restart test-db
    docker compose --profile verify up -d --wait test-db
    Get-Content -Raw ./tests/stage05/staging-after.sql |
        docker compose exec -T test-db psql -v ON_ERROR_STOP=1 -U probe_owner -d $database
}
