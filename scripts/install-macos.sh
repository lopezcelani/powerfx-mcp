#!/usr/bin/env bash
# Interactively installs the PowerFxValidator.Mcp server into Claude Code / OpenCode
# (and optionally VS Code / Codex), at project or global scope.
#
# Run it and follow the menu. No command-line arguments are required.
set -euo pipefail

self_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
if [ -f "$self_dir/powerfx-validator.exe" ] || [ -f "$self_dir/powerfx-validator" ] || [ -f "$self_dir/powerfx-validator.dll" ]; then
    dist_root="$self_dir"
else
    dist_root="$(cd "$self_dir/../dist" && pwd)"
fi

exe=""; dll=""
for n in powerfx-validator.exe powerfx-validator powerfx-validator.dll; do
    if [ -f "$dist_root/$n" ]; then
        case "$n" in
            *.dll) dll="$dist_root/$n" ;;
            *)     exe="$dist_root/$n" ;;
        esac
        break
    fi
done

if [ -z "$exe" ] && [ -z "$dll" ]; then
    echo "No powerfx-validator binary found in $dist_root" >&2
    exit 1
fi

framework=false
[ -n "$dll" ] && framework=true

ask() {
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
echo "PowerFxValidator.Mcp installer"
echo "====================="
echo "Server bundle: $dist_root"
echo

echo "Installation scope:"
echo "  1) Project  - register in the current project's config files"
echo "  2) Global   - register in your user-level config files"
scope="$(ask "Choose [1-2]" "1")"
global=false
[ "$scope" = "2" ] && global=true

project_root=""
if [ "$global" = false ]; then
    default_project="$(pwd)"
    project_root="$(ask "Project root" "$default_project")"
    project_root="$(cd "$project_root" && pwd)"
fi

abs_binary=""
[ -n "$exe" ] && abs_binary="$exe" || abs_binary="$dll"

if [ "$global" = true ]; then
    launch_path="$abs_binary"
else
    rel="$(python3 -c "import os,sys; print(os.path.relpath(sys.argv[1], sys.argv[2]))" "$abs_binary" "$project_root")"
    case "$rel" in ..*) launch_path="$abs_binary" ;; *) launch_path="$rel" ;; esac
fi
schema_path="powerfx.schema.json"

if [ "$framework" = true ]; then
    launch_cmd_json='["dotnet", "exec", "'"$launch_path"'"]'
else
    launch_cmd_json='["'"$launch_path"'"]'
fi

echo
echo "Assistants to install into:"
echo "  1) Claude Code"
echo "  2) OpenCode"
echo "  3) VS Code (GitHub Copilot)"
echo "  4) Codex (global config only)"
echo "  5) All of the above"
sel="$(ask "Choose (comma-separated, e.g. 1,2) or 5 for all" "5")"
[ -z "$sel" ] && sel="5"
choices=()
for c in $(echo "$sel" | tr ',' ' '); do choices+=("$c"); done
for c in "${choices[@]}"; do [ "$c" = "5" ] && choices=("1" "2" "3" "4") && break; done

merge_json() { # file wrapper server value_json
    python3 - "$1" "$2" "$3" "$4" <<'PY'
import json, os, sys
path, wrapper, server, value = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4]
data = {}
if os.path.exists(path):
    try:
        with open(path) as f: data = json.load(f)
    except Exception: data = {}
data.setdefault(wrapper, {})
data[wrapper][server] = json.loads(value)
if wrapper == "mcp" and "$schema" not in data:
    data["$schema"] = "https://opencode.ai/config.json"
os.makedirs(os.path.dirname(path) or ".", exist_ok=True)
with open(path, "w") as f:
    json.dump(data, f, indent=2)
    f.write("\n")
PY
    echo "  updated: $1" >&2
}

install_claude() {
    if [ "$global" = true ]; then path="$HOME/.claude.json"; else path="$project_root/.mcp.json"; fi
    if [ "$framework" = true ]; then
        entry=$(python3 -c "import json,sys; print(json.dumps({'command':'dotnet','args':['exec','$launch_path'],'env':{'POWERFX_SCHEMA_PATH':'$schema_path'}}))")
    else
        entry=$(python3 -c "import json,sys; print(json.dumps({'command':'$launch_path','env':{'POWERFX_SCHEMA_PATH':'$schema_path'}}))")
    fi
    merge_json "$path" "mcpServers" "powerfx-validator" "$entry"
}

install_opencode() {
    if [ "$global" = true ]; then
        path="${XDG_CONFIG_HOME:-$HOME/.config}/opencode/opencode.json"
    else
        path="$project_root/opencode.json"
    fi
    entry=$(python3 -c "import json; print(json.dumps({'type':'local','command':$launch_cmd_json,'environment':{'POWERFX_SCHEMA_PATH':'$schema_path'},'enabled':True}))")
    merge_json "$path" "mcp" "powerfx-validator" "$entry"
}

install_vscode() {
    if [ "$global" = true ]; then
        path="$HOME/Library/Application Support/Code/User/settings.json"
        # merge under mcp.servers
        python3 - "$path" "$launch_path" "$schema_path" "$framework" <<'PY'
import json, os, sys
path, launch, schema, fw = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4] == "true"
data = {}
if os.path.exists(path):
    try:
        with open(path) as f: data = json.load(f)
    except Exception: data = {}
data.setdefault("mcp", {}).setdefault("servers", {})
if fw:
    entry = {"type":"stdio","command":"dotnet","args":["exec",launch],"env":{"POWERFX_SCHEMA_PATH":schema}}
else:
    entry = {"type":"stdio","command":launch,"env":{"POWERFX_SCHEMA_PATH":schema}}
data["mcp"]["servers"]["powerfx-validator"] = entry
os.makedirs(os.path.dirname(path) or ".", exist_ok=True)
with open(path,"w") as f:
    json.dump(data, f, indent=2); f.write("\n")
PY
        echo "  updated: $path" >&2
    else
        path="$project_root/.vscode/mcp.json"
        mkdir -p "$project_root/.vscode"
        if [ "$framework" = true ]; then
            entry=$(python3 -c "import json; print(json.dumps({'type':'stdio','command':'dotnet','args':['exec','$launch_path'],'env':{'POWERFX_SCHEMA_PATH':'$schema_path'}}))")
        else
            entry=$(python3 -c "import json; print(json.dumps({'type':'stdio','command':'$launch_path','env':{'POWERFX_SCHEMA_PATH':'$schema_path'}}))")
        fi
        merge_json "$path" "servers" "powerfx-validator" "$entry"
    fi
}

install_codex() {
    if [ "$global" = false ]; then
        echo "  Codex has no project-local config; skipping (global only)." >&2
        return
    fi
    codex_dir="$HOME/.codex"
    mkdir -p "$codex_dir"
    path="$codex_dir/config.toml"
    marker="[mcp_servers.powerfx-validator]"
    if [ -f "$path" ] && grep -qF "$marker" "$path"; then
        echo "  powerfx-validator already present in $path (not modified)" >&2
        return
    fi
    if [ "$framework" = true ]; then
        args_json='["exec", "'"$launch_path"'"]'
        cmd="dotnet"
    else
        args_json='["'"$launch_path"'"]'
        cmd="$launch_path"
    fi
    {
        echo ""
        echo "[mcp_servers.powerfx-validator]"
        echo "command = \"$cmd\""
        echo "args = $args_json"
        echo ""
        echo "[mcp_servers.powerfx-validator.env]"
        echo "POWERFX_SCHEMA_PATH = \"$schema_path\""
    } >> "$path"
    echo "  updated: $path" >&2
}

echo
for c in "${choices[@]}"; do
    case "$c" in
        1) echo "Claude Code:"; install_claude ;;
        2) echo "OpenCode:"; install_opencode ;;
        3) echo "VS Code:"; install_vscode ;;
        4) echo "Codex:"; install_codex ;;
    esac
done

echo
echo "Done. Restart your assistant to pick up the new server." >&2
echo "Server : $abs_binary" >&2
echo "Schema : $schema_path (relative to the project working directory)" >&2
