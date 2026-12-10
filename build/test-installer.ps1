# test-installer.ps1
<#
.SYNOPSIS
Installs the MSI from artifacts\release, starts the app, then removes the MSI while the app is running.

.DESCRIPTION
Needs administrator rights, so it is run by the build server and not at a desk. It fails if the
install or the removal does not finish cleanly, asks for a restart, or leaves anything behind.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$msi = Get-ChildItem "$root\artifacts\release\*.msi" | Select-Object -First 1
if (-not $msi) { throw 'There is no MSI in artifacts\release. Run build-release.ps1 first.' }
$folder = "$env:ProgramFiles\Blackglass\Trace"
$exe = "$folder\BlackglassTrace.exe"
$shortcut = "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\Blackglass Trace.lnk"

function Invoke-Msi([string[]]$Arguments, [string]$What) {
    $code = (Start-Process msiexec.exe -ArgumentList $Arguments -Wait -PassThru).ExitCode
    if ($code -ne 0) { throw "$What ended with exit code $code." }
}

Invoke-Msi @('/i', "`"$($msi.FullName)`"", '/qn', '/norestart') 'The install'
if (-not (Test-Path $exe)) { throw "The install did not put the program at $exe." }
if (-not (Test-Path $shortcut)) { throw 'The install did not add the Start menu shortcut.' }
# Only the finish screen of an install run by hand may start the app.
Start-Sleep -Seconds 3
if (Get-Process BlackglassTrace -ErrorAction SilentlyContinue) { throw 'The silent install started the app.' }

$app = Start-Process $exe -PassThru
Start-Sleep -Seconds 5
if ($app.HasExited) { throw "The app stopped straight after starting, with exit code $($app.ExitCode)." }

Invoke-Msi @('/x', "`"$($msi.FullName)`"", '/qn', '/norestart') 'The removal'
if (-not $app.WaitForExit(10000)) { throw 'The app was still running after the removal.' }
if (Test-Path $folder) { throw "The removal left $folder behind." }
if (Test-Path $shortcut) { throw 'The removal left the Start menu shortcut behind.' }

'The MSI installed, the app ran, and the MSI was removed while it was running.'