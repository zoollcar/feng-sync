param(
  [Parameter(Mandatory)][string]$PublishDirectory,
  [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
  [Parameter(Mandatory)][string]$InstallerPath,
  [Parameter(Mandatory)][string]$Sha256Path
)

$ErrorActionPreference = 'Stop'

$publish = [IO.Path]::GetFullPath($PublishDirectory)
$installer = [IO.Path]::GetFullPath($InstallerPath)
$sha = [IO.Path]::GetFullPath($Sha256Path)
$expectedInstallerName = "FengSync-$Version-win-x64-Setup.exe"
$expectedShaName = "$expectedInstallerName.sha256"

if (!(Test-Path -LiteralPath $publish -PathType Container)) { throw "Publish directory does not exist: $publish" }
if (!(Test-Path -LiteralPath $installer -PathType Leaf)) { throw "Release installer does not exist: $installer" }
if (!(Test-Path -LiteralPath $sha -PathType Leaf)) { throw "Release checksum does not exist: $sha" }
if ((Split-Path -Leaf $installer) -cne $expectedInstallerName) { throw "Release installer must be named $expectedInstallerName." }
if ((Split-Path -Leaf $sha) -cne $expectedShaName) { throw "Release checksum must be named $expectedShaName." }
if ((Get-Item -LiteralPath $installer).Length -eq 0) { throw "Release installer is empty: $installer" }

foreach ($obsolete in @('FengSync.Updater.exe', 'release-manifest.json')) {
  if (Test-Path -LiteralPath (Join-Path $publish $obsolete)) { throw "Release output contains obsolete file: $obsolete" }
}

# The release folder offers several entry points. FengDriver (cloud drive manager) and FengLan (LAN transfer)
# are separate executables in the same product, so both must ship and carry the same product version.
foreach ($entryName in @('FengSync.exe', 'FengDriver.exe', 'FengLan.exe')) {
  $entry = Join-Path $publish $entryName
  if (!(Test-Path -LiteralPath $entry -PathType Leaf)) { throw "Release output missing: $entryName" }
  $entryVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($entry).ProductVersion
  if ($entryVersion -cne $Version) { throw "$entryName ProductVersion '$entryVersion' must equal release version '$Version'." }
}
$cli = Join-Path $publish 'FengSync.Cli.exe'
if (!(Test-Path -LiteralPath $cli -PathType Leaf)) { throw "Release output missing: FengSync.Cli.exe" }
$cliVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($cli).ProductVersion
if ($cliVersion -cne $Version -and !$cliVersion.StartsWith("$Version+", [StringComparison]::Ordinal)) { throw "FengSync.Cli.exe ProductVersion '$cliVersion' must start with release version '$Version'." }

$actualHash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
$expectedChecksumLine = "$actualHash  $expectedInstallerName"
$checksumLine = (Get-Content -LiteralPath $sha -Raw).Trim()
if ($checksumLine -cne $expectedChecksumLine) { throw "Release checksum must contain exactly '$expectedChecksumLine'." }

Write-Host "Release package gates passed for $expectedInstallerName."
