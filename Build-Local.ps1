[CmdletBinding()]
param([string]$InteropDir,[switch]$EnableOnline)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
if(-not [Environment]::Is64BitProcess){throw 'Please use 64-bit PowerShell.'}
$edition=if($EnableOnline){'online'}else{'offline'}
$dest=Join-Path 'build' $edition
& .\build.ps1 -Target Tools -Destination $dest -InteropDir $InteropDir -OfflineEdition:(-not $EnableOnline)
if($EnableOnline){
    Copy-Item -LiteralPath 'app\online.enable' -Destination $dest -Force
}
foreach($file in 'SwDesk.dll','SwDesk.Start.exe','SwDesk.Setup.exe','SolidWorks.Interop.sldworks.dll','SolidWorks.Interop.swpublished.dll','SolidWorks.Interop.swconst.dll','assets\workbench.ico'){
    if(-not (Test-Path -LiteralPath (Join-Path $dest $file) -PathType Leaf)){throw "Missing output: $file"}
}
Write-Host "Built $edition version in $dest"
Write-Host "Open SOLIDWORKS, then run $dest\SwDesk.Start.exe"
Write-Host "For permanent installation see README.md."
