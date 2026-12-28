<#
    Installs artifacts/Frameboise-Setup-<ver>.exe, starts the app, installs again over it, and uninstalls.
    Only for CI: it touches the user's Start menu, registry and %LOCALAPPDATA%, and closes a running Frameboise.
#>
$ErrorActionPreference = 'Stop'
if (-not $env:CI) { throw 'This installs and removes Frameboise for the current user. It runs only in CI.' }
$root = Split-Path -Parent $PSScriptRoot
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
$setup = Join-Path $root "artifacts/Frameboise-Setup-$version.exe"
$folder = Join-Path $env:LOCALAPPDATA 'Programs\Frameboise'
$exe = Join-Path $folder 'Frameboise.exe'
$shortcut = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Frameboise.lnk'
$silent = '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART'

function Invoke-Quietly([string]$path) {
    $process = Start-Process $path -ArgumentList $silent -PassThru
    if (-not $process.WaitForExit(120000)) { $process.Kill(); throw "$path did not end." }
    if ($process.ExitCode -ne 0) { throw "$path ended with $($process.ExitCode)." }
}

Invoke-Quietly $setup
$found = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion
if ($found -ne "$version.0") { throw "Installed $found, not $version." }
foreach ($needed in 'Frameboise.exe.config', 'Frameboise.Module.dll', 'SwissTechKnife.Sdk.dll', 'frameboise-engine.exe') {
    if (-not (Test-Path (Join-Path $folder $needed))) { throw "$needed was not installed." }
}
if (-not (Test-Path $shortcut)) { throw 'No shortcut in the Start menu.' }

$app = Start-Process $exe -ArgumentList '--startup' -PassThru
Start-Sleep -Seconds 5
if ($app.HasExited) { throw "The app ended by itself with $($app.ExitCode)." }
Invoke-Quietly $setup
if (-not $app.WaitForExit(10000)) { throw 'The update did not close the running app.' }

Invoke-Quietly (Join-Path $folder 'unins000.exe')
for ($i = 0; $i -lt 20 -and (Test-Path $exe); $i++) { Start-Sleep -Milliseconds 500 } # it goes on in a copy of itself
if ((Test-Path $exe) -or (Test-Path $shortcut)) { throw 'The uninstaller left the app behind.' }
$log = Get-Content (Join-Path $env:LOCALAPPDATA 'Frameboise\frameboise.log') -Raw
$log | Write-Host
if ($log -match ' ERROR ') { throw 'The app logged an error.' }
Write-Host 'Installed, started, updated and removed.' -ForegroundColor Green
