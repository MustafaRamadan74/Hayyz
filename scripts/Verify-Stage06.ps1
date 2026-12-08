#requires -Version 7.3
[CmdletBinding()]
param([switch]$InstallDevelopment, [switch]$CheckInitialDevelopmentCredentials)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
Push-Location $root
try {
    . ./scripts/Use-LocalTools.ps1
    ./scripts/Initialize-Local.ps1
    docker compose --profile verify up -d --wait db test-db
    dotnet restore ACUD.sln --locked-mode
    dotnet build ACUD.sln --no-restore
    $settings = Get-Content .env -Raw | ConvertFrom-StringData
    $run = [Guid]::NewGuid().ToString('N')
    $testDb = "acud_seed_test_$run"
    $credentials = New-Item -ItemType Directory ".local/demo-credentials/verify-$run"
    $env:ACUD_ENVIRONMENT = 'Development'
    $env:DB_SEED_PASSWORD = $settings.DB_SEED_PASSWORD
    $env:ACUD_DEMO_CREDENTIALS_DIR = $credentials.FullName
    $env:ACUD_MIGRATION_CONNECTION = "Host=127.0.0.1;Port=55439;Database=$testDb;Username=probe_owner;Password=$($settings.DB_TEST_PASSWORD)"
    $env:ACUD_SEED_CONNECTION = "Host=127.0.0.1;Port=55439;Database=$testDb;Username=hayyiz_seed;Password=$($settings.DB_SEED_PASSWORD)"
    $env:ACUD_DEMO_TEST_CONNECTION = $env:ACUD_SEED_CONNECTION
    $seed = 'src/ACUD.Seed/bin/Debug/net11.0/ACUD.Seed.dll'
    docker compose exec -T test-db createdb -U probe_owner $testDb
    try {
        docker compose exec -T test-db psql -U probe_owner -d $testDb -v ON_ERROR_STOP=1 -c 'CREATE EXTENSION postgis'
        dotnet $seed prepare
        dotnet $seed accounts provision --if-missing
        dotnet $seed seed --profile small
        $env:ACUD_DEMO_TEST_PHASE = 'initial'
        dotnet test ACUD.sln --no-build --filter FullyQualifiedName~DemoSeedTests
        $initialHash = (Get-FileHash (Join-Path $credentials.FullName 'demo-logins.txt')).Hash

        docker compose restart test-db
        docker compose --profile verify up -d --wait test-db
        dotnet $seed accounts provision --if-missing
        dotnet $seed seed --profile small
        if ((Get-FileHash (Join-Path $credentials.FullName 'demo-logins.txt')).Hash -ne $initialHash) {
            throw 'The initial credentials file changed on restart.'
        }
        dotnet $seed seed --profile medium
        $mediumCount = docker compose exec -T test-db psql -U probe_owner -d $testDb -Atc 'SELECT count(*) FROM demo.feature_keys'
        if ($mediumCount.Trim() -ne '1010') { throw 'Unexpected medium fixture count.' }
        dotnet $seed seed --profile stress
        dotnet $seed seed --profile medium
        dotnet $seed seed --profile stress
        $env:ACUD_DEMO_TEST_PHASE = 'repeat'
        dotnet test ACUD.sln --no-build --filter FullyQualifiedName~DemoSeedTests

        dotnet $seed accounts reset clerk02
        $env:ACUD_DEMO_TEST_PHASE = 'reset'
        dotnet test ACUD.sln --no-build --filter FullyQualifiedName~DemoSeedTests
        $env:ACUD_ENVIRONMENT = 'Production'
        $PSNativeCommandUseErrorActionPreference = $false
        try {
            dotnet $seed accounts provision --if-missing 2>&1 | Out-Null
            if ($LASTEXITCODE -ne 2) { throw 'Production mode did not reject provisioning.' }
        } finally {
            $PSNativeCommandUseErrorActionPreference = $true
            $env:ACUD_ENVIRONMENT = 'Development'
        }
    } finally {
        docker compose exec -T test-db dropdb -U probe_owner --force $testDb
        $protectedRoot = (Resolve-Path -LiteralPath '.local/demo-credentials').Path.TrimEnd('') + ''
        if ($credentials.FullName.StartsWith($protectedRoot, [StringComparison]::OrdinalIgnoreCase) -and
            $credentials.Name -eq "verify-$run") {
            foreach ($file in Get-ChildItem -File -LiteralPath $credentials.FullName) { Remove-Item -LiteralPath $file.FullName }
            Remove-Item -LiteralPath $credentials.FullName
        }
    }
    if ($InstallDevelopment) {
        docker compose up --build -d --wait
        if ($CheckInitialDevelopmentCredentials) {
            $env:ACUD_DEMO_TEST_PHASE = 'live'
            $env:ACUD_DEMO_TEST_CONNECTION = "Host=127.0.0.1;Port=5439;Database=hayyiz;Username=hayyiz_seed;Password=$($settings.DB_SEED_PASSWORD)"
            $env:ACUD_DEMO_CREDENTIALS_DIR = Join-Path $root '.local/demo-credentials'
            dotnet test ACUD.sln --no-build --filter FullyQualifiedName~DemoSeedTests
        }
        docker compose run --rm --no-deps provision-dev seed --profile small
        npm.cmd --prefix web run test:e2e
    }
} finally {
    Remove-Item Env:ACUD_ENVIRONMENT,Env:DB_SEED_PASSWORD,Env:ACUD_DEMO_CREDENTIALS_DIR,Env:ACUD_MIGRATION_CONNECTION,Env:ACUD_SEED_CONNECTION,Env:ACUD_DEMO_TEST_CONNECTION,Env:ACUD_DEMO_TEST_PHASE -ErrorAction SilentlyContinue
    Pop-Location
}
