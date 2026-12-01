
#requires -Version 7.3
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

& "$PSScriptRoot/Verify-Stage07.ps1" -AdditionalChecks {
    npm.cmd --prefix web run test:e2e -- tests/editor-workbench.spec.ts tests/role-workspaces.spec.ts --workers=2
    $captures = New-Item -ItemType Directory -Force '.local/stage14-review'
    Get-ChildItem web/test-results -Filter 'shared-boundary.png' -Recurse -File |
        Copy-Item -Destination $captures.FullName
    python tests/spatial_api.py
}
