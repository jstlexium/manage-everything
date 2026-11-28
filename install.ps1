# Compile Manage Everything en Release, fabrique l'installeur à partager
# (dist\ManageEverything-Setup.exe) puis l'installe sur ce PC pour l'utilisateur courant
# (%LOCALAPPDATA%\Programs\Manage Everything, raccourci du menu Démarrer, entrée dans « Applications installées »).
# Relancer ce script = nouvelle version : le setup du dossier dist est régénéré avec les dernières fonctions.
#   -NoInstall : fabrique seulement le setup, sans toucher à la version installée sur ce PC.

param([switch]$NoInstall)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\AppBureau\AppBureau.csproj'
$iss     = Join-Path $PSScriptRoot 'installer\ManageEverything.iss'
$setup   = Join-Path $PSScriptRoot 'dist\ManageEverything-Setup.exe'

# Numéro de version = date et heure de la compilation : chaque setup est plus récent que le précédent.
$now = Get-Date
$version = '{0}.{1}.{2}.{3}' -f $now.Year, $now.Month, $now.Day, ($now.Hour * 100 + $now.Minute)

# « dotnet build » et pas « publish » : publish oublie ManageEverything.pri (XAML compilé) et l'app plante au lancement.
dotnet build $project -c Release -p:Platform=x64 -p:Version=$version --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'La compilation a échoué.' }
$output = Join-Path $PSScriptRoot 'src\AppBureau\bin\x64\Release\net9.0-windows10.0.26100.0\win-x64'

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
