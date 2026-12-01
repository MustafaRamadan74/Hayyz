#requires -Version 7.3
[CmdletBinding()]
param([switch]$SkipBenchmarks)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
& "$PSScriptRoot/Verify-Stage07.ps1" -AdditionalChecks {
    $artifacts = New-Item -ItemType Directory -Force '.local/stage19-review'
    $seed = 'src/Hayyiz.Seed/bin/Debug/net11.0/Hayyiz.Seed.dll'
    try {
        $env:HAYYIZ_STAGE19_DISPOSABLE = '1'
        Get-CimInstance Win32_Processor | Select-Object Name,NumberOfCores,NumberOfLogicalProcessors |
            Out-File (Join-Path $artifacts.FullName 'hardware.txt')
        Get-CimInstance Win32_ComputerSystem | Select-Object TotalPhysicalMemory |
            Out-File (Join-Path $artifacts.FullName 'hardware.txt') -Append
        $profiles = if ($SkipBenchmarks) { @('stress') } else { @('medium','stress') }
        foreach ($profile in $profiles) {
            dotnet $seed seed --profile $profile
            if (-not $SkipBenchmarks) {
                Get-Content -LiteralPath 'tests/map-plans.sql' -Raw |
                    docker compose exec -T test-db psql -v ON_ERROR_STOP=1 -U probe_owner -d $env:HAYYIZ_AUTH_TEST_DB |
                    Tee-Object -FilePath (Join-Path $artifacts.FullName "plans-$profile.txt") | Out-Null
                python tests/map_benchmark.py $profile |
                    Tee-Object -FilePath (Join-Path $artifacts.FullName "http-$profile.jsonl")
            }
        }
        npm.cmd --prefix web run test:e2e -- tests/map-tiles.spec.ts --workers=1
    } finally {
        Remove-Item Env:HAYYIZ_STAGE19_DISPOSABLE -ErrorAction SilentlyContinue
    }
}
