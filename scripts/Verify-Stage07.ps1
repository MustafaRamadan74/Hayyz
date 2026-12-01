#requires -Version 7.3
[CmdletBinding()]
param([switch]$InstallDevelopment, [scriptblock]$AdditionalChecks, [scriptblock]$BrowserOrigin)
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
    docker compose --profile verify up -d --wait db test-db
    dotnet restore Hayyiz.sln --locked-mode
    dotnet build Hayyiz.sln --no-restore
    $settings = Get-Content .env -Raw | ConvertFrom-StringData
    $run = [Guid]::NewGuid().ToString('N')
    $testDb = "hayyiz_auth_test_$run"
    $scratch = New-Item -ItemType Directory ".local/demo-credentials/auth-$run"
    $env:HAYYIZ_DEMO_CREDENTIALS_DIR = $scratch.FullName
    $env:HAYYIZ_AUTH_TEST_DB = $testDb
    $env:HAYYIZ_ENVIRONMENT = 'Development'
    $env:DB_SEED_PASSWORD = $settings.DB_SEED_PASSWORD
    $env:HAYYIZ_MIGRATION_CONNECTION = "Host=127.0.0.1;Port=55439;Database=$testDb;Username=probe_owner;Password=$($settings.DB_TEST_PASSWORD)"
    $env:HAYYIZ_SEED_CONNECTION = "Host=127.0.0.1;Port=55439;Database=$testDb;Username=hayyiz_seed;Password=$($settings.DB_SEED_PASSWORD)"
    $seed = 'src/Hayyiz.Seed/bin/Debug/net11.0/Hayyiz.Seed.dll'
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
        dotnet $seed seed --profile small

        $apiPort = Get-LoopbackPort
        $env:HAYYIZ_AUTH_TEST_ORIGIN = "http://127.0.0.1:$apiPort"
        $env:ASPNETCORE_URLS = $env:HAYYIZ_AUTH_TEST_ORIGIN
        $env:ASPNETCORE_ENVIRONMENT = 'Development'
        $env:Hayyiz__KeyDirectory = Join-Path $scratch.FullName 'keys'
        $env:ConnectionStrings__Hayyiz = "Host=127.0.0.1;Port=55439;Database=$testDb;Username=hayyiz_api;Password=$apiPassword"
        $env:Logging__LogLevel__Default = 'Information'
        $env:Logging__LogLevel__Microsoft__EntityFrameworkCore = 'Warning'
        $apiLaunch = @{
            WorkingDirectory=$root; WindowStyle='Hidden'; PassThru=$true
            RedirectStandardOutput=(Join-Path $scratch.FullName 'api.log')
            RedirectStandardError=(Join-Path $scratch.FullName 'api-error.log')
        }
        $apiProcess = Start-Process dotnet -ArgumentList "src/Hayyiz.Api/bin/Debug/net11.0/Hayyiz.Api.dll --urls $env:HAYYIZ_AUTH_TEST_ORIGIN" @apiLaunch
        Wait-Http "$env:HAYYIZ_AUTH_TEST_ORIGIN/api/v1/health" $apiProcess
        python tests/stage07/api_auth.py

        $webPort = Get-LoopbackPort
        $env:HAYYIZ_PLAYWRIGHT_ORIGIN = "http://127.0.0.1:$webPort"
        $env:HAYYIZ_API_ORIGIN = if ($BrowserOrigin) { & $BrowserOrigin } else { $env:HAYYIZ_AUTH_TEST_ORIGIN }
        $env:HAYYIZ_AUTH_BROWSER_FIXTURES = $scratch.FullName
        $webLaunch = @{
            WorkingDirectory=(Join-Path $root 'web'); WindowStyle='Hidden'; PassThru=$true
            RedirectStandardOutput=(Join-Path $scratch.FullName 'web.log')
            RedirectStandardError=(Join-Path $scratch.FullName 'web-error.log')
        }
        $webProcess = Start-Process node -ArgumentList "node_modules/next/dist/bin/next dev --hostname 127.0.0.1 --port $webPort" @webLaunch
        Wait-Http "$env:HAYYIZ_PLAYWRIGHT_ORIGIN/sign-in" $webProcess
        npm.cmd --prefix web run test:e2e -- tests/auth.spec.ts
        if ($AdditionalChecks) { & $AdditionalChecks }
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
        docker compose exec -T test-db dropdb -U probe_owner --force $testDb
        foreach ($name in @('demo-logins.txt','api.log','api-error.log','web.log','web-error.log')) {
            $path = Join-Path $scratch.FullName $name
            if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
        }
        Remove-Item Env:HAYYIZ_PLAYWRIGHT_ORIGIN,Env:HAYYIZ_API_ORIGIN,Env:HAYYIZ_AUTH_BROWSER_FIXTURES -ErrorAction SilentlyContinue
    }
    if ($InstallDevelopment) {
        docker compose up --build -d --wait
        Wait-Http 'http://127.0.0.1:3000/'
        Wait-Http 'http://127.0.0.1:5080/openapi/v1.json'
        npm.cmd --prefix web run test:e2e -- tests/workspace.spec.ts
    }
} finally {
    Remove-Item Env:HAYYIZ_DEMO_CREDENTIALS_DIR,Env:HAYYIZ_AUTH_TEST_DB,Env:HAYYIZ_ENVIRONMENT,Env:DB_SEED_PASSWORD,Env:HAYYIZ_MIGRATION_CONNECTION,Env:HAYYIZ_SEED_CONNECTION,Env:HAYYIZ_AUTH_TEST_ORIGIN,Env:ASPNETCORE_URLS,Env:ASPNETCORE_ENVIRONMENT,Env:Hayyiz__KeyDirectory,Env:ConnectionStrings__Hayyiz,Env:Logging__LogLevel__Default,Env:Logging__LogLevel__Microsoft__EntityFrameworkCore -ErrorAction SilentlyContinue
    Pop-Location
}
