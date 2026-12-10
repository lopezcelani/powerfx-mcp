# powerfx-validator

[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet)](https://dotnet.microsoft.com/download)
[![MCP](https://img.shields.io/badge/Protocol-MCP-7c3aed)](https://modelcontextprotocol.io)
[![Power Fx SDK](https://img.shields.io/badge/PowerFx.Interpreter-1.8.1-0f766e)](https://www.nuget.org/packages/Microsoft.PowerFx.Interpreter)
[![Tests](https://img.shields.io/badge/tests-158%20passing-brightgreen)](#tests)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

A local, **read-only** MCP server that validates Microsoft Power Fx expressions with the official engine: **parse + type check, never executed**. One tool, `powerfx_validate`, tells you whether a formula is syntactically and type-correct against the symbols it may use, what type it returns, and — in behavior mode — whether `Set` / `Collect` / `Patch` formulas bind correctly. No data is touched, no network is used, and nothing runs.

> **Contents:** [Why](#why) · [Architecture](#architecture) · [Quick start](#quick-start) · [The tool](#the-tool) · [Install into an assistant](#install-into-an-assistant) · [Safety model](#safety-model) · [Repository layout](#repository-layout) · [Tests](#tests) · [Documentation](#documentation) · [License](#license)

## Why

Without this server, checking a Power Fx formula means pasting it into Power Apps Studio and reading the red underline. `powerfx-validator` gives a coding agent the same answer programmatically:

| Without the validator | With `powerfx-validator` |
|---|---|
| Paste formula into Studio, read squiggles by eye | Agent calls one tool and gets machine-readable diagnostics |
| No type inference for the target property | `returnType` plus optional `expectedType` enforcement |
| Behavior formulas can only be eyeballed | `validationMode: "behavior"` bind-checks `Set` / `Collect` / `Patch` |
| Locale mistakes (`;` vs `,`) found at runtime | Locale-aware parsing with canonical invariant output |

## Architecture

```mermaid
flowchart LR
    subgraph Client["Coding assistant (Claude Code / OpenCode)"]
        A["Agent writes a formula"]
    end
    subgraph Server["powerfx-validator (stdio MCP)"]
        T["powerfx_validate tool"]
        S["Schema builder<br/>(records, tables, option sets)"]
        V["Validation service<br/>fresh engine per request"]
        E["Official Power Fx engine<br/>parse + bind only"]
        T --> S --> V --> E
    end
    A -->|"formula + schemaJson<br/>locale · expectedType"| T
    E -->|"valid · status · returnType<br/>diagnostics"| A
    P[("powerfx.schema.json<br/>project schema (optional)")] -.-> S
```

Key properties:

- **One tool, stdio transport.** Stdout is reserved for MCP/JSON-RPC; every log line goes to stderr.
- **Fresh engine + symbol table per request.** No shared mutable state, no mode leakage between calls.
- **Capability self-description.** The MCP `initialize` response advertises the running SDK version and supported schema types, so documentation cannot silently drift from the binary.

Full internals, validation pipeline, and schema-merge diagrams live in [`docs/README.md`](docs/README.md).

## Quick start

```bash
dotnet build -c Release
dotnet test -c Release
```

Self-contained release bundle (single executable, no runtime needed):

```powershell
pwsh -NoProfile -File .\scripts\build-release-windows.ps1   # Windows, interactive
./scripts/build-release-linux.sh                             # Linux, interactive
./scripts/build-release-macos.sh                             # macOS, interactive
```

The bundle lands in `dist/` with the server, an example `powerfx.schema.json`, per-assistant config examples, and interactive install helpers. Prerequisites: .NET 10 SDK to build; the .NET 10 runtime to run a framework-dependent build.

## The tool

`powerfx_validate` — the only tool.

| Parameter | Default | Meaning |
|---|---|---|
| `formula` | required | The Power Fx expression (8,000 characters by default) |
| `schemaJson` | none | `{"symbols":{...}}` declaring the names the formula may reference |
| `locale` | `en-US` | BCP-47 locale (`es-ES` uses `;` / `,` separators) |
| `expectedType` | none | Enforce the result type: a type name or a JSON type definition |
| `maxDiagnostics` | 10 | Hard cap 20 |
| `includeInvariant` | `false` | Also return the locale-invariant canonical form |
| `validationMode` | `expression` | `behavior` bind-checks `Set` / `Collect` / `Patch` and chained statements |

Example response:

```json
{"valid":true,"status":"valid","validationScope":"expression","returnType":"Boolean","diagnostics":[]}
```

Read `status`, not just `valid`:

| Status | Meaning |
|---|---|
| `valid` | Checked and accepted |
| `invalid` | Proven wrong (syntax, type, or request problems such as an unresolvable locale) |
| `unsupported` | Every error is an unresolved reference — declare the missing symbols and re-validate |
| `schema-error` | The schema JSON was invalid; the formula was **not** checked |
| `internal-error` | Server-side failure; retry |

A project can carry a standing schema in `powerfx.schema.json` (`POWERFX_SCHEMA_PATH`, must resolve inside the project working directory). Inline symbols replace same-named project symbols as a whole — never a partial field merge. Stub host objects (`ThisItem`, `App`, screen names) before judging the rest of a formula.

## Install into an assistant

Use the interactive helper for your OS — `scripts/install-windows.ps1`, `scripts/install-linux.sh`, or `scripts/install-macos.sh` (also shipped inside the release bundle). It registers the server in Claude Code, OpenCode, VS Code, or Codex at project or global scope, merging into existing config without overwriting other servers.

Or register it manually. Claude Code (`.mcp.json`):

```json
{
  "mcpServers": {
    "powerfx-validator": {
      "command": "C:/path/to/powerfx-validator.exe",
      "args": [],
      "env": { "POWERFX_SCHEMA_PATH": "powerfx.schema.json" }
    }
  }
}
```

OpenCode (Code Mode: call it as `tools["powerfx-validator"].powerfx_validate({ ... })`):

```json
{
  "mcp": {
    "servers": {
      "powerfx-validator": {
        "type": "local",
        "command": ["C:/path/to/powerfx-validator.exe"],
        "cwd": ".",
        "protocol": "legacy",
        "environment": { "POWERFX_SCHEMA_PATH": "powerfx.schema.json" }
      }
    }
  }
}
```

For Cursor, VS Code, and Codex snippets — plus framework-dependent launches and troubleshooting — see [`docs/INSTALL.md`](docs/INSTALL.md).

## Safety model

- **No evaluation.** There is no `Eval`/`EvalAsync` anywhere; behavior mode registers function metadata for binding only, and no symbol values are ever constructed.
- **No side effects.** No file writes, no network, no connectors, no HTTP listener. The schema file is read-only and project-scoped.
- **Bounded work.** Formula length, schema size, symbol/field counts, nesting depth, and diagnostics are capped; pathological input cannot crash the server.
- **Sanitized failures.** Internal errors return a generic status; details stay in local stderr logs.

## Repository layout

```text
powerfx-mcp/
├── src/PowerFxValidator.Mcp/           server (single .NET 10 console app)
│   ├── Configuration/  Models/  Services/  Tools/
│   └── Program.cs
├── tests/PowerFxValidator.Mcp.Tests/   xUnit suite, incl. real stdio integration tests
├── docs/                               full manual, install guide, diagrams
├── scripts/                            release builders + interactive installers (per OS)
├── examples/                           example schema + Codex config snippet
├── PowerFxValidator.Mcp.slnx
└── Directory.Packages.props            centrally pinned package versions
```

## Tests

```bash
dotnet test -c Release
```

158 xUnit tests against the real Power Fx engine (nothing is mocked): expression and behavior modes, schema types (records, tables, option sets), structural expected types, locales, resource limits, status classification, no-evaluation proofs (`1/0` validates cleanly), and end-to-end stdio integration against the compiled server. CI runs the suite on Linux, Windows, and macOS.

> Note: integration tests spawn the compiled server binary and prefer the **Debug** build — build Debug once (`dotnet build -c Debug`) before a Release-only test run on a fresh clone.

## Documentation

- [`docs/README.md`](docs/README.md) — architecture, build/release, per-assistant installation, tool contract, schema specification, locales, limitations, troubleshooting, pinned versions.
- [`docs/INSTALL.md`](docs/INSTALL.md) — release bundle contents and registration steps.

## License

MIT. See [LICENSE](LICENSE).

---

<footer>
  <p><strong>Ricardo Lopez Celani</strong><br />
  <a href="mailto:rlopez@consuldata.com.ar">rlopez@consuldata.com.ar</a></p>
</footer>
