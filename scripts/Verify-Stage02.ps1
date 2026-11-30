#requires -Version 7.3
[CmdletBinding()]
param([switch]$InstallDevelopment)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
Push-Location $root
try {
    . ./scripts/Use-LocalTools.ps1
    ./scripts/Initialize-Local.ps1
    $settings = Get-Content .env -Raw | ConvertFrom-StringData
    $spec = Get-Content src/Hayyiz.Data/Schema/baseline-v1.json -Raw | ConvertFrom-Json
    $archive = Get-Item (Join-Path .. $spec.source_archive)
    if ((Get-FileHash $archive.FullName).Hash -ne $spec.archive_sha256) { throw 'Unexpected reference archive checksum.' }
    $run = [guid]::NewGuid().ToString('N')
    $source = New-Item -ItemType Directory ".local/stage02/$run" -Force
    tar -xf $archive.FullName -C $source.FullName
    $gdb = Join-Path $source.FullName $spec.file_geodatabase
    docker compose --profile verify up -d --wait db test-db
    docker compose build filegdb
    dotnet tool restore
    dotnet restore Hayyiz.sln --locked-mode
    dotnet build Hayyiz.sln --no-restore
    $testDb = "hayyiz_schema_$run"
    docker compose exec -T test-db createdb -U probe_owner $testDb
    docker compose exec -T test-db psql -U probe_owner -d $testDb -v ON_ERROR_STOP=1 -c 'CREATE EXTENSION postgis'
    $targets = @('test-db')
    if ($InstallDevelopment) { $targets += 'db' }
    foreach ($service in $targets) {
        if ($service -eq 'test-db') {
            $database=$testDb
            $role='probe_owner'
            $port=55439
            $env:PGPASSWORD=$settings.DB_TEST_PASSWORD
        } else {
            $database='hayyiz'
            $role='hayyiz_owner'
            $port=5439
            $env:PGPASSWORD=$settings.DB_OWNER_PASSWORD
        }
        $env:ConnectionStrings__Hayyiz="Host=127.0.0.1;Port=$port;Database=$database;Username=$role;Password=$env:PGPASSWORD"
        $migration = @()
        if ($service -eq 'test-db') { $migration = @('20261130063831_SourceBaseline') }
        dotnet ef database update @migration --no-build --project src/Hayyiz.Data --startup-project src/Hayyiz.Api
        $runner = @('compose','run','--rm','-T','--no-deps','-e',"PGHOST=$service",'-e',"PGUSER=$role",'-e',"PGDATABASE=$database",'-e','PGPASSWORD','-v',"${gdb}:/source/data.gdb:ro",'filegdb')
        $preview = docker @runner dry-run --batch-size 7
        $preview | Write-Output
        $hash = (($preview | Where-Object { $_ -match '^Source SHA256 ' }) -split ' ')[-1]
        if ($hash -notmatch '^[a-f0-9]{64}$') { throw 'Missing source fingerprint.' }
        foreach ($line in $preview | Where-Object { $_.StartsWith('{') }) {
            $summary = $line | ConvertFrom-Json
            if ($summary.schema_error -or $summary.rejected -or $summary.conflicting) { throw "Review source differences in $($summary.layer)" }
        }
        docker @runner load --confirm $hash --batch-size 7
        docker @runner verify
        if ($service -eq 'test-db') {
            dotnet ef database update --no-build --project src/Hayyiz.Data --startup-project src/Hayyiz.Api
        }
        $repeat = docker @runner load --confirm $hash --batch-size 3
        $repeat | Write-Output
        $unchanged = 0
        foreach ($line in $repeat | Where-Object { $_.StartsWith('{') }) {
            $layer = $line | ConvertFrom-Json
            if ($layer.ready -or $layer.conflicting -or $layer.rejected) { throw "Retry mismatch in $($layer.layer)" }
            $unchanged += $layer.unchanged
        }
        if ($unchanged -ne 96) { throw "Expected 96 unchanged source rows, found $unchanged." }
        docker @runner verify
        if ($service -eq 'test-db') {
            Get-Content -Raw ./tests/filegdb/catalog.sql | docker compose exec -T test-db psql -v ON_ERROR_STOP=1 -U probe_owner -d $testDb
            docker compose exec -T test-db psql -v ON_ERROR_STOP=1 -U probe_owner -d $testDb -c "UPDATE ref.au_lut_district_zone SET name='verification conflict' WHERE `"OBJECTID`"=(SELECT min(`"OBJECTID`") FROM ref.au_lut_district_zone)"
            docker @runner review
            docker @runner review
            $count = docker compose exec -T test-db psql -At -U probe_owner -d $testDb -c "SELECT count(*) FROM imports.source_discrepancies WHERE payload ? 'name' AND layer_name='au_lut_district_zone'"
            if ($count.Trim() -ne '1') { throw 'Conflict was not retained exactly once.' }
            docker compose run --rm -T --no-deps -e "PGHOST=$service" -e "PGUSER=$role" -e "PGDATABASE=$database" -e PGPASSWORD -v "${gdb}:/source/data.gdb:ro" -v "${root}/tests/filegdb:/tests:ro" --entrypoint python3 filegdb /tests/filled_source.py
        }
    }
    docker compose exec -T test-db dropdb -U probe_owner $testDb
} finally {
    Remove-Item Env:PGPASSWORD,Env:ConnectionStrings__Hayyiz -ErrorAction SilentlyContinue
    Pop-Location
}
