<#
    Engine (Rust) -> module (C#) -> tests -> module package.
      powershell -File scripts/build.ps1               everything, plus artifacts/frameboise-<ver>.zip and catalog-entry.json
      powershell -File scripts/build.ps1 -SkipEngine   reuse the engine built before
      powershell -File scripts/build.ps1 -SkipTests
    Runs below normal priority, so the PC stays responsive meanwhile.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [switch]$SkipEngine,
    [switch]$SkipTests
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$self = Get-Process -Id $PID
$before = $self.PriorityClass
$self.PriorityClass = 'BelowNormal' # inherited by cargo, dotnet and the tests

try {
    if (-not $SkipEngine) {
        # The toolchain is pinned in engine/rust-toolchain.toml (see ERRORS.md).
        Push-Location (Join-Path $root 'engine')
        try {
            cargo build --release --locked
            if ($LASTEXITCODE -ne 0) { throw 'Engine build failed.' }
            if (-not $SkipTests) {
                cargo test --locked
                if ($LASTEXITCODE -ne 0) { throw 'Engine tests failed.' }
            }
        } finally { Pop-Location }
    }

    dotnet build (Join-Path $root 'Frameboise.sln') -c $Configuration -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

    if (-not $SkipTests) {
        & (Join-Path $root "tests/Frameboise.Tests/bin/$Configuration/net48/Frameboise.Tests.exe")
        if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
    }

    & (Join-Path $PSScriptRoot 'pack.ps1') -Configuration $Configuration -NoBuild
} finally { $self.PriorityClass = $before }
