# build-release.ps1
<#
.SYNOPSIS
Builds the release files into artifacts\release: the MSI installer and a portable zip.

.PARAMETER SkipTests
Builds without running the tests first, for when they have already been run.

.PARAMETER Version

The version to stamp on the program and the installer. Defaults to the one in Directory.Build.props.
#>
param([string]$Version, [switch]$SkipTests)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$versionArgs = @()
if ($Version) { $versionArgs = @("-p:VersionPrefix=$Version") }
else { $Version = ([xml](Get-Content "$root\Directory.Build.props")).Project.PropertyGroup.VersionPrefix | Where-Object { $_ } | Select-Object -First 1 }

$publish = "$root\artifacts\publish\win-x64"
$release = "$root\artifacts\release"
Remove-Item $publish -Recurse -Force -ErrorAction SilentlyContinue
New-Item $release -ItemType Directory -Force | Out-Null

if (-not $SkipTests) {
    dotnet test "$root\Trace.slnx" -c Release --nologo -v q
    if ($LASTEXITCODE) { throw 'Tests failed.' }
}

# One program file with the .NET runtime inside it, plus the few native libraries WPF loads,
# so nothing needs installing first and nothing is unpacked to a temporary folder at start-up.
dotnet publish "$root\src\Blackglass.Trace" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=none -o $publish --nologo -v q @versionArgs
if ($LASTEXITCODE) { throw 'Publish failed.' }

dotnet build "$root\installer" -c Release --nologo -v q "-p:PublishDir=$publish\" @versionArgs
if ($LASTEXITCODE) { throw 'Installer build failed.' }
Copy-Item "$root\installer\bin\Release\en-US\BlackglassTrace-$Version-x64.msi" $release -Force

$zip = "$release\BlackglassTrace-$Version-x64-portable.zip"
Remove-Item $zip -ErrorAction SilentlyContinue
Compress-Archive -Path "$publish\*" -DestinationPath $zip

Get-ChildItem $release | ForEach-Object { '{0,8:N1} MB  {1}' -f ($_.Length / 1MB), $_.Name }