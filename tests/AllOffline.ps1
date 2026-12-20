[CmdletBinding()]
param([string]$Destination='build\2020',[string]$InteropDir='build\reference-2020',[switch]$SkipBuild)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
Set-Location -LiteralPath $root
if(-not $SkipBuild){& .\build.ps1 -Target Tests -Destination $Destination -InteropDir $InteropDir}
else{& (Join-Path $Destination 'Checks.exe'); if($LASTEXITCODE){throw 'Base tests failed'}}
$dest=(Resolve-Path $Destination).Path
$refs='sldworks','swconst','swpublished' | ForEach-Object {"/r:$dest\SolidWorks.Interop.$_.dll"}
$refs+=@('/r:System.Net.Http.dll','/r:System.Web.Extensions.dll','/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll','/r:System.Xml.Linq.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll')
$files=(Get-ChildItem -LiteralPath src -Filter '*.cs' -File).FullName
$csc=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
foreach($suite in 'BendChecks','CoverageChecks','SpecimenChecks','EnvelopeChecks','NotchChecks','HexChecks','PartialFlangeChecks','OnlineChecks','CodexChecks','FixChecks','HistoryChecks','EvidenceChecks','ReviewChecks','FourFlatChecks','OneClickChecks'){
    $exe=Join-Path $dest "$suite.exe"
    & $csc /nologo /platform:x64 /langversion:5 /target:exe /codepage:65001 "/out:$exe" "/main:$suite" @refs @files "tests\$suite.cs"
    if($LASTEXITCODE){throw "Could not compile $suite"}
    & $exe
    if($LASTEXITCODE){throw "$suite failed"}
}
& .\tests\PropChecks.ps1 -Destination $dest
& .\tests\FrameChecks.ps1 -Destination $dest
& .\tests\BatchChecks.ps1 -Destination $dest
& .\tests\TableChecks.ps1 -Redist $dest
Write-Output 'Offline checks completed.'