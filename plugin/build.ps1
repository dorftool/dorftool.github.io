param(
    [Parameter(Mandatory=$true)][string]$GameDir,
    [string]$Configuration = 'Release',
    [string]$CompilerPath = '',
    [string]$BepInExReferenceDir = ''
)

$ErrorActionPreference = 'Stop'
$projectDir = $PSScriptRoot
$outputDir = Join-Path $projectDir "bin\$Configuration"
if ([string]::IsNullOrWhiteSpace($BepInExReferenceDir)) {
    $BepInExReferenceDir = $GameDir
}

if ([string]::IsNullOrWhiteSpace($CompilerPath)) {
    $CompilerPath = Join-Path $projectDir '.tools\roslyn\tasks\net472\csc.exe'
}

if (!(Test-Path -LiteralPath $CompilerPath)) {
    $compilerVersion = '4.8.0'
    $toolsDir = Join-Path $projectDir '.tools'
    $packagePath = Join-Path $toolsDir "microsoft.net.compilers.toolset.$compilerVersion.nupkg"
    $packageUri = "https://api.nuget.org/v3-flatcontainer/microsoft.net.compilers.toolset/$compilerVersion/microsoft.net.compilers.toolset.$compilerVersion.nupkg"

    New-Item -ItemType Directory -Path $toolsDir -Force | Out-Null
    Invoke-WebRequest -Uri $packageUri -OutFile $packagePath

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $roslynDir = Join-Path $toolsDir 'roslyn'
    if (Test-Path -LiteralPath $roslynDir) {
        Remove-Item -LiteralPath $roslynDir -Recurse -Force
    }
    [System.IO.Compression.ZipFile]::ExtractToDirectory($packagePath, $roslynDir)
}

if (!(Test-Path -LiteralPath $CompilerPath)) {
    throw "Roslyn compiler not found after bootstrap: $CompilerPath"
}

$references = @(
    (Join-Path $BepInExReferenceDir 'BepInEx\core\BepInEx.dll'),
    (Join-Path $BepInExReferenceDir 'BepInEx\core\0Harmony.dll'),
    (Join-Path $GameDir 'Dorfromantik_Data\Managed\Assembly-CSharp.dll'),
    (Join-Path $GameDir 'Dorfromantik_Data\Managed\UnityEngine.CoreModule.dll'),
    (Join-Path $GameDir 'Dorfromantik_Data\Managed\UnityEngine.dll'),
    (Join-Path $GameDir 'Dorfromantik_Data\Managed\UnityEngine.InputLegacyModule.dll'),
    (Join-Path $GameDir 'Dorfromantik_Data\Managed\UnityEngine.JSONSerializeModule.dll'),
    (Join-Path $GameDir 'Dorfromantik_Data\Managed\UnityEngine.UIModule.dll'),
    (Join-Path $GameDir 'Dorfromantik_Data\Managed\UnityEngine.TextRenderingModule.dll'),
    (Join-Path $GameDir 'Dorfromantik_Data\Managed\UnityEngine.UI.dll')
)

foreach ($reference in $references) {
    if (!(Test-Path -LiteralPath $reference)) {
        throw "Required reference not found: $reference"
    }
}

New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
$outputDll = Join-Path $outputDir 'PerfectSlotOnly.dll'
$referenceArgs = $references | ForEach-Object { "/reference:$_" }
$sourceFiles = @(
    (Join-Path $projectDir 'Plugin.cs'),
    (Join-Path $projectDir 'Calibration9.cs'),
    (Join-Path $projectDir 'PlayDashboard.cs'),
    (Join-Path $projectDir 'V3Network.cs'),
    (Join-Path $projectDir 'V4Features.cs'),
    (Join-Path $projectDir 'V3Adapter.cs'),
    (Join-Path $projectDir 'V5Adapter.cs'),
    (Join-Path $projectDir 'SurvivalNetwork.cs'),
    (Join-Path $projectDir 'Survival61Network.cs'),
    (Join-Path $projectDir 'V6Adapter.cs'),
    (Join-Path $projectDir 'Properties\AssemblyInfo.cs')
)

& $CompilerPath `
    /nologo `
    /target:library `
    /langversion:latest `
    /optimize+ `
    /deterministic+ `
    "/out:$outputDll" `
    $referenceArgs `
    $sourceFiles

if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE."
}

Write-Output $outputDll
