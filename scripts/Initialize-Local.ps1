$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$localEnv = Join-Path $root '.env'
if (Test-Path $localEnv) { return }
function New-Password {
    $bytes = [byte[]]::new(32)
    [Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
    [Convert]::ToHexString($bytes)
}
$settings = @(
    "DB_OWNER_PASSWORD=$(New-Password)"
    "DB_API_PASSWORD=$(New-Password)"
    "DB_TEST_PASSWORD=$(New-Password)"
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
