#requires -Version 7.3
[CmdletBinding()]
param(
    [ValidateSet('Workspace','Scale','Fallback','Lock')][string]$Case = 'Workspace',
    [string]$ReaderOrigin = 'http://127.0.0.1:58971',
    [string]$PdfOrigin = 'http://127.0.0.1:58972',
    [string]$Grep
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$settings = @{
    NEXT_PUBLIC_LOCK_EDIT_IMPORT = if ($Case -eq 'Lock') { 'true' } else { 'false' }
    ACUD__ShapefileOrigin = if ($Case -eq 'Fallback') { $null } else { $ReaderOrigin }
    ACUD__PdfOrigin = $PdfOrigin
    ACUD_TEST_PDF_FALLBACK = if ($Case -eq 'Fallback') { '1' } else { $null }
    ACUD_TEST_AUDIT_SCALE = if ($Case -eq 'Scale') { '1' } else { $null }
}
$previous = @{}
foreach ($name in $settings.Keys) {
    $previous[$name] = [Environment]::GetEnvironmentVariable($name)
    [Environment]::SetEnvironmentVariable($name, $settings[$name])
}
try {
    $profileName = if ($Case -eq 'Scale') { 'nac259' } else { 'small' }
    $testFilter = if ($Grep) { $Grep } else {
        switch ($Case) {
            'Fallback' { 'primary document reader is unavailable' }
            'Scale' { "audit's exact parcel set|retains the complete parcel set" }
            'Lock' { 'construction lock' }
            'Workspace' { $null }
        }
    }
    $prepareScale = if ($Case -eq 'Scale') {
        {
            @'
BEGIN;
SELECT set_config('hayyiz.actor_id','a6000000-0000-4000-8000-000000000007',true);
UPDATE gis.cp_parcel SET district_name='Round 9 control district'
WHERE catalog.normalize_ar(district_name) LIKE '%' || catalog.normalize_ar(catalog.resolve_alias('district','R7')) || '%';

WITH sample AS (
    SELECT feature_id FROM gis.cp_parcel WHERE parcel_number LIKE 'NAC-L-%' ORDER BY parcel_number LIMIT 75
)
UPDATE gis.cp_parcel p SET district_name='الحي السكني السابع — R7',landuse_type_id=NULL
FROM sample WHERE p.feature_id=sample.feature_id;
COMMIT;
'@ | docker compose exec -T test-db psql -v ON_ERROR_STOP=1 -U probe_owner -d $env:ACUD_AUTH_TEST_DB
        }
    }
    $checkIndex = if ($Case -eq 'Fallback') {
        {
            $query = @'
SELECT count(*) FROM docs.document_text_index i
JOIN docs.document_versions v USING(document_id,version_no)
JOIN docs.document_text_jobs j USING(document_id,version_no)
WHERE v.original_filename='QA fallback report.pdf' AND j.status='indexed'
    AND strpos(i.extracted_text,'stagingword')>0;
'@
            for ($attempt = 0; $attempt -lt 15; $attempt++) {
                $count = $query | docker compose exec -T test-db psql -At -v ON_ERROR_STOP=1 -U probe_owner -d $env:ACUD_AUTH_TEST_DB
                if ([int]$count -gt 0) {
                    Write-Host "Verified that the background worker indexed the PDF without the Python reader."
                    return
                }
                Start-Sleep -Seconds 1
            }
            throw 'The document did not enter the persistent text index.'
        }
    }
    & "$PSScriptRoot/Verify-Stage07.ps1" -FixtureProfile $profileName -AfterSeed $prepareScale -AdditionalChecks $checkIndex -BrowserTests {
        $testArgs = @('--prefix','web','run','test:e2e','--','tests/round9.spec.ts','--workers=1')
        if ($testFilter) { $testArgs += @('--grep',$testFilter) }
        npm.cmd @testArgs
    }
} finally {
    foreach ($name in $previous.Keys) {
        [Environment]::SetEnvironmentVariable($name, $previous[$name])
    }
}
