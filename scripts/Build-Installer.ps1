param(
  [Parameter(Mandatory)][string]$PublishDirectory,
  [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
  [string]$OutputDirectory,
  [string]$IsccPath
)

$ErrorActionPreference = 'Stop'

$publish = [IO.Path]::GetFullPath($PublishDirectory)
if (!(Test-Path -LiteralPath $publish -PathType Container)) { throw "Publish directory does not exist: $publish" }
foreach ($entryName in @('FengSync.exe', 'FengDriver.exe', 'FengLan.exe')) {
  if (!(Test-Path -LiteralPath (Join-Path $publish $entryName) -PathType Leaf)) { throw "Publish directory missing: $entryName" }
}

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
  $root = Split-Path -Parent $PSScriptRoot
  $OutputDirectory = Join-Path $root 'artifacts'
}
$outDir = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$baseName = "FengSync-$Version-win-x64-Setup"

if ([string]::IsNullOrWhiteSpace($IsccPath)) {
  $candidates = @(
    $env:INNO_SETUP_ISCC,
    'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
    'C:\Program Files\Inno Setup 6\ISCC.exe',
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
  ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
  $IsccPath = $candidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
  if ([string]::IsNullOrWhiteSpace($IsccPath)) {
    $command = Get-Command iscc.exe -ErrorAction SilentlyContinue
    if ($command) { $IsccPath = $command.Source }
  }
}
if ([string]::IsNullOrWhiteSpace($IsccPath) -or !(Test-Path -LiteralPath $IsccPath -PathType Leaf)) {
  throw 'Inno Setup 6 ISCC.exe was not found. Install it (winget install JRSoftware.InnoSetup) or pass -IsccPath.'
}

$iss = Join-Path (Split-Path -Parent $PSScriptRoot) 'installer\FengSync.iss'
if (!(Test-Path -LiteralPath $iss -PathType Leaf)) { throw "Installer script not found: $iss" }
& $IsccPath /Qp "/DPublishDir=$publish" "/DAppVersion=$Version" "/O$outDir" "/F$baseName" $iss
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE." }
$installer = Join-Path $outDir "$baseName.exe"
if (!(Test-Path -LiteralPath $installer -PathType Leaf)) { throw "Installer was not produced: $installer" }
$checksumPath = "$installer.sha256"
$checksum = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText($checksumPath, "$checksum  $baseName.exe`n", [Text.UTF8Encoding]::new($false))
Write-Host "Built installer: $installer"
Write-Host "Wrote checksum: $checksumPath"
