# Runs the BCL probe batch on desktop, NetWasm/Node and NetWasm/Wasmtime and prints the lines that differ from desktop.
$ErrorActionPreference = 'Continue'
$env:PATH = "C:\Program Files\dotnet;D:\tools\node-v26.7.0-win-x64;D:\tools\wasmtime-v50.0.1-x86_64-windows;$env:PATH"
Set-Location $PSScriptRoot
$utf8 = [System.Text.Encoding]::UTF8
[Console]::OutputEncoding = $utf8
dotnet publish Conformance\Conformance.NetWasm -c Release -o out\conf --nologo -v q 2>&1 | Select-String ' error ' | Select-Object -First 5
dotnet build Conformance\Conformance.Desktop -c Release --nologo -v q 2>&1 | Select-String ' error ' | Select-Object -First 5
function Probe($lines) { $lines | ForEach-Object { "$_" } | Where-Object { $_ -like 'PROBE*' } }
Probe ($null | dotnet Conformance\Conformance.Desktop\bin\Release\net10.0\Conformance.Desktop.dll bcl) | Set-Content -Encoding utf8 out\bcl-desktop.txt
Probe (node out\conf\netwasm.host.mjs bcl 2>&1) | Set-Content -Encoding utf8 out\bcl-node.txt
Probe (wasmtime run -W max-wasm-stack=2097152 --dir "out\conf::/netwasm-sidecars" out\conf\Conformance.NetWasm.wasm bcl 2>&1) | Set-Content -Encoding utf8 out\bcl-wasmtime.txt
"== node vs desktop"; Compare-Object (Get-Content -Encoding utf8 out\bcl-desktop.txt) (Get-Content -Encoding utf8 out\bcl-node.txt) | ForEach-Object { "$($_.SideIndicator) $($_.InputObject)" }
"== wasmtime vs node"; Compare-Object (Get-Content -Encoding utf8 out\bcl-node.txt) (Get-Content -Encoding utf8 out\bcl-wasmtime.txt) | ForEach-Object { "$($_.SideIndicator) $($_.InputObject)" }
