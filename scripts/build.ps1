# Builds the four projects with MSBuild 4.0 (Visual Studio 2010 / .NET 3.5 targeting pack) on the target server or a developer machine.
# NOT RUN here: this machine has no .NET 3.5 targeting pack and no Microsoft.SharePoint.dll (see docs/STATUS.md).
# The compile-check.ps1 script is the only build evidence recorded so far.
# Usage: powershell -File scripts\build.ps1 [-Configuration Release] [-SkipSharePoint]
param(
    [string]$Root = (Split-Path -Parent $PSScriptRoot),
    [string]$Configuration = 'Release',
    [switch]$SkipSharePoint
)
$ErrorActionPreference = 'Stop'
$msbuild = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\MSBuild.exe'
if (-not (Test-Path $msbuild)) { throw "MSBuild 4.0 not found at $msbuild" }
$projects = @('PropertyInsurance.DbTool','PropertyInsurance.Batch','PropertyInsurance.Web')
if (-not $SkipSharePoint) { $projects += 'PropertyInsurance.SharePoint' }
foreach ($p in $projects) {
    Write-Output "Building $p ($Configuration)"
    & $msbuild (Join-Path $Root ($p + '.csproj')) /nologo /v:minimal "/p:Configuration=$Configuration"
    if ($LASTEXITCODE -ne 0) { throw "Build failed for $p (exit $LASTEXITCODE)" }
}
Write-Output 'Build finished. Outputs are in bin\' + $Configuration
