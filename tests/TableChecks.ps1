param([string]$Redist = (Join-Path (Split-Path -Parent $PSScriptRoot) 'build'))
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$build = Join-Path $root 'build'
if (-not (Test-Path -LiteralPath $build -PathType Container)) {
    [void][IO.Directory]::CreateDirectory($build)
}
$assemblies = @('SolidWorks.Interop.sldworks.dll', 'SolidWorks.Interop.swconst.dll') |
    ForEach-Object { (Resolve-Path -LiteralPath (Join-Path $Redist $_)).Path }
$references = $assemblies | ForEach-Object { "/reference:$_" }
$output = Join-Path $build 'TableCheck.dll'
$files = @((Join-Path $root 'src\NativeTables.cs'), (Join-Path $root 'src\Properties.cs'), (Join-Path $PSScriptRoot 'TableChecks.cs'))
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /target:library /warn:4 /langversion:5 /codepage:65001 "/out:$output" @references @files
if ($LASTEXITCODE -ne 0) { throw 'NativeTables 离线检查模块编译失败。' }
foreach ($file in $assemblies) { [void][Reflection.Assembly]::LoadFrom($file) }
$module = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($output))
$module.GetType('SwDesk.Tests.TableChecks', $true).GetMethod('Run').Invoke($null, $null)
