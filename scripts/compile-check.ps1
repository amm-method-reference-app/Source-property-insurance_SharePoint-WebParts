# Compile-only check of every target with the C# 3.0 language level against the .NET 3.5 reference assemblies.
# Statically checked only: this proves the source compiles at /langversion:3 against 3.5 metadata. It runs nothing.
# Usage: powershell -File scripts\compile-check.ps1 [-OutDir <dir>] [-RefDir <dir>]
param(
    [string]$Root = (Split-Path -Parent $PSScriptRoot),
    [string]$RefDir = '',
    [string]$OutDir = ''
)
$ErrorActionPreference = 'Stop'
if (-not $RefDir) { $RefDir = Join-Path $Root '.build\refs\extracted\build\.NETFramework\v3.5' }
if (-not $OutDir) { $OutDir = Join-Path $Root '.build\out' }
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "csc.exe not found at $csc" }
if (-not (Test-Path (Join-Path $RefDir 'mscorlib.dll'))) { throw "3.5 reference assemblies not found in $RefDir" }
New-Item -ItemType Directory -Force $OutDir | Out-Null

$baseRefs = 'mscorlib','System','System.Core','System.Data','System.Xml','System.Configuration'
function Refs([string[]]$names) { $names | ForEach-Object { '/r:' + (Join-Path $RefDir ($_ + '.dll')) } }
function Src([string[]]$dirs) { $dirs | ForEach-Object { Get-ChildItem (Join-Path $Root $_) -Filter *.cs -File | ForEach-Object { $_.FullName } } }

$targets = @(
    @{ Name='DbTool.exe';                     Kind='exe';     Main='PropertyInsurance.Tools.DbTool';        Dirs=@('src\Core','src\Services','src\Seed','src\Tools'); Refs=$baseRefs },
    @{ Name='PropertyInsurance.Batch.exe';    Kind='exe';     Main='PropertyInsurance.Batch.BatchProgram';  Dirs=@('src\Core','src\Services','src\Seed','src\Tools','src\Batch'); Refs=$baseRefs },
    @{ Name='PropertyInsurance.Web.dll';      Kind='library'; Main='';                                      Dirs=@('src\Core','src\Services','src\WebParts'); Refs=($baseRefs + 'System.Web') },
    @{ Name='PropertyInsurance.SharePoint.dll'; Kind='library'; Main='';                                    Dirs=@('src\Core','src\Services','src\WebParts','src\SharePoint','stubs'); Refs=($baseRefs + 'System.Web') }
)
$failed = 0
foreach ($t in $targets) {
    $dirs = $t.Dirs | Where-Object { Test-Path (Join-Path $Root $_) }
    if ($t.Name -like '*SharePoint*' -and -not (Test-Path (Join-Path $Root 'src\SharePoint'))) { Write-Output ("SKIP  {0} (src\SharePoint not present)" -f $t.Name); continue }
    $out = Join-Path $OutDir ('check-' + $t.Name)
    $args = @('/nologo','/noconfig','/nostdlib+','/langversion:3','/warn:4',"/target:$($t.Kind)","/out:$out") + (Refs $t.Refs)
    if ($t.Main) { $args += "/main:$($t.Main)" }
    $args += (Src $dirs)
    $log = & $csc @args 2>&1 | Out-String
    $code = $LASTEXITCODE
    Write-Output ("{0}  {1}  exit={2}" -f $(if ($code -eq 0) {'OK  '} else {'FAIL'}), $t.Name, $code)
    if ($log.Trim()) { Write-Output $log.Trim() }
    if ($code -ne 0) { $failed++ }
}
exit $failed

