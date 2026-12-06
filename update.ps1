# Met tout à jour d'un coup :
#   1. install.ps1 : nouveau dist\ManageEverything-Setup.exe + installation sur ce PC ;
#   2. commit + push de tout le dossier sur GitHub ;
#   3. nouvelle release GitHub (tag v<version>) avec le setup en pièce jointe.
#   .\update.ps1 -Message "Ce qui a changé"
#   Plusieurs lignes ("Titre`n- point 1`n- point 2") = plusieurs points dans le pop-up « Nouveautés » de l'app.
#   -NoInstall : fabrique le setup sans toucher à la version installée sur ce PC.
#   Numéro de version (fichier VERSION, partagé avec l'APK Android) : -Bump minor (défaut) 1.1 → 1.2,
#   -Bump patch 1.1 → 1.1.1 (petite correction), -Bump major 1.4 → 2.0. Pas encore de fichier VERSION : 1.0.

param([Parameter(Mandatory)][string]$Message, [switch]$NoInstall, [ValidateSet('minor', 'patch', 'major')][string]$Bump = 'minor')

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$versionFile = Join-Path $PSScriptRoot 'VERSION'
if (Test-Path $versionFile) {
    [int[]]$p = (Get-Content $versionFile -Raw).Trim().Split('.')
    $version = switch ($Bump) {
        'major' { "$($p[0] + 1).0" }
        'minor' { if ($p[1] -ge 9) { "$($p[0] + 1).0" } else { "$($p[0]).$($p[1] + 1)" } }  # 1.9 → 2.0, jamais 1.10
        'patch' { "$($p[0]).$($p[1]).$($p[2] + 1)" }  # $p[2] absent = $null, + 1 = 1
    }
} else { $version = '1.0' }

& (Join-Path $PSScriptRoot 'install.ps1') -NoInstall:$NoInstall -Version $version
[IO.File]::WriteAllText($versionFile, $version)  # après la compilation : un échec ne saute pas de numéro
$setup = Join-Path $PSScriptRoot 'dist\ManageEverything-Setup.exe'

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
# Notes = message entier (une ligne = un point du pop-up « Nouveautés » de l'app). Fichier : un argument multiligne passe mal en PowerShell 5.1.
$notes = Join-Path $env:TEMP 'manage-everything-notes.md'
[IO.File]::WriteAllText($notes, (($Message -split "`r?`n") -notmatch '^\s*Co-Authored-By:' -join "`n").Trim())  # UTF-8 sans BOM
& $gh release create "v$version" $setup --title "Manage Everything PC $version" --notes-file $notes --target (git rev-parse HEAD)
if ($LASTEXITCODE -ne 0) { throw 'La release GitHub a échoué.' }
# Une seule release PC sur GitHub : supprime les anciennes (et leur tag).
& $gh release list -L 200 --json tagName -q '.[].tagName' | Where-Object { $_ -match '^v\d' -and $_ -ne "v$version" } |
    ForEach-Object { & $gh release delete $_ --yes --cleanup-tag }

# Annonce dans le salon Changelog du Discord (ping « Notif PC »). Token du bot lu dans discord-server\.env (hors dépôt).
# Un échec ici n'annule rien : la release est déjà publiée.
try {
    $envFile = Join-Path $PSScriptRoot '..\..\discord-server\.env'
    $token = (Get-Content $envFile -Encoding UTF8 | ConvertFrom-StringData).DISCORD_TOKEN
    # Changelog entier en puces : titre en gras, « - » → « • », lignes vides et Co-Authored-By retirées ; 2000 caractères max (Discord).
    $lines = @(($Message -split "`r?`n") | Where-Object { $_.Trim() -and $_ -notmatch '^\s*Co-Authored-By:' })
    $log = (@("**$($lines[0].Trim())**") + ($lines | Select-Object -Skip 1 | ForEach-Object { $_.Trim() -replace '^[-*]\s*', '• ' })) -join "`n"
    $link = "<https://github.com/jstlexium/manage-everything/releases/tag/v$version>"  # <> : pas d'aperçu qui répète le texte
    $head = "<@&1579097187722338374> 💻 **Nouvelle version PC : $version**`n"
    $max = 2000 - $head.Length - $link.Length - 2
    if ($log.Length -gt $max) { $log = $log.Substring(0, $max - 1) + '…' }
    $body = @{
        content = "$head$log`n$link"
        allowed_mentions = @{ roles = @('1579097187722338374') }
    } | ConvertTo-Json
    Invoke-RestMethod 'https://discord.com/api/v10/channels/1579098272298045541/messages' -Method Post `
        -Headers @{ Authorization = "Bot $token" } -UserAgent 'DiscordBot (https://github.com/jstlexium/manage-everything, 1.0)' `
        -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($body)) | Out-Null
} catch { Write-Warning "Annonce Discord ratée : $($_.Exception.Message)" }
Write-Host "Mis à jour : setup $version, code poussé, release v$version publiée."
