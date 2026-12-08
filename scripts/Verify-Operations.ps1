#requires -Version 7.3
[CmdletBinding()]
param([switch]$WithCadDecoder)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
$share = Join-Path $root ".local/operations-share-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $share | Out-Null
[IO.File]::WriteAllText((Join-Path $share '.acud-root'), 'operations-verifier')
$env:ACUD_TEST_MIRROR_ROOT = $share
${env:ACUD__Storage__FileRoots__local-development__Path} = $share
${env:ACUD__Storage__FileRoots__local-development__Identity} = 'operations-verifier'
$decoder = $null
try {
    if ($WithCadDecoder) {
        Push-Location $root
        try {
            $image = (docker compose images -q shapefile).Trim()
            if (!$image) { throw 'Start the local CAD service before verifying stored drawings.' }
            $name = 'acud-verify-cad-' + [guid]::NewGuid().ToString('N')
            docker run --rm --detach --pull=never --name $name -p '127.0.0.1::8091' --read-only --cap-drop ALL --tmpfs '/tmp:rw,nosuid,nodev,noexec,size=134217728' $image | Out-Null
            $decoder = $name
            $address = (docker port $decoder '8091/tcp').Trim()
            if ($address -notmatch '^127\.0\.0\.1:[0-9]+$') { throw 'The verifier requires a loopback CAD service.' }
            $env:ACUD__ShapefileOrigin = 'http://' + $address
            $env:ACUD_TEST_STORED_CAD = '1'
        } finally { Pop-Location }
    }
    & "$PSScriptRoot/Verify-Stage07.ps1" -AdditionalChecks {
        python tests/operational_api.py
        $seed = 'src/ACUD.Seed/bin/Debug/net11.0/ACUD.Seed.dll'
        dotnet $seed seed --profile city50
        $city = @'
SELECT count(*),count(*) FILTER (WHERE s.code='A'),count(*) FILTER (WHERE s.code='B'),
       count(*) FILTER (WHERE ST_IsValid(p."Shape") AND ST_SRID(p."Shape")=22992),
       md5(string_agg(k.feature_id::text,',' ORDER BY k.fixture_key))
FROM demo.feature_keys k JOIN gis.cp_parcel p USING (feature_id)
JOIN auth.feature_scopes f USING (feature_id) JOIN auth.scopes s USING (scope_id)
WHERE k.fixture_key ~ '^city50-[0-9]+$';
'@
        $db = $env:ACUD_AUTH_TEST_DB
        $first = $city | docker compose exec -T test-db psql -Atq -v ON_ERROR_STOP=1 -U probe_owner -d $db
        dotnet $seed seed --profile city50
        $second = $city | docker compose exec -T test-db psql -Atq -v ON_ERROR_STOP=1 -U probe_owner -d $db
        if ($first -cne $second -or $first -notmatch '^50\|25\|25\|50\|[a-f0-9]{32}$') {
            throw 'City 50 identities, geometry validity or scope totals differ.'
        }
        Write-Host "City 50 idempotency and valid EPSG:22992 geometry verified ($second)."
    }
} finally {
    if ($decoder) { docker stop $decoder | Out-Null }
    if ($WithCadDecoder) { Remove-Item Env:ACUD__ShapefileOrigin,Env:ACUD_TEST_STORED_CAD -ErrorAction SilentlyContinue }
    Remove-Item Env:ACUD_TEST_MIRROR_ROOT -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath 'Env:ACUD__Storage__FileRoots__local-development__Path',
        'Env:ACUD__Storage__FileRoots__local-development__Identity' -ErrorAction SilentlyContinue
}
