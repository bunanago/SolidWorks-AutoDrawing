param([string]$Destination = 'build')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = if ([IO.Path]::IsPathRooted($Destination)) { $Destination } else { Join-Path $root $Destination }
$null = New-Item -ItemType Directory -Path $output -Force
$check = Join-Path $output 'FrameChecks.exe'
$files = @((Join-Path $root 'src\FrameDimensions.cs'), (Join-Path $PSScriptRoot 'FrameChecks.cs'))
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /target:exe /langversion:5 /warn:4 /codepage:65001 /define:FRAME_RULES_ONLY "/out:$check" @files
if ($LASTEXITCODE -ne 0) { throw 'Frame location checks failed to compile.' }
& $check
if ($LASTEXITCODE -ne 0) { throw 'Frame location checks failed.' }
