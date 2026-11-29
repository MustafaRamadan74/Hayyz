[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path $PSScriptRoot
$localDir = Join-Path $root '.local'
New-Item -ItemType Directory -Force $localDir | Out-Null
$sdk = (Get-Content "$root/global.json" -Raw | ConvertFrom-Json).sdk.version
$node = (Get-Content "$root/web/.node-version" -Raw).Trim()

function Expand-VerifiedTool($Url, $Digest, $Algorithm, $Destination) {
    $archive = Join-Path $localDir ([IO.Path]::GetFileName($Url))
    & curl.exe --fail --silent --show-error --location --retry 2 --output $archive $Url
    if ($LASTEXITCODE -ne 0) { throw "Download failed for $Url" }
    if ((Get-FileHash $archive -Algorithm $Algorithm).Hash -ne $Digest) {
        throw "Checksum failed for $archive"
    }
    New-Item -ItemType Directory -Force $Destination | Out-Null
    & tar.exe -xf $archive -C $Destination
    if ($LASTEXITCODE -ne 0) { throw "Could not unpack $archive" }
    Remove-Item -LiteralPath $archive
}

if (-not (Test-Path "$localDir/dotnet/sdk/$sdk")) {
    $releases = Invoke-RestMethod 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/11.0/releases.json'
    $release = $releases.releases.sdks | Where-Object version -eq $sdk | Select-Object -First 1
    $file = $release.files | Where-Object { $_.rid -eq 'win-x64' -and $_.url.EndsWith('.zip') } | Select-Object -First 1
    if (-not $file.hash) { throw "No published SHA512 for Windows SDK $sdk" }
    Expand-VerifiedTool $file.url $file.hash 'SHA512' "$localDir/dotnet"
}
if (-not (Test-Path "$localDir/node-v$node-win-x64/node.exe")) {
    $base = "https://nodejs.org/dist/v$node"
    $name = "node-v$node-win-x64.zip"
    $sums = (Invoke-WebRequest "$base/SHASUMS256.txt").Content
    if ($sums -is [byte[]]) { $sums = [Text.Encoding]::UTF8.GetString($sums) }
    $line = ($sums -split '\r?\n') | Where-Object { $_.EndsWith("  $name") }
    if (-not $line) { throw "No published SHA256 for $name" }
    Expand-VerifiedTool "$base/$name" ($line -split '\s+')[0] 'SHA256' $localDir
}
& "$localDir/dotnet/dotnet.exe" --list-sdks
& "$localDir/node-v$node-win-x64/node.exe" --version
