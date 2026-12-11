# release-notes.ps1
<#
.SYNOPSIS
Writes the release notes for one version: its section of CHANGELOG.md followed by the SHA-256 hash of each release file.

.PARAMETER Version
The version being released, without a leading "v".

.PARAMETER OutFile
Where to write the notes.
#>
param([Parameter(Mandatory)][string]$Version, [Parameter(Mandatory)][string]$OutFile)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

$section = New-Object System.Collections.Generic.List[string]
$inside = $false
foreach ($line in Get-Content "$root\CHANGELOG.md") {
    if ($line -match '^## ') {
        if ($inside) { break }
        $inside = $line.Trim() -eq "## $Version"
        continue
    }
    if ($inside) { $section.Add($line) }
}
if ($section.Count -eq 0) { throw "CHANGELOG.md has no section for version $Version." }

$section.Add('')
$section.Add('### File hashes (SHA-256)')
$section.Add('')
$section.Add('| File | SHA-256 |')
$section.Add('| --- | --- |')
foreach ($file in Get-ChildItem "$root\artifacts\release" -File | Sort-Object Name) {
    $section.Add("| $($file.Name) | ``$((Get-FileHash $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant())`` |")
}

# Written without a byte order mark, which would show as a stray character at the top of the release page.
$full = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutFile)
[IO.File]::WriteAllText($full, ($section -join "`n").Trim(), (New-Object System.Text.UTF8Encoding($false)))
"wrote $OutFile"