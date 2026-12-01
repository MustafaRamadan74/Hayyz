#requires -Version 7.3
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
& "$PSScriptRoot/Verify-Stage07.ps1" -AdditionalChecks {
    try {
        $env:HAYYIZ_STAGE18_DISPOSABLE = '1'
        npm.cmd --prefix web run test:e2e -- tests/direct-messages.spec.ts --workers=1
        $captures = New-Item -ItemType Directory -Force '.local/stage18-review'
        Get-ChildItem web/test-results -Recurse -File -Filter 'chat-inbox.png' | Copy-Item -Force -Destination $captures.FullName
    } finally {
        Remove-Item Env:HAYYIZ_STAGE18_DISPOSABLE -ErrorAction SilentlyContinue
    }
}
