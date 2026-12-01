<#
.SYNOPSIS
  Publishes the application twice and asserts the file output is byte-identical.

.DESCRIPTION
  A release whose bytes change on every build cannot be audited, cannot be matched to a
  reproducible-source claim, and cannot be checked by a user who wants to verify what they
  downloaded. This script publishes the same git state twice into two folders and compares every
  file hash, so a nondeterministic build (a timestamp, a GUID, a machine path baked into an
  assembly) fails loudly at build time instead of being discovered after publishing.

  It compares the **publish output**, not the .msix: a package is a zip container that records
  creation timestamps for its entries, so two identical inputs still produce two different
  package files. The claim this script makes is therefore "the binaries and data that go into the
  package are reproducible", which is the part a source-build claim can actually rest on. The
  package itself is verified differently: build-msix.ps1 unpacks it and asserts its contents, and
  hash-release.ps1 records its hash for the release.

  This is the publish step of build-msix.ps1 (Service + App into one staging folder, libmpv and
  Assets copied in, legal files staged). Keep the two in sync: a change to the packaging inputs
  that this script does not replicate would let a non-reproducible build pass.

  libmpv is copied, not rebuilt, so its hash is identical in both folders by construction.

  Run with pwsh 7.

.PARAMETER First
  Output folder for the first publish. Defaults to artifacts/repro/A.

.PARAMETER Second
  Output folder for the second publish. Defaults to artifacts/repro/B.

.PARAMETER Keep
  Keep both folders after a successful comparison. Off by default to reclaim ~200 MB.

.EXAMPLE
  pwsh tools/package/verify-reproducible.ps1
#>
[CmdletBinding()]
param(
    [string]$First = '',
    [string]$Second = '',
    [string]$Configuration = 'Release',
    [string]$Arch = 'x64',
    [switch]$Keep
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)

if (-not $First) { $First = Join-Path $repoRoot 'artifacts\repro\A' }
if (-not $Second) { $Second = Join-Path $repoRoot 'artifacts\repro\B' }

if ($First -eq $Second) { throw 'The two output folders must differ.' }

$libmpv = Join-Path $repoRoot 'src\DlnRenderer.Player\native\x64\libmpv-2.dll'
if (-not (Test-Path -LiteralPath $libmpv)) {
    throw @"
libmpv-2.dll is missing. It is not vendored (GPL-2.0-or-later, docs/licenses.md).
Copy a verified build with scripts/fetch-libmpv.ps1 first.
"@
}

function Get-FileMap([string]$root) {
    $map = @{}
    foreach ($file in Get-ChildItem -LiteralPath $root -Recurse -File) {
        $relative = $file.FullName.Substring($root.Length).TrimStart('\', '/') -replace '\\', '/'
        # SHA256SUMS.txt / release-manifest.json embed their own build time and path, so they
        # legitimately differ between runs and are excluded from the comparison.
        if ($relative -in @('SHA256SUMS.txt', 'release-manifest.json')) { continue }
        $map[$relative] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    return $map
}

# Publishes the same inputs build-msix.ps1 stages before packaging.
function Invoke-Publish([string]$destination) {
    if (Test-Path -LiteralPath $destination) { Remove-Item -LiteralPath $destination -Recurse -Force }

    $serviceProject = Join-Path $repoRoot 'src\DlnRenderer.Renderer\DlnRenderer.Renderer.csproj'
    $appProject = Join-Path $repoRoot 'src\DlnRenderer.App\DlnRenderer.csproj'

    & dotnet publish $serviceProject -c $Configuration -a $Arch --self-contained false `
        -o $destination --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "service publish failed ($LASTEXITCODE)" }

    # -p:PublishTrimmed=false: the App project trims in non-Debug configurations, and trimming
    # requires a self-contained publish (NETSDK1102).
    & dotnet publish $appProject -c $Configuration -a $Arch --self-contained false `
        -p:PublishTrimmed=false -o $destination --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "app publish failed ($LASTEXITCODE)" }

    Copy-Item -LiteralPath $libmpv -Destination (Join-Path $destination 'libmpv-2.dll') -Force

    $assetsSource = Join-Path $repoRoot 'src\DlnRenderer.App\Assets'
    $assetsTarget = Join-Path $destination 'Assets'
    if (Test-Path -LiteralPath $assetsTarget) {
        Remove-Item -LiteralPath $assetsTarget -Recurse -Force
    }
    Copy-Item -Path $assetsSource -Destination $assetsTarget -Recurse -Force

    & (Join-Path $PSScriptRoot 'stage-legal-files.ps1') -Destination $destination
}

Write-Host "==> publish 1 -> $First" -ForegroundColor Cyan
Invoke-Publish $First

Write-Host "==> publish 2 -> $Second" -ForegroundColor Cyan
Invoke-Publish $Second

$mapA = Get-FileMap $First
$mapB = Get-FileMap $Second

$differences = @()
foreach ($name in $mapA.Keys) {
    if (-not $mapB.ContainsKey($name)) { $differences += "only in publish 1: $name" }
    elseif ($mapA[$name] -ne $mapB[$name]) { $differences += "differs: $name" }
}
foreach ($name in $mapB.Keys) {
    if (-not $mapA.ContainsKey($name)) { $differences += "only in publish 2: $name" }
}

if ($differences) {
    $differences | Sort-Object | ForEach-Object { Write-Host $_ -ForegroundColor Red }
    throw "publish output is NOT reproducible: $($differences.Count) file(s) differ."
}

if (-not $Keep) {
    Remove-Item -LiteralPath (Split-Path -Parent $First) -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "reproducible: $($mapA.Count) files are byte-identical across two publishes" -ForegroundColor Green
