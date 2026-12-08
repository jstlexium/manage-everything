# Compile Track Anything en Release, fabrique l'installeur à partager
# (dist\ManageEverything-Setup.exe) puis l'installe sur ce PC pour l'utilisateur courant
# (%LOCALAPPDATA%\Programs\Manage Everything, raccourci du menu Démarrer, entrée dans « Applications installées »).
# Relancer ce script = nouvelle version : le setup du dossier dist est régénéré avec les dernières fonctions.
#   -NoInstall : fabrique seulement le setup, sans toucher à la version installée sur ce PC.
#   -Version 1.2 : numéro posé dans l'app et le setup (update.ps1 le passe) ; sans lui, celui du fichier VERSION.

param([switch]$NoInstall, [string]$Version)

$ErrorActionPreference = 'Stop'
$iss     = Join-Path $PSScriptRoot 'installer\ManageEverything.iss'
$setup   = Join-Path $PSScriptRoot 'dist\ManageEverything-Setup.exe'

# Numéro de version : 1.0, 1.1, 1.1.1… (fichier VERSION = dernière version publiée, augmenté par update.ps1).
$versionFile = Join-Path $PSScriptRoot 'VERSION'
if (-not $Version) { $Version = if (Test-Path $versionFile) { (Get-Content $versionFile -Raw).Trim() } else { '1.0' } }

# App Rust (dossier rust) : numéro posé dans Cargo.toml (semver : 2.3 → 2.3.0 ; l'app le rend en 2.3), puis compilation.
$rust = Join-Path $PSScriptRoot 'rust'
$cargo = Join-Path $rust 'Cargo.toml'
$semver = (@($Version.Split('.')) + @('0', '0'))[0..2] -join '.'
$toml = [IO.File]::ReadAllText($cargo)
[IO.File]::WriteAllText($cargo, ([regex]'(?m)^version = ".*"').Replace($toml, "version = `"$semver`"", 1))  # UTF-8 sans BOM
Get-Process track-anything, ManageEverything -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$rust\*" } | Stop-Process -Force
Push-Location $rust
# Par cmd : PowerShell 5.1 prend la sortie stderr de cargo (sa progression) pour des erreurs.
try { cmd /c "cargo build --release 2>&1" | Select-Object -Last 3 } finally { Pop-Location }
if ($LASTEXITCODE -ne 0) { throw 'La compilation a échoué.' }

# Dossier installé : l'exe garde le nom de l'app C# (raccourcis et épingles de la barre des tâches restent valides),
# l'icône du setup et des raccourcis, et les fonds intégrés (lus à côté de l'exe).
$output = Join-Path $PSScriptRoot 'dist\stage'
if (Test-Path $output) { Remove-Item $output -Recurse -Force }
New-Item -ItemType Directory -Force (Join-Path $output 'Assets') | Out-Null
Copy-Item (Join-Path $rust 'target\release\track-anything.exe') (Join-Path $output 'ManageEverything.exe')
Copy-Item (Join-Path $PSScriptRoot 'src\AppBureau\Assets\AppIcon2.ico') (Join-Path $output 'Assets')
Copy-Item (Join-Path $PSScriptRoot 'src\AppBureau\Assets\Wallpapers') (Join-Path $output 'Wallpapers') -Recurse

# Inno Setup (compilateur de l'installeur), installé pour l'utilisateur s'il manque.
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    winget install --id JRSoftware.InnoSetup -e --scope user --accept-source-agreements --accept-package-agreements --disable-interactivity
    $iscc = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    if (-not (Test-Path $iscc)) { throw 'Inno Setup est introuvable (winget install JRSoftware.InnoSetup).' }
}

Write-Host "Fabrication du setup $version (compression, ~1 min)..."
& $iscc /Q "/DAppVersion=$version" "/DSourceDir=$output" $iss
if ($LASTEXITCODE -ne 0) { throw 'La fabrication du setup a échoué.' }
Write-Host "Setup à partager : $setup ($([math]::Round((Get-Item $setup).Length / 1MB)) Mo)"

if ($NoInstall) { return }

# Installe ce même setup ici, en silencieux (il ferme l'app si elle tourne, pas de raccourci Bureau).
$p = Start-Process $setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/MERGETASKS="!desktopicon"' -Wait -PassThru
if ($p.ExitCode -ne 0) { throw "L'installation a échoué (code $($p.ExitCode))." }
Write-Host "Installé : $env:LOCALAPPDATA\Programs\Manage Everything (version $version)"
