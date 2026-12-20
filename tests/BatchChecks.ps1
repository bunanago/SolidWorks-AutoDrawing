[CmdletBinding()]
param([string]$Destination = 'build')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = if ([IO.Path]::IsPathRooted($Destination)) { $Destination } else { Join-Path $root $Destination }
$references = @('sldworks','swconst','swpublished') | ForEach-Object {
    $library = Join-Path $output "SolidWorks.Interop.$_.dll"
    if (-not (Test-Path -LiteralPath $library -PathType Leaf)) { throw 'Run build.ps1 -Target Fixtures first to stage the local interop assemblies.' }
    "/r:$library"
}
$references += @('/r:System.dll','/r:System.Core.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll',
    '/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll','/r:System.Xml.dll','/r:System.Xml.Linq.dll',
    '/r:System.Net.Http.dll','/r:System.Web.Extensions.dll','/r:Microsoft.CSharp.dll')
$files = @(Get-ChildItem -LiteralPath (Join-Path $root 'src') -File -Filter '*.cs' | ForEach-Object {$_.FullName})
$files += Join-Path $PSScriptRoot 'BatchChecks.cs'
$check = Join-Path $output 'BatchChecks.exe'
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /langversion:5 /target:exe /main:BatchChecks /optimize+ /warn:4 /codepage:65001 "/out:$check" @references @files
if ($LASTEXITCODE -ne 0) { throw 'Batch checks failed to compile.' }
& $check
if ($LASTEXITCODE -ne 0) { throw 'Batch checks failed.' }
