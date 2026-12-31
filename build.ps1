$ErrorActionPreference = 'Stop'

# Locate Roslyn csc.exe from Visual Studio / Build Tools
$cscCandidates = @(
    'C:\Program Files\Microsoft Visual Studio\18\Enterprise\MSBuild\Current\Bin\Roslyn\csc.exe',
    'C:\Program Files\Microsoft Visual Studio\18\Professional\MSBuild\Current\Bin\Roslyn\csc.exe',
    'C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\Roslyn\csc.exe',
    'C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe',
    'C:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\Roslyn\csc.exe',
    'C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\Roslyn\csc.exe',
    'C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe',
    'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe'
)

$csc = $cscCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $csc) {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $installPath = & $vswhere -latest -products * -property installationPath
        if ($installPath) {
            $candidate = Join-Path $installPath 'MSBuild\Current\Bin\Roslyn\csc.exe'
            if (Test-Path $candidate) { $csc = $candidate }
        }
    }
}

if (-not $csc) {
    Write-Error "Roslyn csc.exe not found. Please install Visual Studio or Visual Studio Build Tools."
    exit 1
}

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = Join-Path $root 'src'
$outExe = Join-Path $root 'MicMixer.exe'
$wpfDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF'
$fxDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'

Write-Host "Building MicMixer.exe with $csc ..."

& $csc /nologo /target:winexe /platform:x64 /optimize+ `
    /win32icon:"$src\app.ico" `
    /win32manifest:"$src\app.manifest" `
    /resource:"$src\UiStyles.xaml,MicMixer.UiStyles.xaml" `
    /resource:"$src\app.ico,MicMixer.app.ico" `
    /r:"$wpfDir\PresentationCore.dll" `
    /r:"$wpfDir\PresentationFramework.dll" `
    /r:"$wpfDir\WindowsBase.dll" `
    /r:"$fxDir\System.Xaml.dll" `
    /r:"$fxDir\System.Windows.Forms.dll" `
    /r:"$fxDir\System.Drawing.dll" `
    /out:"$outExe" `
    "$src\WasapiInterop.cs" `
    "$src\RingBuffer.cs" `
    "$src\AutoTuneProcessor.cs" `
    "$src\AudioDeviceManager.cs" `
    "$src\AudioMixerEngine.cs" `
    "$src\SegmentedMeter.cs" `
    "$src\PitchCorrectionMeter.cs" `
    "$src\SettingsStore.cs" `
    "$src\MainWindow.cs" `
    "$src\Program.cs"

if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "Built successfully: $outExe"
Get-Item $outExe | Select-Object Name, Length, LastWriteTime
