param(
    [Parameter(Mandatory = $true)]
    [string]$PortDir,
    [switch]$Json
)

$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$GolemRoot = Split-Path -Parent $ScriptDir
$ClangExe = Join-Path $GolemRoot "toolchain\shared\llvm-mingw\bin\clang.exe"
$CTestExe = Join-Path $GolemRoot "toolchain\shared\cmake\bin\ctest.exe"
if (-not (Test-Path $CTestExe)) {
    $cmd = Get-Command ctest -ErrorAction SilentlyContinue
    if ($cmd) { $CTestExe = $cmd.Source }
}

$portFull = [System.IO.Path]::GetFullPath($PortDir)
if (-not (Test-Path $portFull)) {
    Write-Error "Port directory not found: $portFull"
    exit 2
}

$checks = New-Object System.Collections.Generic.List[object]

function Add-CheckResult {
    param([string]$Name, [string]$Status, [string]$Detail)
    $checks.Add([ordered]@{
        name   = $Name
        status = $Status
        detail = $Detail
    })
}

# 1. Executable (x64 PE) & retail media hygiene
$exeCandidates = @()
foreach ($sub in @("out", "out\windows-clang")) {
    $p = Join-Path $portFull $sub
    if (Test-Path $p) {
        $exeCandidates += Get-ChildItem -Path $p -Filter "*.exe" -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -notmatch "(?:_test|^test_)" }
    }
}

$mediaExts = @(".iso", ".chd", ".z64", ".v64", ".n64", ".bin", ".img")
$leakedMedia = @()
foreach ($dirName in @("out", "releases")) {
    $d = Join-Path $portFull $dirName
    if (Test-Path $d) {
        $leakedMedia += Get-ChildItem -Path $d -Recurse -File -ErrorAction SilentlyContinue |
            Where-Object { $mediaExts -contains $_.Extension.ToLowerInvariant() -and $_.Name -notmatch "(?:seed|pipeline|imgui|cursor)" -and $_.Length -gt 2MB }
    }
}

if ($leakedMedia.Count -gt 0) {
    $names = ($leakedMedia | Select-Object -First 3 -ExpandProperty Name) -join ", "
    Add-CheckResult "executable" "FAIL" "Large binary/retail media found in out/releases: $names"
} elseif ($exeCandidates.Count -eq 0) {
    Add-CheckResult "executable" "WARN" "No built port executable found under out/"
} else {
    $primaryExe = $exeCandidates | Sort-Object Length -Descending | Select-Object -First 1
    $archOk = $false
    $archDesc = "unknown"
    try {
        $fs = [System.IO.File]::OpenRead($primaryExe.FullName)
        try {
            $br = New-Object System.IO.BinaryReader($fs)
            if ($fs.Length -gt 0x40 -and $br.ReadUInt16() -eq 0x5A4D) {
                $fs.Position = 0x3C
                $peOff = $br.ReadInt32()
                if ($peOff -gt 0 -and ($peOff + 6) -lt $fs.Length) {
                    $fs.Position = $peOff
                    if ($br.ReadUInt32() -eq 0x00004550) {
                        $mach = $br.ReadUInt16()
                        if ($mach -eq 0x8664) {
                            $archOk = $true
                            $archDesc = "x64 (0x8664)"
                        } else {
                            $archDesc = ("0x{0:X4}" -f $mach)
                        }
                    }
                }
            }
        } finally {
            $fs.Dispose()
        }
    } catch {
        $archDesc = "read-error"
    }

    if ($archOk) {
        Add-CheckResult "executable" "PASS" "$($primaryExe.Name) ($archDesc, $([Math]::Round($primaryExe.Length / 1MB, 2)) MB), 0 leaked media"
    } else {
        Add-CheckResult "executable" "FAIL" "$($primaryExe.Name) has unexpected PE machine $archDesc (expected x64)"
    }
}

# 2. Canonical 32-bit guest layout headers (*_layouts.h) C99 + C++20 _Static_assert check
$layoutHeaders = @()
foreach ($sub in @("game", "include")) {
    $d = Join-Path $portFull $sub
    if (Test-Path $d) {
        $layoutHeaders += Get-ChildItem -Path $d -Recurse -Filter "*_layouts.h" -File -ErrorAction SilentlyContinue
    }
}

if ($layoutHeaders.Count -eq 0) {
    Add-CheckResult "guest_layouts" "WARN" "No *_layouts.h 32-bit guest layout headers found under game/ or include/"
} elseif (-not (Test-Path $ClangExe)) {
    Add-CheckResult "guest_layouts" "WARN" "$($layoutHeaders.Count) *_layouts.h found, but Clang missing at $ClangExe"
} else {
    $failedHdrs = New-Object System.Collections.Generic.List[string]
    foreach ($hdr in $layoutHeaders) {
        foreach ($mode in @(
            @{ lang = "c"; std = "-std=gnu99" },
            @{ lang = "c++"; std = "-std=c++20" }
        )) {
            $psi = New-Object System.Diagnostics.ProcessStartInfo
            $psi.FileName = $ClangExe
            $psi.Arguments = "-x $($mode.lang) $($mode.std) -Wall -Wextra -Werror -include `"$($hdr.FullName)`" -fsyntax-only -"
            $psi.UseShellExecute = $false
            $psi.RedirectStandardInput = $true
            $psi.RedirectStandardOutput = $true
            $psi.RedirectStandardError = $true
            $psi.CreateNoWindow = $true
            $proc = [System.Diagnostics.Process]::Start($psi)
            $proc.StandardInput.WriteLine("typedef int dummy_tu;")
            $proc.StandardInput.Close()
            $stderr = $proc.StandardError.ReadToEnd()
            $null = $proc.WaitForExit(15000)
            if ($proc.ExitCode -ne 0) {
                $firstErr = ($stderr -split "`r?`n" | Where-Object { $_ -match "error:" } | Select-Object -First 1)
                $failedHdrs.Add("$($hdr.Name) [$($mode.std)]: $firstErr")
                break
            }
        }
    }
    if ($failedHdrs.Count -eq 0) {
        $hNames = ($layoutHeaders | ForEach-Object { $_.Name }) -join ", "
        Add-CheckResult "guest_layouts" "PASS" "$($layoutHeaders.Count) header(s) verified C99+C++20: $hNames"
    } else {
        Add-CheckResult "guest_layouts" "FAIL" ($failedHdrs -join "; ")
    }
}

# 3. CTest / standalone unit test binaries
$ctestDir = $null
foreach ($cand in @("out\windows-clang", "out", "build")) {
    $tf = Join-Path $portFull (Join-Path $cand "CTestTestfile.cmake")
    if (Test-Path $tf) {
        $ctestDir = Split-Path -Parent $tf
        break
    }
}

if ($ctestDir -and $CTestExe -and (Test-Path $CTestExe)) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $CTestExe
    $psi.Arguments = "--output-on-failure --timeout 30"
    $psi.WorkingDirectory = $ctestDir
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $proc = [System.Diagnostics.Process]::Start($psi)
    $stdout = $proc.StandardOutput.ReadToEnd()
    $stderr = $proc.StandardError.ReadToEnd()
    $exited = $proc.WaitForExit(35000)
    if (-not $exited) {
        try { $proc.Kill() } catch {}
        Add-CheckResult "unit_tests" "FAIL" "ctest timed out after 35s in $ctestDir"
    } elseif ($proc.ExitCode -eq 0) {
        $summaryLine = ($stdout -split "`r?`n" | Where-Object { $_ -match "tests passed" } | Select-Object -Last 1)
        if (-not $summaryLine) { $summaryLine = "ctest exited 0" }
        Add-CheckResult "unit_tests" "PASS" $summaryLine.Trim()
    } else {
        $errLine = ($stdout + "`n" + $stderr -split "`r?`n" | Where-Object { $_ -match "Failed|error" } | Select-Object -First 1)
        Add-CheckResult "unit_tests" "FAIL" "ctest failed (code $($proc.ExitCode)): $errLine"
    }
} else {
    $testExes = @()
    foreach ($sub in @("out", "out\windows-clang", "build")) {
        $d = Join-Path $portFull $sub
        if (Test-Path $d) {
            $testExes += Get-ChildItem -Path $d -Filter "*.exe" -File -ErrorAction SilentlyContinue |
                Where-Object { $_.Name -match "(?:_test\.exe$|^test_.*\.exe$)" }
        }
    }
    if ($testExes.Count -eq 0) {
        Add-CheckResult "unit_tests" "WARN" "No CTest suite or built *_test.exe binaries found (compile tests via cmake/ninja)"
    } else {
        $passedTests = 0
        $failedTests = New-Object System.Collections.Generic.List[string]
        foreach ($texe in $testExes) {
            $psi = New-Object System.Diagnostics.ProcessStartInfo
            $psi.FileName = $texe.FullName
            $psi.WorkingDirectory = $texe.DirectoryName
            $psi.UseShellExecute = $false
            $psi.RedirectStandardOutput = $true
            $psi.RedirectStandardError = $true
            $psi.CreateNoWindow = $true
            $proc = [System.Diagnostics.Process]::Start($psi)
            $null = $proc.StandardOutput.ReadToEnd()
            $null = $proc.StandardError.ReadToEnd()
            $okWait = $proc.WaitForExit(30000)
            if (-not $okWait) {
                try { $proc.Kill() } catch {}
                $failedTests.Add("$($texe.Name) (timeout)")
            } elseif ($proc.ExitCode -ne 0) {
                $failedTests.Add("$($texe.Name) (exit $($proc.ExitCode))")
            } else {
                $passedTests++
            }
        }
        if ($failedTests.Count -eq 0) {
            Add-CheckResult "unit_tests" "PASS" "$passedTests/$($testExes.Count) unit test binary(s) passed"
        } else {
            Add-CheckResult "unit_tests" "FAIL" ("$passedTests/$($testExes.Count) passed; failed: " + ($failedTests -join ", "))
        }
    }
}

# 4. Persistent runtime & crash log scan (userdata/port.log)
$logPath = Join-Path $portFull "userdata\port.log"
if (-not (Test-Path $logPath)) {
    Add-CheckResult "port_log" "WARN" "userdata/port.log not created yet (launch port once to record runtime telemetry)"
} else {
    $fi = Get-Item $logPath
    $maxBytes = 262144
    $fs = [System.IO.File]::Open($logPath, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
    try {
        if ($fs.Length -gt $maxBytes) {
            $fs.Seek(-$maxBytes, [System.IO.SeekOrigin]::End) | Out-Null
        }
        $sr = New-Object System.IO.StreamReader($fs)
        $logText = $sr.ReadToEnd()
    } finally {
        $fs.Dispose()
    }

    $crashHits = ([regex]::Matches($logText, "(?im)\[(?:CRASH|FATAL)\]|DEVICE_STALL|unhandled exception")).Count
    $badExitHits = ([regex]::Matches($logText, "(?im)exited with code (?!0\b)-?\d+")).Count
    if ($crashHits -gt 0 -or $badExitHits -gt 0) {
        Add-CheckResult "port_log" "FAIL" "Detected $crashHits crash/stall marker(s) and $badExitHits non-zero exit(s) in userdata/port.log"
    } else {
        Add-CheckResult "port_log" "PASS" "userdata/port.log clean ($([Math]::Round($fi.Length / 1KB, 1)) KB scanned, 0 crashes/stalls)"
    }
}

$hasFail = @($checks | Where-Object { $_.status -eq "FAIL" }).Count -gt 0
$hasWarn = @($checks | Where-Object { $_.status -eq "WARN" }).Count -gt 0
$overall = if ($hasFail) { "FAIL" } elseif ($hasWarn) { "WARN" } else { "PASS" }
$passCount = @($checks | Where-Object { $_.status -eq "PASS" }).Count
$warnCount = @($checks | Where-Object { $_.status -eq "WARN" }).Count
$failCount = @($checks | Where-Object { $_.status -eq "FAIL" }).Count

$summaryText = "$overall ($passCount pass, $warnCount warn, $failCount fail)"
$report = [ordered]@{
    status     = $overall
    summary    = $summaryText
    port_dir   = $portFull
    pass_count = $passCount
    warn_count = $warnCount
    fail_count = $failCount
    checks     = $checks
}

if ($Json) {
    $report | ConvertTo-Json -Depth 5
} else {
    Write-Host "[verify_port] $portFull -> $summaryText"
    foreach ($c in $checks) {
        $tag = switch ($c.status) { "PASS" { "PASS" } "WARN" { "WARN" } default { "FAIL" } }
        Write-Host ("  [{0}] {1}: {2}" -f $tag, $c.name, $c.detail)
    }
}

if ($hasFail) { exit 1 } else { exit 0 }
