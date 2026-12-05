# Met tout à jour d'un coup :
#   1. install.ps1 : nouveau dist\ManageEverything-Setup.exe + installation sur ce PC ;
#   2. commit + push de tout le dossier sur GitHub ;
#   3. nouvelle release GitHub (tag v<version>) avec le setup en pièce jointe.
#   .\update.ps1 -Message "Ce qui a changé"
#   -NoInstall : fabrique le setup sans toucher à la version installée sur ce PC.

param([Parameter(Mandatory)][string]$Message, [switch]$NoInstall)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

& (Join-Path $PSScriptRoot 'install.ps1') -NoInstall:$NoInstall
$setup = Join-Path $PSScriptRoot 'dist\ManageEverything-Setup.exe'
# Inno Setup écrit la version (date-heure de la compilation) dans le setup.
$version = "$((Get-Item $setup).VersionInfo.FileVersion)".Trim()  # Inno complète la version avec des espaces
if (-not $version) { throw 'Version du setup introuvable.' }

# git écrit ses avertissements (LF/CRLF…) sur stderr, que PowerShell 5.1 prend pour des erreurs : les échecs sont vus par $LASTEXITCODE.
$ErrorActionPreference = 'Continue'

git add -A
git diff --cached --quiet
if ($LASTEXITCODE -ne 0) {
    git commit -q -m $Message
    if ($LASTEXITCODE -ne 0) { throw 'Le commit a échoué.' }
}
git push -q origin HEAD
if ($LASTEXITCODE -ne 0) { throw 'Le push a échoué.' }

$gh = (Get-Command gh -ErrorAction SilentlyContinue).Source
if (-not $gh) { $gh = "$env:LOCALAPPDATA\Microsoft\WinGet\Packages\GitHub.cli_Microsoft.Winget.Source_8wekyb3d8bbwe\bin\gh.exe" }
& $gh release create "v$version" $setup --title "Manage Everything PC $version" --notes ($Message -split "`n")[0] --target (git rev-parse HEAD)
if ($LASTEXITCODE -ne 0) { throw 'La release GitHub a échoué.' }
# Une seule release PC sur GitHub : supprime les anciennes (et leur tag).
& $gh release list -L 200 --json tagName -q '.[].tagName' | Where-Object { $_ -match '^v\d' -and $_ -ne "v$version" } |
    ForEach-Object { & $gh release delete $_ --yes --cleanup-tag }
Write-Host "Mis à jour : setup $version, code poussé, release v$version publiée."
