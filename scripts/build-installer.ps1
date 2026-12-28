<#
    Installer of the app without SwissTechKnife: artifacts/Frameboise-Setup-<ver>.exe.
      powershell -File scripts/build-installer.ps1            builds everything first (scripts/build.ps1)
      powershell -File scripts/build-installer.ps1 -NoBuild   uses the Release build already there
    Needs Inno Setup 6; on a CI runner without it, it is installed.
#>
[CmdletBinding()]
param([switch]$NoBuild)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version

if (-not $NoBuild) { & (Join-Path $PSScriptRoot 'build.ps1') -Configuration Release }

# The engine is copied only when it exists: without it the app would install and never record.
$output = Join-Path $root 'src/Frameboise.App/bin/Release/net48'
foreach ($needed in 'Frameboise.exe', 'Frameboise.exe.config', 'Frameboise.Module.dll', 'SwissTechKnife.Sdk.dll', 'frameboise-engine.exe') {
    if (-not (Test-Path (Join-Path $output $needed))) { throw "$needed is missing from $output. Run scripts/build.ps1." }
}
$built = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $output 'Frameboise.exe')).FileVersion
if ($built -ne "$version.0") { throw "Frameboise.exe is $built, not $version. Run scripts/build.ps1." }

function Find-Iscc {
    $command = Get-Command iscc.exe -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command) { return $command.Source }
    foreach ($candidate in (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'), (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')) {
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }
}

$iscc = Find-Iscc
if (-not $iscc) {
    if (-not $env:CI) { throw 'Inno Setup 6 is needed to build the installer (https://jrsoftware.org/isdl.php).' }
    choco install innosetup --version=6.7.1 --no-progress -y
    if ($LASTEXITCODE -ne 0) { throw 'Could not install Inno Setup.' }
    $iscc = Find-Iscc
    if (-not $iscc) { throw 'ISCC.exe was not found after installing Inno Setup.' }
}
& $iscc /Qp "/DAppVersion=$version" (Join-Path $root 'installer\Frameboise.iss')
if ($LASTEXITCODE -ne 0) { throw 'The installer could not be built.' }
$setup = Get-Item -LiteralPath (Join-Path $root "artifacts\Frameboise-Setup-$version.exe")
Write-Host "Built $($setup.FullName) ($($setup.Length) bytes)" -ForegroundColor Green
