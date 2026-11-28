# Régénère WuwaNames.Fr.cs : noms officiels français (personnages, armes, versions, bannières) de Wuthering Waves.
# Source : textes du jeu extraits (github.com/Arikatsu/WutheringWaves_Data), ~110 Mo téléchargés (anglais + français).
# À relancer à chaque nouvelle version du jeu :  powershell -File WuwaNames.Fr.ps1
# Fichiers déjà téléchargés :                    powershell -File WuwaNames.Fr.ps1 -En en.json -Fr fr.json
param([string]$En, [string]$Fr)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

function Get-Text([string]$path, [string]$lang) {
    if ($path) { return [IO.File]::ReadAllText($path) }
    $url = "https://raw.githubusercontent.com/Arikatsu/WutheringWaves_Data/master/Textmaps/$lang/multi_text/MultiText.json"
    Write-Host "Téléchargement $lang..."
    return (Invoke-WebRequest $url -UseBasicParsing).Content
}

$rx = [regex]'"Id":\s*"([^"]*)",\s*"Content":\s*"((?:[^"\\]|\\.)*)"'
function Read-Map([string]$text) {
    $map = @{}
    foreach ($m in $rx.Matches($text)) { $map[$m.Groups[1].Value] = $m.Groups[2].Value }
    $map
}
$enMap = Read-Map (Get-Text $En 'en')
$frMap = Read-Map (Get-Text $Fr 'fr')

# Ordre de priorité quand un même nom anglais a plusieurs traductions (« Lily » : le personnage avant la fleur).
$kinds = '^RoleInfo_\d+_Name$', '^WeaponConf_\d+_WeaponName$', '^Advertising_VersionTitle_\d+$', '^AdvertisingCharacter_\d+_GetWay$'
$names = [ordered]@{}
$seen = New-Object 'System.Collections.Generic.HashSet[string]'
foreach ($kind in $kinds) {
    foreach ($id in ($enMap.Keys -match $kind | Sort-Object)) {
        $en = ('"' + $enMap[$id] + '"' | ConvertFrom-Json)
        $fr = if ($frMap.ContainsKey($id)) { ('"' + $frMap[$id] + '"' | ConvertFrom-Json) } else { $null }
        if (-not $en -or -not $fr -or $en -match '[<{]' -or -not $seen.Add($en)) { continue }
        # Nom identique en français : pas dans la table, mais il bloque les traductions moins prioritaires.
        if ($en -cne $fr) { $names[$en] = $fr }
    }
}

function Quote([string]$s) { '"' + ($s -replace '\\', '\\' -replace '"', '\"') + '"' }
$lines = $names.Keys | ForEach-Object { "        [$(Quote $_)] = $(Quote $names[$_])," }
$out = @"
// Généré par WuwaNames.Fr.ps1 le $(Get-Date -Format 'yyyy-MM-dd') : ne pas modifier à la main.
namespace AppBureau.Games;

public static partial class WuwaNames
{
    private static readonly Dictionary<string, string> Fr = new()
    {
$($lines -join "`r`n")
    };
}
"@
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'WuwaNames.Fr.cs'), $out, [Text.UTF8Encoding]::new($true))
Write-Host "$($names.Count) noms écrits dans WuwaNames.Fr.cs"
