param(
    [Parameter(Mandatory=$true)][string]$GameDir,
    [string]$Python='python',
    [string]$CompilerPath
)
$ErrorActionPreference='Stop'
$GameDir=(Resolve-Path -LiteralPath $GameDir).Path
function AssertClosed {
    if (Get-Process Dorfromantik -ErrorAction SilentlyContinue) { throw 'Close Dorfromantik before installing.' }
}
AssertClosed
if (!(Test-Path -LiteralPath "$GameDir\BepInEx\core\BepInEx.dll")) { throw 'Install BepInEx 5 first.' }
if (!(Test-Path -LiteralPath "$GameDir\Dorfromantik_Data\Managed\Assembly-CSharp.dll")) { throw 'Invalid game directory.' }
$plugin="$GameDir\BepInEx\plugins\PerfectSlotOnly.dll"
$root="$GameDir\BepInEx\PerfectSlotOnlyLogs"
$worker="$root\panel971"
$envDir="$root\.venv"
$models=Get-ChildItem -LiteralPath "$PSScriptRoot\models" -Filter '*.bin' -File
if ($models.Count -ne 3) { throw 'Missing model files.' }
foreach ($path in @($plugin,$worker,$envDir)+@($models | ForEach-Object { Join-Path $root $_.Name })) {
    if (Test-Path -LiteralPath $path) { throw "Existing installation found. Back up and move this item first: $path" }
}
& $Python -c "import sys; assert sys.version_info[:2]==(3,13) and sys.maxsize>2**32"
if ($LASTEXITCODE) { throw 'Use Python 3.13 x64.' }
$argsBuild=@{GameDir=$GameDir}
if ($CompilerPath) { $argsBuild.CompilerPath=$CompilerPath }
& "$PSScriptRoot\plugin\build.ps1" @argsBuild
& $Python -m venv $envDir
if ($LASTEXITCODE) { throw 'Virtual environment creation failed.' }
$exe="$envDir\Scripts\python.exe"
& $exe -m pip install --index-url https://download.pytorch.org/whl/cpu torch==2.11.0
if ($LASTEXITCODE) { throw 'PyTorch installation failed.' }
& $exe -m pip install -r "$PSScriptRoot\requirements.txt"
if ($LASTEXITCODE) { throw 'Dependency installation failed.' }
$ready='' | & $exe -I -B -u "$PSScriptRoot\worker\worker93.py"
if ($LASTEXITCODE -or !($ready -match '^READY 93-panel971-')) { throw 'Worker validation failed.' }
AssertClosed
Copy-Item -LiteralPath "$PSScriptRoot\worker" -Destination $worker -Recurse
foreach ($m in $models) { Copy-Item -LiteralPath $m.FullName -Destination $root }
New-Item -ItemType Directory -Path "$GameDir\BepInEx\plugins" -Force | Out-Null
Copy-Item -LiteralPath "$PSScriptRoot\plugin\bin\Release\PerfectSlotOnly.dll" -Destination $plugin
Write-Output "Installed: $plugin"
