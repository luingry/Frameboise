<#
    Packages the module for the SwissTechKnife host (docs/MODULES.md in the host repository):
      artifacts/frameboise-<ver>.zip    module.json at the root, no SwissTechKnife.Sdk.dll
      artifacts/catalog-entry.json      the entry for the host's catalog/catalog.json
    The version comes from Directory.Build.props and is written into module.json.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/Frameboise'
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version

# module.json follows the build version. Only the first "version": the ones in releaseNotes name past versions.
$manifestPath = Join-Path $project 'module.json'
$utf8 = New-Object Text.UTF8Encoding $false
$manifest = [IO.File]::ReadAllText($manifestPath, $utf8)
$updated = ([regex]'"version":\s*"[^"]*"').Replace($manifest, "`"version`": `"$version`"", 1)
if ($updated -ne $manifest) { [IO.File]::WriteAllText($manifestPath, $updated, $utf8) }

if (-not $NoBuild) {
    dotnet build $project -c $Configuration -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
}

$output = Join-Path $project "bin/$Configuration/net48"
Copy-Item $manifestPath $output -Force
foreach ($needed in 'Frameboise.Module.dll', 'frameboise-engine.exe', 'module.json') {
    if (-not (Test-Path (Join-Path $output $needed))) { throw "$needed is missing from $output. Run scripts/build.ps1." }
}
$artifacts = Join-Path $root 'artifacts'
New-Item -ItemType Directory -Force $artifacts | Out-Null
$zipPath = Join-Path $artifacts "frameboise-$version.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath }

$zip = [IO.Compression.ZipFile]::Open($zipPath, 'Create')
try {
    Get-ChildItem $output -Recurse -File |
        Where-Object { $_.Name -notlike 'SwissTechKnife.Sdk.*' -and $_.Extension -notin '.pdb', '.xml' } |
        ForEach-Object {
            $relative = $_.FullName.Substring($output.Length).TrimStart('\', '/').Replace('\', '/')
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $_.FullName, $relative, 'Optimal') | Out-Null
        }
} finally { $zip.Dispose() }

$hash = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$size = (Get-Item $zipPath).Length
$entry = [ordered]@{
    id             = 'frameboise'
    name           = 'Frameboise'
    tagline        = 'Screenshots with annotations, plus video and GIF recording.'
    description    = "Press Ctrl + PrtSc anywhere and the window or element under the pointer is already framed: click to take it, or drag to choose your own area. The screenshot stays in place on the screen, with arrows, numbered steps, text, blur and crop, all still editable after you draw them. Ctrl + Alt + PrtSc scrolls a page, a folder or an app and joins it all in one tall screenshot. Press T while choosing to copy only the text.`n`nShift + PrtSc records the area as MP4, encoded by the graphics card, and Ctrl + Shift + PrtSc as a compact GIF. The file is ready the moment you stop. Everything stays on this computer."
    version        = $version
    icon           = 'M4,8 V4 H8 M16,4 H20 V8 M20,16 V20 H16 M8,20 H4 V16 M12,9 C9,7.5 7.5,9 7.5,11 C7.5,13.5 10,16.5 12,16.5 C14,16.5 16.5,13.5 16.5,11 C16.5,9 15,7.5 12,9 Z M12,9 L13,6.5'
    accent         = '#E8386C'
    iconImage      = 'icons/frameboise.png'
    iconBackground = '#2B2825'
    settings       = $true
    minHostVersion = '0.7.1' # the oldest one it was tested with
    homepage       = 'https://github.com/luingry/Frameboise'
    package        = "https://github.com/luingry/Frameboise/releases/download/v$version/frameboise-$version.zip"
    sha256         = $hash
    size           = $size
}
[IO.File]::WriteAllText((Join-Path $artifacts 'catalog-entry.json'), ($entry | ConvertTo-Json -Depth 4), $utf8)
Write-Host "Packed $zipPath ($size bytes, sha256 $hash)" -ForegroundColor Green
