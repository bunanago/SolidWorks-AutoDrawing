[CmdletBinding()]
param([string]$Destination = 'build')

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = if ([IO.Path]::IsPathRooted($Destination)) { $Destination } else { Join-Path $root $Destination }
$references = @('SolidWorks.Interop.sldworks.dll','SolidWorks.Interop.swconst.dll') | ForEach-Object {
    $library = Join-Path $output $_
    if (-not (Test-Path -LiteralPath $library -PathType Leaf)) { throw 'Run build.ps1 -Target Fixtures first to stage the local interop assemblies.' }
    "/r:$library"
}
$references += @('/r:System.dll','/r:System.Core.dll','/r:System.Xml.dll','/r:System.Xml.Linq.dll',
    '/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll')
$files = @((Join-Path $root 'src\Properties.cs'), (Join-Path $root 'src\ExcelBom.cs'),
    (Join-Path $PSScriptRoot 'PropChecks.cs'))
$check = Join-Path $output 'PropChecks.exe'
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /target:exe /optimize+ /langversion:5 /warn:4 /codepage:65001 "/out:$check" @references @files
if ($LASTEXITCODE -ne 0) { throw 'Property and BOM checks failed to compile.' }
& $check
if ($LASTEXITCODE -ne 0) { throw 'Property and BOM checks failed.' }
