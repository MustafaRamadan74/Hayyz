$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$localEnv = Join-Path $root '.env'
$localShare = Join-Path (Split-Path $root) 'ACUD-Share'
if (-not (Test-Path -LiteralPath $localShare)) {
    New-Item -ItemType Directory -Path $localShare | Out-Null
    [IO.File]::WriteAllText((Join-Path $localShare '.acud-root'), 'acud-local-development-v1')
}
function New-Password {
    $bytes = [byte[]]::new(32)
    [Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
    [Convert]::ToHexString($bytes)
}
$privateDir = Join-Path $root '.local/demo-credentials'
if (-not (Test-Path -LiteralPath $privateDir)) { New-Item -ItemType Directory -Path $privateDir -Force | Out-Null }
if ($IsWindows) {
    $owner = [Security.Principal.WindowsIdentity]::GetCurrent().User
    & icacls.exe $privateDir /inheritance:r /grant:r "*$($owner.Value):(OI)(CI)F" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not protect the demo credentials directory.' }
    $rules = (Get-Acl -LiteralPath $privateDir).GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])
    $otherReaders = $rules | Where-Object {
        $_.AccessControlType -eq 'Allow' -and $_.IdentityReference -ne $owner
    }
    if ($otherReaders) { throw 'The demo credentials directory has an unexpected access grant.' }
} else {
    & chmod 700 $privateDir
    if ($LASTEXITCODE -ne 0) { throw 'Could not protect the demo credentials directory.' }
}
if (Test-Path -LiteralPath $localEnv) {
    $existing = [IO.File]::Open($localEnv, 'Open', 'ReadWrite', 'None')
    try {
        $reader = [IO.StreamReader]::new($existing, [Text.Encoding]::UTF8, $true, 1024, $true)
        try { $text = $reader.ReadToEnd() } finally { $reader.Dispose() }
        if ($text -notmatch '(?m)^DB_SEED_PASSWORD=') {
            $suffix = [Text.Encoding]::UTF8.GetBytes("`nDB_SEED_PASSWORD=$(New-Password)`n")
            $existing.Write($suffix, 0, $suffix.Length)
        }
    } finally { $existing.Dispose() }
    return
}
$settings = @(
    "DB_OWNER_PASSWORD=$(New-Password)"
    "DB_API_PASSWORD=$(New-Password)"
    "DB_TEST_PASSWORD=$(New-Password)"
    "DB_SEED_PASSWORD=$(New-Password)"
)
# CreateNew prevents a concurrent initializer from replacing local credentials.
$file = [IO.File]::Open($localEnv, 'CreateNew', 'Write', 'None')
try {
    if ($IsWindows) {
        $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
        $acl = Get-Acl -LiteralPath $localEnv
        $acl.SetAccessRuleProtection($true, $false)
        $acl.SetAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid, 'FullControl', 'Allow'))
        Set-Acl -LiteralPath $localEnv -AclObject $acl
    } else { & chmod 600 $localEnv }
    $content = [Text.Encoding]::UTF8.GetBytes(($settings -join [Environment]::NewLine) + [Environment]::NewLine)
    $file.Write($content, 0, $content.Length)
} finally { $file.Dispose() }
