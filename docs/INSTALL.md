# powerfx-validator — install into your coding assistant

This `dist/` folder contains everything needed to run the Power Fx validation MCP server:

| File | Purpose |
|---|---|
| `powerfx-validator.exe` (or `powerfx-validator` on Linux/macOS) | The MCP server as **one self-contained executable** (~85 MB): runtime + dependencies bundled. Launch directly — no `dotnet exec`, no .NET installation. (If this bundle was built framework-dependent instead, the server is `powerfx-validator.dll` plus runtime files, launched with `dotnet exec <path>/powerfx-validator.dll`.) |
| `powerfx.schema.json` | Example project schema: declares the variables/records/tables formulas may reference. |
| `README.md` | Full documentation: schema format, tool parameters, validation behaviour, limitations. |
| `claude-code.mcp.json` | Example for Claude Code (same shape works for Cursor's `.cursor/mcp.json`). |
| `opencode.json` | Example for OpenCode. |
| `vscode-mcp.json` | Example for VS Code (GitHub Copilot MCP). |
| `install-windows.ps1` / `install-linux.sh` / `install-macos.sh` | Interactive installers: register the `powerfx-validator` server in Claude Code / OpenCode / VS Code / Codex at project or global scope. |

## Install helpers (recommended)

This bundle also ships interactive installers that register the `powerfx-validator` server for you
(no command-line arguments needed):

- `install-windows.ps1` (Windows, PowerShell 7+)
- `install-linux.sh` (Linux)
- `install-macos.sh` (macOS)

Run the one matching your OS and follow the menu: pick project vs. global scope and the
assistants to install into (Claude Code, OpenCode, VS Code, Codex). The installer merges
the `powerfx-validator` entry into the existing config file without overwriting other servers.

The bundle can also be installed manually using the steps below.

1. **Requirement**: none for a single-file/self-contained bundle — the .NET runtime is bundled. A framework-dependent bundle needs the .NET 10 runtime installed (`dotnet --list-runtimes`).
2. **Deploy**: copy this `dist/` folder into your project (or leave it where it was built). The server is launched as a subprocess by the assistant; it may live anywhere.
3. **Project schema** (recommended): copy/edit `powerfx.schema.json` into your project (e.g. the project root) and point `POWERFX_SCHEMA_PATH` at it. The path must resolve **inside the working directory of the assistant's project** — the relative paths in the examples assume the schema file sits at the project root. Without a schema the server still validates standalone expressions and inline `schemaJson`.
4. **Register the server** with your assistant (project-local, no global install):

### Claude Code — `.mcp.json` (project root)
Copy `claude-code.mcp.json` to `.mcp.json`. If a `.mcp.json` already exists, merge the `powerfx-validator` entry instead of replacing the file.

### OpenCode — `opencode.json` (project root)
Copy `opencode.json` (merge the `mcp` entry if the file already exists).

### Cursor — `.cursor/mcp.json` (project root)
Same JSON shape as Claude Code: put the `powerfx-validator` entry from `claude-code.mcp.json` under `"mcpServers"` in `.cursor/mcp.json`.

### VS Code (GitHub Copilot) — `.vscode/mcp.json`
Copy `vscode-mcp.json` into `.vscode/mcp.json` (merge the `servers` entry if present).

### Codex
Codex has no project-local MCP configuration yet. Append the block from `codex-config.example.toml` to `~/.codex/config.toml` (absolute paths required).

### Any other MCP client
Any client that supports stdio servers works with the equivalent of:

```text
command: dotnet
args:    [exec, <path>/powerfx-validator.dll]
env:     POWERFX_SCHEMA_PATH=<path inside the project>/powerfx.schema.json
```

## Paths in the examples

The generated example files use paths **relative to the assistant's project root** (`dist/powerfx-validator.exe` / `dist/powerfx-validator.dll`, `powerfx.schema.json`). Adjust them if you placed the folder or schema elsewhere; absolute paths are also accepted for the server binary. For the schema, absolute paths must still be inside the project scope.

## Verify

Restart the assistant, then ask it to validate a formula, e.g.:

```text
powerfx_validate { "formula": "If(1 > 0, \"yes\", \"no\")" }
```

Expected result: `{"valid": true, "returnType": "Text", "diagnostics": []}`.

With the example schema loaded this also works without any inline metadata:

```text
powerfx_validate { "formula": "Filter(Opportunities, Amount > Threshold)" }
```
