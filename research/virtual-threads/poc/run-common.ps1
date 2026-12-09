# Shared by run-desktop.ps1 and run-netwasm.ps1.
#
# Invoke-HarnessGroups lists the scenarios, then runs each scenario group in its own process (so a crash, such as a
# stack overflow in a nesting scenario, loses only that group), parses the "@@..." marker lines the harness prints,
# and writes one JSON file. A process that dies mid-group is recorded as an error on the scenario that was running
# and on the group's scenarios that never started.

function Invoke-HarnessGroups {
    param([string]$Platform, [string]$Out, [string]$Filter, [scriptblock]$Command, [string]$Runtime = '')
    $ErrorActionPreference = 'Continue'   # a host writing to stderr must not abort the run

    $listArgs = @('--list')
    if ($Filter) { $listArgs += @('--filter', $Filter) }
    $names = @(& $Command $listArgs 2>&1 | ForEach-Object { "$_" } | Where-Object { $_ -and $_ -notmatch '^(NetWasm:|@@|platform:)' })
    if ($names.Count -eq 0) { throw 'no scenarios listed' }
    # Each scenario runs in its own process: a scenario that leaves a large or fragmented heap behind (NetWasm's
    # collector does not move objects) must not slow the next one down, and a crash loses only that scenario.
    $groups = [ordered]@{}
    foreach ($n in $names) { $g = $n; if (-not $groups.Contains($g)) { $groups[$g] = @() }; $groups[$g] += $n }

    $results = New-Object System.Collections.ArrayList
    foreach ($g in $groups.Keys) {
        Write-Host "== group '$g' ($($groups[$g].Count) scenarios)"
        $skip = @()
        while ($true) {
            $args2 = @('--filter', $g)
            if ($skip.Count -gt 0) { $args2 += @('--skip', ($skip -join ',')) }
            $lines = @(& $Command $args2 2>&1 | ForEach-Object { "$_" })
            $code = $global:LASTEXITCODE
            $current = $null
            foreach ($line in $lines) {
                if ($line -like '@@INFO *') { if (-not $Runtime) { $Runtime = $line.Substring(7) } }
                elseif ($line -like '@@BEGIN *') { $current = $line.Substring(8) }
                elseif ($line -like '@@RESULT *') {
                    $o = $line.Substring(9) | ConvertFrom-Json
                    [void]$results.Add($o); $skip += $o.scenario; $current = $null
                }
                elseif ($line -notlike '@@*' -and $line -notmatch '^\s+(at |\d+:)') { Write-Host $line }
            }
            if ($current) {
                # The process died while running $current (stack overflow or a Wasm trap): record it, then run the rest.
                $detail = ($lines | Where-Object { $_ -match 'wasm trap|Stack overflow|StackOverflow|Fatal|unhandled|RangeError|exhausted' } | Select-Object -First 1)
                if (-not $detail) { $detail = ($lines | Where-Object { $_ -notlike '@@*' } | Select-Object -Last 1) }
                Write-Host "!! $current crashed (exit code $code): $detail"
                [void]$results.Add([pscustomobject]@{ scenario = $current; group = $g.Split('/')[0]; medianNsPerOp = $null; minNsPerOp = $null; maxNsPerOp = $null; error = "process crashed (exit code $code): $detail" })
                $skip += $current
                continue
            }
            break
        }
        foreach ($n in $groups[$g]) {
            if ($skip -notcontains $n) {
                [void]$results.Add([pscustomobject]@{ scenario = $n; group = $g.Split('/')[0]; medianNsPerOp = $null; minNsPerOp = $null; maxNsPerOp = $null; error = "not run: the process for group '$g' exited (code $code) before reaching it" })
            }
        }
    }

    $doc = [ordered]@{ platform = $Platform; runtime = $Runtime; results = $results }
    $dir = Split-Path $Out
    if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory $dir | Out-Null }
    $doc | ConvertTo-Json -Depth 5 | Set-Content -Path $Out -Encoding utf8
    Write-Host "== wrote $Out"
    Write-Host ('{0,-46} {1,16}  {2}' -f 'scenario', 'median ns/op', 'error')
    foreach ($r in $results) {
        $v = if ($null -ne $r.medianNsPerOp) { '{0:N1}' -f $r.medianNsPerOp } else { '-' }
        $e = if ($r.error) { ([string]$r.error).Substring(0, [Math]::Min(100, ([string]$r.error).Length)) } else { '' }
        Write-Host ('{0,-46} {1,16}  {2}' -f $r.scenario, $v, $e)
    }
}
