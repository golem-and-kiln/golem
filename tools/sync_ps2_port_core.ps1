param(
    [Parameter(Mandatory = $true)]
    [string]$Target,
    [switch]$Check,
    [switch]$Apply,
    [switch]$ScaffoldNew,
    [switch]$Json
)

$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$GolemRoot = Split-Path -Parent $ScriptDir
$CoreRoot = Join-Path $GolemRoot "toolchain\bundled\ps2-port-core"
$ManifestPath = Join-Path $CoreRoot "manifest.json"

if (-not (Test-Path $ManifestPath)) {
    Write-Error "ps2-port-core manifest not found: $ManifestPath"
    exit 2
}

$targetFull = [System.IO.Path]::GetFullPath($Target)
if (-not (Test-Path $targetFull)) {
    Write-Error "Target PC port directory not found: $targetFull"
    exit 2
}

# Accept either pc port/<Game> or pc port/<Game>/port
$portDir = if ((Split-Path -Leaf $targetFull) -ieq "port") {
    $targetFull
} else {
    Join-Path $targetFull "port"
}

if (-not $Apply) {
    $Check = $true
}

$manifest = Get-Content -Path $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$coreSrcDir = Join-Path $CoreRoot "core"
$tmplSrcDir = Join-Path $CoreRoot "templates"

$identical = New-Object System.Collections.Generic.List[string]
$modified = New-Object System.Collections.Generic.List[string]
$missing = New-Object System.Collections.Generic.List[string]
$appliedFiles = New-Object System.Collections.Generic.List[string]
$templateScaffolded = New-Object System.Collections.Generic.List[string]
$templateDrifted = New-Object System.Collections.Generic.List[string]

$nowUtc = [DateTime]::UtcNow

foreach ($prop in $manifest.core_files.PSObject.Properties) {
    $rel = $prop.Name
    $expectedHash = ([string]$prop.Value).ToUpperInvariant()
    $dstPath = Join-Path $portDir ($rel -replace "/", "\")
    $srcPath = Join-Path $coreSrcDir ($rel -replace "/", "\")

    if (-not (Test-Path $dstPath)) {
        $missing.Add($rel)
        if ($Apply) {
            $dstParent = Split-Path -Parent $dstPath
            if (-not (Test-Path $dstParent)) {
                New-Item -ItemType Directory -Path $dstParent -Force | Out-Null
            }
            Copy-Item -Path $srcPath -Destination $dstPath -Force
            [System.IO.File]::SetLastWriteTimeUtc($dstPath, $nowUtc)
            $appliedFiles.Add($rel)
        }
        continue
    }

    $curHash = (Get-FileHash -Path $dstPath -Algorithm SHA256).Hash.ToUpperInvariant()
    if ($curHash -eq $expectedHash) {
        $identical.Add($rel)
    } else {
        $modified.Add($rel)
        if ($Apply) {
            Copy-Item -Path $srcPath -Destination $dstPath -Force
            [System.IO.File]::SetLastWriteTimeUtc($dstPath, $nowUtc)
            $appliedFiles.Add($rel)
        }
    }
}

foreach ($prop in $manifest.template_files.PSObject.Properties) {
    $rel = $prop.Name
    $expectedHash = ([string]$prop.Value).ToUpperInvariant()
    $dstPath = Join-Path $portDir ($rel -replace "/", "\")
    $srcPath = Join-Path $tmplSrcDir ($rel -replace "/", "\")

    if (-not (Test-Path $dstPath)) {
        if ($Apply -and $ScaffoldNew) {
            $dstParent = Split-Path -Parent $dstPath
            if (-not (Test-Path $dstParent)) {
                New-Item -ItemType Directory -Path $dstParent -Force | Out-Null
            }
            Copy-Item -Path $srcPath -Destination $dstPath -Force
            [System.IO.File]::SetLastWriteTimeUtc($dstPath, $nowUtc)
            $templateScaffolded.Add($rel)
        } else {
            $templateDrifted.Add("$rel (missing)")
        }
    } else {
        $curHash = (Get-FileHash -Path $dstPath -Algorithm SHA256).Hash.ToUpperInvariant()
        if ($curHash -ne $expectedHash) {
            $templateDrifted.Add($rel)
        }
    }
}

$result = [ordered]@{
    version = [string]$manifest.version
    mode = if ($Apply) { "apply" } else { "check" }
    port_dir = $portDir
    core_total = ($identical.Count + $modified.Count + $missing.Count)
    core_identical = $identical.Count
    core_modified = $modified
    core_missing = $missing
    applied_count = $appliedFiles.Count
    template_drifted = $templateDrifted
    template_scaffolded = $templateScaffolded
}

if ($Json) {
    $result | ConvertTo-Json -Depth 5
} else {
    Write-Host ("[ps2-port-core v{0}] mode={1} target={2}" -f $manifest.version, $result.mode, $portDir)
    Write-Host ("  core: {0}/{1} identical | {2} modified | {3} missing" -f $identical.Count, $result.core_total, $modified.Count, $missing.Count)
    if ($modified.Count -gt 0) {
        Write-Host ("  modified sample: {0}" -f (($modified | Select-Object -First 10) -join ", "))
    }
    if ($missing.Count -gt 0) {
        Write-Host ("  missing sample:  {0}" -f (($missing | Select-Object -First 10) -join ", "))
    }
    if ($Apply) {
        Write-Host ("  applied: {0} core file(s) synced (UTC timestamps refreshed for Ninja); game/, userdata/, mods/ untouched." -f $appliedFiles.Count)
    }
    Write-Host ("  templates (game-specific, never overwritten): {0} differ from reference" -f $templateDrifted.Count)
}

exit 0
