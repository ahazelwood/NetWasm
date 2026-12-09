<#
.SYNOPSIS
  Runs the full suite on desktop, NetWasm under Node and NetWasm under Wasmtime, and stores the three result files
  under results/opt/<Tag>/. The tracked results/*.json files are restored afterwards.
.PARAMETER Tag
  Folder name under results/opt.
.PARAMETER Optimization
  Passed to run-netwasm.ps1 (for example O3).
.PARAMETER Filter
  Only scenarios whose name contains this text.
#>
param([Parameter(Mandatory)][string]$Tag, [string]$Optimization = '', [string]$Filter = '')
$ErrorActionPreference = 'Stop'
$dir = Join-Path $PSScriptRoot "results\opt\$Tag"
New-Item -ItemType Directory -Force $dir | Out-Null
$suffix = if ($Optimization) { "-$Optimization" } else { '' }

if (-not $Optimization) { & (Join-Path $PSScriptRoot 'run-desktop.ps1') -Filter $Filter -Out (Join-Path $dir 'desktop.json') | Out-Null }
& (Join-Path $PSScriptRoot 'run-netwasm.ps1') -Optimization $Optimization -Filter $Filter | Out-Null
foreach ($h in 'node', 'wasmtime') {
    $f = Join-Path $PSScriptRoot "results\netwasm-$h$suffix.json"
    Copy-Item $f (Join-Path $dir "netwasm-$h$suffix.json") -Force
}
git -C $PSScriptRoot checkout -- results 2>$null
Write-Host "== stored in $dir"
