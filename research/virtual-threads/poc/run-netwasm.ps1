<#
.SYNOPSIS
  Publishes the NetWasm harness in Release and runs every scenario group in its own process, under Node and
  under Wasmtime. Writes results/netwasm-node.json and results/netwasm-wasmtime.json.
.PARAMETER HostName
  node, wasmtime or both (default).
.PARAMETER Optimization
  Passed as NetWasmOptimization (O0, O1, O2, O3, Os, Oz). Empty keeps the Release default (Oz).
.PARAMETER Filter
  Only scenarios whose name contains this text.
#>
param([ValidateSet('node', 'wasmtime', 'both')][string]$HostName = 'both', [string]$Optimization = '', [string]$Filter = '')
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'run-common.ps1')

$node = 'D:\tools\node-v26.7.0-win-x64'
$wasmtime = 'D:\tools\wasmtime-v50.0.1-x86_64-windows'
$env:PATH = "C:\Program Files\dotnet;$node;$wasmtime;$env:PATH"   # for this run only

$project = Join-Path $PSScriptRoot 'Harness\Harness.NetWasm'
$publish = Join-Path $PSScriptRoot 'out\netwasm'
Write-Host '== publishing Harness.NetWasm (Release)'
$props = @()
if ($Optimization) { $props += "-p:NetWasmOptimization=$Optimization" }
dotnet publish $project -c Release -o $publish --nologo -v q @props
if ($LASTEXITCODE -ne 0) { throw 'netwasm publish failed' }
$suffix = if ($Optimization) { "-$Optimization" } else { '' }

if ($HostName -in 'node', 'both') {
    Write-Host '== host: node'
    $launcher = Join-Path $publish 'netwasm.host.mjs'
    Invoke-HarnessGroups -Platform 'netwasm-node' -Out (Join-Path $PSScriptRoot "results\netwasm-node$suffix.json") -Filter $Filter `
        -Command { param($extra) & node $launcher @extra }
}
if ($HostName -in 'wasmtime', 'both') {
    Write-Host '== host: wasmtime'
    $wasm = Join-Path $publish 'Harness.NetWasm.wasm'
    Invoke-HarnessGroups -Platform 'netwasm-wasmtime' -Out (Join-Path $PSScriptRoot "results\netwasm-wasmtime$suffix.json") -Filter $Filter `
        -Command { param($extra) & wasmtime run -W max-wasm-stack=2097152 --dir "$publish::/netwasm-sidecars" $wasm @extra }
}
