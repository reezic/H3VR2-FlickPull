# Builds FlickPull.dll and the release zip.
# Usage: powershell -ExecutionPolicy Bypass -File build.ps1 "<your RETUBED folder>"
param([Parameter(Mandatory = $true)][string]$R)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$managed = "$R\recompdata\game\RETUBED_Data\Managed"
$core = "$R\recompdata\mods\BepInEx\core"
if (-not (Test-Path "$core\BepInEx.dll")) { throw "BepInEx not found: turn mods on once on RETUBED's Mods page." }
$refs = @(Get-ChildItem "$managed\*.dll") + @(Get-Item "$core\BepInEx.dll", "$core\0Harmony.dll") |
    ForEach-Object { '-r:"' + $_.FullName + '"' }
@('-nologo', '-nostdlib+', '-target:library', '-optimize+', '-langversion:9.0',
  '-nowarn:CS1701,CS1702', '-out:FlickPull.dll') + $refs + (Get-ChildItem *.cs | ForEach-Object { '"' + $_.Name + '"' }) | Set-Content FlickPull.rsp
$env:DOTNET_ROOT = "$R\app\dotnet"; $env:DOTNET_MULTILEVEL_LOOKUP = '0'; $env:DOTNET_ROLL_FORWARD = 'Major'
& "$R\app\dotnet\dotnet.exe" "$R\app\tools\roslyn\tasks\net6.0\bincore\csc.dll" -noconfig '@FlickPull.rsp'
if ($LASTEXITCODE -ne 0) { throw "Build failed." }
$version = (Get-Content manifest.json -Raw | ConvertFrom-Json).version_number
if ((Get-Content Plugin.cs -Raw) -notmatch ('Version = "' + [regex]::Escape($version) + '"')) { throw "Version in Plugin.cs does not match manifest.json ($version)." }
$zip = "Rezic-Flick_Pull-$version.zip"   # Author-Name-version: RETUBED's mod updates look for this name
Compress-Archive -Force -Path FlickPull.dll, manifest.json, README.md -DestinationPath $zip
Write-Host "Built FlickPull.dll and $zip"
