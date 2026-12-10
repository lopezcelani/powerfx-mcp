#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Interactively builds the PowerFxValidator.Mcp release bundle into .\dist.

.DESCRIPTION
    Run it and follow the menu: pick a build mode, optionally a target runtime,
    and confirm. No command-line arguments are required.

    Build modes:
      1. Single file (recommended) - one self-contained executable (~85 MB).
         No .NET runtime needed on the target machine; launch it directly.
      2. Self-contained (multi-file) - native binary + runtime files, no runtime needed.
      3. Framework-dependent - small, but needs the .NET 10 runtime on the target.

    The single file / self-contained modes cross-compile: you can target any
    OS/architecture from this machine. The output binary's name follows the
    target runtime id (powerfx-validator.exe for win-*, powerfx-validator otherwise).
#>

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $repoRoot "dist"

function Read-Choice {
    param([string]$Prompt, [int]$Min, [int]$Max, [int]$Default)
    while ($true) {
        $raw = Read-Host $Prompt
        if ([string]::IsNullOrWhiteSpace($raw)) { return $Default }
        $n = 0
        if ([int]::TryParse($raw, [ref]$n) -and $n -ge $Min -and $n -le $Max) { return $n }
        Write-Host "  Please enter a number between $Min and $Max." -ForegroundColor Yellow
    }
}

function Read-YesNo {
    param([string]$Prompt, [bool]$Default = $true)
    $hint = if ($Default) { "[Y/n]" } else { "[y/N]" }
    while ($true) {
        $answer = Read-Host "$Prompt $hint"
        if ($null -eq $answer) { return $Default }
        $raw = $answer.Trim().ToLowerInvariant()
        if ($raw -eq "") { return $Default }
        if ($raw -in @("y","yes")) { return $true }
        if ($raw -in @("n","no")) { return $false }
        Write-Host "  Please answer y or n." -ForegroundColor Yellow
    }
}

Write-Host ""
Write-Host "PowerFxValidator.Mcp release build" -ForegroundColor Cyan
Write-Host "=========================" -ForegroundColor Cyan
Write-Host "Repository: $repoRoot"
Write-Host ""

# --- Build mode ---------------------------------------------------------------
Write-Host "Build mode:"
Write-Host "  1) Single file (recommended) - one self-contained exe, ~85 MB, no runtime needed on target"
Write-Host "  2) Self-contained (multi-file) - native binary + runtime files, no runtime needed on target"
Write-Host "  3) Framework-dependent - small, needs .NET 10 runtime on target"
$mode = Read-Choice "Choose [1-3]" 1 3 1

$singleFile = $false
$selfContained = $false
switch ($mode) {
    1 { $singleFile = $true; $selfContained = $true }
    2 { $selfContained = $true }
    3 { }
}

# --- Target runtime (only for self-contained / single-file) -------------------
$runtimeId = $null
if ($selfContained) {
    $defaultRid = "win-x64"
    Write-Host ""
    Write-Host "Target runtime (cross-compiling from this machine is supported):"
    Write-Host "  1) Native for this machine ($defaultRid)"
    Write-Host "  2) win-x64"
    Write-Host "  3) win-arm64"
    Write-Host "  4) osx-arm64  (macOS Apple Silicon)"
    Write-Host "  5) osx-x64    (macOS Intel)"
    Write-Host "  6) linux-x64"
    Write-Host "  7) linux-arm64"
    Write-Host "  8) linux-musl-x64 (Alpine)"
    $r = Read-Choice "Choose [1-8]" 1 8 1
    $runtimeId = switch ($r) {
        1 { $defaultRid }
        2 { "win-x64" }
        3 { "win-arm64" }
        4 { "osx-arm64" }
        5 { "osx-x64" }
        6 { "linux-x64" }
        7 { "linux-arm64" }
        8 { "linux-musl-x64" }
    }
}

Write-Host ""
Write-Host "Summary:" -ForegroundColor Cyan
Write-Host "  Mode     : $(if ($singleFile) { 'single file' } elseif ($selfContained) { 'self-contained' } else { 'framework-dependent' })"
if ($selfContained) { Write-Host "  Runtime  : $runtimeId" }
Write-Host "  Output   : $dist"
Write-Host ""

if (-not (Read-YesNo "Proceed with build?" $true)) {
    Write-Host "Aborted." -ForegroundColor Yellow
    exit 0
}

# --- Clean dist (safe: never kill processes by name) --------------------------
if (Test-Path $dist) {
    try {
        Remove-Item $dist -Recurse -Force
    }
    catch {
        Write-Host "Cannot delete '$dist' - a file is locked, most likely an PowerFxValidator.Mcp server still" -ForegroundColor Red
        Write-Host "running from it (e.g. an OpenCode/Claude session). Stop that session's server first, or" -ForegroundColor Red
        Write-Host "identify the exact process with:" -ForegroundColor Red
        Write-Host "  Get-CimInstance Win32_Process | Where-Object { `$_.CommandLine -like '*$dist*' } | Select-Object ProcessId, CommandLine" -ForegroundColor Yellow
        Write-Host $_.Exception.Message -ForegroundColor DarkGray
        exit 1
    }
}

# --- Publish -----------------------------------------------------------------
$publishArgs = @(
    "publish", (Join-Path $repoRoot "src/PowerFxValidator.Mcp/PowerFxValidator.Mcp.csproj"),
    "-c", "Release",
    "-o", $dist,
    "--nologo"
)
if ($selfContained) {
    $publishArgs += @("-r", $runtimeId, "--self-contained", "true")
    if ($singleFile) {
        $publishArgs += @("-p:PublishSingleFile=true", "-p:DebugSymbols=false")
    }
}

Write-Host ""
Write-Host "Running: dotnet $($publishArgs -join ' ')" -ForegroundColor DarkGray
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

# --- Companion files ---------------------------------------------------------
Copy-Item (Join-Path (Join-Path $repoRoot "examples") "powerfx.schema.json") $dist -Force
Copy-Item (Join-Path $repoRoot "docs/README.md") $dist -Force
Copy-Item (Join-Path $repoRoot "docs/INSTALL.md") $dist -Force
# Install helpers (interactive, no arguments) - ship them so the bundle is self-installing.
foreach ($f in @("install-windows.ps1", "install-linux.sh", "install-macos.sh")) {
    $src = Join-Path $PSScriptRoot $f
    if (Test-Path $src) { Copy-Item $src $dist -Force }
}

# --- Launch mode -------------------------------------------------------------
if ($selfContained) {
    $exeName = if ($runtimeId -like "win-*") { "powerfx-validator.exe" } else { "powerfx-validator" }
} else {
    $exeName = "powerfx-validator.dll"
}
$launchArgs = @("dist/$exeName")
if (-not $selfContained) {
    $launchArgs = @("dotnet", "exec", "dist/powerfx-validator.dll")
}
$serverCommand = $launchArgs[0]
$serverArgs = if ($launchArgs.Count -gt 1) { $launchArgs[1..($launchArgs.Count - 1)] } else { @() }

# --- Config examples (relative to the assistant's project root) ---------------
function New-CommandArgsConfig([string]$wrapperKey) {
    $entry = [ordered]@{ command = $serverCommand }
    if ($serverArgs.Count -gt 0) { $entry.args = $serverArgs }
    $entry.env = [ordered]@{ POWERFX_SCHEMA_PATH = "powerfx.schema.json" }
    return [ordered]@{ $wrapperKey = $entry }
}

$claudeConfig = [ordered]@{ mcpServers = (New-CommandArgsConfig "powerfx-validator") }
$claudeConfig | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $dist "claude-code.mcp.json") -Encoding utf8

$openCodeConfig = [ordered]@{
    '$schema' = "https://opencode.ai/config.json"
    mcp       = [ordered]@{
        "powerfx-validator" = [ordered]@{
            type        = "local"
            command     = $launchArgs
            environment = [ordered]@{ POWERFX_SCHEMA_PATH = "powerfx.schema.json" }
            enabled     = $true
        }
    }
}
$openCodeConfig | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $dist "opencode.json") -Encoding utf8

$vsCodeEntry = [ordered]@{ type = "stdio"; command = $serverCommand }
if ($serverArgs.Count -gt 0) { $vsCodeEntry.args = $serverArgs }
$vsCodeEntry.env = [ordered]@{ POWERFX_SCHEMA_PATH = "powerfx.schema.json" }
$vsCodeConfig = [ordered]@{ servers = [ordered]@{ "powerfx-validator" = $vsCodeEntry } }
$vsCodeConfig | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $dist "vscode-mcp.json") -Encoding utf8

$distAbsolute = $dist -replace '\\', '/'
$exeAbsolute = "$distAbsolute/$exeName"
if ($selfContained) {
    $codexCommand = $exeAbsolute
    $codexArgs = '"' + $exeAbsolute + '"'
} else {
    $codexCommand = "dotnet"
    $codexArgs = '"exec", "' + $exeAbsolute + '"'
}
$codexToml = @"
# Codex does not use a project-local MCP file today; add this block to ~/.codex/config.toml.
# Use absolute paths (Codex config is global, not project-local).

[mcp_servers.powerfx-validator]
command = "$codexCommand"
args = [$codexArgs]

[mcp_servers.powerfx-validator.env]
POWERFX_SCHEMA_PATH = "$distAbsolute/powerfx.schema.json"
"@
$codexToml | Set-Content (Join-Path $dist "codex-config.example.toml") -Encoding utf8

# --- Sanity checks -----------------------------------------------------------
$serverFile = Join-Path $dist $exeName
if (-not (Test-Path $serverFile)) {
    throw "Expected server entry point not found: $serverFile"
}
if (-not (Test-Path (Join-Path $dist "powerfx.schema.json"))) {
    throw "powerfx.schema.json was not copied to the bundle."
}
if ($singleFile) {
    $strays = Get-ChildItem $dist -File |
        Where-Object { $_.Extension -in ".dll", ".pdb", ".deps.json", ".runtimeconfig.json" }
    if ($strays) {
        throw "Single-file build expected ONE exe in dist/, but found runtime files: $($strays.Name -join ', ')"
    }
    $sizeMb = [math]::Round((Get-Item $serverFile).Length / 1MB, 1)
    Write-Host "  Single file: $exeName ($sizeMb MB)" -ForegroundColor Green
}

Write-Host ""
Write-Host "Release bundle ready: $dist" -ForegroundColor Green
Write-Host ("  Launch: " + ($launchArgs -join ' '))
Write-Host ("  Mode  : " + $(if ($singleFile) { "single file" } elseif ($selfContained) { "self-contained ($runtimeId)" } else { "framework-dependent" }))

if (Read-YesNo "Open the dist folder now?" $false) {
    Start-Process explorer.exe $dist
}
