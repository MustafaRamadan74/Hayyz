#requires -Version 7.3
[CmdletBinding()]
param([switch]$InstallDevelopment, [scriptblock]$AdditionalChecks, [scriptblock]$BrowserOrigin, [switch]$AssistantMasterPlan,
    [scriptblock]$BrowserTests, [scriptblock]$AfterSeed, [ValidateSet('small','city50','nac259')][string]$FixtureProfile)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
Push-Location $root

function Get-LoopbackPort {
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    try { return $listener.LocalEndpoint.Port } finally { $listener.Stop() }
}

function Wait-Http($url, $process) {
    $last = 'no response'
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        if ($process -and $process.HasExited) { throw "Verification server stopped before $url was ready." }
        try {
            $response = Invoke-WebRequest $url -NoProxy -SkipHttpErrorCheck -TimeoutSec 4
            if ($response.StatusCode -eq 200) { return }
            $last = "HTTP $($response.StatusCode)"
        } catch { $last = $_.Exception.Message }
        Start-Sleep -Seconds 1
    }
    throw "Timed out waiting for $url ($last)."
}

try {
    . ./scripts/Use-LocalTools.ps1
    ./scripts/Initialize-Local.ps1
    if ($AssistantMasterPlan -or $BrowserTests) {
        docker compose --profile verify up -d --wait test-db
    } else {
        docker compose --profile verify up -d --wait db test-db
    }
    dotnet restore ACUD.sln --locked-mode
    dotnet build ACUD.sln --no-restore
    $settings = Get-Content .env -Raw | ConvertFrom-StringData
    $run = [Guid]::NewGuid().ToString('N')
    $testDb = "acud_auth_test_$run"
    $scratch = New-Item -ItemType Directory ".local/demo-credentials/auth-$run"
    $env:ACUD_DEMO_CREDENTIALS_DIR = $scratch.FullName
    $env:ACUD_AUTH_TEST_DB = $testDb
    $env:ACUD_ENVIRONMENT = 'Development'
    $env:DB_SEED_PASSWORD = $settings.DB_SEED_PASSWORD
    $testPort = if ($env:ACUD_TEST_DB_PORT) { $env:ACUD_TEST_DB_PORT } else { '55439' }
    $env:ACUD_MIGRATION_CONNECTION = "Host=127.0.0.1;Port=$testPort;Database=$testDb;Username=probe_owner;Password=$($settings.DB_TEST_PASSWORD)"
    $env:ACUD_SEED_CONNECTION = "Host=127.0.0.1;Port=$testPort;Database=$testDb;Username=hayyiz_seed;Password=$($settings.DB_SEED_PASSWORD)"
    $seed = 'src/ACUD.Seed/bin/Debug/net11.0/ACUD.Seed.dll'
    $apiProcess = $null
    $webProcess = $null
    $nextTypes = Join-Path $root 'web/next-env.d.ts'
    $originalNextTypes = [IO.File]::ReadAllBytes($nextTypes)
    $agentRules = Join-Path $root 'web/AGENTS.md'
    $hadAgentRules = Test-Path -LiteralPath $agentRules
    docker compose exec -T test-db createdb -U probe_owner $testDb
    try {
        $apiPassword = $settings.DB_API_PASSWORD
        if ($apiPassword -notmatch '^[0-9a-fA-F]{64}$') { throw 'Expected the generated local API password.' }
        $setup = @'
DO $$ BEGIN
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname='hayyiz_api') THEN
        CREATE ROLE hayyiz_api LOGIN NOSUPERUSER NOCREATEROLE NOCREATEDB;
    END IF;
END $$;
CREATE EXTENSION postgis;
'@
        ($setup + [Environment]::NewLine + "ALTER ROLE hayyiz_api PASSWORD '$apiPassword';") |
            docker compose exec -T test-db psql -v ON_ERROR_STOP=1 -U probe_owner -d $testDb
        dotnet $seed prepare
        dotnet $seed accounts provision --if-missing
        $seedProfile = if ($FixtureProfile) { $FixtureProfile } elseif ($AssistantMasterPlan) { 'city50' } else { 'small' }
        dotnet $seed seed --profile $seedProfile
        if ($AfterSeed) { & $AfterSeed }

        $apiPort = Get-LoopbackPort
        $env:ACUD_AUTH_TEST_ORIGIN = "http://127.0.0.1:$apiPort"
        $env:ASPNETCORE_URLS = $env:ACUD_AUTH_TEST_ORIGIN
        $env:ASPNETCORE_ENVIRONMENT = 'Development'
        $env:ACUD__KeyDirectory = Join-Path $scratch.FullName 'keys'
        $env:ConnectionStrings__ACUD = "Host=127.0.0.1;Port=$testPort;Database=$testDb;Username=hayyiz_api;Password=$apiPassword"
        $env:Logging__LogLevel__Default = 'Information'
        $env:Logging__LogLevel__Microsoft__EntityFrameworkCore = 'Warning'
        $apiLaunch = @{
            WorkingDirectory=$root; WindowStyle='Hidden'; PassThru=$true
            RedirectStandardOutput=(Join-Path $scratch.FullName 'api.log')
            RedirectStandardError=(Join-Path $scratch.FullName 'api-error.log')
        }
        $apiProcess = Start-Process dotnet -ArgumentList "src/ACUD.Api/bin/Debug/net11.0/ACUD.Api.dll --urls $env:ACUD_AUTH_TEST_ORIGIN" @apiLaunch
        Wait-Http "$env:ACUD_AUTH_TEST_ORIGIN/api/v1/health" $apiProcess
        if (-not $AssistantMasterPlan -and -not $BrowserTests) { python tests/stage07/api_auth.py }

        $webPort = Get-LoopbackPort
        $env:ACUD_PLAYWRIGHT_ORIGIN = "http://127.0.0.1:$webPort"
        $env:ACUD_API_ORIGIN = if ($BrowserOrigin) { & $BrowserOrigin } else { $env:ACUD_AUTH_TEST_ORIGIN }
        $env:ACUD_AUTH_BROWSER_FIXTURES = $scratch.FullName
        $webLaunch = @{
            WorkingDirectory=(Join-Path $root 'web'); WindowStyle='Hidden'; PassThru=$true
            RedirectStandardOutput=(Join-Path $scratch.FullName 'web.log')
            RedirectStandardError=(Join-Path $scratch.FullName 'web-error.log')
        }
        $webProcess = Start-Process node -ArgumentList "node_modules/next/dist/bin/next dev --hostname 127.0.0.1 --port $webPort" @webLaunch
        Wait-Http "$env:ACUD_PLAYWRIGHT_ORIGIN/sign-in" $webProcess
        if ($BrowserTests) {
            & $BrowserTests
            if ($AdditionalChecks) { & $AdditionalChecks }
        } elseif ($AssistantMasterPlan) {
            try {
                npm.cmd --prefix web run test:e2e -- tests/assistant-and-or.spec.ts --workers=1
            } finally {
                if ($AdditionalChecks) { & $AdditionalChecks }
            }
        } else {
            npm.cmd --prefix web run test:e2e -- tests/auth.spec.ts
            if ($AdditionalChecks) { & $AdditionalChecks }
        }
    } catch {
        foreach ($log in Get-ChildItem -File -LiteralPath $scratch.FullName -Filter '*.log') {
            if ($log.Length -gt 0) { Get-Content -LiteralPath $log.FullName -Tail 12 | Write-Output }
        }
        throw
    } finally {
        foreach ($process in @($webProcess,$apiProcess)) {
            if ($process -and -not $process.HasExited) { $process.Kill($true); $process.WaitForExit(10000) | Out-Null }
        }
        if ($webProcess) {
            [IO.File]::WriteAllBytes($nextTypes, $originalNextTypes)
            if (-not $hadAgentRules -and (Test-Path -LiteralPath $agentRules)) {
                $generated = (Get-Content -Raw -LiteralPath $agentRules).Trim()
                if ($generated -match '(?s)\A<!-- BEGIN:nextjs-agent-rules -->.*?<!-- END:nextjs-agent-rules -->\z') {
                    Remove-Item -LiteralPath $agentRules
                }
            }
        }
        try {
            docker compose exec -T test-db dropdb -U probe_owner --force $testDb
        } catch {
            Write-Warning "Could not remove disposable database $testDb because the test container is unavailable."
        }
        foreach ($name in @('demo-logins.txt','api.log','api-error.log','web.log','web-error.log')) {
            $path = Join-Path $scratch.FullName $name
            if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
        }
        Remove-Item Env:ACUD_PLAYWRIGHT_ORIGIN,Env:ACUD_API_ORIGIN,Env:ACUD_AUTH_BROWSER_FIXTURES -ErrorAction SilentlyContinue
    }
    if ($InstallDevelopment) {
        docker compose up --build -d --wait
        Wait-Http 'http://127.0.0.1:3000/'
        Wait-Http 'http://127.0.0.1:5080/openapi/v1.json'
        npm.cmd --prefix web run test:e2e -- tests/workspace.spec.ts
    }
} finally {
    Remove-Item Env:ACUD_DEMO_CREDENTIALS_DIR,Env:ACUD_AUTH_TEST_DB,Env:ACUD_ENVIRONMENT,Env:DB_SEED_PASSWORD,Env:ACUD_MIGRATION_CONNECTION,Env:ACUD_SEED_CONNECTION,Env:ACUD_AUTH_TEST_ORIGIN,Env:ASPNETCORE_URLS,Env:ASPNETCORE_ENVIRONMENT,Env:ACUD__KeyDirectory,Env:ConnectionStrings__ACUD,Env:Logging__LogLevel__Default,Env:Logging__LogLevel__Microsoft__EntityFrameworkCore -ErrorAction SilentlyContinue
    Pop-Location
}
