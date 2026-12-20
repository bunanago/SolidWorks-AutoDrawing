[CmdletBinding()]
param(
  [ValidateSet('All','Inspect','Tools','Tests','Fixtures','Release')][string]$Target='All',
  [string]$InteropDir,
  [string]$Destination='build',
  [switch]$OfflineEdition
)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
if (-not $InteropDir) {
    $roots=@(Get-ChildItem 'HKLM:\SOFTWARE\SOLIDWORKS' -ErrorAction SilentlyContinue |
        Where-Object {$_.PSChildName -match '^SOLIDWORKS 20[2-9][0-9]$'} | Sort-Object PSChildName |
        ForEach-Object {(Get-ItemProperty ($_.PSPath+'\Setup') -ErrorAction SilentlyContinue).'SolidWorks Folder'} |
        Where-Object {$_})
    $roots += "$env:ProgramFiles\SOLIDWORKS Corp\SOLIDWORKS"
    $exePath = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\SLDWORKS.exe' -ErrorAction SilentlyContinue).'(default)'
    if ($exePath) { $roots += Split-Path $exePath.Trim('"') -Parent }
    foreach($candidate in $roots){
        $dir=Join-Path $candidate 'api\redist'
        if (Test-Path (Join-Path $dir 'SolidWorks.Interop.sldworks.dll')) {$InteropDir=$dir;break}
    }
}
if(-not $InteropDir){throw 'Use -InteropDir to specify SOLIDWORKS\api\redist.'}
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$null=New-Item -ItemType Directory -Path $Destination -Force
$versions=@()
$tokens=@{sldworks='7c4797c3e4eeac03';swconst='19f43e188e4269d8';swpublished='89a97bdc5284e6d8'}
$refs = @('sldworks','swconst','swpublished') | ForEach-Object {
  $source=Join-Path $InteropDir "SolidWorks.Interop.$_.dll"
  $lib=Join-Path $Destination ([IO.Path]::GetFileName($source))
  $assembly=[Reflection.AssemblyName]::GetAssemblyName((Resolve-Path -LiteralPath $source).Path)
  if ($assembly.Name -ne "SolidWorks.Interop.$_" -or ([BitConverter]::ToString($assembly.GetPublicKeyToken()) -replace '-','') -ne $tokens[$_]) {throw "Unexpected SW assembly $source"}
  if($assembly.Version.Major -lt 28){throw 'SOLIDWORKS 2020 or later PIAs required.'}
  $versions+=$assembly.Version.ToString()
  if (-not (Test-Path -LiteralPath $lib) -or (Get-FileHash -LiteralPath $lib).Hash -ne (Get-FileHash -LiteralPath $source).Hash) {Copy-Item -LiteralPath $source -Destination $lib -Force}
  "/r:$lib"
}
if(@($versions|Sort-Object -Unique).Count -ne 1){throw 'Interop versions must match.'}
if($Target -eq 'Release' -and $versions[0] -notlike '28.*'){throw 'The 2020-compatible release requires -InteropDir pointing to SW 2020 api\redist.'}
Write-Output "SOLIDWORKS API $($versions[0])"
$refs+=@('/r:System.dll','/r:System.Core.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll','/r:System.Xml.dll','/r:System.Xml.Linq.dll','/r:System.Net.Http.dll','/r:System.Web.Extensions.dll','/r:Microsoft.CSharp.dll')
function Invoke-SwCompile([string]$OutputName,[string]$Kind,[string[]]$Sources,[string[]]$Additional=@()) {
  $outFile=Join-Path $Destination $OutputName
  & $csc /nologo /langversion:5 /codepage:65001 /optimize+ /debug:pdbonly /platform:x64 "/target:$Kind" "/out:$outFile" @refs @Additional @Sources
  if ($LASTEXITCODE -ne 0) { throw "Compile failed: $OutputName" }
  Write-Output "Built $outFile"
}
if($Target -eq 'Inspect'){Invoke-SwCompile 'Inspect.exe' 'exe' @('tests\Inspect.cs','src\Properties.cs');return}
if($Target -eq 'Fixtures'){Invoke-SwCompile 'Fixtures.exe' 'exe' @('tests\Fixtures.cs','src\Specimens.cs','src\SwConnection.cs','src\Compatibility.cs') @('/define:FIXTURE_TEST');return}
$files=Get-ChildItem -LiteralPath 'src' -Filter '*.cs' -File | ForEach-Object {$_.FullName}
$switches=@()
if($OfflineEdition){$switches+=@('/define:OFFLINE_EDITION')}
foreach($article in Get-ChildItem -LiteralPath 'docs' -Filter '*.md' -File){
  if ($article.Name -match ',' -or $article.Length -gt 1048576){throw "Invalid knowledge article: $($article.Name)"}
  $switches+="/resource:$($article.FullName),SwDesk.Knowledge.$($article.Name)"
}
Invoke-SwCompile 'SwDesk.dll' 'library' $files $switches
$refCore="/r:$(Join-Path $Destination 'SwDesk.dll')"
if(Test-Path 'tests\WindowChecks.cs') {
   Invoke-SwCompile 'WindowChecks.exe' 'exe' @('tests\WindowChecks.cs') @($refCore)
   & (Join-Path $Destination 'WindowChecks.exe') --icons
   if($LASTEXITCODE){throw 'Icon build failed'}
}
$ui=@($refCore,"/win32icon:$(Join-Path $Destination 'assets\workbench.ico')","/win32manifest:app\workbench.manifest")
if(Test-Path 'app\Start.cs') { Invoke-SwCompile 'SwDesk.Start.exe' 'winexe' @('app\Start.cs') $ui }
if(Test-Path 'app\Setup.cs') { Invoke-SwCompile 'SwDesk.Setup.exe' 'winexe' @('app\Setup.cs') $ui }
if($Target -in @('Tools','Release')){return}
if(Test-Path 'tests\Run.cs') { Invoke-SwCompile 'DeskTest.exe' 'exe' @('tests\Run.cs') @($refCore) }
if(Test-Path 'tests\Workflow.cs') { Invoke-SwCompile 'FlowTest.exe' 'exe' @('tests\Workflow.cs') @($refCore) }
if($Target -eq 'Tests'){Invoke-SwCompile 'Acceptance.exe' 'exe' @('tests\Acceptance.cs') @($refCore)}
if($Target -eq 'Tests'){Invoke-SwCompile 'PublicTrial.exe' 'exe' @('tests\PublicTrial.cs') @($refCore)}
if($Target -eq 'Tests'){Invoke-SwCompile 'DefectTrial.exe' 'exe' @('tests\DefectTrial.cs') @($refCore)}
if($Target -eq 'Tests'){Invoke-SwCompile 'PaneTrial.exe' 'exe' @('tests\PaneTrial.cs') @($refCore)}
if($Target -eq 'Tests'){Invoke-SwCompile 'Checks.exe' 'exe' @('tests\Checks.cs') @($refCore); & (Join-Path $Destination 'Checks.exe'); if($LASTEXITCODE){throw 'Checks failed'} }
