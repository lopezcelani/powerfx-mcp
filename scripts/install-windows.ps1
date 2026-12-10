#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Interactively installs the PowerFxValidator.Mcp server into Claude Code / OpenCode (and
    optionally VS Code / Codex), at project or global scope.

.DESCRIPTION
    Run it and follow the menu. No command-line arguments are required.

    The script is meant to ship inside the dist/ folder (or be run from
    scripts/ pointing at ../dist). It detects the server binary next to it and
    registers the `powerfx-validator` MCP server in the chosen assistant's config file,
    merging with any existing servers (never overwriting them).

    Scope:
      - Project : writes to the project root (e.g. ./.mcp.json, ./opencode.json).
      - Global  : writes to the user's global config (e.g. ~/.claude.json).

    The server binary path is stored relative to the project root when possible
    (project scope) or as an absolute path (global scope). The schema path is
    always `powerfx.schema.json` so it resolves against the assistant's project.
#>

if ($PSVersionTable.PSVersion.Major -lt 6) {
    Write-Host "This script requires PowerShell 7+ (pwsh). Install from https://aka.ms/powershell" -ForegroundColor Red
    exit 1
}

$ErrorActionPreference = "Stop"

$selfDir = $PSScriptRoot
$hasBinary = (Test-Path (Join-Path $selfDir "powerfx-validator.exe")) -or (Test-Path (Join-Path $selfDir "powerfx-validator")) -or (Test-Path (Join-Path $selfDir "powerfx-validator.dll"))
if ($hasBinary) {
    $distRoot = $selfDir
} else {
    $distRoot = (Resolve-Path (Join-Path $selfDir "..\dist")).Path
}

$exe = $null; $dll = $null
foreach ($n in @("powerfx-validator.exe","powerfx-validator")) { if (Test-Path (Join-Path $distRoot $n)) { $exe = Join-Path $distRoot $n; break } }
if (-not $exe -and (Test-Path (Join-Path $distRoot "powerfx-validator.dll"))) { $dll = Join-Path $distRoot "powerfx-validator.dll" }

if (-not $exe -and -not $dll) {
    Write-Host "No powerfx-validator binary found in $distRoot" -ForegroundColor Red
    exit 1
}
$frameworkDependent = [bool]$dll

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
Write-Host "PowerFxValidator.Mcp installer" -ForegroundColor Cyan
Write-Host "=====================" -ForegroundColor Cyan
Write-Host "Server bundle: $distRoot"
Write-Host ""

# --- Scope --------------------------------------------------------------------
Write-Host "Installation scope:"
Write-Host "  1) Project  - register in the current project's config files"
Write-Host "  2) Global   - register in your user-level config files"
$scopeChoice = Read-Choice "Choose [1-2]" 1 2 1
$global = ($scopeChoice -eq 2)

$projectRoot = $null
if (-not $global) {
    $defaultProject = (Get-Location).Path
    $pr = Read-Host "Project root [$defaultProject]"
    if ([string]::IsNullOrWhiteSpace($pr)) { $pr = $defaultProject }
    $projectRoot = (Resolve-Path $pr).Path
}

# --- Resolve launch path ------------------------------------------------------
$absBinary = if ($exe) { $exe } else { $dll }
if ($global) {
    $launchPath = $absBinary -replace '\\','/'
} else {
    $rel = [System.IO.Path]::GetRelativePath($projectRoot, $absBinary) -replace '\\','/'
    if ($rel.StartsWith("..")) { $launchPath = $absBinary -replace '\\','/' } else { $launchPath = $rel }
}
$schemaPath = "powerfx.schema.json"

if ($frameworkDependent) {
    $launchCmd = @("dotnet", "exec", $launchPath)
} else {
    $launchCmd = @($launchPath)
}

# --- Assistants ---------------------------------------------------------------
Write-Host ""
Write-Host "Assistants to install into:"
Write-Host "  1) Claude Code"
Write-Host "  2) OpenCode"
Write-Host "  3) VS Code (GitHub Copilot)"
Write-Host "  4) Codex (global config only)"
Write-Host "  5) All of the above"
$sel = Read-Host "Choose (comma-separated, e.g. 1,2) or 5 for all [5]"
if ([string]::IsNullOrWhiteSpace($sel)) { $sel = "5" }
$choices = $sel -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ -ne "" }
if ($choices -contains "5") { $choices = @("1","2","3","4") }

# --- Helpers ------------------------------------------------------------------
function Merge-JsonFile {
    param([string]$Path, [string]$WrapperKey, [string]$ServerKey, [hashtable]$ServerEntry)
    $data = @{}
    if (Test-Path $Path) {
        try { $data = Get-Content $Path -Raw | ConvertFrom-Json -AsHashtable } catch { $data = @{} }
    }
    if (-not $data.ContainsKey($WrapperKey)) { $data[$WrapperKey] = @{} }
    $data[$WrapperKey][$ServerKey] = $ServerEntry
    if ($WrapperKey -eq "mcp" -and -not $data.ContainsKey('$schema')) {
        $data['$schema'] = "https://opencode.ai/config.json"
    }
    $dir = Split-Path $Path -Parent
    if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $data | ConvertTo-Json -Depth 10 | Set-Content $Path -Encoding utf8
    Write-Host "  updated: $Path" -ForegroundColor Green
}

function Install-ClaudeCode {
    if ($global) { $path = Join-Path $HOME ".claude.json" } else { $path = Join-Path $projectRoot ".mcp.json" }
    $entry = @{ command = $launchCmd[0]; env = @{ POWERFX_SCHEMA_PATH = $schemaPath } }
    if ($launchCmd.Count -gt 1) { $entry.args = $launchCmd[1..($launchCmd.Count-1)] }
    Merge-JsonFile -Path $path -WrapperKey "mcpServers" -ServerKey "powerfx-validator" -ServerEntry $entry
}
function Install-OpenCode {
    if ($global) {
        $base = if ($env:APPDATA) { Join-Path $env:APPDATA "opencode" } else { Join-Path $HOME ".config\opencode" }
        $path = Join-Path $base "opencode.json"
    } else {
        $path = Join-Path $projectRoot "opencode.json"
    }
    $entry = @{ type = "local"; command = $launchCmd; environment = @{ POWERFX_SCHEMA_PATH = $schemaPath }; enabled = $true }
    Merge-JsonFile -Path $path -WrapperKey "mcp" -ServerKey "powerfx-validator" -ServerEntry $entry
}
function Install-VSCode {
    if ($global) {
        $path = Join-Path $env:APPDATA "Code\User\settings.json"
        # merge into settings.json under mcp.servers
        $data = @{}
        if (Test-Path $path) { try { $data = Get-Content $path -Raw | ConvertFrom-Json -AsHashtable } catch { $data = @{} } }
        if (-not $data.ContainsKey("mcp")) { $data["mcp"] = @{} }
        if (-not $data["mcp"].ContainsKey("servers")) { $data["mcp"]["servers"] = @{} }
        $entry = @{ type = "stdio"; command = $launchCmd[0]; env = @{ POWERFX_SCHEMA_PATH = $schemaPath } }
        if ($launchCmd.Count -gt 1) { $entry.args = $launchCmd[1..($launchCmd.Count-1)] }
        $data["mcp"]["servers"]["powerfx-validator"] = $entry
        $dir = Split-Path $path -Parent
        if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
        $data | ConvertTo-Json -Depth 10 | Set-Content $path -Encoding utf8
        Write-Host "  updated: $path" -ForegroundColor Green
    } else {
        $vsDir = Join-Path $projectRoot ".vscode"
        if (-not (Test-Path $vsDir)) { New-Item -ItemType Directory -Path $vsDir -Force | Out-Null }
        $path = Join-Path $vsDir "mcp.json"
        $entry = @{ type = "stdio"; command = $launchCmd[0]; env = @{ POWERFX_SCHEMA_PATH = $schemaPath } }
        if ($launchCmd.Count -gt 1) { $entry.args = $launchCmd[1..($launchCmd.Count-1)] }
        Merge-JsonFile -Path $path -WrapperKey "servers" -ServerKey "powerfx-validator" -ServerEntry $entry
    }
}
function Install-Codex {
    if (-not $global) {
        Write-Host "  Codex has no project-local config; skipping (global only)." -ForegroundColor Yellow
        return
    }
    $codexDir = Join-Path $HOME ".codex"
    if (-not (Test-Path $codexDir)) { New-Item -ItemType Directory -Path $codexDir -Force | Out-Null }
    $path = Join-Path $codexDir "config.toml"
    $marker = "[mcp_servers.powerfx-validator]"
    $existing = if (Test-Path $path) { Get-Content $path -Raw } else { "" }
    if ($existing -match [regex]::Escape($marker)) {
        Write-Host "  powerfx-validator already present in $path (not modified)" -ForegroundColor Yellow
        return
    }
    $cmd = ($launchCmd[0] -replace '\\','/')
    $argsList = ($launchCmd[1..($launchCmd.Count-1)] | ForEach-Object { '"' + ($_ -replace '\\','/') + '"' }) -join ", "
    $block = @"

[mcp_servers.powerfx-validator]
command = "$cmd"
args = [$argsList]

[mcp_servers.powerfx-validator.env]
POWERFX_SCHEMA_PATH = "$schemaPath"
"@
    Add-Content -Path $path -Value $block -Encoding utf8
    Write-Host "  updated: $path" -ForegroundColor Green
}

Write-Host ""
foreach ($c in $choices) {
    switch ($c) {
        "1" { Write-Host "Claude Code:" -ForegroundColor Cyan; Install-ClaudeCode }
        "2" { Write-Host "OpenCode:" -ForegroundColor Cyan; Install-OpenCode }
        "3" { Write-Host "VS Code:" -ForegroundColor Cyan; Install-VSCode }
        "4" { Write-Host "Codex:" -ForegroundColor Cyan; Install-Codex }
    }
}

Write-Host ""
Write-Host "Done. Restart your assistant to pick up the new server." -ForegroundColor Green
Write-Host "Server : $absBinary"
Write-Host "Schema : $schemaPath (relative to the project working directory)"
