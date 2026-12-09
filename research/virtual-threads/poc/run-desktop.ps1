<#
.SYNOPSIS
  Builds the desktop harness in Release and runs every scenario group in its own process.
  Writes results/desktop.json.
.PARAMETER Filter
  Only scenarios whose name contains this text.
#>
param([string]$Filter = '', [string]$Out = '')
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'run-common.ps1')

$env:PATH = "C:\Program Files\dotnet;$env:PATH"
$project = Join-Path $PSScriptRoot 'Harness\Harness.Desktop'
Write-Host '== building Harness.Desktop (Release)'
dotnet build $project -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'desktop build failed' }
$dll = Join-Path $project 'bin\Release\net10.0\Harness.Desktop.dll'

if (-not $Out) { $Out = Join-Path $PSScriptRoot 'results\desktop.json' }
Invoke-HarnessGroups -Platform 'desktop' -Out $Out -Filter $Filter -Command { param($extra) & dotnet $dll @extra }
