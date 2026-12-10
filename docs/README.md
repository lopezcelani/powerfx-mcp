# powerfx-validator

A lightweight, **project-local MCP server** that validates **Microsoft Power Fx** expressions with the official Microsoft Power Fx SDK — including **tables, records, nested fields and schema-aware validation** — so AI coding assistants (OpenCode, Claude Code, Codex, …) can check generated formulas against the real language engine instead of relying on model knowledge.

The server is read-only: expressions are **parsed and type-checked, never executed**.

---

## 1. Purpose and architecture

```
AI assistant ──MCP stdio──► PowerFxValidator.Mcp (console app, .NET 10)
                              ├─ Tools/PowerFxValidationTool.cs      exactly one MCP tool: powerfx_validate
                              ├─ Services/PowerFxValidationService.cs parse + bind via official Engine APIs
                              ├─ Services/PowerFxSchemaBuilder.cs    JSON schema → RecordType/TableType (recursive)
                              ├─ Services/PowerFxSchemaProvider.cs   project-local powerfx.schema.json (read-only, cached)
                              └─ Models/…                            request/result records (compact JSON)
```

```mermaid
flowchart LR
    A["AI assistant (MCP client)"] <-->|"stdio / JSON-RPC"| S["PowerFxValidator.Mcp (.NET 10 console)"]
    S --> T["PowerFxValidationTool<br/>powerfx_validate"]
    T --> V["PowerFxValidationService"]
    V --> P["PowerFxSchemaProvider<br/>(cached project schema)"]
    V --> B["PowerFxSchemaBuilder<br/>(JSON to RecordType/TableType)"]
    V --> E["Microsoft.PowerFx<br/>RecalcEngine"]
    E --> R["ValidationResult"]
    R -->|"text JSON"| A
    S -. "logs" .-> L["stderr"]
```

The same diagrams are available as standalone `.mmd` files in `docs/diagrams/`.

- Single .NET 10 console application, MCP over **stdio** via the official
  [`ModelContextProtocol`](https://github.com/modelcontextprotocol/csharp-sdk) C# SDK.
- Validation via the official [`Microsoft.PowerFx.Interpreter`](https://github.com/microsoft/Power-Fx) engine
  (`RecalcEngine.CheckResult` pipeline: `SetText` → `SetBindingInfo` → `SetExpectedReturnValue` → `ApplyErrors`).
- No ASP.NET/HTTP, no Docker, no Node/Python, no database, no Power Platform authentication, no cloud services,
  no global MCP registration.

**Security model**

- The validation path contains **no evaluation**: `Eval`/`EvalAsync` are never called, and the engine runs with
  `Features.PowerFxV1`. In the default `expression` mode, `ParserOptions.AllowsSideEffects = false` disables
  behavior functions (`Set`, `Collect`, `Patch`, …) at parse time. In the optional `behavior` mode (§5),
  behavior functions are registered **for binding only**: expressions are parsed and type-checked, but no
  symbol values are ever created, so nothing can be executed or mutated — the check pipeline stops at
  `ApplyErrors()` (parse + bind), and tests prove it (e.g. `Set(X, 1/0)` validates cleanly; an evaluating
  validator would raise a division-by-zero error).
- Each request builds a fresh engine + symbol table; only immutable, pre-built types are shared between requests.
- `stdout` is reserved for the MCP protocol; all logs go to **stderr**.
- The project schema path (`POWERFX_SCHEMA_PATH`) must resolve **inside the current working directory**
  (the assistant's project scope). The schema file is only read, never written. The tool never accepts arbitrary
  file paths, and no environment variables or secrets are ever echoed back through tool results.
- Static validation proves syntax/type correctness only. It does **not** make an arbitrary formula safe to
  execute somewhere else.

### Repository layout

```
src\PowerFxValidator.Mcp\              the MCP server (single .NET 10 console app)
tests\PowerFxValidator.Mcp.Tests\      158 xUnit tests, incl. real stdio MCP integration tests
docs\                         documentation (full manual and install guide)
scripts\build-release-windows.ps1     builds the release bundle into dist\ (Windows, interactive)
scripts\build-release-linux.sh        same for Linux (interactive)
scripts\build-release-macos.sh        same for macOS (interactive)
scripts\install-windows.ps1      interactive installer (Windows, copied into dist\)
scripts\install-linux.sh         interactive installer (Linux, copied into dist\)
scripts\install-macos.sh         interactive installer (macOS, copied into dist\)
dist\                         generated release bundle (server + schema example + config examples + docs + install helpers)
examples\powerfx.schema.json   example project schema (also copied into dist\)
(no assistant config files at root — install via scripts/install-*.ps1|.sh; examples ship in dist\)
```

---

## 2. Prerequisites

- To **build**: the [.NET 10 SDK](https://dotnet.microsoft.com/download) (built and tested with 10.0.404).
- To **run**: the [.NET 10 runtime](https://dotnet.microsoft.com/download) (`dotnet --list-runtimes`) — not
  needed if you build the self-contained variant (§3).
- A coding assistant with MCP support (OpenCode, Claude Code, Codex, Cursor, VS Code/GitHub Copilot, …).

## 3. Build and release bundle (`dist/`)

```mermaid
flowchart LR
    Src["Source + tests"] --> Build["dotnet build / test"]
    Build --> Script["build-release-* script<br/>(interactive menu)"]
    Script --> Publish["dotnet publish<br/>self-contained single-file"]
    Publish --> Dist["dist/ bundle"]
    Dist --> Files["exe + schema + configs<br/>+ docs + installers"]
    Files --> Config["assistant config<br/>POWERFX_SCHEMA_PATH"]
```

**Recommended** — build the ready-to-deploy release bundle into `dist\`:

```powershell
# Windows (PowerShell or pwsh) - run and follow the interactive menu
.\scripts\build-release-windows.ps1
```

```bash
# Linux - run and follow the interactive menu
./scripts/build-release-linux.sh

# macOS - run and follow the interactive menu
./scripts/build-release-macos.sh
```

The bundle also ships interactive installers (`install-windows.ps1`, `install-linux.sh`,
`install-macos.sh`) that register the `powerfx-validator` server for you — no command-line arguments.
Run the one matching your OS and follow the menu (project vs. global scope, which assistants).
They merge the `powerfx-validator` entry into the existing config file without overwriting other servers.

The script publishes the server and assembles a complete, portable bundle. With the recommended
`-SingleFile` mode the layout is:

```
dist\
  powerfx-validator.exe                     the whole server (runtime + dependencies in one file);
                                      launch directly — no dotnet exec, no .NET installation.
                                      (Linux/macOS: powerfx-validator, extensionless)
  powerfx.schema.json                 example project schema (for POWERFX_SCHEMA_PATH)
  README.md                           full documentation
  INSTALL.md                          quick install guide for each coding assistant
  claude-code.mcp.json                example .mcp.json (Claude Code / Cursor shape)
  opencode.json                       example OpenCode project config
  vscode-mcp.json                     example VS Code (GitHub Copilot) MCP config
  codex-config.example.toml           example Codex global config block
```

Without `-SingleFile`, the first entry becomes `powerfx-validator.dll` plus the .NET runtime files, launched with
`dotnet exec <path>/dist/powerfx-validator.dll` (framework-dependent) or the native binary plus runtime files
(self-contained).

With `-SingleFile` / `--single-file`, the build is self-contained and bundles the runtime and all dependencies
into a single executable, so `dist\` contains only `powerfx-validator.exe` (or `powerfx-validator` on Linux/macOS, ~85 MB)
plus the companion files above — launch it directly, no `dotnet exec`, no .NET installation. No IL trimming is
applied (the MCP SDK and PowerFx are reflection-heavy). Note: on Linux the single-file executable still needs
`libicu` installed, because the server keeps full locale support (`InvariantGlobalization=false`).

The single file is specific to a runtime identifier (OS + architecture). Build one per target platform —
cross-compiling from any host OS works, no Mac or Linux machine required. Run the interactive script for your
host OS and pick the target runtime from the menu:

```powershell
.\scripts\build-release-windows.ps1   # Windows host; pick any target RID from the menu
```
```bash
./scripts/build-release-linux.sh      # Linux host; pick any target RID from the menu
./scripts/build-release-macos.sh     # macOS host; pick any target RID from the menu
```

Target runtimes offered by the menu: `win-x64`, `win-arm64`, `osx-arm64`, `osx-x64`, `linux-x64`,
`linux-arm64`, `linux-musl-x64` (Alpine), plus the native default for the host OS. The generated binary's
name follows the target RID (`powerfx-validator.exe` for `win-*`, extensionless otherwise), so the sanity checks and
config examples stay correct when cross-compiling.

The generated config examples use paths relative to the assistant's project root (`dist/powerfx-validator.exe`,
`powerfx.schema.json`) and work on Windows, Linux and macOS unchanged.

A plain build (without the bundle, as the test suite uses) is still possible:

```powershell
dotnet build -c Release    # -> src\PowerFxValidator.Mcp\bin\Release\net10.0\powerfx-validator.dll
```

A framework-dependent bundle must be launched with `dotnet exec` (never `dotnet build` at MCP startup, and no
automatic package restore happens per session — build once after checkout). Single-file and self-contained
builds are launched directly.

## 4. Installation in coding assistants (project-local, no global registration)

The general shape is the same for every stdio MCP client (single-file build):

```text
command: <path>/dist/powerfx-validator.exe      (Windows; Linux/macOS: powerfx-validator, no extension)
env:     POWERFX_SCHEMA_PATH=<path inside the project>/powerfx.schema.json
```

For a framework-dependent bundle, use `command: dotnet` / `args: [exec, <path>/dist/powerfx-validator.dll]` instead.

The examples below assume the assistant is started in the project root that contains the `dist\` folder, so the
relative paths and the schema's working-directory scope apply. If you copy the `dist\` folder or the schema
somewhere else, adjust the paths; absolute paths are accepted for the server binary, and for the schema they
must still resolve inside the assistant's project directory.

### OpenCode — `opencode.json` (project root)

```json
{
  "$schema": "https://opencode.ai/config.json",
  "mcp": {
    "powerfx-validator": {
      "type": "local",
      "command": ["dist/powerfx-validator.exe"],
      "environment": { "POWERFX_SCHEMA_PATH": "powerfx.schema.json" },
      "enabled": true
    }
  }
}
```

(An example is shipped in `dist/opencode.json` by the build scripts; merge the `mcp.powerfx-validator` entry into your own
file rather than replacing it. Framework-dependent build: `"command": ["dotnet", "exec", "dist/powerfx-validator.dll"]`.)

### Claude Code — `.mcp.json` (project root)

```json
{
  "mcpServers": {
    "powerfx-validator": {
      "command": "dist/powerfx-validator.exe",
      "env": { "POWERFX_SCHEMA_PATH": "powerfx.schema.json" }
    }
  }
}
```

(An example is shipped in `dist/claude-code.mcp.json` by the build scripts; merge the `powerfx-validator` entry into an
existing file rather than replacing it. Framework-dependent build: `"command": "dotnet"`, `"args": ["exec", "dist/powerfx-validator.dll"]`.)

### Cursor — `.cursor/mcp.json` (project root)

Same JSON shape as Claude Code; place the `powerfx-validator` entry under `"mcpServers"`.

### VS Code (GitHub Copilot) — `.vscode/mcp.json`

```json
{
  "servers": {
    "powerfx-validator": {
      "type": "stdio",
      "command": "dist/powerfx-validator.exe",
      "env": { "POWERFX_SCHEMA_PATH": "powerfx.schema.json" }
    }
  }
}
```

(Framework-dependent build: `"command": "dotnet"`, `"args": ["exec", "dist/powerfx-validator.dll"]`.)

### Codex — global `~/.codex/config.toml`

Codex currently has no project-local MCP configuration file; servers are declared globally. Append the block
from `codex.config.example.toml` (absolute paths required).

### Self-contained and single-file builds

If the bundle was built with `-SelfContained` / `--self-contained` (or `-SingleFile` / `--single-file`), the
launch line is the native binary instead of `dotnet exec`:

```text
command: <path>/dist/powerfx-validator.exe      (Windows)
command: <path>/dist/powerfx-validator          (Linux/macOS)
```

### Windows PowerShell quick check (any assistant)

```powershell
.\scripts\build-release-windows.ps1
# tool discovery smoke test without an assistant (Ctrl+C to exit):
$init = '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"smoke","version":"1.0"}}}'
$init | & dist\powerfx-validator.exe
```

On Linux/macOS the same commands work with forward slashes (run the corresponding script and pick from the
menu; `& dist/powerfx-validator`); no other platform-specific differences apply. For a framework-dependent bundle,
use `& dotnet exec dist\powerfx-validator.dll` instead.

> Note: `scripts/build-release-linux.sh` and `scripts/build-release-macos.sh` implement the identical flow for
> Linux/macOS. They were not executed in the environment this documentation was written in (no bash available
> there); `scripts/build-release-windows.ps1` was executed and its `dist\` output verified end-to-end.

### Environment variables

| Variable | Purpose |
|---|---|
| `POWERFX_SCHEMA_PATH` | Optional path (relative or absolute) of the project's `powerfx.schema.json`. Relative paths resolve against the working directory; absolute paths must be inside it. |
| `POWERFX_DEFAULT_LOCALE` | Optional default formula locale (BCP-47), e.g. `es-ES`. |
| `POWERFX_MAX_FORMULA_LENGTH` | Optional override for the formula length cap (positive integer). |
| `POWERFX_MAX_SCHEMA_JSON_SIZE` | Optional override for the schema JSON size cap in bytes (positive integer). |
| `POWERFX_MAX_SYMBOLS` | Optional override for the top-level symbol cap (positive integer). |
| `POWERFX_MAX_FIELDS_PER_SCHEMA` | Optional override for the total field cap (positive integer). |
| `POWERFX_MAX_SCHEMA_DEPTH` | Optional override for the nesting depth cap (positive integer). |
| `POWERFX_MAX_OPTIONS_PER_OPTION_SET` | Optional override for the options-per-option-set cap (positive integer). |
| `POWERFX_DEFAULT_MAX_DIAGNOSTICS` | Optional override for the default diagnostics count (positive integer). |
| `POWERFX_CAP_MAX_DIAGNOSTICS` | Optional override for the diagnostics hard cap (positive integer). |

If the variable is unset, the server still validates standalone expressions and inline `schemaJson`.
If the file is missing, malformed, out of scope or too large, the server **logs the problem to stderr and starts
without a base schema** — it never crashes the MCP session.

---

## 5. The `powerfx_validate` tool

Exactly one tool is exposed — no separate parsing/type-check/schema-discovery tools.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `formula` | string | yes | Power Fx expression to validate (never executed). |
| `schemaJson` | string | no | Inline symbol schema (see §6). Whole-symbol overrides of project schema symbols. |
| `locale` | string | no | Formula locale (BCP-47), default `en-US`. |
| `expectedType` | string | no | Expected result type — a type name (see §6 scalar list), `Record`, `Table` (kind only), or a **JSON type definition** (e.g. `{"type":"Table","fields":{"a":"Number"}}`) for full structural comparison. |
| `maxDiagnostics` | integer | no | Max diagnostics returned (default 10, hard cap 20). |
| `includeInvariant` | boolean | no | When true, also return the locale-invariant (canonical) form of the formula. |
| `validationMode` | string | no | `expression` (default) or `behavior` — see §5.1. |

### Response

```json
{ "valid": true, "status": "valid", "validationScope": "expression", "returnType": "Boolean", "diagnostics": [] }
```

```json
{
  "valid": false,
  "status": "unsupported",
  "validationScope": "expression",
  "diagnostics": [
    { "severity": "Error", "code": "ErrInvalidName", "message": "Name isn't valid. 'Nope' isn't recognized.", "start": 31, "end": 36 }
  ]
}
```

- `valid`: **unchanged semantics** — `true` only when the selected validator checked the formula and found no
  errors. Never `true` when the formula could not be verified.
- `status`: why `valid` has its value:

  | `status` | Meaning |
  |---|---|
  | `valid` | Checked and accepted by the selected validator. |
  | `invalid` | Checked and rejected: syntax, type, arity or request-input error (codes like `ErrOperandExpected`, `ErrBadType_*`, `invalid-locale`, `empty-formula`, `invalid-validation-mode`, …). |
  | `unsupported` | Checked, but **every** error is an unresolved reference (`ErrUnknownFunction`, `ErrUnimplementedFunction`, `ErrInvalidName`). The validator cannot prove the formula wrong — it may reference host-specific symbols/functions (e.g. `Navigate`) or contain a naming error. **Not proof of a Power Apps error.** |
  | `schema-error` | The supplied `schemaJson` was invalid; the formula was **not** checked. |
  | `internal-error` | Unexpected server failure; the formula was **not** checked (details on stderr). |

  Classification is evidence-based: as soon as one *proven* violation (type/arity/syntax) exists alongside
  unresolved names, the status is `invalid`. The SDK's own distinction between "unknown function"
  (`ErrUnknownFunction`), "recognized but not supported function" (`ErrUnimplementedFunction`, typically
  host-specific) and "unknown identifier" (`ErrInvalidName`) is preserved in the diagnostic codes.
- `validationScope`: the mode that produced the result — `expression` or `behavior`.
- `severity`: `Error` (formula failed parse/binding), `Warning` (non-blocking SDK diagnostic or result-truncation
  notice), `Schema` (schema/inputs invalid — the formula was not checked), `Internal` (unexpected server
  failure — the formula was not checked).
- `code`: the Power Fx SDK's own `MessageKey` where available (e.g. `ErrInvalidName`, `ErrOperandExpected`,
  `ErrUnimplementedFunction`), or a server-side code for schema/limits (`unsupported-type`, `duplicate-symbol`,
  `depth-exceeded`, `limit-exceeded`, `invalid-json`, `invalid-locale`, `empty-formula`,
  `invalid-expected-type`, `invalid-validation-mode`, …). Nothing is invented: messages, codes, severities and
  positions come from the SDK; server-generated codes are lowercase-hyphen and always carry a non-`Error`
  severity, so the two namespaces are never confused.
- `start`/`end`: character offsets into the formula (`start` inclusive, `end` exclusive, UTF-16 code units),
  only where the SDK provides a span (e.g. expected-type mismatches are spanless).
- `returnType`: inferred result type on success; also reported when an `expectedType` mismatch is the reason
  for failure (the actual type helps fix the expectation); **absent/`null`** for other failures (the MCP SDK
  omits null fields).
- Successful responses are minimal — no AST, no expanded formula, no schema echo.
- An invalid formula is a normal validation result, **not** a transport failure (`IsError` stays false).

### 5.1 Validation modes (`validationMode`)

| | `expression` (default) | `behavior` |
|---|---|---|
| Side effects | Disabled (`AllowsSideEffects = false`) | Parsed for **static checking only** |
| `Set` / `Collect` / `Patch` / `ClearCollect` / … | Rejected (`ErrUnimplementedFunction`) | Registered for binding; argument types, targets and columns are checked |
| Chained statements (`a; b`) | Rejected | Accepted (locale-aware separator: `;`, or `;;` in comma-decimal locales) |
| Mutable schema symbols | No (symbols are immutable) | Yes — schema symbols model writable app state |
| Execution | Never | Never — no symbol values exist, `Eval` is never called |

Behavior mode exists to validate *syntax and types* of behavior expressions without executing them. It does not
simulate the Power Apps runtime: functions that require host services (connectors, `SubmitForm`, `Navigate`
screen logic, delegation) are still reported as unsupported, not silently accepted. The default `expression`
mode is byte-for-byte the pre-existing behavior, so current clients are unaffected.

A request with an unknown `validationMode` is rejected with the `invalid-validation-mode` input diagnostic.

```json
{ "formula": "Set(Threshold, 100); Collect(Items, {Name: \"a\", Qty: 2})", "validationMode": "behavior" }
```
→ `{"valid":true,"status":"valid","validationScope":"behavior","returnType":"Void","diagnostics":[]}`
(with `Items` declared as a `Table` of `{Name: Text, Qty: Number}` in `schemaJson`)

Negative (still checked, never rubber-stamped): `Set(Threshold, "abc")` → `status: "invalid"`
(`ErrBadType_ExpectedType_ProvidedType`); `Set(NoSuchVar, 1)` → `status: "unsupported"`
(`ErrInvalidName`); `Collect(Items, {Wrong: 1})` → `status: "invalid"` (`ErrColDNE_Name`).

---

## 6. Schema JSON specification

```json
{
  "symbols": {
    "<Name>": "<scalar type>"
    | { "type": "Record" | "Table", "fields": { "<Field>": <type definition> } }
    | { "type": "OptionSet", "name": "<identity>", "options": [ "<Option>", ... ] }
  }
}
```

- `fields` of a **Table** describes the schema of **each row**.
- Field values may themselves be Record/Table/OptionSet definitions to any depth (records inside records,
  tables inside records, record- or table-valued columns inside tables).
- Supported scalar types: `Text` (alias `String`), `Number`, `Decimal`, `Boolean`, `Date`, `DateTime`,
  `DateTimeNoTimeZone`, `Time`, `Guid`, `Color`, `Hyperlink`, `UntypedObject`, `Blob`, `Blank`.
  Everything else is rejected with an `unsupported-type` diagnostic listing the supported set — nothing
  is silently coerced to another type.
- **Option sets**: `{ "type": "OptionSet", "options": ["Low", "Medium", "High"] }` declares an option set
  referenceable as `Priority.High`. The optional `"name"` sets the option set's *identity* (default: the
  definition's own symbol/field name) — **option sets with the same name and options are interchangeable**,
  so a record/table field can share a top-level option set by declaring the same `name` and `options`.
  Option names follow field-name rules and are deduplicated case-insensitively.
  Known SDK semantics: formula-level comparisons (`Field = Priority.High`) verify option-set identity
  **strictly** (name *and* options — mismatches produce `ErrIncompatibleTypesForEquality`), while
  `expectedType` comparisons treat all option-set types as equal (see §10).
- Top-level symbol names that collide with Power Fx literals (`true`, `false`, `blank`) are rejected with a
  `reserved-name` diagnostic.
- Top-level symbol names must be referable in formulas. Bare identifiers (letters/digits/underscore) work
  as-is; names containing spaces or special characters must be quoted in formulas, e.g. `'My Symbol'`.
  Names are rejected when empty, longer than 100 characters, have leading/trailing whitespace, or contain
  quotes/control characters. **Field names follow the same rule** and are referenced with single quotes when
  they contain special characters: `Account.'Account Name'`.
- Limits (all configurable in `Configuration/PowerFxOptions.cs`): 256 KB schema JSON, 200 symbols, 500 fields,
  nesting depth 16, 500 options per option set, formula length 8 000.

### Expected types (`expectedType`)

Three forms, all checked by the official engine (never by hand-written rules):

1. **Scalar type name** — `Text`, `Number`, … `Blob`, `Blank`: exact-match via the SDK's
   `SetExpectedReturnValue` (no silent coercion; mismatch → `ErrExpectedRVTypeMismatch`).
2. **`Record` / `Table` keywords** — kind-only check (backward compatible; mismatch →
   `return-type-mismatch`).
3. **JSON type definition** — the same grammar as schema types
   (`{"type":"Table","fields":{...}}`, including nested records/tables and option sets): full
   **structural** comparison performed by the SDK — missing/extra fields, field-type mismatches and kind
   mismatches produce the SDK's own `ErrExpectedRV*` diagnostics, and the actual `returnType` is reported
   so the expectation can be fixed.

### Merge policy (project schema + inline `schemaJson`)

```mermaid
flowchart TD
    Start([Request]) --> Base{Project schema loaded?}
    Base -->|yes| Cached["Cached read-only base schema"]
    Base -->|no| None["No base symbols"]
    Cached --> Inline{schemaJson provided?}
    None --> Inline
    Inline -->|no| Build["Build types from base only"]
    Inline -->|yes| Valid{Inline schema valid?}
    Valid -->|no| SchemaErr["Schema diagnostics<br/>base unchanged for future requests"]
    Valid -->|yes| Merge["Replace same-named symbols<br/>(case-insensitive) as a whole<br/>add inline-only symbols"]
    Merge --> Build
    Build --> Bind["Bind formula with merged types"]
```

1. The project schema (if any) is loaded once at startup, cached, and reused read-only for every request.
2. If `schemaJson` is provided, its symbols are validated on their own (a broken inline schema returns `Schema`
   diagnostics and **does not suppress** the base symbols' availability for later requests).
3. Inline symbols **replace a base symbol with the same name (case-insensitive) as a whole** — individual nested
   fields are never partially overridden. New inline-only symbols are added.
4. The base file is never modified.

Token efficiency: once the project schema declares `Opportunities`, the agent validates
`Filter(Opportunities, Amount > Threshold)` without resending any table definition.

---

## 7. What is validated

```mermaid
sequenceDiagram
    participant C as MCP client
    participant S as PowerFxValidator.Mcp server
    participant V as ValidationService
    participant P as SchemaProvider
    participant B as SchemaBuilder
    participant E as PowerFx engine
    C->>S: tools/call powerfx_validate
    S->>V: Validate(request)
    V->>P: base schema (cached)
    V->>B: build + merge schema
    B-->>V: RecordType / TableType
    V->>E: CheckResult pipeline
    E-->>V: diagnostics + returnType
    V-->>S: ValidationResult
    S-->>C: CallToolResult (text JSON)
```

Using the engine's own binding pipeline (`CheckResult`):

1. Lexical/syntax validation (SDK parser, locale-aware).
2. Function name resolution against the engine's function table.
3. Function argument count and type validation.
4. Variable and identifier resolution (schema symbols, `With`/`Filter`/`ForAll` scopes).
5. Record field resolution — including nested records (`LookUp(O, Id = 100).Customer.Name`).
6. Table column resolution — including record- and table-valued columns.
7. Type compatibility and coercion rules (SDK semantics; `Number` and `Decimal` interoperate).
8. Nested expression validation (whole expression tree is bound).
9. Result type inference (`returnType`).
10. Optional expected result type: scalar types and JSON type definitions via the SDK's
    `SetExpectedReturnValue` (`ErrExpectedRVTypeMismatch`, `ErrExpectedRV*Field*` diagnostics);
    `Record`/`Table` keywords checked for kind only.
11. In `behavior` mode additionally: behavior-function recognition, argument count/types, mutable
    targets, record-shape arguments for `Collect`/`Patch`, and statement chaining — all at bind
    time, never executed.

Sample expressions verified against the SDK (all in the test suite):

```
Threshold > 100
CurrentUser.Active
CurrentUser.Name & " - " & CurrentUser.Country
Filter(Opportunities, Amount > 100000)
Filter(Opportunities, Amount > Threshold && Customer.Active)
LookUp(Opportunities, Id = 100).Customer.Name
Sum(Opportunities, Amount)
First(Opportunities).Customer.Name
With({ Total: 150 }, If(Total > 100, "High", "Low"))
Table({ A: 1, B: "x" }, { A: 2, B: "y" })
{ Name: "A", Inner: { X: 1 } }
Sum(ForAll(First(Opportunities).Items, ThisRecord.Quantity * UnitPrice), Value)
ForAll(Opportunities As O, O.Customer.Name)
RGBA(1, 0, 0, 1)                          (Color)
Text(Website)                              (Hyperlink → Text)
Payload.name                               (Untyped object member access)
Priority.High = Priority.Low               (option set)
Set(Threshold, 100)                        (behavior mode, root schema)
```

---

## 8. Locale behaviour

Power Fx syntax varies per locale, and the SDK parser handles it — the server performs **no separator
rewriting**:

| Locale | Argument separator | Decimal separator | Chaining separator (behavior mode) |
|---|---|---|---|
| `en-US` (default) | `,` | `.` | `;` |
| `es-ES` | `;` | `,` | `;;` (double semicolon) |

Examples (all validated in the tests): en-US `If(Threshold > 100, "High", "Low")`,
es-ES `If(Threshold > 1,5; "High"; "Low")`, en-US behavior `Set(A, 1); Set(A, 2)`,
es-ES behavior `Set(A; 1);; Set(A; 2)`. The chaining separator follows the official Power Fx grammar
(semicolon for dot-decimal locales, double semicolon for comma-decimal locales). Diagnostics are also
localized by the engine in the requested locale (e.g. Spanish messages for `es-ES`).

The SDK provides the canonical representation: `Engine.GetInvariantExpression` maps es-ES
`Filter(T, Amount > 1,5)` → invariant `Filter(T, Amount > 1.5)`. This is useful when sending formulas to
locale-agnostic consumers. The tool returns this canonical form when `includeInvariant: true` is passed,
to keep responses small by default. The invariant form is available even when validation fails, as long
as the formula could be parsed.

Note: .NET resolves loosely-formatted BCP-47 tags leniently (`not-a-locale` → culture `not`); only syntactically
invalid names (e.g. `invalid`) are rejected with an `invalid-locale` diagnostic.

---

## 9. Tests

```powershell
dotnet test            # Debug (also what the MCP integration tests spawn)
dotnet test -c Release
```

158 xUnit tests (all run against the real Power Fx engine — the engine is never mocked):

- **Basics** — valid arithmetic/comparison/conditional/text expressions; invalid syntax; unknown function;
  unknown identifier; arity errors; type mismatches; empty formula; behavior functions rejected in
  expression mode.
- **Records** — field access, unknown fields, nested records, field access on scalars, record literals,
  special-character field names (quoted access).
- **Tables** — `Filter`/`LookUp`/`Sum`/`First`/`CountRows`, row scopes (`ThisRecord`, `As` aliases), nested
  record/table columns, invalid columns, invalid comparisons, table literals, multi-predicate misuse.
- **Schemas** — valid schema, malformed JSON, unsupported types, excessive nesting, symbol/field/size limits,
  duplicate symbols/fields, invalid names, project schema loading, out-of-scope rejection, missing files,
  inline overrides and inline-only schemas, **hot reload on file change, last-good fallback for invalid
  replacements, recovery after correction**.
- **Types** — the expanded scalar set (`Color`, `Hyperlink`, `UntypedObject`, `DateTimeNoTimeZone`, `Blob`)
  declared/referenced/used as expected types and nested in records/tables; option sets (references,
  comparisons, record fields, `name` identity override, unknown/duplicate/invalid options, option limits,
  mismatched definitions producing real type errors); unsupported types still rejected.
- **Behavior mode** — valid `Set`/chained/`Collect`/`Patch`; wrong types, unknown targets, syntax errors,
  wrong columns, `Void` misuse rejected; default-mode rejection preserved; **no-evaluation proofs**
  (division by zero binds cleanly, repeated validation is identical, no mode leakage); invalid
  `validationMode`; case/whitespace insensitivity; es-ES `;`/`;;` separators.
- **Status model** — `valid`/`invalid`/`unsupported`/`schema-error` classification (unknown identifiers and
  host functions → `unsupported`, proven violations → `invalid`, mixed → `invalid`), `validationScope`,
  no `valid: true` with a failure status.
- **Expected types** — scalar/keyword regression, structural JSON (exact match, missing/extra fields,
  column type mismatch, kind mismatch, derived types), malformed JSON input, updated supported list.
- **Locales** — en-US and es-ES valid forms; separators invalid in the wrong locale; canonical invariant form.
- **Limits/behaviour** — formula length cap, diagnostics truncation and 20-cap, expected-type enforcement,
  concurrent requests are independent, no stack traces in diagnostics.
- **MCP integration** — the compiled server binary is launched as a real subprocess over stdio with the official
  client SDK: initialization, tool discovery (exactly one tool), successful/invalid invocations, inline schema
  over the wire, repeated requests, missing-argument handling, unknown tool, stdout/stderr separation,
  **`status`/`validationScope` over the wire, behavior mode over the wire, invalid `validationMode`,
  and the server's capability self-description**.

Performance (Release, .NET 10, single core; median of 50 runs): simple scalar ≈ 0.02 ms, complex `Filter`
over a 104-symbol schema ≈ 0.26 ms, behavior expression ≈ 0.31 ms, schema parse (9.5 KB) ≈ 0.6 ms,
cold service + first validation ≈ 0.8 ms; valid response ≈ 120 bytes. Reproduce with the `Measure`-style
micro-benchmark pattern described in `docs/ASSESSMENT.md`.

---

## 10. Known limitations and Power Apps compatibility

The open-source Power Fx engine is a subset of the full Power Apps / Power Platform engine. This server
distinguishes three kinds of limits: **SDK** (the open-source engine cannot check it), **host** (supplied by
Power Apps, not the language), and **deliberate** (this server refuses by design). The response `status` field
reflects what was actually verified — see §5.

- **Functions the OSS engine knows but does not implement** (`Set`, `Navigate`, `SubmitForm`, … in
  expression mode; connector-backed functions in any mode) are reported as
  `ErrUnimplementedFunction` — *"'X' is a recognized but not supported function"* — with
  `status: "unsupported"`. This is evidence of an environment limitation, **not** proof of a Power Apps error.
- **Completely unrecognized names** (`ErrUnknownFunction` for functions, `ErrInvalidName` for identifiers)
  cannot be distinguished from typos or Power Apps host symbols by the SDK. When *all* errors are of this
  kind the status is `unsupported`, never `invalid`; a name-not-valid error proves only that the name is
  not resolvable **in this validation scope** (add it to `schemaJson` if it is a project symbol).
- **Behavior functions** (`Set`, `Collect`, `Patch`, `ClearCollect`, `Remove`, …): statically checked in
  `validationMode: "behavior"` (argument types, mutable targets, record shapes, chaining) and rejected in
  the default `expression` mode — deliberately, since expression mode models non-behavior properties.
  Neither mode ever executes anything (no symbol values are created; `Eval` is never called).
- **Host-only capabilities** are not simulated: data-source/connector operations, delegation metadata,
  control references (`Screen1`, `Button1`), `App`/`Host` globals, `SubmitForm`/`Navigate` semantics and
  runtime services are outside the OSS engine. The validator reports them as unsupported instead of
  guessing — there is no Power Apps compatibility profile, and none is claimed.
- **Number semantics**: in the OSS engine, numeric literals are `Decimal` by default (matching modern Power Fx
  decimal emphasis); `Number` (double) and `Decimal` interoperate in comparisons and arithmetic. Hosts that
  force float semantics differ slightly.
- **`expectedType` and option sets**: the SDK's expected-return comparison treats all option-set types as
  equal (verified: `OptionSetValueType.Equals` ignores name and options), so `expectedType` cannot verify
  option-set identity. Formula-level comparisons (`Field = Priority.High`) do verify it strictly. Structural
  field/type checks for scalars, records and tables are fully SDK-verified.
- **Delegation**: the OSS engine has no delegation analysis against live data sources — schema-only validation
  by design (no data inference).
- **Types** beyond the supported schema list are rejected with an explicit `unsupported-type` diagnostic
  instead of being silently mapped. (`Color`, `Hyperlink`, `UntypedObject`, `DateTimeNoTimeZone`, `Blob` and
  `OptionSet` are now supported; `Deferred`/`Unknown`/`Void`/`BindingError` are internal engine states and
  are not declarable.)
- The engine's diagnostic wording/keys can vary slightly between SDK versions — this build is verified
  against Microsoft.PowerFx 1.8.1 (see §12).

---

## 11. Troubleshooting

| Symptom | Cause / fix |
|---|---|
| Server never appears / tool list empty | Run `.\scripts\build-release-windows.ps1` (or `dotnet build -c Release`); verify the server path in the MCP config (`dist/powerfx-validator.exe` for the single-file build, `dotnet exec dist/powerfx-validator.dll` for framework-dependent); run the PowerShell smoke test from §4. |
| `dist\` cannot be deleted during a rebuild | A server is running from `dist\` (e.g. an active OpenCode/Claude session). Stop that session's server first — the build script names the exact process (by command line) instead of killing by name, which once caused unrelated assistant sessions to crash with "Connection closed: exit code 255". |
| `Schema` diagnostic "outside the project scope" | `POWERFX_SCHEMA_PATH` is absolute and outside the working directory. Use a path inside the project (or a relative path). |
| Server starts but base symbols are unknown ("Name isn't valid") | The schema file is missing/malformed — check **stderr** for `Project schema error:` lines. The server stays functional (and keeps the last good schema if it had one). |
| `status: "unsupported"` on a formula you expect to be valid | Every error was an unresolved reference: the validator cannot prove host-specific symbols/functions wrong. Add missing project symbols to `schemaJson`/`powerfx.schema.json`; if the function only exists in Power Apps (or another host), this is the honest answer — the validator does not pretend to verify it. |
| `Set(...)` rejected with "recognized but not supported" | You are in the default `expression` mode. Pass `validationMode: "behavior"` to statically validate behavior expressions (still never executed). |
| `invalid-validation-mode` | `validationMode` must be `expression` or `behavior`. |
| `schema-error` status / `invalid-json` | The inline `schemaJson` (or the project schema) is malformed — the formula was not checked; fix the JSON (the diagnostic pinpoints the problem). |
| Spanish formula fails with comma separators | Pass `locale: "es-ES"`; en-US is the default. Behavior chaining in es-ES uses `;;`, not `;` (§8). |
| `expectedType` accepts a mismatched option set | Known SDK semantic (§10): expected-return comparison treats option-set types as equal; use a formula-level comparison to verify identity. |
| `internal-error` diagnostic | A bug in the server (never a formula problem) — details on stderr. Please report. |

---

## 12. Package versions (verified)

| Package | Version |
|---|---|
| `Microsoft.PowerFx.Interpreter` (+ `Microsoft.PowerFx.Core`) | 1.8.1 — **the latest stable release on NuGet** (checked during the 1.8.1 capability audit; no newer stable version exists, and preview/nightly packages are deliberately not used) |
| `ModelContextProtocol` (official MCP C# SDK) | 2.4.0 |
| `Microsoft.Extensions.Hosting` | 10.0.15 |
| Target framework | net10.0 (SDK 10.0.404) |

The MCP server's `initialize` response advertises the **actual running** Power Fx SDK version and the schema
types this build supports, so capability information cannot silently drift after an upgrade.
