<#
.SYNOPSIS
    Turnkey Headless Ghidra Binary Analyzer Wrapper (PowerShell)
.DESCRIPTION
    Accepts an executable or DLL path, creates a temporary Ghidra project database,
    runs auto-analysis, and dumps:
      - Decompiled C functions to a structured directory (decompiled/ + all_functions.c)
      - String cross-references (strings_xrefs.md / .json)
      - Import Address Table (IAT) callers (iat_callers.md / .json)
      - Function index & binary summary (functions_index.md, SUMMARY.md)
.EXAMPLE
    .\scripts\ghidra_headless_analyze.ps1 -BinaryPath "C:\Games\RetroFPS\game.exe" -OutputDir ".\analysis_out"
#>
param(
    [Parameter(Mandatory=$true, Position=0)]
    [string]$BinaryPath,

    [Parameter(Mandatory=$false, Position=1)]
    [string]$OutputDir = "",

    [Parameter(Mandatory=$false)]
    [int]$TimeoutSeconds = 600,

    [Parameter(Mandatory=$false)]
    [int]$MaxCpu = 4,

    [Parameter(Mandatory=$false)]
    [switch]$KeepProject
)

$ErrorActionPreference = "Stop"
$PipelineRoot = Split-Path -Parent $PSScriptRoot
$RepoRoot = Split-Path -Parent $PipelineRoot
$PythonExe = Join-Path $RepoRoot "utilities\python_env\Scripts\python.exe"
$PyScript = Join-Path $PSScriptRoot "ghidra_headless_analyze.py"

$cmdArgs = @($PyScript, $BinaryPath, "--timeout", $TimeoutSeconds, "--max-cpu", $MaxCpu)
if ($OutputDir -ne "") {
    $cmdArgs += @("-o", $OutputDir)
}
if ($KeepProject) {
    $cmdArgs += "--keep-project"
}

& $PythonExe @cmdArgs
exit $LASTEXITCODE
