[CmdletBinding()]
param(
    [ValidateSet('Check','Editor','Materials','Game','Package','Verify')]
    [string]$Phase = 'Check',
    [string]$UE = 'F:\Program Files\Epic Games\UE_5.9',
    [string]$VerifyAgainst = ''
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$engine = Join-Path $UE 'Engine'
$project = Join-Path $root 'LyraCinema.uproject'
$staged = Join-Path $root 'Saved\StagedBuilds\Windows'
$build = Join-Path $engine 'Build\BatchFiles\Build.bat'
$uat = Join-Path $engine 'Build\BatchFiles\RunUAT.bat'
$editor = Join-Path $engine 'Binaries\Win64\UnrealEditor-Cmd.exe'
$materials = Join-Path $root 'Tools\Celestial.py'

function Require-File([string]$Path) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf) -or (Get-Item -LiteralPath $Path).Length -lt 1) {
        throw "Missing or empty: $Path"
    }
}
function Check-Materials {
    foreach ($name in 'M_SiderealAlloy','M_Radiance','M_Aureole') {
        Require-File "$root\Content\Celestial\$name.uasset"
    }
}
function Check-Package {
    foreach ($name in 'LyraCinema.exe','LyraCinema\Binaries\Win64\LyraCinema.exe',
        'LyraCinema\Content\Paks\global.ucas','LyraCinema\Content\Paks\global.utoc',
        'LyraCinema\Content\Paks\LyraCinema-Windows.pak','LyraCinema\Content\Paks\LyraCinema-Windows.ucas',
        'LyraCinema\Content\Paks\LyraCinema-Windows.utoc') { Require-File "$staged\$name" }
    $inner = 'LyraCinema\Binaries\Win64\LyraCinema.exe'
    $game = "$root\Binaries\Win64\LyraCinema.exe"
    Require-File $game
    if ((Get-FileHash -LiteralPath $game).Hash -ne (Get-FileHash -LiteralPath "$staged\$inner").Hash) {
        throw 'Staged executable differs from compiled game. Run Package.'
    }
    if ($VerifyAgainst) {
        $checked = 0
        foreach ($file in (Get-ChildItem -LiteralPath $staged -Recurse -File)) {
            $rel = $file.FullName.Substring($staged.Length+1)
            if ($rel -match '(^|\\)Saved\\|\.pdb$') { continue }
            $to = Join-Path $VerifyAgainst $rel
            Require-File $to
            if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $to).Hash) {
                throw "Mismatch: $rel"
            }
            $checked++
        }
        Write-Host "Verified $checked staged files against $VerifyAgainst"
    }
    Write-Host "Staged: $staged\LyraCinema.exe"
}
function Build-Target([string]$Target) {
    & $build $Target Win64 Development "-Project=$project" -WaitMutex -NoHotReloadFromIDE -NoUBA -NoUBALocal -MaxParallelActions=1
    if ($LASTEXITCODE -ne 0) { throw "$Target build returned $LASTEXITCODE" }
}

if ($Phase -eq 'Verify') { Check-Package; exit 0 }
foreach ($path in $project,$build,$uat,$editor,$materials,"$engine\Build\Build.version",
    "$root\Source\LyraCinema\LyraLibrary.h","$root\Source\LyraCinema\LyraLibrary.cpp",
    "$root\Source\LyraCinema\LyraGeometry.h","$root\Source\LyraCinema\LyraHall.cpp",
    "$root\Source\LyraCinema\LyraObservatory.cpp","$root\Config\DefaultEngine.ini") { Require-File $path }
$ver = [IO.File]::ReadAllText("$engine\Build\Build.version") | ConvertFrom-Json
if ($ver.MajorVersion -ne 5 -or $ver.MinorVersion -ne 9) { throw 'Expected Unreal Engine 5.9' }
Write-Host "UE 5.9.$($ver.PatchVersion) at $UE"
switch ($Phase) {
    Check { Check-Materials; Write-Host "Project files OK: $project" }
    Editor { Build-Target 'LyraCinemaEditor' }
    Materials {
        Build-Target 'LyraCinemaEditor'
        & $editor $project -run=pythonscript "-script=$materials" -nullrhi -unattended -NoSound -NoSplash -stdout -NoP4
        if ($LASTEXITCODE -ne 0) { throw "Material generation returned $LASTEXITCODE" }
        Check-Materials
    }
    Game { Build-Target 'LyraCinema'; Require-File "$root\Binaries\Win64\LyraCinema.exe" }
    Package {
        Check-Materials
        Build-Target 'LyraCinemaEditor'
        Build-Target 'LyraCinema'
        & $uat BuildCookRun "-project=$project" -noP4 -unattended -utf8output -installed -nocompileuat -NoCompileEditor -platform=Win64 -clientconfig=Development -skipbuild -cook -map=/Engine/Maps/Entry -stage -pak -iostore -compressed -nodebuginfo
        if ($LASTEXITCODE -ne 0) { throw "Packaging returned $LASTEXITCODE" }
        Check-Package
    }
}
