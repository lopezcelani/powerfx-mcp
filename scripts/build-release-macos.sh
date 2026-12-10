#!/usr/bin/env bash
# Interactively builds the PowerFxValidator.Mcp release bundle into ./dist.
#
# Run it and follow the menu: pick a build mode, optionally a target runtime,
# and confirm. No command-line arguments are required.
#
# Build modes:
#   1. Single file (recommended) - one self-contained executable (~85-90 MB).
#      No .NET runtime needed on the target machine; launch it directly.
#   2. Self-contained (multi-file) - native binary + runtime files, no runtime needed.
#   3. Framework-dependent - small, but needs the .NET 10 runtime on the target.
#
# Cross-compiling is supported: you can target any OS/architecture from this machine.
# macOS ships bash 3.2, so this script avoids bash 4+ features.
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
dist="$repo_root/dist"
default_rid="osx-arm64"

ask() { # ask "prompt" default
    local prompt="$1" default="${2:-}" reply
    if [ -n "$default" ]; then
        read -rp "$prompt [$default]: " reply
        reply="${reply:-$default}"
    else
        read -rp "$prompt: " reply
    fi
    printf '%s' "$reply"
}

echo
echo "PowerFxValidator.Mcp release build"
echo "========================="
echo "Repository: $repo_root"
echo

echo "Build mode:"
echo "  1) Single file (recommended) - one self-contained executable, no runtime needed on target"
echo "  2) Self-contained (multi-file) - native binary + runtime files, no runtime needed on target"
echo "  3) Framework-dependent - small, needs .NET 10 runtime on target"
mode="$(ask "Choose [1-3]" "1")"
case "$mode" in
    1) single_file=true;  self_contained=true ;;
    2) single_file=false; self_contained=true ;;
    3) single_file=false; self_contained=false ;;
    *) echo "Invalid choice: $mode" >&2; exit 1 ;;
esac

runtime_id=""
if [ "$self_contained" = true ]; then
    echo
    echo "Target runtime (cross-compiling from this machine is supported):"
    echo "  1) Native for this machine ($default_rid)"
    echo "  2) win-x64"
    echo "  3) win-arm64"
    echo "  4) osx-arm64  (macOS Apple Silicon)"
    echo "  5) osx-x64    (macOS Intel)"
    echo "  6) linux-x64"
    echo "  7) linux-arm64"
    echo "  8) linux-musl-x64 (Alpine)"
    r="$(ask "Choose [1-8]" "1")"
    case "$r" in
        1) runtime_id="$default_rid" ;;
        2) runtime_id="win-x64" ;;
        3) runtime_id="win-arm64" ;;
        4) runtime_id="osx-arm64" ;;
        5) runtime_id="osx-x64" ;;
        6) runtime_id="linux-x64" ;;
        7) runtime_id="linux-arm64" ;;
        8) runtime_id="linux-musl-x64" ;;
        *) echo "Invalid choice: $r" >&2; exit 1 ;;
    esac
fi

echo
echo "Summary:"
echo "  Mode    : $( [ "$single_file" = true ] && echo 'single file' || { [ "$self_contained" = true ] && echo 'self-contained' || echo 'framework-dependent'; } )"
[ "$self_contained" = true ] && echo "  Runtime : $runtime_id"
echo "  Output  : $dist"
echo

confirm="$(ask "Proceed with build? (Y/n)" "Y")"
confirm_lc="$(printf '%s' "$confirm" | tr '[:upper:]' '[:lower:]')"
case "$confirm_lc" in
    y|yes|"") ;;
    *) echo "Aborted."; exit 0 ;;
esac

# --- Clean dist (safe: never kill processes by name) --------------------------
if [ -d "$dist" ]; then
    if ! rm -rf "$dist" 2>/dev/null; then
        echo "Cannot delete '$dist' - a file is locked, most likely an PowerFxValidator.Mcp server" >&2
        echo "still running from it (e.g. an OpenCode/Claude session). Stop that session's" >&2
        echo "server first, or identify the exact process with:" >&2
        echo "  ps aux | grep -i powerfx-validator | grep -v grep" >&2
        exit 1
    fi
fi

# --- Publish -----------------------------------------------------------------
publish_args=(publish "$repo_root/src/PowerFxValidator.Mcp/PowerFxValidator.Mcp.csproj" -c Release -o "$dist" --nologo)
if [ "$self_contained" = true ]; then
    publish_args+=(-r "$runtime_id" --self-contained true)
    if [ "$single_file" = true ]; then
        publish_args+=(-p:PublishSingleFile=true -p:DebugSymbols=false)
    fi
fi

echo
echo "Running: dotnet ${publish_args[*]}"
dotnet "${publish_args[@]}"

# --- Companion files ---------------------------------------------------------
cp "$repo_root/examples/powerfx.schema.json" "$dist/"
cp "$repo_root/docs/README.md" "$dist/README.md"
cp "$repo_root/docs/INSTALL.md" "$dist/INSTALL.md"
# Install helpers (interactive, no arguments) - ship them so the bundle is self-installing.
for f in install-windows.ps1 install-linux.sh install-macos.sh; do
    [ -f "$repo_root/scripts/$f" ] && cp "$repo_root/scripts/$f" "$dist/"
done

# --- Launch mode -------------------------------------------------------------
if [ "$self_contained" = true ]; then
    if [[ "$runtime_id" == win-* ]]; then
        exe_name="powerfx-validator.exe"
    else
        exe_name="powerfx-validator"
    fi
    launch_command=("dist/$exe_name")
else
    exe_name="powerfx-validator.dll"
    launch_command=("dotnet" "exec" "dist/powerfx-validator.dll")
fi

first_arg="${launch_command[0]}"
rest_args=("${launch_command[@]:1}")

# --- Config examples ----------------------------------------------------------
cat > "$dist/claude-code.mcp.json" <<EOF
{
  "mcpServers": {
    "powerfx-validator": {
      "command": "$first_arg",
      "args": [$(printf '"%s", ' "${rest_args[@]}" | sed 's/, $//')],
      "env": { "POWERFX_SCHEMA_PATH": "powerfx.schema.json" }
    }
  }
}
EOF

cat > "$dist/opencode.json" <<EOF
{
  "\$schema": "https://opencode.ai/config.json",
  "mcp": {
    "powerfx-validator": {
      "type": "local",
      "command": [$(printf '"%s", ' "${launch_command[@]}" | sed 's/, $//')],
      "environment": { "POWERFX_SCHEMA_PATH": "powerfx.schema.json" },
      "enabled": true
    }
  }
}
EOF

cat > "$dist/vscode-mcp.json" <<EOF
{
  "servers": {
    "powerfx-validator": {
      "type": "stdio",
      "command": "$first_arg",
      "args": [$(printf '"%s", ' "${rest_args[@]}" | sed 's/, $//')],
      "env": { "POWERFX_SCHEMA_PATH": "powerfx.schema.json" }
    }
  }
}
EOF

dist_absolute="$dist"
exe_absolute="${launch_command[-1]}"
if [ "$self_contained" = true ]; then
    codex_command="$exe_absolute"
    codex_args="\"$exe_absolute\""
else
    codex_command="dotnet"
    codex_args="\"exec\", \"$exe_absolute\""
fi

cat > "$dist/codex-config.example.toml" <<EOF
# Codex does not use a project-local MCP file today; add this block to ~/.codex/config.toml.
# Use absolute paths (Codex config is global, not project-local).

[mcp_servers.powerfx-validator]
command = "$codex_command"
args = [$codex_args]

[mcp_servers.powerfx-validator.env]
POWERFX_SCHEMA_PATH = "$dist_absolute/powerfx.schema.json"
EOF

# --- Sanity checks -----------------------------------------------------------
if [ "$self_contained" = true ]; then
    [ -f "$dist/$exe_name" ] || { echo "ERROR: native server binary ($exe_name) not found in $dist" >&2; exit 1; }
else
    [ -f "$dist/powerfx-validator.dll" ] || { echo "ERROR: powerfx-validator.dll not found in $dist" >&2; exit 1; }
fi
[ -f "$dist/powerfx.schema.json" ] || { echo "ERROR: powerfx.schema.json missing from bundle" >&2; exit 1; }

if [ "$single_file" = true ]; then
    if ls "$dist"/*.dll "$dist"/*.pdb "$dist"/*.deps.json "$dist"/*.runtimeconfig.json >/dev/null 2>&1; then
        echo "ERROR: single-file build expected one executable in $dist, but found runtime files:" >&2
        ls "$dist"/*.dll "$dist"/*.pdb "$dist"/*.deps.json "$dist"/*.runtimeconfig.json 2>/dev/null >&2
        exit 1
    fi
    size_mb=$(( $(wc -c < "$dist/$exe_name") / 1024 / 1024 ))
    echo "  Single file: $exe_name (${size_mb} MB)"
fi

echo
echo "Release bundle ready: $dist"
printf '  Launch: '; printf '%s ' "${launch_command[@]}"; echo
echo "  Mode  : $( [ "$single_file" = true ] && echo 'single file' || { [ "$self_contained" = true ] && echo "self-contained ($runtime_id)" || echo 'framework-dependent'; } )"
