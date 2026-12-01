
#requires -Version 7.3
[CmdletBinding()]
param([switch]$Regressions)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

& "$PSScriptRoot/Verify-Stage07.ps1" -AdditionalChecks {
    npm.cmd --prefix web run test:e2e -- tests/review-administration.spec.ts --workers=1
    $captures = New-Item -ItemType Directory -Force '.local/stage15-review'
    Get-ChildItem web/test-results -Filter 'review-split.png' -Recurse -File |
        Copy-Item -Destination $captures.FullName
}
if ($Regressions) {
    & "$PSScriptRoot/Verify-Stage07.ps1" -AdditionalChecks {
        npm.cmd --prefix web run test:e2e -- tests/editor-workbench.spec.ts tests/role-workspaces.spec.ts --workers=2
        python tests/review_api.py
    }
}
