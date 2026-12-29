# Lacerte MCP — Instruction Manual

A complete reference for installing, configuring, and operating the Lacerte MCP server. Written for the tax professional or developer encountering the project for the first time. Self-contained: you should not need to read any other document to install, configure, and use every feature.

> Conventions used throughout this manual: code blocks use language tags; tool names are exact (`lacerte_*` for MCP tools, `lacerte-mcp` for CLI subcommands); paths use forward slashes (Windows accepts these in JSON config files — see Section 6).

---

## Table of contents

- [0. Quick reference card](#0-quick-reference-card)
- [1. What is Lacerte MCP](#1-what-is-lacerte-mcp)
- [2. Who is it for](#2-who-is-it-for)
- [3. Prerequisites and system requirements](#3-prerequisites-and-system-requirements)
- [4. Installation](#4-installation)
  - [4a. Try-it-in-simulation](#4a-try-it-in-simulation)
  - [4b. Production install](#4b-production-install)
- [5. First five minutes](#5-first-five-minutes)
- [6. Configuration in your MCP client](#6-configuration-in-your-mcp-client)
- [7. Tool catalog](#7-tool-catalog)
  - [7a. Session and context](#7a-session-and-context)
  - [7b. Read](#7b-read)
  - [7c. Write](#7c-write)
  - [7d. Create](#7d-create)
  - [7e. Discovery and metadata](#7e-discovery-and-metadata)
  - [7f. Schema management](#7f-schema-management)
  - [7g. Observability](#7g-observability)
  - [7h. Operator accelerators](#7h-operator-accelerators)
- [8. Prompts catalog](#8-prompts-catalog)
- [9. CLI reference](#9-cli-reference)
- [10. Environment variables](#10-environment-variables)
- [11. Common workflows](#11-common-workflows)
- [12. Error reference](#12-error-reference)
- [13. Wire conventions cheat sheet](#13-wire-conventions-cheat-sheet)
- [14. Best practices](#14-best-practices)
- [15. Two modes: simulation vs live](#15-two-modes-simulation-vs-live)
- [16. Operational notes](#16-operational-notes)
- [17. Troubleshooting](#17-troubleshooting)
- [18. Architecture overview](#18-architecture-overview)
- [19. Where to go next](#19-where-to-go-next)
- [20. Glossary](#20-glossary)

---

## 0. Quick reference card

```text
SERVER BINARY  (the MCP server itself, registered with your host)
  src/LacertMCP.Server/bin/x64/Debug/LacertMCP.Server.exe

CLI BINARY     (operator utilities — register, login, status, doctor, tools)
  src/LacertMCP.Cli/bin/x64/Debug/lacerte-mcp.exe

KEY CLI COMMANDS
  lacerte-mcp status                # show registration + mode (no wire I/O)
  lacerte-mcp doctor                # 13-probe install verification
  lacerte-mcp sdk-inspect           # what the installed Lacerte SDK exposes (names, methods, enum values)
  lacerte-mcp tools --names-only    # list every MCP tool by reflection
  lacerte-mcp register              # mint AppID + Intuit consent ceremony
  lacerte-mcp login                 # refresh the 24-hour Intuit auth ticket
  lacerte-mcp unregister --confirm  # wipe persisted AppID
  lacerte-mcp update                # install the latest GitHub release (--check / --schedule daily)

MCP CLIENT CONFIG FILES
  Claude Desktop : %APPDATA%/Claude/claude_desktop_config.json
  Cursor         : ~/.cursor/mcp.json
  Windsurf       : Settings -> MCP servers

MINIMAL LIVE-MODE CONFIG BLOCK
  { "command": "C:/LacertMCP/server/LacertMCP.Server.exe",
    "env": { "LACERTE_LIVE": "1",
             "LACERTE_DATA_PATH": "C:/Lacerte/24Data",
             "LACERTE_DEFAULT_TAX_YEAR": "2024" } }

MINIMAL SIMULATION-MODE CONFIG (no Lacerte install needed)
  { "command": "C:/path/to/LacertMCP.Server.exe",
    "env": { "LACERTE_SIMULATION": "1" } }

FIRST CALL AFTER INSTALL
  /lacerte_session_status   (Claude Desktop prompt picker; or just ask "show me the lacerte session status")

LOG FILE (when LACERTE_DEBUG_WIRE=1)
  ./logs/lacerte-YYYYMMDD.log  (override with LACERTE_DEBUG_LOG_PATH)

HEARTBEAT FILE
  %TEMP%/lacerte-mcp-heartbeat-{pid}.json   (30s cadence by default)
```

---

## 1. What is Lacerte MCP

Lacerte MCP is a local Windows MCP server that exposes Intuit Lacerte tax software (tax years 2018 and later) as tools an LLM can call. It wraps the Lacerte SDK — the `LacerteSDK.Access` COM/.NET assembly and the `LacerteDSII` ODBC driver — and surfaces 42 typed tools over JSON-RPC/stdio.

In plain English: when you connect Claude Desktop (or Cursor, Windsurf, or any other stdio-compatible MCP host) to this server, the model gains the ability to read clients, dependents, states, forms, e-file statuses, and detail rows out of your Lacerte install, and to write individual fields, append detail rows, and create new clients. Two modes are supported: `live` (real SDK against your real Lacerte install) and `simulation` (an in-memory store seeded with 8 sample clients, default off-Windows). Simulation mode is observationally identical to live for the happy path, so most exploration, testing, and demos can happen anywhere — no Lacerte install required.

What the MCP does **not** do (call this out up front to avoid a triage loop with the LLM):

- **No e-filing actions.** `lacerte_ef_status` reads status; submitting / retransmitting / correcting an e-file still happens in the Lacerte UI.
- **No printing or PDF rendering.** Use Lacerte's File → Print or Print to PDF for rendered output.
- **No organizer, client portal, letter template, or diagnostics-detail access.** Those live in non-DBF Lacerte surfaces this MCP doesn't wire up.
- **Single-operator only.** Don't point two MCP servers at the same `LACERTE_DATA_PATH` simultaneously — there's no concurrency control.
- **No archive / closed-copy access.** The MCP sees the live working set under `{YY}Tax\{Module}Data`, not Lacerte's archive folders.
- **No live UI refresh.** Writes land on disk; the Lacerte editor only rereads on client close/reopen.

---

## 2. Who is it for

The primary operator is a tax professional running Lacerte locally on Windows who wants to drive Lacerte from an LLM-powered assistant for:

1. Reading client information without opening Lacerte and clicking through screens.
2. Bulk-updating fields across many clients (mailing addresses, EF flags, preparer assignments).
3. Bootstrapping new clients from a CSV or an upstream system (Tax Organizer responses).
4. Watching e-file status across the firm.
5. Pulling tax-detail context into review chats without manual lookup.

A secondary audience is the developer wiring this MCP into a custom assistant or stdio host. The same surface serves both: a typed tool catalog, structured error envelopes, and CLI utilities for setup verification.

The product bar is **"works flawlessly on the operator's box,"** not "ships to thousands of firms." See `REQUIREMENTS.md` for the full operator profile and capabilities matrix.

---

## 3. Prerequisites and system requirements

Live mode:

- **Operating system:** Windows 10 / 11 / Server 2019+ (64-bit). Windows is mandatory in live mode; the Lacerte SDK is local-only.
- **Lacerte install:** Intuit Lacerte tax year 2018 or later, completed first-run setup. The MCP cannot bootstrap an uninitialized Lacerte.
- **Lacerte SDK MSI:** the **64-bit** MSI from [Intuit's developer portal](https://developer.intuit.com/app/developer/lacerte-sdk/docs/lacerte-get-started). The 32-bit MSI has a known INSERT crash and is **not supported**. See `DECISIONS.md` 2026-05-30 "64-bit host process and 64-bit Lacerte SDK MSI required".
- **.NET Framework 4.8 runtime** (preinstalled on supported Windows builds).
- **MCP host:** Claude Desktop, Cursor, Windsurf, opencode, or any stdio-capable MCP client.

Simulation mode (for development / off-Windows demo):

- macOS, Linux, or Windows. No Lacerte install required.
- The .NET runtime to execute `LacertMCP.Server.exe` (shipped self-contained in the release zip).

For building from source:

- .NET 8 SDK (used to build the net48 target). On this codebase the user-local `$env:USERPROFILE\.dotnet\dotnet.exe` is required because the system-wide `dotnet` is runtime-only. PowerShell wrappers under `scripts/` resolve this automatically.

---

## 4. Installation

You can install three ways:

1. **Simulation only** (any OS, no Lacerte install) — Section 4a.
2. **Production install** (Windows + Lacerte + SDK) — Section 4b.
3. **Build from source** (developer iteration) — see `README.md` "Quick start (dev / simulation mode)" and `scripts/build.ps1`.

### 4a. Try-it-in-simulation

You don't need Windows or a Lacerte install to kick the tires. The server ships with an in-memory 12-client seed fixture (`src/LacertMCP.Server/Session/Fixtures/SeedData.cs`).

**Step 1.** Obtain a built server binary. Either run `./scripts/build.ps1` (PowerShell) or download a release zip and unpack it. The binary you want is `LacertMCP.Server.exe`.

**Step 2.** Add a sim-mode block to your MCP host's config. The Claude Desktop variant lives at `%APPDATA%/Claude/claude_desktop_config.json`:

```json
{
  "mcpServers": {
    "lacerte": {
      "command": "C:/path/to/LacertMCP.Server.exe",
      "env": {
        "LACERTE_SIMULATION": "1"
      }
    }
  }
}
```

**Step 3.** Restart Claude Desktop (or your host). Type `/` and confirm that `lacerte_client_intake`, `lacerte_review_ef_status`, `lacerte_field_write_bulk`, `lacerte_csv_intake`, `lacerte_entity_return_entry` and `lacerte_individual_return_entry` appear in the prompt picker.

**Step 4.** Drive the seeded datapaths (six in all; the S-corp `SData` and trust `FData` paths are listed in the seed table below). Type these prompts verbatim:

| Prompt | What the LLM calls | Seeded ClientIDs returned |
| --- | --- | --- |
| "Set my Lacerte context to 2020 Individual at `C:\Lacerte\20Tax\IData`, then list every client." | `lacerte_set_context` + `lacerte_client_list` | `SMIT`, `JONE`, `REJE` |
| "Switch to 2024 Individual at `C:\Lacerte\24Tax\IData`, then list every client." | `lacerte_set_context` + `lacerte_client_list` | `BROW`, `PEND` |
| "Switch to 2024 Corporate at `C:\Lacerte\24Tax\CData`, then list every client and show me the state rows for ACME." | `lacerte_set_context` + `lacerte_client_list` + `lacerte_state_read` | `ACME` (CA + NY), `WIDG` (TX) |
| "Switch to 2024 Partnership at `C:\Lacerte\24Tax\PData`, then list every client and read PART's subclients." | `lacerte_set_context` + `lacerte_client_list` + `lacerte_subclient_read` | `PART` (3 partners) |

All 12 seeded ClientIDs (`SMIT`, `JONE`, `REJE`, `BROW`, `PEND`, `ACME`, `WIDG`, `PART`, `ORCH`, `HOLW`, `MAPL`, `BIRC`) live across 6 sim datapaths (S-corps `ORCH`/`HOLW` under `C:\Lacerte\24Tax\SData`, trusts `MAPL`/`BIRC` under `C:\Lacerte\24Tax\FData`). Anything that works here works against a real Lacerte install once you flip `LACERTE_LIVE=1`.

### 4b. Production install

Five steps. Each must succeed before moving on.

**1. Install Intuit Lacerte** (tax year 2018 or later) and complete its first-run setup on the operator's box.

**2. Install the 64-bit Lacerte SDK MSI** from [Intuit's developer portal](https://developer.intuit.com/app/developer/lacerte-sdk/docs/lacerte-get-started). Confirm via the 64-bit `odbcad32.exe` (under `C:\Windows\System32`) that the `LacerteDSII` DSN appears under "System DSN".

**3. Stage the MCP binaries.** Run `./scripts/release.ps1` to produce `dist/LacertMCP-v0.1.0/LacertMCP-v0.1.0.zip`. Unzip on the operator box (e.g. to `C:\LacertMCP\`). Confirm `App.config` sits next to `LacertMCP.Server.exe` — it carries the mixed-mode CLR shim required by the Lacerte SDK. **Do not delete or modify `App.config`.**

**4. Verify the install with the doctor command:**

```powershell
& C:\LacertMCP\cli\lacerte-mcp.exe doctor
```

Exit 0 means every probe is green. Doctor probes cover OS / runtime (Windows, x64, .NET 4.8, App.config shim), install (ODBC DSN, Lacerte SDK install dir, Lacerte COM ProgID), config (operating mode, `LACERTE_DATA_PATH`, `LACERTE_DATA_ROOT`, FieldAccessMap shards), and identity (AppID GUID). Canonical list lives in `src/LacertMCP.Cli/Commands/DoctorCommand.cs`.

Exit codes (see `DoctorCommand.cs` XML doc):
- **0** — every probe green, no warnings
- **1** — at least one probe failed
- **2** — PARTIAL: at least one probe warned (advisory; remediation printed) or skipped (typical off-Windows), no fails
- **3** — not used by doctor (reserved for "not implemented here")

**5. Run the one-time registration ceremony:**

```powershell
& C:\LacertMCP\cli\lacerte-mcp.exe register --app-name "Operator Lacerte MCP" --tax-year 2024
```

This mints (or reuses) the AppID GUID, persists it to Windows Credential Manager, then runs the **real Intuit consent ceremony** via `ITPRegistration.Register()` (`Bridge/Registration.cs`) — watch the desktop for the consent + Intuit sign-in dialogs. Exit **0** means `AccessGranted` and the 24-hour sign-in ticket is live; exit **1** means the ceremony ran but did not grant access (or threw); exit **2** means PARTIAL — the Lacerte SDK COM surface is unavailable on this box (AppID persisted; install the 64-bit SDK MSI and re-run). Full exit-code table in Section 9. The end-to-end ceremony against a real Intuit dialog remains pending verification on a Windows + Lacerte box (see `REGRESSION_CHECKLIST.md` "Manual Live-Mode Verification").

Within 24 hours of a successful registration, set `LACERTE_LIVE=1` in your MCP client config — the server will silently re-attach to the cached session. After 24 hours, run `lacerte-mcp login` to refresh.

---

## 5. First five minutes

Once Claude Desktop / Cursor / Windsurf can see the `lacerte` server, walk this three-step verification:

**1.** Type: **"Show me the Lacerte data folders on this machine."**
→ The LLM calls `lacerte_list_datapaths` and returns the discovered `{YY}Tax\{Module}Data` folders under `LACERTE_DATA_ROOT` (default `C:\Lacerte`).

**2.** Type: **"Set my active context to 2024 Individual at C:\\Lacerte\\24Tax\\IData."**
→ The LLM calls `lacerte_set_context(dataPath, taxYear, module)`.

**3.** Type: **"List my first 10 clients."**
→ The LLM calls `lacerte_client_list(limit=10)`.

A successful response in Claude Desktop's tool-call expander looks like:

```json
{
  "success": true,
  "result": {
    "rows": [{ "clientNumber": "1001", "C1_1": "...", "C1_2": "..." }],
    "total": 2,
    "limit": 10,
    "offset": 0,
    "hasMore": false,
    "nextOffset": null
  },
  "cid": "a1b2c3d4"
}
```

If the first call returns `success: false` with `statusCode: 9007 LoginExpired` (proactive probe) or raw SDK `statusCode: 203 NotSignedIn` (reactive path), your 24-hour ticket expired — run `lacerte-mcp login` from PowerShell and retry. If the call returns `statusCode: 9006 AppNotRegistered`, run `lacerte-mcp register` first.

The `cid` (8-hex correlation ID) appears on every response. Use it to grep the wire log (`logs/lacerte-YYYYMMDD.log` when `LACERTE_DEBUG_WIRE=1`) for the full causal chain of a tool call.

---

## 6. Configuration in your MCP client

The server binary is `LacertMCP.Server.exe`; the CLI binary is `lacerte-mcp.exe`. Only the server is registered with your MCP host. (A frequent mistake: pointing the host at `lacerte-mcp.exe` instead.)

### Claude Desktop

File: `%APPDATA%/Claude/claude_desktop_config.json`

Live mode (Windows + Lacerte + SDK):

```json
{
  "mcpServers": {
    "lacerte": {
      "command": "C:/LacertMCP/server/LacertMCP.Server.exe",
      "env": {
        "LACERTE_LIVE": "1",
        "LACERTE_DATA_PATH": "C:/Lacerte/24Data",
        "LACERTE_DEFAULT_TAX_YEAR": "2024",
        "LACERTE_APP_NAME": "Operator Lacerte MCP",
        "LACERTE_DEBUG_WIRE": "0"
      }
    }
  }
}
```

Simulation mode (no Lacerte install required):

```json
{
  "mcpServers": {
    "lacerte": {
      "command": "C:/LacertMCP/server/LacertMCP.Server.exe",
      "env": {
        "LACERTE_SIMULATION": "1"
      }
    }
  }
}
```

> Tip: Windows accepts forward slashes in JSON paths. `"C:/LacertMCP/..."` works and avoids the double-backslash gotcha when hand-editing.

### Cursor

File: `~/.cursor/mcp.json` (same JSON shape as Claude Desktop). After saving, reload the window; `@lacerte` should surface the tools.

### Windsurf

Open Settings → MCP servers. Paste the same JSON block. Restart Windsurf.

### Generic stdio MCP host

```yaml
command: C:/path/to/LacertMCP.Server.exe
transport: stdio
env:
  LACERTE_LIVE: "1"
  LACERTE_DATA_PATH: C:/Lacerte/24Data
```

Sim variant:

```yaml
command: C:/path/to/LacertMCP.Server.exe
transport: stdio
env:
  LACERTE_SIMULATION: "1"
```

To switch from live to sim mode, drop `LACERTE_LIVE` + `LACERTE_DATA_PATH` and add `LACERTE_SIMULATION=1`.

---

## 7. Tool catalog

The server registers 54 MCP tools (the authoritative categorization is `HelpTools.ToolsByCategory()`, kept in lock-step with the registered surface by a bidirectional parity test — `lacerte_help(topic: "tools")` reports the same 53). Each tool method is decorated with `[McpServerTool]` and lives under `src/LacertMCP.Server/Tools/` (plus `Prompts/PromptsCatalogTool.cs` for `lacerte_prompts`). The exact tool name on the wire is the snake_case form of the C# method name (e.g. `LacerteClientList` → `lacerte_client_list`). Discovery happens via `WithToolsFromAssembly()` in `Program.cs`.

Every tool returns one of two JSON envelope shapes (see `Errors/WrapToolHandler.cs`):

```json
{ "success": true,  "result": { /* tool payload */ }, "cid": "a1b2c3d4" }
{ "success": false, "statusCode": 9012, "statusName": "UnknownFieldAccess",
  "origin": "synthetic", "severity": "error",
  "userMessage": "...", "remediation": "...",
  "context": { /* structured retry hints, redacted */ }, "cid": "a1b2c3d4" }
```

Tools are organized below by intent, not alphabetically.

### 7a. Session and context

These tools touch no SDK wire — they read in-memory session state, the static schema catalog, or the local filesystem. Source: `Tools/SessionTools.cs`, `Tools/HealthTools.cs`.

#### `lacerte_session_status`

Returns mode, registration state, 24h expiry, active context, debug-log state, and a `nextSteps` array of bootstrap hints. Call this **first** on every fresh session.

- Parameters: none.
- Response: `{ mode, isRegistered, registeredAt, expiresAt, minutesUntilExpiry, context: { dataPath, taxYear, module, readOnly }?, appName, appId, debugWireEnabled, wireLogPath, nextSteps[] }`. `mode` is lowercase (`"simulation"` or `"live"`).
- Example:
  ```json
  { "name": "lacerte_session_status", "arguments": {} }
  ```

#### `lacerte_set_context`

Sets the active (dataPath, taxYear, module) triple used by every subsequent read/write tool. Validates `taxYear >= 2018` and `module` in `I/C/P/S/F/R/T/N/B`.

- Required: `dataPath: string` (fully-qualified absolute path incl. drive; trailing separators and `/` are normalized; drive-relative `C:foo` / drive-less `\foo` are rejected with 9013), `module: string` (length 1).
- Optional: `taxYear: int` — defaults to the server's `LACERTE_DEFAULT_TAX_YEAR`; omitted with no default configured → 9017. `readOnly: bool = false` — when true, every write tool short-circuits to 9001 (`FieldIsReadOnly`) before any side effect.
- Response: `{ dataPath, taxYear, module, readOnly }`.
- Example:
  ```json
  { "name": "lacerte_set_context",
    "arguments": { "dataPath": "C:\\Lacerte\\24Tax\\IData",
                   "taxYear": 2024, "module": "I", "readOnly": false } }
  ```

#### `lacerte_can_use_new_apis`

Returns whether the (taxYear, module) pair supports the TY21+ `UpdateTaxReturn` API path. Cached per pair.

- Required: `taxYear: int`, `module: string` (length 1).
- Response: `{ taxYear, module, canUseNewApis, apiPath }` (`apiPath` ∈ `"UpdateTaxReturn"` / `"WriteToDBFDatabase"`).

#### `lacerte_list_modules`

Returns the 9-module Lacerte catalog (I, C, P, S, F, R, T, N, B) with display names and ODBC ReturnType strings. Static schema; zero wire I/O.

- Parameters: none.
- Response: `{ count, rows: [{ module, name, returnType }], modules: <same as rows, v0.1 alias> }`.

#### `lacerte_list_datapaths`

Discovers Lacerte data paths under the install root by scanning for `{YY}Tax\{Module}Data` folders. Root resolves from `LACERTE_DATA_ROOT` (several roots separated by `;`), falling back to `C:\Lacerte`. `rows` are the only folders `lacerte_set_context` accepts.

Live (round 6): each row has `lacerteUses`: `true` when it is the folder Lacerte uses for that return type and year, `false` when Lacerte's settings name another folder (an old copy; `lacerte_set_context` refuses it with 9013), `null` when no setting names one. `configured` lists the folders Lacerte's settings name, each with `inUse` (the one that decides for its type and year), `setting` (which file decided: a user's option file `OPT*.w{Y}` beats the machine-wide `OPMaster.w{Y}`, which beats any other value; history lists never decide) and `underRoot`. Lacerte may keep return types in different places (on the office PC, 2025 Individual on the file server and every other type on `C:\LACERTE`); then the data root must name both places.

- Parameters: none.
- Response: `{ root, roots, rootExists, count, rows: [{ path, taxYear, module, moduleName, lacerteUses }], datapaths: <alias>, configured: [{ path, taxYear, module, writtenAs, inUse, setting, underRoot, source }], hint? }`. `configured` (live mode on Windows; always empty in simulation) lists the data folders Lacerte's own settings name, read from its option files on the Lacerte PC; `writtenAs` is the mapped-drive form when Lacerte names the folder by drive letter. `hint` is non-null when the scan returns zero rows, or when any `configured` folder is outside the data root (`underRoot: false`): then `rows` may be an old copy, and no client data should be read until the operator runs `lacerte-mcp data-root --from-lacerte`.

#### `lacerte_health`

Health probe. Returns `{ mode, status }` plus `{ heartbeatPath, heartbeatSeconds }` when `LACERTE_HEARTBEAT_SECONDS > 0`. `status` is `"reachable"` on the happy path. Used to confirm the MCP stdio plumbing and SDK runtime shim are functional.

- Parameters: none.

### 7b. Read

Read tools delegate to `LacerteSessionManager` which dispatches to either `SimulationStore` (sim mode) or the ODBC `LacerteDsnReader` (live mode). Live mode is strictly reads-only — all mutations go through the COM bridge (Boundary Invariant #6 in `ARCHITECTURE.md`). All read tools accept pagination (`limit`, `offset`) and a `CancellationToken`.

#### `lacerte_client_list`

Lists clients in the active context. Optional case-insensitive substring filter on the conventional name fields — Individual modules match against both first name (C1_1) and last name (C1_2); non-Individual modules match against the entity name (C1_1).

- Optional: `nameFilter: string?`, `limit: int? = 100` (4-state contract: `null` = default 100; `0` = count-only with empty rows; positive up to 1000; negative rejected), `offset: int? = 0`.
- Response: `{ rows, total, limit, offset, hasMore, nextOffset, count, clients }` (last two are v0.1 aliases, removed v0.2).

#### `lacerte_client_read`

Reads one client by ClientNumber from DATA1.

- Required: `clientNumber: string`.
- Response: `{ clientNumber, found, client, hint? }` — envelope is never null. Check `found` (or `client != null`), not the top-level result. `hint` is populated when the client is not present.

> **ClientNumber vs ClientID:** ClientNumber is the SDK-minted identifier (sim's monotonic counter, e.g. `"1001"`); ClientID is the operator-chosen 8-char identifier (e.g. `"BROW"`). They are **not** interchangeable. To resolve a name to a ClientNumber, use `lacerte_client_find`.

#### `lacerte_client_find`

Resolves a plain-English client name, or a client number, to ClientNumber(s) in the active context. A client number matches first (exact, then the start of a number with 2+ characters, ignoring case), then names. Returns a disambiguation envelope shaped for an LLM picker, with a Levenshtein-based `didYouMean` fallback when the match count is 0.

- Required: `name: string` (non-empty).
- Optional: `limit: int? = 20` (max 100, positive only).
- Response: `{ matches: [{ clientNumber, clientId, firstName, lastName, email }], total, truncated, didYouMean? }`.

#### `lacerte_client_check`

Read-only. Compares one client's client-list row (DATA1) and status rows (DATA5) with those of a sample of other clients in the active context, and lists the columns that are filled for (nearly) every sampled client but empty for this one. Use it on a client the operator cannot see in Lacerte, or one created through the SDK, before any write. Added in v0.2.14 because a client the SDK created on TY2025 passed every existence check and Lacerte did not show it.

- Required: `clientNumber: string`.
- Optional: `sampleSize: int? = 20` (1..50; out of range is `9017 InvalidArgument`). The sample is spread over the whole client list, not the first N.
- Response (client not in the client list): `{ clientNumber, found: false, hint }`.
- Response: `{ clientNumber, found: true, finding, summary, sampleSize, tables: [{ table, name, clientHasRows, sampledWithRows, sampledUnreadable, columnsCompared, emptyHereFilledElsewhere: [{ column, kind, filledIn, of }], notChecked }] }`.
  - Each gap's `kind` (round 6): `"not entered yet"` for a column the operator fills by entering the return (Individual: the taxpayer and spouse name and address columns `C1_2`, `C1_4`, `C1_6`, `C1_8`, `C1_10`, `C1_14`–`C1_17`, `C1_22`, `C1_30`, `C1_37`, `C1_46`, `C1_50`–`C1_52`, and `C5_G7`, all empty on the blank test client `ZZTEST3` made in Lacerte); `"setup"` for any other column (status, preparer, due date…). Other return types: every gap is `"setup"`.
  - `finding: "gaps"`: a set-up column at least 90% of the sampled clients have filled is empty here, or the client has no status rows while the sampled clients do. Probably a record Lacerte has not set up: do not write to it; ask the operator to look in Lacerte.
  - `finding: "not entered yet"`: only name and address columns are empty: a client made in Lacerte with nothing entered yet. Normal; not a sign of a broken record.
  - `finding: "nothing found"`: no such column. This does **not** prove Lacerte shows the client: the columns Lacerte needs may not be visible over ODBC.
  - `finding: "not compared"`: fewer than 3 other clients with rows in either table.
- Column names and counts only: no value and no other client's number is returned. Empty means null or blank text; `0` and `false` count as filled. The 90% threshold (not 100%) keeps one other skeleton in the sample from hiding every gap.

#### `lacerte_client_query`

Server-side filtered search over one DATA1..DATA7 table in the active context — the token-economical way to answer roster-wide questions ("all clients missing an email", "every DATA1 row where C1_5 is empty"). The filter runs server-side and only matching rows are returned, so prefer this over paging `lacerte_client_list` / `lacerte_table_read` through the context window whenever you need a subset defined by a field predicate. Use `lacerte_client_list` for plain enumeration and `lacerte_client_find` for name-to-ClientNumber resolution.

- Required: `fieldName: string` (a row key exactly as `lacerte_table_read` returns it — a FoxPro DBF column code like `C1_3`, or one of the injected camelCase meta keys `clientNumber` / `clientId` / `subClientId` / `stateAbbrev`; case-sensitive), `op: string` (one of `eq` / `ne` / `contains` / `startsWith` / `empty` / `notEmpty`, case-insensitive; the string ops compare with OrdinalIgnoreCase, `empty` matches missing OR null OR `""` and ignores `value`).
- Optional: `value: string = ""` (ignored for `empty`/`notEmpty`), `table: int = 1` (1-7; DATA8 rejected), `limit: int = 100`, `offset: int = 0` (pagination applies to the *filtered* set).
- Response: `{ filter: { table, fieldName, op, value }, rows, total, limit, offset, returnedCount, hasMore, nextOffset }` — `rows` carry the same shape as `lacerte_table_read`; `total` is the matched count across the full table (not the page size, not the table size).

#### `lacerte_table_read`

Generic DBF table reader for DATA1..DATA7. Optional `clientNumber` + `stateAbbrev` filters narrow the result. TY21+ branching is handled by the session manager; the tool just passes the table number through.

- Required: `table: int` (1-7; 8 reserved/rejected).
- Optional: `clientNumber: string?`, `stateAbbrev: string?`, `limit: int = 100`, `offset: int = 0`.
- Response: `{ table, clientNumber, stateAbbrev, rows, total, limit, offset, hasMore, nextOffset, count }`.

Tables: 1 = Client, 2 = SubClient, 3 = State, 4 = StateSubClient, 5 = Status (F4), 6 = Display (read-only), 7 = Forms (read-only).

#### `lacerte_subclient_read`

Reads DATA2 subclient rows for one client. Subclients are dependents (Individual), partners (Partnership), shareholders (S-Corp), or beneficiaries (Fiduciary).

- Required: `clientNumber: string`.
- Optional: `limit: int = 100`, `offset: int = 0`.
- Response: `{ clientNumber, rows, total, limit, offset, hasMore, nextOffset, count, subclients }`.

#### `lacerte_state_read`

Reads DATA3 state rows for one client. Each row carries state-level overrides (apportionment, addbacks, residency).

- Required: `clientNumber: string`.
- Optional: `stateAbbrev: string?`, `limit: int = 100`, `offset: int = 0`.
- Response: `{ clientNumber, stateAbbrev, rows, total, ..., states }`.

#### `lacerte_state_subclient_read`

Reads DATA4 state-subclient rows for one client. Each row is a per-state override on a subclient (e.g. partner-level state apportionment). Generates the largest result sets in the API for multistate partnerships.

- Required: `clientNumber: string`.
- Optional: `stateAbbrev: string?`, `limit: int = 100`, `offset: int = 0`.
- Response: `{ clientNumber, stateAbbrev, rows, total, ..., stateSubclients }`.

#### `lacerte_status_read`

Reads DATA5 F4-status rows for one client. Surfaces per-client status indicators (completed, e-file ready, locked).

- Required: `clientNumber: string`.
- Optional: `limit: int = 100`, `offset: int = 0`.
- Response: `{ clientNumber, rows, total, ..., statuses }`.

#### `lacerte_forms_read`

Reads DATA7 form rows for one client. Returns the list of forms attached to the return.

- Required: `clientNumber: string`.
- Optional: `limit: int = 100`, `offset: int = 0`.
- Response: `{ clientNumber, rows, total, ..., forms }`.

#### `lacerte_detail_read`

Reads detail rows for a client from the per-client `{CLIENT}.{Mod}{YY}` file in original row order. Detail files are unbounded by design — paging is the canonical defense against MCP message-size limits.

- Required: `clientNumber: string`.
- Optional: `limit: int = 100`, `offset: int = 0`, `series: int?` (numeric Lacerte Series identifier — 11=W-2, 12=Interest, 13=Dividends, 14=Dependents, 20=Income, 30=State, 40=Partners).
- Response: `{ clientNumber, rows, total, limit, offset, hasMore, nextOffset, count }`.

#### `lacerte_ef_status`

Reads per-client e-file status by joining EFilings and EFStatuses in the active context. **TY19+ only.**

- Optional: `sinceUtc: string?` (ISO-8601: `yyyy-MM-dd` / `yyyy-MM-ddTHH:mm:ss` / `yyyy-MM-ddTHH:mm:ssZ`), `limit: int = 100`, `offset: int = 0`.
- Response: `{ rows, total, limit, ..., efStatuses }`. Flat row fields: `EFilingId, ClientId, EFId, InstanceId, Status, StatusDate`.

Bad `sinceUtc` parse throws `9017 InvalidArgument` (not 9013) with `{ argument, value, reason }` context.

### 7c. Write

Write tools route through `LacerteSessionManager.WriteField` which:
1. Enforces the session `readOnly` flag (throws 9001 if set).
2. Calls `assertWritable(...)` against the access map (throws 9012 / 9001 / etc.).
3. Year-routes to `WriteToDBFDatabase` (pre-TY21) or `UpdateTaxReturn` (TY21+).
4. Returns a structured TAPIStatus result.

#### `lacerte_field_write`

Writes a single field value to a DATA1..DATA5 row. DATA6/DATA7 are read-only per spec and rejected with `ExposedForRead`. This is the primary write entrypoint for all years; `lacerte_update_return` is a thin alias.

- Required: `table: int` (1-5), `clientNumber: string`, `field: string` (e.g. `C1_1`, `C2_15`, `C4_G3`), `value: object?` (JSON-serializable scalar — string, number, or boolean).
- Optional: `subClientId: int?` (required for DATA2/4), `stateAbbrev: string?` (required for DATA3/4), `dryRun: bool = false`, `idempotencyKey: string?` (strongly recommended).
- Response: `{ statusCode, statusName, table, clientNumber, field, dryRun, verified, verificationNote, lacerteField: { screen, label, maxLength, dataType, labelSource, dictionaryId } }`.
- Round 6 gates, all before anything is sent to Lacerte and in dry runs too: the field needs a recorded Lacerte screen and label (`9026 FieldNotIdentified`); the value must fit the field's width and type (`9027 ValueTooLong`); the client must not be open in Lacerte (`9028 ClientOpenInLacerte`). Tell the operator `lacerteField.screen` and `lacerteField.label` so they can look at the value in Lacerte.

> **Idempotency keys:** Pass a stable string keyed on op+target+intent (e.g. `"field_write-1001-C1_1"`). Same key + same payload returns the cached result for up to 24 hours; same key + different payload throws `9102 IdempotencyConflict`. The payload fingerprint includes the active session context (dataPath, taxYear, module) and the `dryRun` flag — reusing a key after a `lacerte_set_context` switch or across a dry-run/commit pair is a loud 9102, never a silent replay. Only **Success** results are cached; a failed write retried under the same key re-executes. (Full semantics in Section 16.) Without an idempotency key, an MCP transport timeout + LLM auto-retry re-executes the write (safe at the cell level for `field_write`, but the LLM cannot verify whether the first call landed).

#### `lacerte_update_return`

Alias for `lacerte_field_write`, kept to mirror Intuit's TY21+ `UpdateTaxReturn` developer-doc surface. Behavior is identical — both funnel through the same session chokepoint, and the session year-routes the backend call. Prefer `lacerte_field_write` in new code; only use this when a workflow explicitly references the `UpdateTaxReturn` SDK API by name.

- Parameters: same as `lacerte_field_write`.

#### `lacerte_detail_write`

Appends a detail row, or replaces the row at `replaceIndex` if supplied. Runs **mandatory client-side validation** before the session call — the SDK does not validate detail-row shape, and a malformed row silently corrupts the return.

- Required: `clientNumber: string`, `series: string` (numeric, e.g. `"11"` = W-2), `code: string` (numeric, leading minus allowed), `amount: double?`, `description: string`.
- Optional row-key segments (all default to empty): `prefix`, `suffix`, `stateAbbrev` (validated as `^[A-Z]{2}$` when non-empty), `cityAbbr` (≤ 3 chars), `source` (SDK Source flag: blank, `Nonsource` or `Source` — not a form tag), `tsj` (one of T/S/J or empty), `importSrc` (read-only per the SDK — must be blank). `prefix`/`suffix` are SDK Integers (blank or a whole number); `prefix` is the form's instance number (1 for the first W-2 on the return, 2 for a second); `amount` is within ±999,999,999 with ≤ 12 decimals (SDK detail-file constraints, enforced in both modes).
- Optional: `replaceIndex: int?`, `dryRun: bool = false`, `idempotencyKey: string?`.
- Response: `{ statusCode, statusName, clientNumber, replaceIndex, dryRun }`.

> **Critical:** in live mode, passing `replaceIndex` throws `9019 LiveReplaceIndexUnsupported`. The Lacerte SDK's `WriteToDetailFile` only appends; there is no documented update-by-index path. To correct a row: read existing rows via `lacerte_detail_read`, append the corrected row, then delete the stale one (delete-tool ships in a future phase). Without the idempotency key, an MCP transport retry will **append a duplicate row** — silently doubling a W-2/1099/dependent.

#### `lacerte_field_write_bulk`

Fans out N field writes through one MCP call. Iterates the same `WriteField` chokepoint per entry (DATA6/7 still rejected, access-map gate still applied, dry-run undo still honored, idempotency-lock still serialized per key). Aggregates per-row outcomes into `{ totalCount, successCount, errorCount, perItem[] }`.

- Required: `table: int`, `entries: BulkWriteEntry[]` where each entry is `{ clientNumber, field, value, subClientId?, stateAbbrev? }`.
- Optional preflight assertions: `taxYear: int?` (must match active context — throws 9016 on drift), `readOnly: bool?` (must match active context — throws 9016 on drift), `expectedCount: int?` (must equal `entries.Length` — throws 9021 on mismatch).
- Optional: `dryRun: bool = false`, `continueOnError: bool = false`, `idempotencyKey: string?` (used as a prefix; per-row key becomes `"{prefix}-{index}-{clientNumber}-{field}"` — **positional**, so a batch retry must resubmit the same `entries[]` in the same order; repeated client+field pairs in one batch never alias).
- Limits: entries capped at 500 by default (override via `LACERTE_BULK_WRITE_MAX`); exceeding the cap throws `9020 BulkBatchTooLarge` before any row runs. Honors MCP cancellation between rows (partial envelope with `stoppedEarly: true` + `processedCount`).

> **Preview/commit prefixes:** since v0.2.20 a dry run is not stored in the idempotency cache, so the commit pass may use the same prefix as the preview pass, or a different one (the `bulk-<batchId>-preview` / `bulk-<batchId>` convention still works). Only real writes replay. (Up to v0.2.19 dry runs were cached and a shared prefix failed the commit with `9102 IdempotencyConflict` before anything was written.)

#### `lacerte_detail_write_bulk`

Bulk-appends (or sim-only replaces, per-entry via `replaceIndex`) detail rows across one or many clients in one MCP call — the canonical tool for intake workflows that seed many W-2 / 1099 / dependent rows instead of looping `lacerte_detail_write` per row. Runs the same **mandatory client-side row validation** per entry before the session call (bad rows fail with `9008 DetailWriteInvalid`), and iterates the existing detail-write chokepoint — read-only rejection, dry-run undo, per-key idempotency lock, and the live `9019` replaceIndex rejection all still apply per row.

- Required: `entries: BulkDetailEntry[]` where each entry mirrors the single detail-write params — `{ clientNumber, series, code, amount, description }` required, plus the 7 optional row-key segments (`prefix`, `suffix`, `stateAbbrev`, `cityAbbr`, `source`, `tsj`, `importSrc`, all defaulting to empty) and optional `replaceIndex`.
- Optional: `dryRun: bool = false`, `continueOnError: bool = false` (default stops at the first failure and marks the remainder skipped), `idempotencyKey: string?` (used as a prefix; per-row key becomes `"{prefix}-{index}-{clientNumber}-{series}-{code}"` — positional).
- Response: `{ requestedCount, processedCount, succeededCount, failedCount, skippedCount, stoppedEarly, rows[] }`.
- Limits: shares the 500-entry cap with `lacerte_field_write_bulk` (`LACERTE_BULK_WRITE_MAX`); exceeding it throws `9020 BulkBatchTooLarge` before any row runs. Honors MCP cancellation between rows.

> **Critical:** detail files have no primary key — a retried append without an idempotency prefix silently doubles W-2/1099/dependent amounts. Always pass a prefix; a batch retry then replays already-appended rows from cache and re-executes only failed/skipped rows. Use the `detail-<batchId>-preview` / `detail-<batchId>` prefix convention for dry-run vs commit.

### 7d. Create

#### `lacerte_client_create`

Creates a new client in the active datapath/taxYear/module. Wraps `LacerteSessionManager.CreateClient` with client-side validation gates that mirror the SDK's pre-check behavior.

- Required: `clientId: string` (≤ 8 chars, alphanumeric `^[A-Z0-9]+$`; lowercase accepted and normalized to uppercase), `taxType: string` (must match the active module — e.g. `"Individual"` or `"1040"` for I; the tool canonicalizes operator-aliased values to the spec strings before calling the SDK), `firstName: string`, `lastName: string`, `emailId: string`.
- Optional: `dryRun: bool = false`, `idempotencyKey: string?`.
- Live: a real create is refused with `9025 ClientCreateDisabled` (nothing reaches Lacerte) unless the server runs with `LACERTE_ALLOW_SDK_CREATE=1`. On TY2025 the clients the SDK created (`ZZTEST1`, `ZZTEST2`) did not show in Lacerte and cannot be removed. Dry runs and simulation are not affected. Ask the operator to create the client in Lacerte by hand, then use `lacerte_client_find`.
- Response (dry run): `{ statusCode, statusName, clientNumber: null, clientId, dryRun: true }`.
- Response (real create): `{ statusCode, statusName, clientNumber, clientId, dryRun: false, confirmedInLacerte: false, warning, checks: { inRoster, hasStatusRow, hasDetailTables, notChecked[] }, clientNumberHint }`.
  - A real create is never reported as verified. `warning` always starts "Created; not confirmed visible in Lacerte. The operator must check that Lacerte lists and opens {clientId} before any write to it." It adds "The checks also found a problem: …" when a check failed, and "Not checked: …" when one could not be read.
  - `checks` is what the ODBC driver shows: the client is in the client list (DATA1), has a status row (DATA5), and its detail tables exist. These can find a problem but cannot confirm the client: `ZZTEST2` passed all three and Lacerte did not show it. `lacerte_client_check` compares the client's records with other clients'.
  - Do not write to the client until the operator confirms it in Lacerte, and do not re-run the create (`DuplicateClient`). See README Troubleshooting, "A created client does not appear in Lacerte".
  - `clientNumber` is read from the client list when the SDK does not return it (on real data it equals the `clientId`).
- `lacerte_client_create_bulk` is refused the same way (9025, before any row). When allowed it reports the same per row (`confirmedInLacerte: false`, `warning`, `checks`) plus `createdCount` and a `warning` on the envelope.

Validation order:
1. `clientId` non-empty and ≤ 8 chars (synthetic `9002 ClientIDTooLong` otherwise).
2. `clientId` matches `^[A-Z0-9]+$` (SDK `24 InValidClientName` otherwise).
3. `taxType` non-whitespace (`14 TaxModuleMismatch` otherwise).
4. `firstName`, `lastName`, `emailId` non-whitespace (each throws `24 InValidClientName` with `field` key).
5. `taxType` accepted for the active module (`14 TaxModuleMismatch` with `acceptedTaxTypes` context).
6. Active context's `taxYear >= 2018` (synthetic `9003 TaxYearTooOld` otherwise).

Per-module accepted TaxType aliases live on `Schema.Modules.TaxTypeAliases`.

#### `lacerte_client_create_bulk`

Bulk-creates N clients in the active datapath/taxYear/module from one MCP call — the canonical tool for bootstrapping clients from a CSV roster (REQUIREMENTS.md #3) instead of looping `lacerte_client_create` per row. Each entry runs the identical single-create validation + TaxType canonicalization before hitting the session chokepoint (registration gate, read-only rejection, dry-run undo, and idempotency cache all still apply per row).

- Required: `entries: BulkCreateEntry[]` where each entry is `{ clientId, taxType, firstName, lastName, emailId }` — all five required, mirroring `lacerte_client_create`. Empty array returns a no-op envelope with `requestedCount: 0`.
- Optional: `dryRun: bool = false` (dry-run rows report `wouldCreate: true` with `clientNumber: null` — a dry run cannot mint a real ClientNumber, in both sim and live), `continueOnError: bool = false` (pass `true` to e.g. surface ALL duplicate clientIds in one pass), `idempotencyKey: string?` (used as a prefix; per-row key becomes `"{prefix}-{index}-{clientId}"` — positional).
- Response: `{ requestedCount, processedCount, succeededCount, failedCount, skippedCount, stoppedEarly, rows[] }`.
- Limits: entries capped at **100** by default — creates are heavier than field writes — override via `LACERTE_BULK_CREATE_MAX`; exceeding the cap throws `9020 BulkBatchTooLarge` before any row runs. Honors MCP cancellation between rows.

With an idempotency prefix, resubmitting the same batch replays already-created rows from cache **with their original clientNumbers** instead of minting duplicates; without one, a transport retry re-attempts every create and already-created rows fail with `12 DuplicateClient`. Use the `create-<batchId>-preview` / `create-<batchId>` prefix convention for dry-run vs commit.

### 7e. Discovery and metadata

#### `lacerte_field_access_map`

Returns the resolved field access map for `(module, table, taxYear)`. Includes the universal `C{t}_0 → ReadOnly` rule and every cataloged field for the module/table from the loaded JSON shard. The same gate runs server-side via `AssertWritable` before any write.

- Required: `module: string` (length 1), `table: int` (1-7), `taxYear: int` (≥ 2018). Optional: `labelsFor: string`, up to 25 field names separated by commas.
- Response: `{ module, moduleName, table, taxYear, count, fields: { fieldName: accessEnum }, writable: [field], lacerteFields: [{ field, access, screen, label, maxLength, dataType, labelSource, dictionaryId }], labelsNotShown, readWriteWithoutLabel: [field], hint }`. Access enum values: `ReadWrite, ReadOnly, Hidden, NotExposed, NotSupported, Unknown`.
- `writable` (round 6) lists the fields `lacerte_field_write` accepts: `ReadWrite` **and** with a recorded Lacerte screen and label. `readWriteWithoutLabel` lists `ReadWrite` fields with no known screen; writes refuse them with `9026 FieldNotIdentified`. `lacerteFields` is a list (not a map keyed by field, so the response redactor never masks it). Since v0.2.32 it describes a field from the field dictionary only when `labelsFor` names it, and `labelsNotShown` counts the others.

The base shards list a few fields as `ReadWrite` from the SDK manual (3 DATA1 fields for Individual and Partnership: `C1_G4`, `C1_G12`, `C1_G13`), but the manual names no Lacerte screen for them, so they are not writable. A field becomes writable when `lacerte-mcp map-diff record ... --screen --label` records where it shows in Lacerte (see Workflow H step 1). `lacerte-mcp field-access set` changes a field's access only, and keeps a recorded screen and label.

#### `lacerte_return_codes`

Returns the full Lacerte SDK return-code table: TAPIStatus 0-28 + TPSDKStatus 200-204 + synthetic 9xxx. Each row carries `code`, `name`, `severity`, `userMessage`, `remediation`, `origin` (TAPIStatus / TPSDKStatus / Synthetic), and `originGroup` (`sdk` / `synthetic` — matches the wire-envelope `origin` field for direct filtering).

- Parameters: none.
- Response: `{ count, rows, codes: <v0.1 alias> }`.

#### `lacerte_help`

Returns a distilled README — what this MCP is, what it does **not** do, modes, tool categories, env vars, first-call example, and related prompts. Pure static content; safe to call before `lacerte_set_context`.

- Optional: `topic: string?` — one of `"modes"`, `"tools"`, `"env"`, `"limits"`, `"first-call"`, `"prompts"`. Null returns the full overview. Aliases: `envvars`, `quickstart`, `overview`, etc.
- Response: depends on topic (see `Tools/HelpTools.cs`).

#### `lacerte_prompts`

Lists the 4 MCP prompts (see Section 8) and returns body text for hosts that don't expose a Prompts UI. Wrapper around `Prompts/PromptsCatalogTool.cs`.

#### CLI-only discovery: `lacerte-mcp tools`

The CLI offers a richer reflection-based tool listing without booting stdio. See Section 9.

### 7f. Schema management

#### `lacerte_reload_schema`

Drops the in-process `FieldAccessMap` caches so freshly written shards on disk take effect without restarting the server (which would invalidate the Intuit 24h auth ticket). Use this after adding fields with `lacerte-mcp field-access set`.

- Parameters: none.
- Response: `{ modulesReloaded, overlaysReloaded, schemaRoot }`. Counts reflect cache entries evicted, not shards on disk. The next field-write or lookup lazily repopulates the cache from disk.

Single-load semantics remain the default; no `FileSystemWatcher` surprise reloads. This is an explicit operator-triggered reload.

### 7g. Observability

All observability tools have zero wire I/O and are safe to call pre-registration. Source: `Tools/ObservabilityTools.cs`.

#### `lacerte_recent_log`

Returns the in-process tail of WireLog records — the LLM's self-diagnostic surface for `cid`-correlated forensics. Independent of `LACERTE_DEBUG_WIRE` (the disk-log gate); the ring is always-on with a ~50KB cap (default 256 entries; override via `LACERTE_RECENT_LOG_CAPACITY`, clamped 16..4096).

- Optional: `cid: string?` (8-hex correlation ID from a prior error envelope; filter to entries matching this cid), `limit: int = 50` (newest-first; 1..256).
- Response: `{ entries: [{ ts, op, cid?, durationMs, error? }], totalSeen, droppedSinceProcessStart, capacity, filteredByCid }`.

#### `lacerte_request_stats`

Returns process-lifetime aggregate counters — uptime, total tool calls / successes / errors, per-op count + p50/p95/p99 latency, idempotency cache hits/misses/conflicts, AutoReconnect attempts/exhausted totals. Counters reset only on process restart.

- Parameters: none.

#### `lacerte_cache_state`

Snapshot of the three in-process caches the session manager owns — idempotency, new-APIs branch decisions, edition probe. Surfaces idempotency `count/cap/TTL/nearCap/peakCount` so the LLM can diagnose `9102 IdempotencyConflict` near eviction pressure, per-(taxYear, module) memoized new-APIs answers, and edition-probe state including the P14-061 cached-failure sentinel.

- Parameters: none.
- Response: `{ idempotency: { count, cap, ttlHours, nearCap, oldestCreatedAt, newestCreatedAt, peakCount, persistEnabled, persistPath }, newApis: { entries, count }, edition: { probed, sentinelFailure, edition, build, sdkVersion }, snapshotAtUtc }`.

#### `lacerte_resource_usage`

Process telemetry. Pure in-process perf counters; no wire I/O.

- Parameters: none.
- Response: `{ pid, uptimeSeconds, workingSetMB, peakWorkingSetMB, privateMemoryMB, handleCount, threadCount, gcTotalMemoryMB, gcCollections: { gen0, gen1, gen2 }, processorTimeMs, is64BitProcess, isServerGC }`.

#### `lacerte_active_locks`

Snapshot of currently-held idempotency semaphores. Lists each held write-key (8-char SHA-256 prefix), seconds held, and total held / total-tracked counts. Diagnostic surface for "tool call hangs — what's in flight?"

- Optional: `limit: int = 20` (1..500).
- Response: `{ idempotency: [{ keyHashPrefix, held, heldForSeconds }], totalLockEntries, heldCount, returnedCap, snapshotAtUtc }`.

### 7h. Operator accelerators

These tools fan out across multiple session reads to collapse common multi-step workflows into one call. Source: `Tools/ClientSummaryTools.cs`, `ClientDiffTools.cs`, `ClientResourceTools.cs`, `FirmDashboardTools.cs`, `PreFilingCheckTools.cs`, `YearOverYearTools.cs`, `FieldHistoryTools.cs`.

#### `lacerte_client_summary`

One-call snapshot of a client in the active context. Fans out `ReadClient + ReadSubclients + ReadStates + ReadStatuses + ReadForms + ReadEFStatus` in a single envelope. Replaces 5-7 round-trips for "what's the deal with client X?"

- Required: `clientNumber: string`.
- Optional: `includeDetail: bool = false` (when true, also fan out to `ReadDetail`).
- Response: `{ summaryVersion, clientNumber, found, context: { dataPath, taxYear, module, returnType }, identity: { clientId, name, firstName, lastName, email, filingStatus, taxYear, module, returnType }, counts: { subclients, statesFiled, formsCount, statusRowsSet, detailRows? }, states[], statesTruncated, flags: { completed, eFileReady, locked, hasErrors }, efStatus: { latestStatus, latestStatusDate, perStateBreakdown }, cursors }`.

#### `lacerte_diff_clients`

Compares two clients field-by-field across DATA1 (identity), DATA2 (subclients), DATA3 (states), and optionally DATA6 (detail rows). Returns **only** the rows that differ. Use for "did I import the right one?", "spot-check a proforma rollover", "how does this couple differ from their parents?". Same-context only in v1 (cross-context diff rejected with 9017). Rejects A==B with 9017.

- Required: `client1Number: string`, `client2Number: string` (must differ).
- Optional: `includeSubclients: bool = true`, `includeStates: bool = true`, `includeDetail: bool = false`, `ignoreFields: string[]?`.
- Response: `{ client1Number, client2Number, summary: { matchedFieldsCount, differingFieldsCount, ignoredCount }, dataOne: { fields: [{ field, a, b }] }, subclients, states, detail, ignoredFields[] }`.

Detail rows are compared across **all 11 `DetailRow` fields** — rows differing only in TSJ (taxpayer vs spouse), Source, Prefix, Suffix, CityAbbr, or ImportSrc now surface as differences. Rows that lack a usable diff key are counted in `rowsWithoutKey: { a, b }` instead of silently vanishing from the comparison.

#### `lacerte_export_client`

Exports one client as a portable, self-documenting envelope keyed by the `lacerte://client/{clientNumber}` URI. Mirrors the JSON shape of an MCP Resource read (promotes to a true Resource when SDK 1.x ships). The context echo pins the (datapath, year, module) the row was resolved against.

- Required: `clientNumber: string` (digits only, 1-16 chars).
- Response: `{ uri, clientNumber, found, context: { dataPath, taxYear, module }, client: { ...row... }, hint? }`.

#### `lacerte_firm_dashboard`

One-call Monday-morning firm snapshot. Fans out across every `(taxYear, module)` tuple under `LACERTE_DATA_ROOT` and returns per-tuple client counts + EF-status histogram + latest StatusDate watermark, plus a firm-level rollup. Replaces ~30 round-trips. Pure-read: each tuple is read through an explicit per-call context (R6-D2) — the active `set_context` is never read or modified, and the scan is safe to run concurrently with any other tool (including writes).

- Optional: `yearFilter: int?`, `modulesFilter: string?` (default `"ICPSFRTNB"`), `sinceUtc: string?`.

Per-tuple errors are surfaced on that row's `error` field — one bad datapath does not poison the aggregate.

#### `lacerte_pre_filing_check`

Pre-filing readiness check. Runs a catalog of rules against one client in the active context and returns whether the return is ready to e-file. **Covers five modules — Individual ('I', 1040), Partnership ('P', 1065), Corporate ('C', 1120), S-Corporation ('S', 1120-S) and Fiduciary ('F', 1041).** Exempt, Estate, Gift and Benefit (R/T/N/B) return `readiness = "unsupported-module"`.

- Required: `clientNumber: string`.
- Optional: `severity: string = "normal"` (or `"strict"` to promote every warning to a blocker).
- Response: `{ clientNumber, module, readiness: "ready"|"blocked"|"warn"|"unsupported-module", passed, blockers[], warnings[], checkedRules[], skippedRules[] }` (`module` is the single-character DBF code).

Rule catalog:
- **Module-agnostic** (run on I/P/C/S/F): required-name (C1_1 — first name for I, entity name for P/C/S/F), required-email (C1_3), forms-at-least-one, main-form presence (`forms-has-1040` / `forms-has-1065` / `forms-has-1120` / `forms-has-1120s` / `forms-has-1041` per module; hyphens and spaces in the stored form id are ignored), status-rows-present (DATA5 returns at least one row — surfaces "never ran F4 status" as a warning, not a blocker).
- **Individual-only**: required-last-name (C1_2), dependents-have-description (every Series=14 detail row has non-empty Description). On P/C/S/F these are reported in `skippedRules` with a not-applicable reason — never silently passed.
- **Partnership-only**: partners-present (DATA2 partner rows — 0 rows is a blocker; exactly 1 row warns, since a 1065 needs at least two partners).
- **S-Corporation-only**: shareholders-present (DATA2 shareholder rows — 0 rows is a blocker). Ownership totals wait for verified field-dictionary mappings and are listed in `skippedRules`.
- **Fiduciary-only**: beneficiaries-present (DATA2 beneficiary rows — 0 rows is a warning, since grantor trusts and trusts with no distributions can have none).

Gate order is fixed regardless of module — input validation, then context (9009), then module support, then existence — so the response shape never depends on which gate fired. An unknown `clientNumber` returns a success envelope `{ clientNumber, found: false, hint }` (same shape as `lacerte_client_read`), not an SDK error.

#### `lacerte_year_over_year`

Diffs one client across two tax years. Uses the active context's `dataPath/module` to derive the per-year paths by rewriting the `{YY}Tax` segment (e.g. `24Tax` → `23Tax`). Returns only changed/delta rows.

- Required: `clientNumber: string`, `fromYear: int` (≥ 2018, < toYear), `toYear: int` ((toYear - fromYear) ≤ 5).
- Optional: `scope: string = "all"` (one of `"demographics"`, `"detailTotals"`, `"all"`), `seriesIds: int[]?` (default `[11, 12, 13, 20]` = Wages/Interest/Dividends/Income; ignored when `scope == "demographics"`).
- Response: `{ clientNumber, fromYear, toYear, scope, seriesIds, fromDataPath, toDataPath, foundInFromYear, foundInToYear, demographicsDiff, detailTotalsDiff, errors }`. **Always check `foundInFromYear` / `foundInToYear`** — a typo'd clientNumber returns both `false` instead of masquerading as "no changes between years". Error rows use the canonical `taxYear` key.

The active context's dataPath must follow the canonical `{root}\{YY}Tax\{Module}Data` layout — flat-share alternate layouts surface an actionable error. The active context is only read (to derive the per-year paths and module), never modified — per-year reads use explicit per-call contexts (R6-D2), so the diff is safe to run concurrently with any other tool.

#### `lacerte_field_history`

Reads the audit history for one `(clientNumber, field)` pair from the WireLog JSONL records. **Requires `LACERTE_DEBUG_WIRE=1`** — when disabled, returns an empty rows list with a hint pointing at the env var.

- Required: `clientNumber: string`, `field: string` (exact field name, e.g. `"C1_3"` for email).
- Optional: `sinceUtc: string?` (default = now - 14 days), `limit: int = 100` (clamped to 1000; `<= 0` returns `rows: []` with the unfiltered `total` and `truncated: true`).

Each row carries `succeeded: true/false` — failed writes (WireLog error records) surface with `succeeded: false` plus the error text, so a rejected write is distinguishable from a landed one. Rows are returned oldest-first; when `total` exceeds `limit`, the **newest** rows are kept (the truncated older tail is the recoverable-from-archives part).

The `value` column is always the redacted `"***"` sentinel — disk-scope redaction is unconditional per the WireLog policy. The operator's original write payload is recoverable from their input record, not from this tool. Counts only outer `op="WriteField"` records (skips inner `Bridge.*` mirrors to avoid double-counting).

---

### 7i. Proposals (prepare, then a person approves)

Return preparation goes through a **proposal**: Claude puts every intended entry into it, a person reviews and approves it, and only then does Claude commit it to the return. No MCP tool can approve. Approval happens on the control page's **Proposals** tab (from the Lacerte PC itself or the owner's device) or with `lacerte-mcp proposal approve` on the Lacerte PC. Approving needs the **approval PIN** (set once on the Lacerte PC with `lacerte-mcp approval-pin set`) and the client number typed to confirm the target return. The approval is bound to the proposal's version and content hash, which include the target return captured when the proposal was created (client number and name, module, year, data folder): any change after approval revokes it. With `LACERTE_REQUIRE_APPROVAL=1` (`install-http.ps1 -RequireApproval`) the direct write tools refuse real writes (9023), so a proposal is the only way agents can change a return.

Statuses: Draft → Submitted → Approved → Committing → Committed (or PartiallyCommitted / CommitFailed, which can be committed again), plus Rejected and ReturnedForChanges (the agent fixes it and submits again).

#### `lacerte_proposal_create`
Start a proposal for one client in the active context. Params: `clientNumber`, `title?`. Checks the client exists.

#### `lacerte_proposal_add_lines`
Add up to 200 lines per call to a Draft or ReturnedForChanges proposal. A line is a field write (`{kind:"field", table, field, value, subClientId?, stateAbbrev?}`) or a detail row (`{kind:"detail", detail:{series, code, amount, description, suffix, prefix?, ...}}`), with `dictionaryId`, `source` (`document`, `page?`, `location?`, `excerpt?`; required), `reasoning?` and `confidence` (high / medium / low; required). Each line is dry-run validated through the real write path when added; a line whose preview fails can't be approved.

#### `lacerte_proposal_update_line` / `lacerte_proposal_remove_line`
Replace (re-validated, review decision reset) or remove one line.

#### `lacerte_proposal_add_manual_items` / `lacerte_proposal_add_questions`
Source lines the preparer must enter by hand (unmapped or refused targets), and open questions for the preparer.

#### `lacerte_proposal_submit`
Submit for review. The proposal is locked against agent edits until the reviewer approves, rejects or returns it.

#### `lacerte_proposal_get` / `lacerte_proposal_list`
Read one proposal (lines, sources, previews, decisions, commit results, approval record and `state`: `contentHash`, `approvalCurrent`, `readyToCommit`, `blockers`), or list proposals by `clientNumber?` / `status?`. Both work on read-only devices.

#### `lacerte_proposal_commit`
Write an approved, unchanged proposal: only the approved lines, in the proposal's own context, through the guarded write paths (read-back, dictionary gate, backup, duplicate protection). Idempotency keys are `proposal-{id}-v{version}-{lineId}`, so a retry never writes twice. Before writing anything it re-reads the client from Lacerte and refuses (9024, nothing written) if the client is gone or its name no longer matches the approved target. Field failures are recorded and the commit continues. A detail line that may already be on the return becomes **Uncertain** and stops the commit: a person checks Lacerte and resolves it (control page or `lacerte-mcp proposal resolve`), then commit again runs only unfinished lines.

## 8. Prompts catalog

Six first-class MCP prompts registered via `WithPromptsFromAssembly()` in `Program.cs`. Discoverable through the standard MCP `prompts/list` handshake. In Claude Desktop, type `/` to surface them; in Cursor, `@lacerte`. Source: `src/LacertMCP.Server/Prompts/WorkflowPrompts.cs`.

### `lacerte_client_intake`

Walks an operator through creating a brand-new Lacerte client end-to-end. References real tool names — the LLM's tool-use loop is deterministic.

- Args: `clientName?: string` (optional friendly name to seed the intake script).
- Steps (canonical):
  1. Verify session via `lacerte_session_status`.
  2. Confirm or set active context via `lacerte_list_datapaths` + `lacerte_set_context`.
  3. Create the client record via `lacerte_client_create`.
  4. Seed core fields via `lacerte_field_write` (with distinct per-field idempotency keys).
  5. Seed Schedule C / W-2 detail rows via `lacerte_detail_write`.
  6. Verify roster via `lacerte_client_read`.

### `lacerte_review_ef_status`

Triages e-file status across the active module's client roster. **TY19+ only.**

- Args: `taxYear?: int` (filter; default = active context's year).
- Steps: pull EFiling+EFStatus join, group by Status, surface Rejected first, flag stale Pending/Transmitted (>72h), report counts per bucket + per-row NextAction.

### `lacerte_field_write_bulk`

Applies the same field write across many clients with mandatory dry-run preview, per-row idempotency keys, and stop-on-first-error. Name matches the underlying tool (was `lacerte_bulk_field_update` pre-P16).

- Args: `table: int = 1`, `field: string` (required), `previewCount: int = 3`.
- Steps: confirm session, sanity-check the field is `ReadWrite` via `lacerte_field_access_map`, build target client list, dry-run preview of first `previewCount`, real write only if preview was 100% clean, verify a sample of 3 random clients post-write.

### `lacerte_csv_intake`

Bulk-onboards clients from a CSV / Tax-Organizer export. Requires a one-shot column→field mapping declaration upfront, per-row idempotency keys, stop-on-first-error.

- Args: `sourceLabel?: string`, `rowCount?: int`.
- Steps: confirm session, declare column→field mapping once, validate row payloads before any write, per-row create + seed with stop-on-first-error, per-row outcome report.

### `lacerte_entity_return_entry`

Prepares an 1120, 1120-S, 1065 or 1041 return from source documents as a proposal for your approval. See Workflow H.

- Args: `returnType: string = "1120"` (1120 / 1120S / 1065 / 1041, or C / S / P / F), `sourceLabel?: string`.
- Steps: session and context, the client, the verified mappings (stops if there are none), owners, build the proposal, submit for your approval, commit after approval, pre-filing check.

### `lacerte_individual_return_entry`

Prepares a 1040 return from the client's documents (W-2s, 1099s, 1098s, K-1s, organizer, prior-year return) as a proposal for your approval. See Workflow I.

- Args: `taxYear?: int`, `sourceLabel?: string`.
- Steps:
  1. Session and context (Individual data folder, module I).
  2. The client: find it, read what is already there.
  3. The verified mappings via `lacerte_field_dictionary`. Stops if module I has none.
  4. Document inventory: every document, who it belongs to, its tax year. You confirm the list is complete before anything is entered.
  5. People and filing status: differences become lines or manual items; filing status and dependents are questions for you.
  6. Build the proposal: one cited line per box per document, never totals.
  7. Coverage check: every document is fully entered, partly entered with manual items, or explained.
  8. Submit for your approval (your PIN and the client number).
  9. Commit after approval, with read-back.
  10. Review: `lacerte_pre_filing_check` and `lacerte_year_over_year`. Claude can't see the refund or tax due.

---

## 9. CLI reference

The CLI binary is `lacerte-mcp.exe` (under `src/LacertMCP.Cli/bin/x64/Debug/` after build, or `cli/` in the release zip). Seven subcommands. All commands accept `--help` for in-line usage. Exit-code convention:

- **0** — success.
- **1** — hard failure (missing args, IO error, no match for `--name`, invalid `--access`, a denied/failed register/login ceremony, etc.).
- **2** — partial / skipped (e.g. `doctor` with at least one probe warned or skipped, `register`/`login` when the Lacerte SDK COM surface is unavailable, `tools` with invalid regex or mutually-exclusive flags).
- **3** — reserved for "not implemented through this verb" (e.g. `field-access discover`). No longer used by `register`/`login` — the old Phase-9 exit-3 `[partial]` stub contract is retired.

Source: `src/LacertMCP.Cli/Commands/*.cs`.

### `lacerte-mcp register [--app-name X] [--tax-year Y] [--reset]`

One-time AppID mint + Intuit consent + sign-in ceremony. Mints a per-install AppID GUID, persists it via the AppID store (Credential Manager on Windows, file fallback off-Windows), then on Windows calls `ITPRegistration.Register(appName, appId, taxYear)` through `Bridge/Registration.cs`, which surfaces the consent + Intuit sign-in dialogs on the interactive desktop and returns the SDK's TPSDKStatus outcome (reported with the catalog name + remediation from `StatusCodes.GetStatusInfo`).

| Flag | Type | Default | Purpose |
| --- | --- | --- | --- |
| `--app-name` | string | `"Operator Lacerte MCP"` | Friendly name shown in the Intuit consent dialog. |
| `--tax-year` | int | the server's year: `LACERTE_DEFAULT_TAX_YEAR`, else the newest installed Lacerte year | Tax year to sign in for. `lacerte-mcp default-year` shows the default. |
| `--reset` | bool | `false` | **Operator recovery path** — mints a fresh GUID even if one exists, forcing a new Intuit consent ceremony. Use when the AppID is lost or corrupted. |

Must be run from an **interactive PowerShell** (not a service or scheduled task) so the consent dialog can surface.

Exit codes (aligned with doctor's 0 green / 1 red / 2 partial convention; exit **3 is retired** for this verb — update any wrapping script written against the old `[partial]` exit-3 stub):
- **0** — `AccessGranted (201)`: ceremony complete, 24h sign-in ticket live. Also exit 0 off-Windows, where the ceremony is impossible by definition — the command prints `[skipped]`, persists the AppID, and stays green for cross-platform dev smoke loops.
- **1** — the ceremony ran but did not grant access (`ConsentDenied`, `NotSignedIn`, `RegVersionBlocked`, `LacerteTaxSetupRequired`, unknown status), or it threw a real error. Status name + remediation print on stderr.
- **2** — **PARTIAL:** on Windows but the Lacerte SDK COM surface is unavailable (`BridgeUnavailable` — the `LacerteSDK.Access.LacerteAccess` COM class is missing / COM activation failed). The AppID is persisted and intact; install the 64-bit SDK MSI, confirm `lacerte-mcp doctor` shows the "Lacerte COM ProgID" probe green, then re-run.

### `lacerte-mcp login [--app-name X] [--tax-year Y] [--wait S] [--no-read-check]`

Re-calls `Register()` to refresh the 24-hour Intuit auth ticket (register and login end in the same `ITPRegistration.Register` wire call), then checks with a one-row read that `lacerte-mcp` commands can read Lacerte. Use this when `lacerte_session_status` reports `ticketExpired: true`, when a tool starts returning `LoginExpired (9007)`, or when a CLI command stops with "STOPPED: not signed in" (exit 4). Reuses the persisted AppID; no fresh consent dialog unless the ticket is fully gone.

Since v0.2.26: the SDK's refresh can answer `AccessGranted` while Lacerte's data driver still wants an Intuit sign-in (office PC, Run 20). The read check leaves the driver's "Sign In" window open, brings it to the front and waits while you finish it; a Sign In window already open is brought to the front and waited on first. Only the read's outcome is recorded for the "CLI sign-in (lacerte-mcp)" row.

| Flag | Type | Default | Purpose |
| --- | --- | --- | --- |
| `--app-name` | string | `"Operator Lacerte MCP"` | Must match the name used at first register. |
| `--tax-year` | int | as for `register` | Tax year to sign in for. |
| `--wait` | int | `180` | Seconds (10..1800) the read check waits for you to finish the Sign In window. |
| `--no-read-check` | flag | off | Only refresh the SDK's session. The always-on server's own `login` runs this way. |

Exit codes: **0** `AccessGranted` and the read answered (or off-Windows no-op, or no data folder to read), **1** failed refresh or failed read, **2** PARTIAL (SDK COM surface unavailable), **4** Lacerte still asks for a sign-in, **5** the read got no answer and no sign-in window opened. A failed refresh exits loudly so a cron wrapper can alarm instead of silently letting the ticket lapse.

If no AppID is found, prints `"No AppID found. Run lacerte-mcp register first."` to stderr and exits **1**.

### `lacerte-mcp status [--show-app-id] [--json]`

Snapshot of registration state, mode, storage backend, and platform. Zero wire I/O — safe to run on a cron. Default output is a human-readable summary (7-line table); pass `--json` for the machine-parseable shape.

| Flag | Type | Default | Purpose |
| --- | --- | --- | --- |
| `--show-app-id` | bool | `false` | Print the full AppID GUID instead of the masked form (first 8 chars + `****`). Useful for backup before a Lacerte reinstall. |
| `--json` | bool | `false` | Emit machine-parseable JSON. |

JSON shape: `{ registered, appId, appName, mode, storageBackend, storageLocation, platform, buildVersion, lastRegisterAttempt }`. `mode` is `"live"` or `"simulation"`; `storageBackend` is `"windows-credential-manager"` or `"file"`.

When no AppID is persisted, the human output appends a self-curing `Next:` hint with the right next command for the current platform.

Exit code: always **0**.

### `lacerte-mcp unregister --confirm`

Wipes the persisted AppID GUID from the active storage backend (Windows Credential Manager on Windows, the file fallback off-Windows). Discoverable counterpart to `register --reset`. After `unregister`, the next `lacerte-mcp register` mints a fresh GUID and forces a new Intuit consent ceremony.

| Flag | Type | Default | Purpose |
| --- | --- | --- | --- |
| `--confirm` | bool | `false` | **Required.** Without it the command refuses (exit 1) and prints a preview of what would be deleted. |

Exit codes:
- **0** — wipe successful, or no AppID persisted (no-op).
- **1** — refused without `--confirm`. The preview body is on stdout (redirectable / pipeable); the one-line refusal banner is on stderr.

### `lacerte-mcp tools [--json] [--filter <regex>] [--name <exact>] [--names-only]`

Lists every MCP tool the server registers, by reflecting over the `LacertMCP.Server` assembly. Mirrors the SDK's own `WithToolsFromAssembly()` discovery — no stdio transport boot required, runs anywhere (including off-Windows). Parameter listings mirror the MCP wire schema: `CancellationToken` parameters are excluded (they are infrastructure, not wire-visible arguments).

| Flag | Type | Default | Purpose |
| --- | --- | --- | --- |
| `--json` | bool | `false` | Emit a machine-parseable JSON array. Mutually exclusive with `--names-only`. |
| `--filter` | string | (none) | Case-insensitive regex matched against tool name (e.g. `'^lacerte_ef_'`). Exit **1** if zero matches. Exit **2** on invalid regex. |
| `--name` | string | (none) | Deep-print one tool's full parameter surface (incl. per-parameter descriptions, declaring type, optionality). Exit **1** if no match. When combined with `--filter`, the name must also satisfy the filter. |
| `--names-only` | bool | `false` | One tool name per line, no descriptions. Pairs cleanly with shell pipelines. Mutually exclusive with `--json`. |

Exit codes:
- **0** — listing produced output.
- **1** — zero matches (with `--filter`), or no match (with `--name`).
- **2** — invalid regex or `--json` + `--names-only` combined (usage error).

Sample `--name` output:

```text
$ lacerte-mcp tools --name lacerte_field_write
lacerte_field_write
  Write one DBF field (pre-TY21 entrypoint) ...
  declaringType: LacertMCP.Server.Tools.FieldWriteTools
  parameters:
    - table: int
        DBF table number (1..7).
    - clientNumber: string
        Lacerte ClientNumber, e.g. "1001".
    ...
```

### `lacerte-mcp field-access {set | list | discover}`

Operator surface for the per-field access map (`Schema/FieldAccessMap/base/<module>.json`).

**`field-access list --module <X> --table <N> [--year YYYY]`** — prints every field the server knows for a module/table at the requested year: base map, the year's overlay, and fields recorded with `map-diff` (the field dictionary next to the access map). Each line shows the access the server resolves and, for ReadWrite fields, whether a write may reach it (`writable`, with `--field C1_2` also the Lacerte screen, label and width the dictionary has for that field, or "not writable … (9026)"); the last line counts the writable fields. Same rule as `lacerte_field_access_map` and `/healthz`.

| Flag | Type | Required | Default |
| --- | --- | --- | --- |
| `--module` | string (length 1) | yes | — |
| `--table` | int (1-7) | yes | — |
| `--year` | int | no | prior calendar year |

**`field-access set --module <X> --table <N> --field <F> --access <A> [--data-type T] [--max-length N] [--source S] [--note STR] [--force]`** — upserts one field entry into the base map (re-serialized sorted so PR diffs stay stable).

| Flag | Type | Required | Default | Purpose |
| --- | --- | --- | --- | --- |
| `--module` | string (length 1) | yes | — | I/C/P/S/F/R/T/N/B |
| `--table` | int (1-7) | yes | — | DBF table number |
| `--field` | string | yes | — | Must match `<letter><table>_<n>` unless `--force` |
| `--access` | string | yes | — | `ReadWrite` / `ReadOnly` / `Hidden` / `NotExposed` / `NotSupported` / `Unknown` |
| `--data-type` | string | no | — | Declared data type (string/int/...) |
| `--max-length` | int | no | — | Max length in chars |
| `--source` | string | no | `"manual"` | Provenance tag (`spec` / `introspect` / `manual`) |
| `--note` | string | no | — | Description / note |
| `--force` | bool | no | `false` | Override the field-name shape check |

**`field-access discover`** — redirect stub; always exits **3**. Prints a pointer to the standalone introspector `LacertMCP.FieldAccessDumper.exe`, whose `--live` probe is not implemented yet; use `field-access set` meanwhile.

### `lacerte-mcp doctor [--json]`

Setup verification across OS / runtime, install, config, and identity probes. Canonical probe list lives in `src/LacertMCP.Cli/Commands/DoctorCommand.cs` XML doc (13 probes spanning Build version, Windows version, x64 process, App.config runtime shim, .NET 4.8, ODBC DSN `LacerteDSII`, Lacerte SDK install, Lacerte COM ProgID, Operating mode, `LACERTE_DATA_PATH`, `LACERTE_DATA_ROOT`, FieldAccessMap base shards, persisted AppID).

| Flag | Type | Default | Purpose |
| --- | --- | --- | --- |
| `--json` | bool | `false` | Emit `{ exitCode, probes: [{ name, status, detail, remediation? }] }`. |

On an `install-http.ps1` install doctor adds an **Always-on server** row: whether the server is answering at `http://localhost:<port>/healthz` and which mode `install.json` sets for it (with how to start it when it is not). The "Operating mode" row is the mode of the console you ran doctor in, not the server's. If the server is running but Windows refuses its address, the row is red and shows what the server recorded in `%APPDATA%\lacerte-mcp\startup-error.txt` (Windows error code, message, addresses tried); the server keeps running and retries every 30 seconds instead of exiting.

It also adds a **Startup launcher** row: whether the Startup-folder `LacertMCP.vbs` has the sign-in tax year (`LACERTE_DEFAULT_TAX_YEAR`) and a working folder. Green: "up to date". Yellow: what is missing; the always-on server adds both itself when it starts (since v0.2.14; they are used from the next Windows sign-in), and when it cannot write the file it records why in `%APPDATA%\lacerte-mcp\launcher-patch.txt`, which the row shows. Fix: `lacerte-mcp setup`; if that cannot write the file either, re-run `install-http.ps1` as Administrator. Yellow also when the launcher starts another copy of the server.

Exit-code contract:
- **0** — every probe green, no warnings.
- **1** — at least one probe failed (e.g. fresh checkout with no AppID; ODBC DSN missing).
- **2** — **PARTIAL**: at least one probe warned (advisory — Warn rows now print their remediation line, R6-29) or was skipped, with no fails. Skips are the typical off-Windows result since the Windows-only probes can't run; a warn-only box also lands here instead of claiming "all probes green" with exit 0.
- **3** is **not used by doctor** — it is reserved across the CLI for "not implemented here" verbs.

Status badges adapt to the active terminal encoding: pretty Unicode glyphs (`✓ ⚠ ✗`) on UTF-8 terminals (Windows Terminal, PowerShell 7), `[OK] [WARN] [FAIL] [--]` on legacy code pages.

### `lacerte-mcp default-year [--data-root <path>] [--installed]`

Shows the tax year `register`, `login` and the server sign in to Lacerte for when none is named, and where it comes from. One rule for all three:

1. a year that was named (`--tax-year`; for the server, the active session context);
2. `LACERTE_DEFAULT_TAX_YEAR` (the CLI also reads the always-on server's year from `install.json`);
3. the newest Lacerte year installed under the data root: a `{YY}Tax` folder that holds that year's `OPTION{YY}` or `Setup{YY}` folder. A `{YY}Tax` folder with only data folders (next year's, before that program is installed) and the Tax Planner's `{YY}taxpln` folder do not count;
4. last calendar year, then this one.

For 3 and 4 Lacerte has the last word: when it answers `LacerteTaxSetupRequired` for a year, sign-in asks for the next one (at most three). A year from 1 or 2 is asked once. `--installed` prints only the newest installed year (nothing, exit 1, when none is found); the installer uses it.

### `lacerte-mcp sdk-inspect [--factories] [--out <file>]`

Prints what the installed Lacerte SDK really exposes. The server calls the SDK by name, and those names came from Intuit's Developer Instructions; on the first real install (SDK 64-bit 1.0.505.0) the COM class turned out to be registered as `LacerteSDK.Access.LacerteAccess`, not the documented `LacerteSDK_Access.LacerteAccess`. This command is how the rest is checked.

It prints: the COM names the server tries and which are registered, every registered ProgID starting with `LacerteSDK`, the registration behind the class, each `Lacerte*` assembly's public types with their methods, properties and enum values, and the runtime type of the created `LacerteAccess` object.

| Flag | Type | Default | Purpose |
| --- | --- | --- | --- |
| `--factories` | bool | `false` | Also create the reader, writer, registration, client and client-list objects (no method is called on them) and report their runtime types. |
| `--out <file>` | string | none | Also write the output to this file. |

Type information only: it opens no data folder, reads no client and writes nothing, so the output can be sent to the developer as is. Exit 0 when the SDK was found and described, 1 otherwise.

### `lacerte-mcp line-usage [--tax-year Y] [--module I] [--data-path <folder>] [--limit N] [--top 60] [--out <file.json>] [--include-test] [--schema-dir <dir>]`

Read-only. For each client of one module and tax year (default: the sign-in year, module I, the data folder Lacerte's settings use) it reads the detail file and counts how many clients have a value at each Series:Code, split into typed and calculated by ImportSrc. It also counts the DATA1 columns with a value. Lacerte's own bookkeeping is left out: Series 95, the save counter and checksum rows, and the DATA1 columns Lacerte sets. Each line shows the field-dictionary entries mapped to it, and the end gives the coverage: typed detail lines at a mapped Series:Code, and DATA1 columns with a value that are mapped. Phase B of the roadmap uses it to choose the next lines to map and to measure its exit (90% of last season's input lines mapped).

It prints and writes only counts: never an amount, a description, a name or a client number. Clients whose number starts with `ZZTEST` are left out unless `--include-test`. It reads one query per client: run it with `--limit 20` first to see the time per client. Exit 0 counted, 1 the client list couldn't be read, 2 bad input, 4 / 5 from the CLI read guard (not signed in / no answer).

| Flag | Default | Purpose |
| --- | --- | --- |
| `--tax-year` | the sign-in year | Last season's year is the one to count. |
| `--module` | `I` | Return type. |
| `--data-path` | Lacerte's folder for the module and year | The data folder to read. |
| `--limit` | all | Read at most this many clients (the first in DATA1). |
| `--top` | `60` | Lines of each list to print. |
| `--out` | none | Also write every count to a JSON file (`lacerte-mcp/line-usage/1`). |
| `--include-test` | off | Count `ZZTEST` clients too. |
| `--schema-dir` | installed | The schema tree whose field dictionary marks mapped lines. |

### `lacerte-mcp proposal`

Review and approve proposals on the Lacerte PC (the same actions as the control page's Proposals tab). Reads the server's proposal folder (`LACERTE_HTTP_DATA_DIR\proposals`, else `%APPDATA%\lacerte-mcp\proposals`; `--dir` to override).

| Command | What it does |
| --- | --- |
| `proposal list [--client N] [--status S]` | Proposals, newest first. |
| `proposal show <id>` | Every line with target, value, source, reasoning, dry-run preview and decision; manual items; questions; approval record. |
| `proposal approve <id> [--reject L3 ...] [--version N] [--note X] --confirm` | Shows the target return ("Entries go into: client … · name · form year · folder"), asks you to type the client number and your approval PIN, then approves every line except the `--reject`ed ones (lines whose dry run failed can't be approved). `--version` refuses if the proposal changed since you looked. Without `--confirm` it only prints what would be approved. |
| `proposal reject <id> --note X --confirm` | Reject it (final). |
| `proposal return <id> --note X --confirm` | Send it back to the agent for changes. |
| `proposal resolve <id> --line L --in-return\|--missing --confirm` | (Asks for the approval PIN.) Settle an Uncertain detail line after checking the client's detail rows in Lacerte: `--in-return` if the row is there (never written again), `--missing` if not (the next commit writes it once). |

Committing is done by the agent (`lacerte_proposal_commit`) or the control page's Commit button, after approval. The PIN prompts work only when typed in a console; input piped from a script or an agent is refused.

### `lacerte-mcp approval-pin`

The PIN that approves proposals and resolves Uncertain lines. Set it yourself on the Lacerte PC; nobody else (and no agent) should know it.

| Command | What it does |
| --- | --- |
| `approval-pin set` | Set or change it (asks for the current PIN when one exists, then the new one twice). 6-64 characters; not one repeated character or a straight digit run like 123456. |
| `approval-pin status` | Whether one is set, when it last changed, and the wrong-attempt count / lockout. |
| `approval-pin reset --confirm` | For a forgotten PIN: type RESET to clear it, then `set` a new one. |

`set` and `reset` run only when typed in a console. The PIN is stored as a PBKDF2-SHA256 hash (310,000 iterations) in `approval-pin.json` next to the `proposals` folder, never in plain text. 5 wrong PINs (control page or CLI) lock approvals for 15 minutes. If "last changed" shows a time you didn't change it, someone else did: reset it and set a new one. `--dir` points at the data folder (default `LACERTE_HTTP_DATA_DIR`, else `%APPDATA%\lacerte-mcp`).

### `lacerte-mcp update`

Keeps the install current with what is published on GitHub. A new version exists once a `v*` tag is pushed and the Release workflow has attached `LacertMCP-v<x.y.z>.zip`.

| Flag | Type | Default | Purpose |
| --- | --- | --- | --- |
| `--check` | bool | `false` | Only report; exit `2` if an update is available. Changes nothing. |
| `--tag` | string | latest | Install a specific release (`0.2.1` or `v0.2.1`); allows downgrades. |
| `--force` | bool | `false` | Reinstall even when already current. |
| `--reset-field-map` | bool | `false` | Take the release's field-access map as-is instead of merging in the entries built on this PC. |
| `--allow-running` | bool | `false` | Swap while a `LacertMCP.Server.exe` the launcher didn't start (a stdio server) runs from this install; restart that host right after. |
| `--install-dir` | path | the install this CLI runs from | Install root (the folder holding `server\` and `cli\`). |
| `--repo` | owner/name | `RealDealCPA-VR/LacertMCP` | Where releases come from. |
| `--schedule` | `daily` \| `off` | — | Add / remove the per-user scheduled task **LacertMCP auto-update**. |
| `--at` | HH:mm | `03:00` | Time of day for `--schedule daily`. |

How a release install is updated:

0. If `.update-pending` is in the install, an earlier update was interrupted mid-swap (console closed, reboot, power loss). Its backup is restored first (logged in `update.log`), then the update carries on normally.
1. The latest release is looked up (prereleases such as `v0.3.0-rc.1` only with `--tag`) and exactly `LacertMCP-v<version>.zip` is downloaded to `%TEMP%`. Its size and SHA-256 are checked against the values GitHub publishes, and the zip is checked for the `server\` + `cli\` shape. Nothing in the install changes until all of that passes.
2. If `install-http.ps1`'s Startup launcher runs this install, the launcher loop and the server it started are stopped; a server it didn't start (a stdio server under Claude Desktop), with or without the launcher, makes the update refuse unless `--allow-running` is passed. If the launcher or its server can't be stopped (it was started elevated), the update stops here, changes nothing and starts no second launcher: sign out of Windows and back in, then retry.
3. `server\`, `cli\` and `dumper\` are copied to `backups\v<old>-<time>\` (the newest 3 are kept, by the time in the folder name), then swapped. This PC's writable-field map is merged into the release's per entry (the installer uses the same rule): entries built here by the dumper or `field-access set`, and entries the release doesn't have, are kept; curated entries (`source` `sdk-pdf` / `spec`) come from the release, so a corrected classification arrives. Files Windows has locked are renamed to `*.old-update` and deleted next run. If anything fails, the backup is put back.
4. The new server must report the release's version, the launcher is restarted through Explorer (as at logon: the update console's environment, rights and priority don't carry over) and `/healthz` is polled for up to 45 s. If the version is wrong or the server doesn't answer, the backup is restored and restarted, and `update.log` records `rolled back to v<old>`; exit 1. One exception: if the server was not answering before the update either, the new version is kept (exit 2) and the output points at `lacerte-mcp doctor`, so a server that can't start can still be fixed by updating. A PC on v0.2.10 or earlier whose updates keep rolling back: see README, "`lacerte-mcp update` keeps rolling back" (re-run the release zip's `install-http.ps1` as Administrator; settings and the AppID are kept). Every run, including failures and refusals, adds a line to `update.log` in the install folder.

The `--schedule daily` task runs as you, only while you're signed in, without elevation. If the PC was asleep or off at the set time, it runs as soon as you're signed in again.

From a git working copy, the same command fast-forwards the current branch to its upstream and prints the rebuild command instead.

Exit codes: **0** updated or already current; **1** failed or refused; **2** `--check` found an update.

---

## 10. Environment variables

Resolved at process startup unless otherwise noted. Live in your MCP host's `env` block (Section 6) or in a `.env` file copied from `.env.example`. New env vars must be documented in README + `.env.example` + this manual — keep the trio in lock-step.

| Var | Required? | Default | Purpose |
| --- | --- | --- | --- |
| `LACERTE_LIVE` | one of LIVE / SIMULATION required | unset | `1` enables live SDK on Windows. |
| `LACERTE_SIMULATION` | one of LIVE / SIMULATION required | `1` off-Windows | `1` forces simulation regardless of platform. |
| `LACERTE_DATA_PATH` | advisory | unset | Quoted in ODBC-error remediations and probed by `lacerte-mcp doctor`. **NOT** auto-applied to session context — every session must still call `lacerte_set_context`. |
| `LACERTE_DEFAULT_TAX_YEAR` | recommended | unset | Tax year the server signs in for, and the year `lacerte_set_context` uses when it omits one. Unset: sign-in uses the newest Lacerte year installed under `LACERTE_DATA_ROOT`. Written by `install-http.ps1` (`-DefaultTaxYear`). |
| `LACERTE_CLI_READ_SECONDS` | optional | `120` | CLI only: seconds one read of Lacerte's data by `map-diff snapshot` or `detail-restore plan / apply` may take before the command stops (10..3600; `0` = no limit). Since v0.2.22 a read during which the Lacerte driver asks for a sign-in stops at once with "not signed in" (exit 4); since v0.2.23 that includes Intuit's `AccountServer` "Sign In" window (closed again), and a read doesn't start while one is already open. The server's sign-in doesn't carry over to these commands: run `lacerte-mcp login`, then retry. The control page row "CLI sign-in (lacerte-mcp)" and `doctor` show it. |
| `LACERTE_SIGNIN_TIMEOUT_SECONDS` | optional | `60` | Seconds the server waits for one Lacerte sign-in call (10..600) before it gives up with "No live Intuit sign-in: run `lacerte-mcp login`". |
| `LACERTE_AUTO_SIGNIN` | optional | on | Always-on server: start `lacerte-mcp login` on the desktop when there is no live Intuit sign-in (at most every 30 minutes) or under 4 hours are left (at most hourly). `0` turns it off. |
| `LACERTE_APP_NAME` | recommended | `LacerteMCP` | Friendly name in the SDK consent dialog. |
| `LACERTE_APP_ID` | runtime read-only | from Credential Manager | Source of truth is Windows Credential Manager (set via `lacerte-mcp register`). Used only as an emergency override; remediation strings call out this case. |
| `LACERTE_DATA_ROOT` | optional | `C:\Lacerte` | The folder that holds Lacerte's `{YY}TAX` folders, or several separated by `;` when Lacerte keeps return types in different places (e.g. `\\FileSrv\Office Files\TAX DATA;C:\Lacerte`): the server only opens client data under them, and `lacerte_list_datapaths` scans them. On a file-server setup it is the network path; `lacerte-mcp data-root` compares it with Lacerte's own settings (README, "Lacerte data on a file server"). |
| `LACERTE_DEBUG_WIRE` | optional | `0` | `1` logs COM + SQL to `logs/lacerte-YYYYMMDD.log`. Secrets redacted (disk scope — broader than wire scope). |
| `LACERTE_DEBUG_LOG_PATH` | optional | `./logs` | Override the log directory. |
| `LACERTE_DEBUG_LOG_MAX_BYTES` | optional | unset | Per-file size cap for log rotation. |
| `LACERTE_DEBUG_LOG_MAX_DIR_BYTES` | optional | unset | Whole-directory size cap. |
| `LACERTE_DEBUG_LOG_RETENTION_DAYS` | optional | unset | Per-day retention for log rotation. |
| `LACERTE_DEBUG_LOG_RESULT_SAMPLE` | optional | unset | Number of sample rows to record for large result arrays. |
| `LACERTE_DEBUG_LOG_FULL_RESULTS` | optional | `0` | `1` disables result summarization in the wire log. |
| `LACERTE_LOG_LEVEL` | optional | (host default) | Operator-tunable host log verbosity (parsed via `LogLevelEnv`). |
| `LACERTE_HEARTBEAT_SECONDS` | optional | `30` | Heartbeat JSON write cadence to `%TEMP%/lacerte-mcp-heartbeat-{pid}.json`. `0`, a negative value, or an **unparseable** value disables the writer; values above **86400** (24h) are clamped down to 86400 (an over-clamp value would otherwise overflow `Task.Delay`). External watchers enumerate `lacerte-mcp-heartbeat-*.json` and read file mtime + JSON to check liveness + 24h-auth state without speaking MCP. |
| `LACERTE_BULK_WRITE_MAX` | optional | `500` | Per-call entry cap shared by `lacerte_field_write_bulk` **and** `lacerte_detail_write_bulk`; exceeding throws 9020. |
| `LACERTE_BULK_CREATE_MAX` | optional | `100` | Per-call entry cap on `lacerte_client_create_bulk` (creates are heavier than field writes); exceeding throws 9020. |
| `LACERTE_HTTP_SESSION_IDLE_HOURS` | optional | `24` | Always-on server only. Hours an idle agent connection is kept (1–720). A call on a closed connection gets HTTP 404 "Session not found" with the reason; the client must start a new session. |
| `LACERTE_HELD_CHECK_SECONDS` | optional | `15` | While Lacerte runs on the Lacerte PC, seconds a one-row check read may take before a read fails with 9207 DataHeldByLacerte; `0` turns the check off. |
| `LACERTE_READ_TIMEOUT_SECONDS` | optional | `120` | Seconds one live ODBC read may take before it fails with 9206 DataReadTimeout (a network share that stops answering, or a file Lacerte holds). |
| `LACERTE_RECENT_LOG_CAPACITY` | optional | `256` | In-process WireLog ring capacity (clamped 16..4096). |
| `LACERTE_ALLOW_UNC` | optional | unset | `1` permits network (`\\server\share`) dataPaths in `lacerte_set_context`, **only under `LACERTE_DATA_ROOT`** (no root set: refused with 9013). A path on a mapped drive (`B:\...`) is checked as its network path. `install-http.ps1` and `lacerte-mcp data-root --set` write it for a network data root. |
| `LACERTE_IDEMPOTENCY_PERSIST` | optional | on | Idempotency-cache disk persistence (replay protection across restarts) is **default ON** — the safer posture for duplicate-write protection. Only the **exact string `0`** disables it (`"false"`/`"off"` leave it enabled; the startup validator warns on such values). |
| `LACERTE_IDEMPOTENCY_PERSIST_PATH` | optional | `%APPDATA%/lacerte-mcp/idempotency-cache.json` | Override the persistence path. |
| `LACERTE_SIM_EXPIRED` | testing only | unset | `1` simulates an expired 24h auth session. |
| `LACERTE_LIVE_DETAIL_WRITES` | optional | unset (off) | `1` enables live detail-row writes through the Lacerte ODBC driver (separate worker process, per-client snapshot before the first write, read-back after each). Leave off until the REGRESSION_CHECKLIST "FP-2 live items" pass on the Lacerte PC; while off, live detail writes return 9202. |
| `LACERTE_ALLOW_SDK_CREATE` | optional | unset (off) | `1` allows real live client creates. Off: `lacerte_client_create` and `lacerte_client_create_bulk` are refused with 9025 ClientCreateDisabled (dry runs and simulation still work), because on TY2025 the clients the SDK created did not show in Lacerte and cannot be removed. Only the exact string `1` turns it on. |
| `LACERTE_REQUIRE_APPROVAL` | optional | unset (off) | `1` refuses real writes from `lacerte_field_write`, `lacerte_update_return`, `lacerte_detail_write` and their bulk forms (9023; dry runs still work): data reaches a return only through an approved proposal. Set by `install-http.ps1 -RequireApproval`. |
| `LACERTE_DETAIL_SNAPSHOT_DIR` | optional | `%APPDATA%\lacerte-mcp\detail-snapshots` | Absolute folder for pre-write detail-row snapshots (taxpayer data; not cleaned up automatically). |
| `LACERTE_MCP_FORCE_FILE_STORE` | testing / dev | unset | `1` bypasses Windows Credential Manager and uses the file-based AppID store at `%APPDATA%\lacerte-mcp\config.json` (auto-on off-Windows). |
| `LACERTE_PARITY_RECORDING` | testing only | unset | Path to recorded parity JSON consumed by the `BothModesData` test harness. |

> ODBC connections are DSN-less — `ConnectionStringBuilder` composes them from driver + datapath + module + year, so no `LACERTE_DSN` env var is honored or needed. The `LacerteDSII` DSN name is only probed by `lacerte-mcp doctor` as an install-sanity check; it is not used at runtime.

The idempotency-cache TTL is **24 hours**, hard-coded as `IdempotencyTtl` in `LacerteSessionManager.cs:221` — there is no env var to tune it today.

---

## 11. Common workflows

Each workflow is a numbered step-by-step with the actual tool calls. Paste the natural-language prompts to your MCP host; the LLM picks the right tools.

### Workflow A — Onboarding a new client from intake notes

Prefer the `lacerte_client_intake` prompt (Section 8) — type `/lacerte_client_intake` in Claude Desktop and the LLM follows the canonical script. Manual version:

1. **Verify session.** Ask: *"Show the Lacerte session status."* → `lacerte_session_status`. Confirm `isRegistered: true` and a non-null `context`. If `nextSteps` carries a remediation, follow it first.
2. **Set context.** Ask: *"Switch to 2024 Individual at `C:\Lacerte\24Tax\IData`."* → `lacerte_set_context(dataPath, taxYear=2024, module="I")`.
3. **Create the client.** Ask: *"Create a new client SMIT, taxType 1040, first name John, last name Smith, email john@example.com."* → `lacerte_client_create({ clientId: "SMIT", taxType: "1040", firstName: "John", lastName: "Smith", emailId: "john@example.com" })`. Capture the returned `clientNumber`.
4. **Seed core fields** via `lacerte_field_write` with distinct per-field idempotency keys: `intake-SMIT-C1_1`, `intake-SMIT-C1_3`, etc. Reusing one key across fields triggers `9102 IdempotencyConflict`.
5. **Seed detail rows** (W-2, 1099, dependents) via `lacerte_detail_write`. Required fields: `clientNumber, series, code, amount, description`. **Pass `idempotencyKey`** — otherwise a transport retry appends duplicates.
6. **Verify the roster.** Ask: *"List the clients in this context."* → `lacerte_client_list` and confirm the new ClientNumber appears.

### Workflow B — Bulk-updating an address field across many clients

Prefer the `lacerte_field_write_bulk` prompt. Manual version:

1. `lacerte_session_status` → confirm registered + correct context.
2. **Sanity-check the field is writable.** `lacerte_field_access_map(module="I", table=1, taxYear=2024)`. The target field must appear in `writable` (access `ReadWrite` and a recorded Lacerte screen and label). **STOP if** it is not there: absent, `readWriteWithoutLabel`, or any of `Unknown / ReadOnly / Hidden / NotExposed / NotSupported`. Check each value against its `maxLength` and `dataType` before the dry run.
3. **Build the target client list.** Either an explicit `[clientNumber...]` from the operator, or via `lacerte_client_list` with a filter.
4. **Dry-run preview of the first 3.** Call once with:
   ```json
   { "name": "lacerte_field_write_bulk",
     "arguments": {
       "table": 1,
       "entries": [
         { "clientNumber": "1001", "field": "C1_5", "value": "100 Main St" },
         { "clientNumber": "1002", "field": "C1_5", "value": "100 Main St" },
         { "clientNumber": "1003", "field": "C1_5", "value": "100 Main St" }
       ],
       "dryRun": true,
       "continueOnError": false,
       "idempotencyKey": "addr-batch-2024-q4-preview"
     } }
   ```
5. **Inspect `perItem[]`.** If any row's `success` is false (or `statusCode` non-Success), STOP. Report the failed clientNumber + structured error.
6. **Real write.** Same call shape with the full `entries` array, `dryRun: false`, and the commit prefix (`"addr-batch-2024-q4"`, dropping the `-preview` suffix; since v0.2.20 the preview's prefix would work too, because a dry run is not cached). Previewed rows are NOT skipped on the commit; every row in the commit array is written for real.
7. **Verify a sample.** Pick 3 random successful rows from `perItem[]` and call `lacerte_client_read` for each; confirm the new value. To RETRY a failed commit, reuse the **same** commit prefix — succeeded rows replay from cache; failed/skipped rows re-execute.

### Workflow C — Reviewing e-file status across your firm

Two flavors. For one tax year + module, use the `lacerte_review_ef_status` prompt. For the whole firm:

1. `lacerte_firm_dashboard` — one call, fans out across every `(taxYear, module)` tuple under `LACERTE_DATA_ROOT`. Returns per-tuple client counts + EF-status histogram + latest StatusDate watermark, plus a firm-level rollup.
2. **Drill down to Rejected returns.** For the tuple with the most rejections, ask: *"Switch context to {dataPath, taxYear, module} and list the rejected e-files."* → `lacerte_set_context` + `lacerte_ef_status`. Filter rows where `Status == "Rejected"`.
3. **Per-client triage.** For each Rejected row, `lacerte_detail_read(clientNumber=ef.ClientId)` to surface rejection reason fields.
4. **Flag stale Pending/Transmitted.** Anything with `StatusDate > 72h` ago is "stale, escalate."

For the polling cadence, pass `sinceUtc` to either `lacerte_firm_dashboard` or `lacerte_ef_status` so each cycle returns only the delta since the last poll.

### Workflow D — Pre-filing readiness check

1. Set context to the client's `(dataPath, taxYear, module)` — the rule catalog covers modules I, P, C, and S.
2. `lacerte_pre_filing_check(clientNumber="1001")` — returns `{ readiness, passed, blockers[], warnings[], checkedRules[], skippedRules[] }`. On entity modules, Individual-only rules appear in `skippedRules` with a not-applicable reason rather than silently passing.
3. If `readiness == "blocked"`, fix every entry in `blockers[]` via the appropriate write tool, then re-run.
4. If `readiness == "warn"`, decide whether to address the warnings or proceed. Pass `severity="strict"` to promote warnings to blockers.
5. If `readiness == "unsupported-module"` (modules R/T/N/B), the module has no rule catalog yet — surface readiness manually via `lacerte_client_read` / `lacerte_table_read` / `lacerte_detail_read`.

### Workflow E — Year-over-year client comparison

1. Set context to the client's "current year" `(dataPath, taxYear, module)`. The dataPath must follow `{root}\{YY}Tax\{Module}Data` — flat-share layouts surface an actionable error.
2. `lacerte_year_over_year(clientNumber="1001", fromYear=2023, toYear=2024, scope="all")` — returns only changed/delta rows.
3. For deeper detail comparisons, pass `scope="detailTotals"` with custom `seriesIds`.
4. (Or: `lacerte_diff_clients(client1Number, client2Number)` — for same-context comparisons, e.g. spousal returns.)

### Workflow F — Debugging a failed write via cid + recent_log

1. The write returns:
   ```json
   { "success": false, "statusCode": 9012, "statusName": "UnknownFieldAccess",
     "origin": "synthetic", "cid": "a1b2c3d4", "remediation": "..." }
   ```
2. **Immediate self-diagnosis** — call `lacerte_recent_log(cid="a1b2c3d4", limit=50)`. The ring is always-on (independent of `LACERTE_DEBUG_WIRE`). You get the causal chain for that one call.
3. **Disk-log forensics** — if `LACERTE_DEBUG_WIRE=1`, grep `logs/lacerte-YYYYMMDD.log` (resolved path is on `lacerte_session_status.wireLogPath`) for `"cid":"a1b2c3d4"`. Disk scope is broader; SSN/EIN/email/address columns are scrubbed there but operator-actionable strings survive.
4. **Field-history audit** — `lacerte_field_history(clientNumber, field)` reads the WireLog JSONL records for outer `op="WriteField"` entries on that pair (requires `LACERTE_DEBUG_WIRE=1`).
5. **Cache state probe** — for 9102 conflicts near eviction pressure, call `lacerte_cache_state` to inspect `idempotency.count/cap/nearCap/peakCount`.

### Workflow G — Enabling a field and hot-reloading the field-access schema

When you fix `UnknownFieldAccess (9012)` by adding a field, do **not** restart the server (that invalidates the Intuit 24h auth ticket). (The automatic builder, `LacertMCP.FieldAccessDumper.exe --live`, is not implemented yet.)

1. Confirm in Lacerte that the field is an input field, then run `lacerte-mcp field-access set --module <X> --table <N> --field <F> --access ReadWrite` — it writes the entry into the server's `Schema/FieldAccessMap/base/` shard.
2. From your MCP host, call `lacerte_reload_schema` — drops the in-process caches. Returns `{ modulesReloaded, overlaysReloaded, schemaRoot }`.
3. Re-attempt the write that failed with 9012. The next field-write or lookup lazily repopulates the cache from disk.

The cached AppID + 24h auth ticket are preserved across the reload.

### Workflow H — Preparing an 1120 / 1120-S / 1065 / 1041 return

What it takes, and what is in place:

1. **Map the fields once, on the Lacerte PC.** Claude may only write fields and detail codes listed in the verified field dictionary (`lacerte_field_dictionary`). The release ships the Individual taxpayer first name (`C1_2`, TY2025) and, since v0.2.24, the W-2's wages, Social Security wages and Medicare wages (Series 11 Codes 3, 5 and 7, TY2025); everything else is recorded on the PC. The recorded files are encrypted for your Windows account since v0.2.32: after recording, run `lacerte-mcp dictionary export --out <file>` and keep that password-protected copy somewhere else (README, "Field dictionary files"). Build them with a test client:
   - `lacerte-mcp map-diff snapshot --data-path <folder> --year <yyyy> --module <C|S|P|F> --client <number> --out before.json`
   - In Lacerte, enter ONE known value on ONE input screen (e.g. gross receipts 12345) and close the client.
   - `lacerte-mcp map-diff snapshot ... --out after.json`, then `lacerte-mcp map-diff compare --before before.json --after after.json` to see what changed.
   - `lacerte-mcp map-diff record --before before.json --after after.json --id 1120.gross_receipts --concept "Gross receipts or sales" --form 1120 --line 1a --expect 12345 --screen "<the Lacerte screen>" --label "<the field's label>"` saves the mapping, with the screen, the label and the field's width. Lacerte's own bookkeeping rows and the columns it sets itself are left out by themselves. When one entry changes several detail rows (one W-2's wages go into codes 3, 5 and 7), add `--code <series>:<code>` for the row you typed in: Lacerte's Help (F1) on the field shows its code ("Screen 10; Code 3"; the screen number is not the series). Otherwise it is refused unless exactly one cell or detail row changed. A detail row's Prefix (the form's instance: W-2 #1, #2) is not recorded, so the entry applies to every instance (since v0.2.19).
   - Since v0.2.29: `snapshot` refuses while the client is open in Lacerte (Lacerte saves some rows only when the client is closed; `--allow-open` only for a lock file left behind, which you never delete), and `--out before` writes `before.json`. `record --data-type decimal` is for a number that isn't money (an exchange rate, or a rate Lacerte stores as a fraction such as 0.01234; say which in `--notes`); `percent` is percentage points (23 for 23%). `record --expect-file <file>` takes the value from a file when it has a line break (a Ctrl+E heading).
   - Since v0.2.30: `lacerte-mcp map-diff record-batch --rows rows.json --before before.json --after after.json` records every value typed between two snapshots in one call, from a JSON list with one object per field (keys as `record`'s options). It lists the rows it refuses and records the rest. Format: `Schema/FieldDictionary/README.md`.
   - Ask Claude to call `lacerte_reload_schema`. Recorded entries survive `lacerte-mcp update` and installer re-runs. Copy them into the source tree to ship them in a release.
2. **Client-level fields** listed in the dictionary become writable under the SDK manual's range rules (a literal access-map entry or year overlay still wins), and only with a recorded Lacerte screen and label (else 9026). A value longer than the field's width, or not a number for an amount field, is refused before anything is sent (9027).
3. **Amounts (detail rows)** need live detail writes switched on: after the REGRESSION_CHECKLIST "FP-2 live items" pass, re-run the installed version's `install-http.ps1 -LiveDetailWrites`, by its full path from that version's unzipped release (remembered in install.json; it sets `LACERTE_LIVE_DETAIL_WRITES=1`). Even then the server writes only Series/Code listed in the verified dictionary (else 9012). Each client's detail rows are snapshotted before the first write, every write is read back, and a row that may have landed locks its idempotency key so a retry can never append a duplicate. Bulk detail writes need the `previewToken` from a passing dry run of the same entries. To undo the MCP's own rows for a client, use `lacerte-mcp detail-restore plan --journal <file>` then `apply --journal <file> --confirm` (journals sit next to the backups; `detail-restore list` shows them). Rows entered in Lacerte are never touched; try restore on a TEST client first.
4. **Claude prepares the return as a proposal** with the `lacerte_entity_return_entry` prompt (returnType 1120, 1120S, 1065 or 1041). It stops when the dictionary has no mappings. Otherwise it builds a proposal: every mapped value with its source document, page and box, its reasoning and a confidence; every line dry-run validated; unmapped lines listed for hand entry; questions for you. Then it submits the proposal and tells you its id. Nothing is written yet.
5. **You review and approve.** First, once, set your approval PIN on the Lacerte PC: `lacerte-mcp approval-pin set`. On the control page open **Proposals**, review each line beside its source, reject any you disagree with, then check "Entries go into: client … · name · form year · folder", type the client number and your PIN, and approve; or send it back with a note. On the Lacerte PC the same is `lacerte-mcp proposal show <id>` then `lacerte-mcp proposal approve <id> --confirm`. Claude can't approve and never asks for your PIN. To make proposals the only way agents can write, re-run `install-http.ps1 -RequireApproval`.
6. **Commit.** Claude commits the approved proposal (`lacerte_proposal_commit`), or you press Commit on the control page. The commit first re-reads the client and writes nothing if it isn't the return you approved. Only approved lines are written, each read back. If a detail line is marked Uncertain, check the client's detail rows in Lacerte and resolve it; then commit again. Claude finishes with `lacerte_pre_filing_check`.
7. Close and reopen the client in Lacerte to see the changes; Lacerte computes the forms. Enter the manual items. Filing stays in Lacerte.

### Workflow I — Preparing a 1040 return

The setup is the same as Workflow H steps 1–3 (map the fields for module I with `map-diff`, switch on live detail writes after the live checks) and the approval is the same as steps 5–7. What differs is how Claude prepares the proposal, with the `lacerte_individual_return_entry` prompt:

1. **Give Claude the client's documents** (W-2s, 1099s, 1098s, K-1s, organizer pages, last year's return) and name the client and tax year. Example: "Prepare the 2024 return for Robert Brown from these documents."
2. **Claude lists the documents and asks you whether the list is complete.** Each document is listed with its type, payer, owner (taxpayer, spouse or joint) and tax year. A document for another year or another person is not entered. If last year's folder exists, Claude compares against last year and asks about anything that had a document then and has none now.
3. **Claude builds the proposal.** One line per box per document, with the figure as printed, the payer's name as the description, and the source page and box. It doesn't add or net amounts; Lacerte does the math.
4. **Judgement calls come to you as questions**: filing status, dependents, whether income is Schedule C, Schedule E or other income, home office and vehicle method, estimated payments with no record, conflicts between the organizer and a form.
5. **Hand-entry items are listed**: anything unmapped, long 1099-B transaction lists (use Lacerte's own import), depreciation and assets, carryovers, anything Claude couldn't read with confidence.
6. **Coverage check.** Before submitting, Claude shows a table of every document and what was done with it, so nothing goes unentered without you seeing it.
7. **You approve, Claude commits** (Workflow H steps 5–6). Afterwards Claude runs the pre-filing check and a year-over-year comparison and points out large changes.
8. **In Lacerte**: reopen the client, review Lacerte's diagnostics and the refund or balance due, and enter the manual items. Claude can't see calculated results and won't state a refund.

Full SSNs, bank and account numbers are never repeated in Claude's reasoning, excerpts or chat; only the last 4 digits.

---

## 12. Error reference

Every tool returns either `{ success: true, result, cid }` or `{ success: false, statusCode, statusName, severity, userMessage, remediation, origin, context?, cid }`. The `origin` discriminator separates SDK-origin codes (operator fixes something in Lacerte) from synthetic codes (operator fixes the MCP call):

- `"sdk"` — codes 0..204. Real Lacerte SDK TAPIStatus (0..28) or TPSDKStatus (200..204). Look up in Intuit's SDK docs; remediation is typically operator-side.
- `"synthetic"` — codes 9001..9299. Minted by this MCP **before** any SDK call (pre-flight validation 9001-9099, auth lifecycle 9100-9199, COM bridge/runtime 9200-9299). Remediation is typically MCP-side (fix tool args, flip a server config flag, or run a CLI command).

Call `lacerte_return_codes` for the live catalog with names, severities, user messages, and remediation strings.

### TAPIStatus 0-28 (SDK general)

Source: `src/LacertMCP.Server/Errors/StatusCodes.cs`.

| Code | Name | Severity | When it fires | Recommended action |
| --- | --- | --- | --- | --- |
| 0 | Error | error | Generic SDK error with no further detail. | Re-run with `LACERTE_DEBUG_WIRE=1`; check Windows Event Viewer for SDK traces. |
| 1 | Success | success | OK. | None. |
| 2 | DBFNotAccessable | error | DBF file missing, locked, or unreachable. | Confirm `LACERTE_DATA_PATH` exists and is read/write; close the file in Lacerte if open exclusively. |
| 3 | CodeBaseError | error | DBF index is corrupt. | Lacerte → File → Repair Indexes for the affected module/year. |
| 4 | OutOfIndex | error | Pre-TY21 row number doesn't exist. | Re-query the table or switch to the TY21+ `UpdateTaxReturn` path (keyed by ClientNumber). |
| 5 | DBNotSupported | error | Table not supported for this module/year. | Check `lacerte_list_modules`. |
| 6 | NotImplemented | error | SDK doesn't implement this operation. | File with Intuit. |
| 7 | NotExposed | error | Field exists in DBF but SDK refuses to expose it. | Remove the field from the request payload. |
| 8 | ExposedForRead | warning | Field is read-only. | Use a read tool, not a write tool. |
| 9 | ExposedForWrite | warning | Field is write-only. | Don't try to read this field. |
| 10 | ExposedForReadWrite | warning | Field supports read+write. | None — informational. |
| 11 | VersionBlocked | error | Lacerte/SDK build too old. | Upgrade Lacerte; or set `LACERTE_DEFAULT_TAX_YEAR` to a supported year. |
| 12 | DuplicateClient | error | ClientID already exists for this tax year/module. | Pick a different clientId, or `lacerte_client_read` the existing record. |
| 13 | LengthExceeded | error | A field value is too long (clientId > 8 chars is the most common cause). | Trim; clientId must be ≤ 8 alphanumeric chars. |
| 14 | TaxModuleMismatch | error | Connection's ReturnType doesn't match the module character of the addressed DBF. | Re-call `lacerte_set_context` with the correct module. |
| 15 | DetailCreationError | error | Failed to create the per-client detail file for a new client. | Verify disk space + write permission on the datapath. |
| 16-23 | DB1Error..DB8Error | error | Table-specific DBF I/O error. Context carries `{expectedDbf, dataPath}`. | Run Lacerte → File → Repair Indexes for the affected module/year. |
| 24 | InValidClientName | error | Token failed validation — clientId character whitelist, single-char module code, OR a required name field missing. Reused for three gates. | Read `context.reason` and `context.field/module` for the specific rule. Common: clientId must match `^[A-Z0-9]+$` (no spaces, hyphens, or apostrophes); module must be one of I/C/P/S/F/R/T/N/B; firstName/lastName/emailId required for `lacerte_client_create`. |
| 25 | InValidTaxYear | error | Tax year < 2018 or not installed. | Set `LACERTE_DEFAULT_TAX_YEAR >= 2018`, or install the Lacerte module for that year. |
| 26 | FieldNotSupported | error | Field name doesn't exist in this module/year's schema. | Cross-check `lacerte_field_access_map`. |
| 27 | InValidSubClientID | error | `subClientId` must be > 0 for DATA2/4 writes. | Pass a positive integer subClientId. |
| 28 | InValidStateAbbrev | error | `stateAbbrev` required and must be a valid 2-letter code for DATA3/4 writes. | Pass the 2-letter postal code (e.g. CA, NY). |

### TPSDKStatus 200-204 (SDK registration)

| Code | Name | Severity | When it fires | Recommended action |
| --- | --- | --- | --- | --- |
| 200 | ConsentDenied | error | Operator declined consent in the Lacerte registration dialog. | Re-run `lacerte-mcp register` and click Accept. |
| 201 | AccessGranted | success | Registration succeeded. | None. |
| 202 | RegVersionBlocked | error | Lacerte/SDK below the minimum version. | Upgrade Lacerte, then re-run `lacerte-mcp register`. |
| 203 | NotSignedIn | error | No active Intuit login or 24h ticket expired. The one-time consent is still valid. | Run `lacerte-mcp login`. Fall back to `lacerte-mcp register` if `login` reports the AppID is unknown. |
| 204 | LacerteTaxSetupRequired | error | Lacerte for the tax year that was asked for isn't installed or hasn't finished first-run setup. The message names the year(s) tried. | Install Lacerte for that year and open it once, or sign in for an installed year (`register --tax-year <yyyy>`; `LACERTE_DEFAULT_TAX_YEAR` for the server). |

### Synthetic 9001-9299 (MCP-side)

Source: `src/LacertMCP.Server/Errors/SyntheticStatusCodes.cs`.

| Code | Name | Range | When it fires | Recommended action |
| --- | --- | --- | --- | --- |
| 9001 | FieldIsReadOnly | preflight | Caller tried to write a ReadOnly/Hidden/NotExposed/session-readOnly field. | Remove the field; or use the corresponding read tool. |
| 9002 | ClientIDTooLong | preflight | `clientId` > 8 chars or contains a disallowed character. | Trim to ≤ 8 alphanumeric. |
| 9003 | TaxYearTooOld | preflight | Tax year < 2018. | Pass `taxYear >= 2018`. |
| 9004 | StateAbbrevRequired | preflight | DATA3/4 write without `stateAbbrev`. | Pass a 2-letter `stateAbbrev`. |
| 9005 | SubClientIDRequired | preflight | DATA2/4 write without `subClientId`. | Pass a positive integer `subClientId`. |
| 9006 | AppNotRegistered | preflight | A read/write tool called before `lacerte-mcp register`. | Run `lacerte-mcp register` on the Lacerte box; restart the MCP server. |
| 9007 | LoginExpired | preflight | 24h Intuit auth ticket lapsed (proactive probe). | Run `lacerte-mcp login`; restart the MCP server. |
| 9008 | DetailWriteInvalid | preflight | `lacerte_detail_write` failed client-side validation. | Fix the failed field per the validation message. |
| 9009 | ContextNotSet | preflight | Read/write tool called before `lacerte_set_context`. | Call `lacerte_list_datapaths` + `lacerte_list_modules` + `lacerte_set_context`. |
| 9012 | UnknownFieldAccess | preflight | Field not in access map. | In-session: call `lacerte_field_access_map`. Permanent fix: operator confirms the field in Lacerte, runs `lacerte-mcp field-access set ... --access ReadWrite`, then `lacerte_reload_schema`. |
| 9013 | InvalidDataPath | preflight | dataPath failed validation (relative, `..` traversal, control chars, a network path without `LACERTE_ALLOW_UNC=1` or outside the data root, outside `LACERTE_DATA_ROOT`), or (live, round 6) it is not the folder Lacerte uses for that return type and year (an old copy). `context.reason` says which. | Call `lacerte_list_datapaths` and pass one of its `rows` paths with `lacerteUses: true`. If Lacerte's own folders (`configured`, `inUse`) are outside the data root, ask the operator to run `lacerte-mcp data-root --from-lacerte` on the Lacerte PC. |
| 9014 | TaxYearTooNew | preflight | Tax year exceeds installed Lacerte coverage (above current year + 1). | Pass a `taxYear` at or before current calendar year. |
| 9015 | FieldWriteInvalid | preflight | `lacerte_field_write` `value` was not a JSON-serializable scalar. | Pass a scalar — string, number, bool, or null. Use `lacerte_detail_write` for multi-field row payloads. |
| 9016 | ContextMismatch | preflight | Caller-supplied `taxYear` or `readOnly` does not match active session context. | Re-set context OR drop the mismatching assertion. Do NOT re-set with the same value. Inspect `context.expectedTaxYear/actualTaxYear`. |
| 9017 | InvalidArgument | preflight | A tool argument failed validation. See `context.reason`. Since v0.2.21 also: a write tool got an argument its schema doesn't list (`context.unknownArguments`, `context.allowedArguments`); nothing ran. | Fix the argument per `reason` (for an unknown name, use the one from `allowedArguments`); do NOT change context/registration. |
| 9019 | LiveReplaceIndexUnsupported | preflight | `lacerte_detail_write` `replaceIndex` supplied in live mode. | Read existing rows, append corrected row, delete stale one via future `lacerte_detail_delete`. |
| 9020 | BulkBatchTooLarge | preflight | A bulk tool's entries exceed its cap (field/detail bulk: 500 via `LACERTE_BULK_WRITE_MAX`; create bulk: 100 via `LACERTE_BULK_CREATE_MAX`). | Split into ≤ `maxAllowed` chunks with a shared `idempotencyKey` prefix; or override the cap via the env var in `context.envOverride`. |
| 9021 | BulkBatchCountMismatch | preflight | `expectedCount` does not match `entries.Length`. | Inspect `context.expected/actual`; fix entries or update assertion. |
| 9023 | ApprovalRequired | preflight | A direct write tool was called for a real write while `LACERTE_REQUIRE_APPROVAL=1`. | Put the entry in a proposal (`lacerte_proposal_*`); a person approves it, then `lacerte_proposal_commit`. |
| 9024 | ProposalConflict | preflight | The proposal's status or version doesn't allow that step (editing a submitted proposal, committing one that isn't approved or changed after approval, a stale `--version`). | `lacerte_proposal_get` to see `status` and `state.blockers`; follow them. |
| 9026 | FieldNotIdentified | preflight | A field write to a field whose Lacerte screen and label are not recorded (dry run included). | Don't write it. Ask the operator to record it with `lacerte-mcp map-diff record ... --screen --label`; `lacerte_field_access_map` lists `writable`. |
| 9027 | ValueTooLong | preflight | The value is longer than the field's `maxLength`, or not a number for an amount / percent / integer field. Nothing was sent (dry run included). | Shorten it to `context.maxLength` characters or give a `context.dataType` value. |
| 9028 | ClientOpenInLacerte | preflight | Lacerte's lock file for the client (`{client}.{module}L{year digit}`, e.g. `ZZTEST3.IL5`) is next to the data: the client is open in Lacerte. Nothing was written (dry run included). | Ask the operator to close the client in Lacerte, then retry. If no one has it open, the operator opens and closes it once in Lacerte. Never delete Lacerte's files. |
| 9029 | FieldCalculatedByLacerte | preflight | A detail write where Lacerte calculates the amount on that form (its row's ImportSrc says `isCalculated`, e.g. a hand-entered W-2's Social Security and Medicare wages). A detail write only adds rows and ImportSrc is read-only, so it would put a second row next to Lacerte's. Nothing was written (dry run included). | Leave it when the document's amount equals `context.calculatedAmount`; otherwise it is the preparer's call: typing it in Lacerte stops the calculation for good (deleting the typed value later leaves 0 marked `isDeleted`). A new form instance (a Prefix with no rows) is not affected. |
| 9030 | FieldDeletedInLacerte | preflight | A detail write where someone deleted the amount on Lacerte's screen (its row stays with amount 0 and ImportSrc `isDeleted`, and Lacerte doesn't calculate it again), or where the row's ImportSrc is one this version doesn't know. A detail write only adds rows, so it would put a second row for the field next to it. Nothing was written (dry run included). | Leave it unless the preparer says otherwise; if it should be entered, the operator types it in Lacerte. A new form instance (a Prefix with no rows) is not affected. A typed row at the place is not refused: the write's `alreadyAtPlace` and `warning` report it. |
| 9025 | ClientCreateDisabled | preflight | A real live `lacerte_client_create` / `lacerte_client_create_bulk` while the server runs without `LACERTE_ALLOW_SDK_CREATE=1`. Nothing reached Lacerte. On TY2025 the clients the SDK created did not show in Lacerte and cannot be removed. | Ask the operator to create the client in Lacerte by hand, then `lacerte_client_find`. Do not retry. Set `LACERTE_ALLOW_SDK_CREATE=1` (and restart) only once Intuit says how to create a usable client. |
| 9101 | ReAuthRequired | auth | 24h Intuit auth ticket expired (reactive detection — NotSignedIn slipped past the proactive probe). | Run `lacerte-mcp login`. |
| 9102 | IdempotencyConflict | auth | Same idempotency key reused with a different payload fingerprint — different args, or a `lacerte_set_context` switch of dataPath/taxYear/module (the context triple is part of the fingerprint). Refused before anything is written. Since v0.2.20 a dry run neither stores nor conflicts with a key (before, a dry run followed by the real call under one key gave 9102). | Pick a fresh key, or replay the original payload byte-for-byte in the original context. |
| 9103 | InvalidAppId | auth | Supplied AppID failed bridge-boundary shape check. | Re-run `lacerte-mcp unregister` then `lacerte-mcp register`; or fix the `LACERTE_APPID` env var. |
| 9201 | BridgeUnavailable | bridge | Live mode requested but the .NET/COM bridge process didn't start or crashed. | Confirm Windows + SDK installed. Enable `LACERTE_DEBUG_WIRE=1`, restart, reproduce; grep the log for `cid`. |
| 9202 | SimulationOnly | bridge | Op available in simulation mode only; its live path is not wired yet (pre-TY21 row-number writes; detail-row writes, which the SDK performs only via its ODBC driver). | Run in simulation mode, or do the step in Lacerte; `context.reason` names the gap. |
| 9203 | InternalServerError | bridge | MCP server raised an unexpected exception — not an SDK error. | Capture `exceptionType` from context. Enable `LACERTE_DEBUG_WIRE=1`, reproduce, file an issue with the log block. |
| 9204 | DataDriverNotLoaded | bridge | The Lacerte ODBC driver could not load Lacerte's client-data component in the server (`[CLIDSI] (90) … COM class factory … 8007007e`). Not a missing table or client. | Restart Windows on the Lacerte PC (needed once after installing the Lacerte SDK), then `lacerte-mcp doctor`. Retrying before that gives the same answer. |
| 9205 | TableNotFound | bridge | A table the read needs does not exist for this client (for example a client with no per-client detail tables, `<ClientNumber>-Detail-SubClientInfo` and so on). An error, not an empty result; `context` has `table`, `tablesTried`, `reason`, `clientNumber`. Was `DBNotSupported` before v0.2.14. | Check the client with `lacerte_client_find` and `lacerte_client_check`: a client the SDK created may have no tables. If Lacerte shows and opens the client, report `tablesTried`. |
| 9206 | DataReadTimeout | bridge | A live ODBC read did not finish within `LACERTE_READ_TIMEOUT_SECONDS` (default 120): the data share may be slow or not answering, or Lacerte may hold the file. `context` has `dataPath`, `timeoutSeconds`. | Try once more in a minute. If it repeats, ask the operator to run `lacerte-mcp doctor` on the Lacerte PC ("Lacerte data path" row); for a slow share, raise `LACERTE_READ_TIMEOUT_SECONDS`. |
| 9208 | DataSignInRequired | bridge | Lacerte's data driver asked Intuit for a sign-in: an `AccountServer` "Sign In" window opened during the read, or was open when the read ran out of time (`context.signInWindows`, `context.waitedSeconds`). Nothing was read; this is not Lacerte holding the file. The window is left open and brought to the front (`context.broughtToFront`). Ask the operator to finish it on the Lacerte PC (or run `lacerte-mcp login` there, which brings it forward and waits), then try again. Don't retry in a loop. |
| 9207 | DataHeldByLacerte | bridge | Lacerte is open on the Lacerte PC (`context.lacerteRunning`) and a read of its data folder got no answer: a one-row check read in `LACERTE_HELD_CHECK_SECONDS` (default 15), the read itself, or an earlier read still waiting. Nothing was read. Ask the operator whether Lacerte can be closed there, then try again; `lacerte-mcp lock-check` records what holds the file. Never delete or edit Lacerte's files. |

### "When you see X, do Y" mapping

| Symptom | Likely code | Action |
| --- | --- | --- |
| Tool calls all fail right after install | 9006 AppNotRegistered | Run `lacerte-mcp register`. |
| Tool calls were working, now fail with auth-flavored error | 9007 LoginExpired / 203 NotSignedIn / 9101 ReAuthRequired | Run `lacerte-mcp login`. |
| Write returns "field is unknown" | 9012 UnknownFieldAccess | `lacerte_field_access_map` to confirm; then `field-access set` + `lacerte_reload_schema`. |
| Write returns `success: true` but Lacerte UI shows old value | none (UI staleness) | Close & reopen the client in Lacerte. The write actually landed; verify via `lacerte_client_read`. |
| Replaying a write returns success without going to the wire | (idempotency cache hit) | Expected. Different idempotency key needed for a genuinely-new operation. |
| Replaying returns 9102 | 9102 IdempotencyConflict | Different payload with the same key. Pick a fresh key OR replay the original payload byte-for-byte. |
| Bulk write rejected before any row runs | 9016 / 9020 / 9021 | Inspect `context.expected*/actual*`. |
| Detail write rejected in live mode for replaceIndex | 9019 LiveReplaceIndexUnsupported | Append + (future) delete pattern. |
| Live mode tools return "bridge unavailable" | 9201 BridgeUnavailable | Confirm Windows + 64-bit SDK; grep wire log for cid. |
| MCP server crashes / returns unexpected error | 9203 InternalServerError | Server-side bug — file an issue with the cid'd log block. |

---

## 13. Wire conventions cheat sheet

Canonical as of round 3 (P16). Enforced by `NamingConventionsTests.cs` (13 reflection-driven sentinels).

**Tool parameters (always camelCase):**

| Name | Type | Notes |
| --- | --- | --- |
| `taxYear` | int | Never `year`. |
| `stateAbbrev` | string ("" or 2-letter postal) | Never `stateAbbr`. |
| `fieldName` / `field` | string | `field` on single-write tools, `fieldName` on the bulk entry shape — but the bulk entry property is `Field` (canonicalized in P16-026). |
| `module` | string (length 1) | Never `char`. JSON binding sends `"I"` not `'I'`. |
| `clientId` / `emailId` / `subClientId` | string / string / int? | Microsoft acronym convention — `Id` mixed-case. Never ALL-CAPS `clientID`. |
| `dataPath` | string | Absolute path. |
| `dryRun` | bool | Default `false`. |
| `readOnly` | bool | Session-level flag in `lacerte_set_context`; per-call assertion in `lacerte_field_write_bulk`. |
| `idempotencyKey` | string? | Strongly recommended on writes. |

**Tool response envelopes** (outer always `{success:true, result:{...}, cid}` from `WrapToolHandler`):

- Collection key: `rows` (canonical). Legacy domain aliases (`clients`, `forms`, `subclients`, `states`, `stateSubclients`, `statuses`, `efStatuses`, `modules`, `datapaths`, `codes`) retained as v0.1 back-compat siblings; removed in v0.2.
- Counts: `total` (full-set size), `limit` (requested), `returnedCount` (actual page size — emitted on every paginated envelope; legacy `count` retained as a sibling until v0.2).
- Pagination: `hasMore`, `nextOffset`.
- `module` wire key: the single-character DBF code (`"I"`, `"C"`, ...) everywhere — on requests AND response envelopes (R6-18). Friendly names ride the separate `moduleName` key where surfaced (e.g. `lacerte_list_datapaths`).
- Mode strings: lowercase (`"sim"` / `"live"`, also `"simulation"` / `"live"` in `mode` field of session_status + health).
- Correlation ID: `cid` (8-hex AsyncLocal, also stamped in nested WireLog records).

**Error envelope** (when WrapToolHandler catches `LacerteSDKError`):

```json
{
  "success": false,
  "statusCode": 9012,
  "statusName": "UnknownFieldAccess",
  "origin": "synthetic",
  "severity": "error",
  "userMessage": "...",
  "remediation": "...",
  "context": { "...": "..." },
  "cid": "a1b2c3d4"
}
```

- `origin` ∈ `{"sdk", "synthetic"}` — disambiguates 28 SDK + 5 TPSDKStatus codes vs synthetic 9xxx.
- `severity` ∈ `{"error", "warning", "success"}` (lowercase).
- `userMessage` and `remediation` are **en-US only** (`DECISIONS.md` 2026-05-30 "Status messages are en-US only").
- `context` is a structured retry-hint dict. Redacted of true secrets (wire scope) before leaving the process.
- `cid` is the same 8-hex value used elsewhere on the response.

---

## 14. Best practices

**Pass `idempotencyKey` on every write.** Same key + same payload returns the cached result for up to 24 hours. Same key + different payload throws 9102. Without a key, a transport timeout + LLM auto-retry can append a duplicate detail row (catastrophic for W-2 / 1099 / dependents).

**Use `dryRun: true` to preview bulk operations.** `lacerte_field_write_bulk` honors dryRun per-row; pair with a 3-row preview before the real batch. The canonical bulk-write prompt enforces this.

**Set `readOnly: true` at the session level when you only want reads.** `lacerte_set_context(..., readOnly: true)` hard-blocks every write tool with 9001 before any side effect — ideal for review / triage sessions.

**Check `lacerte_session_status` before writes** to confirm registration and context. The response's `nextSteps[]` array preemptively surfaces "run lacerte-mcp register / call lacerte_set_context / lacerte-mcp login (auth expires in N min)" before you hit a 9006/9007/9009 error envelope.

**Use the `cid` in error envelopes to find log entries.** Every tool call gets an 8-hex correlation ID. Disk wire log: `grep "cid":"a1b2c3d4" logs/lacerte-YYYYMMDD.log`. In-process ring (always-on): `lacerte_recent_log(cid="a1b2c3d4")`.

**Prefer the bulk tools over a Python/JS loop of single calls.** `lacerte_field_write_bulk` (cap 500), `lacerte_detail_write_bulk` (shares the 500 cap), and `lacerte_client_create_bulk` (cap 100) each give you a single MCP round-trip, aggregated outcomes, positional per-row idempotency keys, and stop-on-first-error. Similarly, prefer `lacerte_client_query` over paging the full roster client-side when selecting bulk targets by a field predicate.

**Always pass an `expectedCount` on a bulk write you got from an LLM.** This catches LLM-vs-operator intent drift before any row runs ("the operator said 47 clients but the LLM emitted 200").

**Never reuse one idempotencyKey across multiple field writes.** Each different field needs a distinct key (e.g. `intake-SMIT-C1_1` and `intake-SMIT-C1_3`). Same key + different payload throws 9102.

**Use the operator accelerators (Section 7h) instead of fan-out chains.** `lacerte_client_summary` replaces 5-7 round-trips. `lacerte_firm_dashboard` replaces ~30. `lacerte_diff_clients` is the right tool for "did I import the right one?".

**Call `lacerte_help` early** in any host that doesn't expose a Prompts UI. Single MCP call, zero wire I/O, returns the distilled README including the "what this MCP does NOT do" list — saves the LLM from asking "can you e-file?" / "can you print?" on every fresh session.

**Don't restart the server to refresh schema shards.** A restart invalidates the Intuit 24h auth ticket. Use `lacerte_reload_schema` instead.

---

## 15. Two modes: simulation vs live

| Behavior | Simulation | Live |
| --- | --- | --- |
| Trigger | Default off-Windows OR `LACERTE_SIMULATION=1` | `OS == Win32NT && LACERTE_LIVE=1 && LACERTE_SIMULATION != "1"` |
| Backend | `Session/SimulationStore.cs` in-memory `ConcurrentDictionary` | COM `LacerteAccessClient` + ODBC `LacerteDsnReader` |
| Read path | Sim store query | ODBC SQL templates (TY21+ branched) |
| Write path | Sim store mutation | COM `WriteToDBFDatabase` (pre-TY21) or `UpdateTaxReturn` (TY21+) |
| Registration | `register` returns `AccessGranted` synchronously | Runs `ITPRegistration.Register()` ceremony |
| Seed data | 12 clients across 6 datapaths (`SMIT/JONE/REJE/BROW/PEND/ACME/WIDG/PART/ORCH/HOLW/MAPL/BIRC`) | Whatever's in your real Lacerte install |
| `lacerte_client_create` | Appends to the in-memory store | Real SDK call; persists to DBF |
| `lacerte_detail_write replaceIndex` | Honored via `ApplySimDetailWriteWithUndo` | **Rejected with 9019** (SDK only appends) |
| 24h auth ticket | N/A | Real; tracked via `ExpiresAt` in session manager |
| Wire log | Records sim calls if enabled | Records COM + ODBC calls |
| Heartbeat writer | Same shape; mode field shows "simulation" | Mode field shows "live" |
| Mutation across processes | Each process has its own store | Real DBF on disk — **don't point two MCPs at the same datapath** |
| Off-Windows | Default mode | Cannot run — Lacerte SDK is local-only |

**The non-negotiable rule:** simulation and live must be observationally identical for the happy path. A tool can't tell which mode it's running in by reading the response. When you change a live behavior, change the simulation too (or stub it). See `CLAUDE.md` "Two-mode discipline" and `DECISIONS.md` 2026-05-30 "Two-mode parity rule".

Mode is resolved once in the `LacerteSessionManager` constructor and is immutable for the process lifetime.

---

## 16. Operational notes

### 24-hour Intuit auth ticket

The Intuit auth ticket has a 24-hour lifetime. The session manager stamps `registeredAt + 24h` at startup and rejects calls past expiry without firing the Intuit dialog (Boundary Invariant #8 in `ARCHITECTURE.md`).

- **Proactive expiry probe:** `LacerteSessionManager.ThrowIfAuthExpired` surfaces synthetic `9007 LoginExpired` with remediation.
- **Reactive path:** raw SDK `NotSignedIn (203)` propagates unchanged if it slips past the probe; `Resilience/AutoReconnect.cs` does not re-auth inside a tool call.
- **Refresh:** run `lacerte-mcp login` from an interactive PowerShell. Reuses the persisted AppID; no fresh consent dialog unless the ticket is fully gone.
- **Detect expiry:** `lacerte_session_status` returns `minutesUntilExpiry` and surfaces a `nextSteps[]` entry below 10 minutes (configured via `ExpirySoonThresholdMinutes` in `SessionTools.cs:159`).

### Wire log

Enable via `LACERTE_DEBUG_WIRE=1`.

- **File location:** `./logs/lacerte-YYYYMMDD.log` relative to the MCP server's working directory. Override with `LACERTE_DEBUG_LOG_PATH`. Path is symlink/junction-resolved and allowlist-checked (P17-010 / P17-016).
- **Format:** newline-delimited JSON (JSONL). Each line is one tool-call structured record with `ts, op, cid, durationMs, args, result, error?`.
- **Rotation:** opt-in via `LACERTE_DEBUG_LOG_MAX_BYTES` (per-file cap), `LACERTE_DEBUG_LOG_MAX_DIR_BYTES` (directory cap), and `LACERTE_DEBUG_LOG_RETENTION_DAYS`.
- **Result summarization:** large result arrays are reduced to `{kind, count, sample}` on insert. Override sample size via `LACERTE_DEBUG_LOG_RESULT_SAMPLE`. Disable summarization with `LACERTE_DEBUG_LOG_FULL_RESULTS=1`.
- **Redaction split:** the on-disk log uses a **broad** keyset (`RedactionScope.Disk`) that scrubs identity + address columns. The on-wire envelope uses a **narrow** keyset (`RedactionScope.Wire`) that scrubs only true secrets (SSN/EIN/TIN, bank/routing, DOB, email, phone) and preserves operator-actionable strings like `context.reason`, `context.rawError`, detail-row `Description`, address `City`/`Zip`. The asymmetry is intentional — see `WireLog.cs:176,222` and `DECISIONS.md` "WireLog redaction: HashSet walker, two scopes".

The disk log file handle stays open for the process lifetime. If your filesystem fills, the writer falls back gracefully — see `Logging/WireLog.cs`.

### Heartbeat writer

Default 30-second cadence; disable with `LACERTE_HEARTBEAT_SECONDS=0`.

- **File location:** `%TEMP%/lacerte-mcp-heartbeat-{pid}.json` (per-process so two MCP instances don't clobber each other — P17-014).
- **JSON shape:** `{ pid, mode, registered, expiresAt, minutesUntilExpiry, buildVersion, writtenAtUtc }`.
- **External watchers:** Task Scheduler / NSSM / PowerShell scripts can detect a hung server via file mtime + read the JSON for liveness + 24h-auth state, all without speaking MCP.

### Idempotency cache

- **TTL:** 24 hours (constant `IdempotencyTtl` in `LacerteSessionManager.cs`; no env override today).
- **Capacity:** sliding eviction; per-key `SemaphoreSlim` for write serialization.
- **Fingerprint:** unkeyed SHA-256 over (op, session context `dataPath`/`taxYear`/`module`, args, `dryRun`) — stable across process restarts (R6-01 removed the per-process HMAC key that broke persisted replay after a real restart). Including `dryRun` (P18) means a preview-then-commit pair sharing one key conflicts instead of silently replaying; including the context triple (R6-03) means a "stable" key reused after a `lacerte_set_context` year/module switch surfaces `9102` instead of silently replaying the old context's result while the new-context write never lands.
- **Success-only caching (R6-04):** only `Success` results are stored. The live bridge returns raw failure ints (e.g. `DBFNotAccessable (2)` while the return is open in the Lacerte UI) — those are never cached, so closing the file and retrying the same key actually executes instead of replaying a sticky 24h failure.
- **Persistence:** **default ON** (replay protection across host restarts is the safer posture); disable with `LACERTE_IDEMPOTENCY_PERSIST=0` (exact string `0` only). Storage at `%APPDATA%/lacerte-mcp/idempotency-cache.json`; override with `LACERTE_IDEMPOTENCY_PERSIST_PATH`. Writes are multi-instance safe (R6-11): each process writes a per-PID `.tmp` and every persist is **merge-on-write** (the current disk file is re-read and merged before replace), so two MCP instances — e.g. Claude Desktop + Cursor — don't clobber each other's entries. Expired entries are filtered on load.
- **Replay:** same key + same fingerprint → cached result (across restarts too); same key + different fingerprint → `9102 IdempotencyConflict`.
- **Conflict envelope:** the SHA-256 prefix is hidden by default (P17-007) to prevent brute-force oracle attacks on small payloads; revealed only under `LACERTE_DEBUG_WIRE=1`.
- **Bulk per-row keys:** positional — `{prefix}-{index}-{clientNumber}-{field}` (field bulk), `{prefix}-{index}-{clientNumber}-{series}-{code}` (detail bulk), `{prefix}-{index}-{clientId}` (create bulk). A batch retry must resubmit the same `entries[]` in the same order.
- **Preview/commit convention:** dry-run pass `bulk-<batchId>-preview`, commit `bulk-<batchId>`. Since v0.2.20 a dry run isn't cached, so one shared key works too.

### AutoReconnect

Source: `Resilience/AutoReconnect.cs`.

- **Trigger:** raw SDK `NotSignedIn (203)` from the live bridge on an idempotent read.
- **Action:** one-shot reconnect attempt; logs `op="AutoReconnect"` with `cid`. Does **not** re-auth the 24h Intuit ticket (Boundary Invariant #8).
- **Non-idempotent writes:** not retried.
- **Counters:** `lacerte_request_stats` surfaces `autoReconnectAttempts` and `autoReconnectExhausted`.

---

## 17. Troubleshooting

### "No tools appear in Claude Desktop"

Three independent failure modes present with the same silent symptom (most hosts swallow spawned-process stderr by default). Walk this diagnostic ladder:

1. **Confirm the server binary boots.** From PowerShell on the same machine: `& "C:\path\to\LacertMCP.Server.exe"` (use the absolute path from your host config). If it crashes with a CLR loader error, see "BadImageFormatException" below. If it hangs waiting for stdio, that's healthy — Ctrl+C and continue.
2. **Confirm the assembly registers tools at all.** Run `& "C:\path\to\lacerte-mcp.exe" tools --names-only` (reflection only, no stdio handshake). If this lists 42 tools beginning with `lacerte_` (the listing mirrors the MCP wire schema — `CancellationToken` parameters are excluded), the server is healthy and the problem is in the host config: typically (a) wrong path in `command` field — note that `LacertMCP.Server.exe` and `lacerte-mcp.exe` are **different binaries**, only the former is the MCP server; (b) unescaped backslashes in the JSON path string (use forward slashes); (c) `LACERTE_LIVE=1` set on a machine with no registered AppID. Run `lacerte-mcp doctor` to confirm.
3. **Inspect the host's stderr capture.** Claude Desktop writes spawned-MCP stderr to `%APPDATA%\Claude\logs\mcp*.log`. Cursor writes to `~/.cursor/logs/`. Windsurf surfaces it in its log pane.

### "doctor shows red"

Identify which probe failed. The output names every probe; each red carries a one-line remediation pointer. Common patterns:

- **ODBC DSN `LacerteDSII` not found** — the SDK installer registers it under the 64-bit ODBC hive (`HKLM\SOFTWARE\ODBC\ODBC.INI\LacerteDSII`). 32-bit `odbcad32.exe` (under `SysWOW64`) won't see it. Use the 64-bit `odbcad32.exe` at `C:\Windows\System32\odbcad32.exe` → "System DSN" tab. If absent, reinstall the 64-bit SDK MSI.
- **AppID GUID missing** — fresh checkout. Run `lacerte-mcp register`.
- **App.config shim missing** — `App.config` next to `LacertMCP.Server.exe` was deleted. Restore from source control or re-run `dotnet build`.
- **`LACERTE_DATA_PATH` directory does not exist** — fix the env var to the correct Lacerte data folder.
- **FieldAccessMap base shards missing** — the build did not copy `Schema/FieldAccessMap/base/*.json` next to the exe. Re-run `dotnet build` or re-extract the release zip.

### "Register doesn't open the Intuit dialog"

- **Exit 2 with `PARTIAL` on stderr:** the Lacerte SDK COM surface is unavailable (`TPRegistration` ProgID missing / COM activation failed) — typically the 64-bit SDK MSI isn't installed. The AppID is persisted and intact. Install the 64-bit MSI, confirm `lacerte-mcp doctor` shows the "Lacerte COM ProgID" probe green, then re-run `lacerte-mcp register`. (Older docs/scripts referenced an exit-3 `[partial]` Phase-9 stub — that contract is retired; the ceremony is wired via `Bridge/Registration.cs`.)
- **Exit 0/1 but no dialog appeared:** you're running from a **non-interactive** shell (SSH, Windows service, scheduled task). The Intuit `ITPRegistration` COM call needs a desktop session. Open a normal interactive PowerShell on the operator's desktop session and re-run. Confirm with `lacerte-mcp status` that `registered: true`.

### "24-hour login expired"

Symptom: reads + writes that worked yesterday now fail with `LoginExpired (9007)` (proactive) or raw SDK `NotSignedIn (203)` (reactive). Remediation is in the envelope.

Fix: from an interactive PowerShell, run `lacerte-mcp login --app-name "Operator Lacerte MCP" --tax-year 2024`. This re-calls `Register()` to mint a fresh 24h ticket using the existing AppID. Exit 0 = `AccessGranted`; exit 1 = the refresh failed loudly (status name + remediation on stderr — fall back to `lacerte-mcp register` if the AppID is unknown); exit 2 = SDK COM surface unavailable.

### "BridgeUnavailable on a Lacerte install"

Symptom: live-mode writes throw an opaque ODBC INSERT crash, often with `DBFNotAccessable (2)` or a generic Win32 fault. Or `9201 BridgeUnavailable` envelope.

Diagnosis: the **32-bit** Lacerte SDK MSI is installed instead of the 64-bit MSI. The 32-bit driver has a known INSERT bug and is unsupported.

Fix: uninstall the 32-bit MSI from Add/Remove Programs, then install the 64-bit Lacerte SDK MSI from Intuit's developer portal. Verify via 64-bit `odbcad32.exe`.

If you're already on 64-bit and seeing 9201: enable `LACERTE_DEBUG_WIRE=1`, restart, reproduce, and grep the log for the `cid` value on the error envelope. The bridge stderr will be there. Set the flag **before** the failure — it must be on to capture the bridge startup error.

### "BadImageFormatException or MissingMethodException on server boot"

The `App.config` next to `LacertMCP.Server.exe` was deleted or modified. The Lacerte SDK is a mixed-mode CLR assembly that needs `useLegacyV2RuntimeActivationPolicy="true"` + `supportedRuntime v4.0 / .NETFramework v4.6` set in the host's `.config`.

Fix: restore `App.config` from source control or re-run `dotnet build` (MSBuild copies it next to the output).

### "Build succeeds but tests fail"

Run the project-specific verifier first: `& "$env:USERPROFILE\.dotnet\dotnet.exe" test C:/Users/VR/Projects/LacertMCP/src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64`.

Expected counts: **0 failed**, with the current pass/skip totals pinned in `HANDOFF.md` "Verify Before Continuing" (the pass count grows as tests land; the operative invariants are 0 failed + the documented skip set). When the `LACERTE_PARITY_RECORDING` fixture is absent, ~29 Live-leg parity-theory rows drop and `LiveLegParityPlaceholder.LiveLeg_AwaitsRecordedReplayFixture` adds 1 honest Skip.

The 11 expected skips are:
- 9 `[Fact(Skip = "Requires real Lacerte SDK")]` in `Tests/Bridge/`.
- 1 Windows-only Credential Manager P/Invoke in `Tests/Cli/AppIdStoreTests.cs`.
- 1 `LiveLegParityPlaceholder` (flips green when the operator drops a recording under `tests/Parity/fixtures/`).

If you see failures beyond these, check the test output for `[Collection("AccessMapMutation")]` / `[Collection("Cli (serial)")]` ordering issues — tests that touch static state are serialized by collection markers.

### "Wire log fills disk"

Defaults are unbounded — enable rotation explicitly:

```text
LACERTE_DEBUG_LOG_MAX_BYTES=10485760           # 10 MiB per file
LACERTE_DEBUG_LOG_MAX_DIR_BYTES=104857600      # 100 MiB total
LACERTE_DEBUG_LOG_RETENTION_DAYS=14            # delete files older than 14 days
LACERTE_DEBUG_LOG_RESULT_SAMPLE=3              # smaller sample for big rows
```

These take effect at process start.

### "`lacerte_field_write` returned success but my change isn't visible in Lacerte"

Lacerte's editor displays a cached view of the currently-open return; DBF / COM writes land on disk, but the editor does not reread them while the client is open. **Structural** to how the Lacerte desktop app works, not an MCP defect.

Verify-then-refresh:
1. Verify via the MCP: `lacerte_client_read` (or `lacerte_table_read`) against the same client + field. If the MCP read returns the new value, the write succeeded; the Lacerte UI is just stale.
2. Refresh the Lacerte UI: File → Close Client and reopen. The editor will reread from disk.

If the MCP read still shows the old value, the write itself failed silently — escalate (check the wire log when `LACERTE_DEBUG_WIRE=1`).

### "`lacerte_list_datapaths` returns an empty list"

Either `LACERTE_DATA_ROOT` is not set and the install isn't under `C:\Lacerte`, or the env var was misspelled. The **real** name is `LACERTE_DATA_PATH` (path-with-underscore) and `LACERTE_DATA_ROOT` (root-with-underscore). Watch for `LACERTE_DATAPATH` (no underscore) — that's wrong and silently falls through.

Set `LACERTE_DATA_ROOT=C:\path\to\your\Lacerte\root` in the MCP client config and restart.

### "Writes return `UnknownFieldAccess (9012)` after adding a field"

The server caches shards at startup and does **not** re-scan disk on every write. A restart would invalidate the Intuit 24h ticket. Call `lacerte_reload_schema` instead — see Workflow G.

---

## 18. Architecture overview

The MCP server runs as a stdio-bound process on the same Windows machine as Lacerte. There is no hosted variant possible — the Lacerte SDK is local-only. Tools never construct SQL or COM calls directly; they speak in C# parameters to the session manager, which dispatches to either the COM bridge (`Bridge/LacerteAccessClient.cs`) for writes, the ODBC layer (`Odbc/LacerteDsnReader.cs`) for reads, or the in-memory simulation store. Status codes are always structured; the on-wire response envelope is generated by `Errors/WrapToolHandler.cs`. The 24-hour Intuit auth ticket is never refreshed inside a tool call — that happens only via the CLI.

```text
┌────────────────┐  JSON-RPC/stdio  ┌─────────────────────────────────────────┐
│  MCP client    │ ◄──────────────► │  LacertMCP.Server (this, net48 x64)     │
└────────────────┘                  │                                         │
                                    │  Tools/*.cs — [McpServerTool] attrs     │
                                    │      │                                  │
                                    │      ▼                                  │
                                    │  Session/LacerteSessionManager.cs       │
                                    │   - Registration / 24h login state      │
                                    │   - Context (datapath, year, module)    │
                                    │   - CanUseNewApis branching             │
                                    │   - Read-only gate (synth 9001)         │
                                    │   - Idempotency cache (synth 9102)      │
                                    │   - Dry-run snapshot/restore            │
                                    │      │                                  │
                                    │      ├─► Bridge/LacerteAccessClient.cs  │ ← live: COM/.NET
                                    │      ├─► Odbc/LacerteDsnReader.cs       │ ← live: ODBC reads
                                    │      └─► Session/SimulationStore.cs     │ ← sim:  in-memory
                                    │                                         │
                                    │  Schema/  — modules, tables, fields     │
                                    │  Errors/  — TAPIStatus + 9xxx synth     │
                                    └─────────────────────────────────────────┘
```

Boundary invariants live in `ARCHITECTURE.md` "Boundary Invariants". The two-mode discipline rule is in `CLAUDE.md` "Two-mode discipline".

---

## 19. Where to go next

- [README.md](README.md) — high-level intro + install table + tool table.
- [ARCHITECTURE.md](ARCHITECTURE.md) — layer responsibilities + boundary invariants + data flow.
- [DECISIONS.md](DECISIONS.md) — dated tradeoff log (cross-tool naming, ODBC reads-only, 64-bit MSI, two-mode parity, etc.).
- [REGRESSION_CHECKLIST.md](REGRESSION_CHECKLIST.md) — pre-completion verification list, including manual live-mode verification.
- [REQUIREMENTS.md](REQUIREMENTS.md) — product truth + operator capabilities matrix.
- [ACCEPTANCE_CRITERIA.md](ACCEPTANCE_CRITERIA.md) — what "done" means per task.
- [Lacerte_MCP_Structure_Spec.md](Lacerte_MCP_Structure_Spec.md) — source spec mined from the Lacerte SDK Developer Instructions PDF.
- [HANDOFF.md](HANDOFF.md) — current session state + verify-before-continuing checklist.
- [Todo.md](Todo.md) — ordered task queue (Phases 14-18 complete; Phase 9 + Windows-gated work pending).
- [CLAUDE.md](CLAUDE.md) — project operating system for AI-assisted development.
- [docs/research/agents/](docs/research/agents/) — research outputs that informed decisions.
- Source spec for prompts: [src/LacertMCP.Server/Prompts/WorkflowPrompts.cs](src/LacertMCP.Server/Prompts/WorkflowPrompts.cs).
- CLI source: [src/LacertMCP.Cli/Commands/](src/LacertMCP.Cli/Commands/).
- Error catalogs: [src/LacertMCP.Server/Errors/StatusCodes.cs](src/LacertMCP.Server/Errors/StatusCodes.cs) + [SyntheticStatusCodes.cs](src/LacertMCP.Server/Errors/SyntheticStatusCodes.cs).

---

## 20. Glossary

- **MCP** — Model Context Protocol. Anthropic + Microsoft's open spec for connecting LLMs to tools / resources / prompts over a transport (stdio in our case). The C# SDK is `ModelContextProtocol` 1.4.0 on NuGet (bumped from 0.3.0-preview.4 on 2026-06-11, F9).
- **Lacerte** — Intuit's professional tax-prep desktop application. Multi-module: Individual (1040), Corporate (1120), Partnership (1065), S-Corp (1120S), Fiduciary (1041), Exempt (990), Estate (706), Gift (709), Benefit (5500).
- **Lacerte SDK** — Intuit's developer SDK for Lacerte. Two surfaces: `LacerteSDK.Access` (a mixed-mode .NET/COM assembly for writes + registration) and the `LacerteDSII` ODBC driver (for reads, FoxPro-style).
- **TAPIStatus** — the Lacerte SDK return code enum for general SDK calls. Range 0..28. See Section 12.
- **TPSDKStatus** — the Lacerte SDK return code enum for registration calls. Range 200..204. Folded into the same flat namespace as TAPIStatus, with the `VersionBlocked` collision resolved by namespacing as `RegVersionBlocked = 202`.
- **DBF** — dBASE table file format. Lacerte stores its main tables (DATA1..DATA8) as DBF files under `{YY}Tax\{Module}Data\`.
- **TY18+** — tax year 2018 and later. The SDK floor; `lacerte_set_context` rejects `taxYear < 2018` with `9003 TaxYearTooOld`.
- **TY21+** — tax year 2021 and later. The branch point for the new `UpdateTaxReturn` write API; pre-TY21 writes go through `WriteToDBFDatabase`. The session manager handles the branch (Boundary Invariant #5).
- **cid** — correlation ID. An 8-hex `AsyncLocal` value stamped by `WrapToolHandler` on every tool call. Appears on the response envelope, on nested `WireLog.Record` entries in the disk log, and on the in-process WireLog ring entries surfaced by `lacerte_recent_log`. Use it to grep the whole causal chain for one tool call.
- **AppID** — the per-install GUID minted by `lacerte-mcp register`. Persisted to Windows Credential Manager (`target=lacerte-mcp account=app-id`) or to `%APPDATA%/lacerte-mcp/config.json` off-Windows. Bearer credential — back it up via `lacerte-mcp status --show-app-id`.
- **COM ProgID** — the COM-registered program identifier for a Lacerte SDK object. Probed by `lacerte-mcp doctor` as an install-sanity check.
- **ODBC DSN** — Data Source Name. The Lacerte SDK installer registers a DSN named `LacerteDSII` under the 64-bit ODBC hive. The MCP uses DSN-less connection strings at runtime (composed from driver + datapath + module + year by `Odbc/ConnectionStringBuilder.cs`); the DSN itself is only probed by doctor as an install-sanity check.
- **DATA1..DATA7** — the seven DBF tables the MCP exposes. 1=Client (`lacerte_client_*`), 2=SubClient (dependents/partners/shareholders), 3=State, 4=StateSubClient, 5=Status (F4), 6=Display (read-only), 7=Forms (read-only). DATA8 is reserved and rejected.
- **Series ID** — the Lacerte detail-file screen identifier. Numeric (11=W-2, 12=Interest, 13=Dividends, 14=Dependents, 20=Income, 30=State, 40=Partners). Drives the `series` filter on `lacerte_detail_read` and the validation on `lacerte_detail_write`.
- **Detail file** — the per-client `{CLIENT}.{Mod}{YY}` row-ordered store with no primary key. Read via `lacerte_detail_read`, written via `lacerte_detail_write`. Live writes append only; `replaceIndex` is sim-only.
- **Module character** — single letter identifying the Lacerte module. I (Individual), C (Corporate), P (Partnership), S (S-Corp), F (Fiduciary), R (Exempt), T (Estate), N (Gift), B (Benefit). Always typed `string` length-1 on the wire (P16).
- **ClientNumber vs ClientID** — ClientNumber is the SDK-minted monotonic identifier (sim's counter, e.g. `"1001"`); ClientID is the operator-chosen 1-8 character alphanumeric (e.g. `"BROW"`). Both are surfaced in seeded fixtures as separate fields. Never interchange them.
- **Wire log scope (Disk vs Wire)** — Disk scope is a broad redaction keyset for the on-disk debug log (scrubs identity + address columns). Wire scope is a narrower subset for the on-the-wire response envelope (scrubs only true secrets). The asymmetry preserves operator-actionable diagnostic strings in tool responses while keeping the disk log safe.
- **Idempotency key** — a stable client-supplied string keyed on op+target+intent. Same key + same payload returns the cached result for up to 24 hours; same key + different payload throws 9102. Without a key, transport retries can append duplicate rows.
- **Dry-run** — `dryRun: true` runs the full validation + access-map gate then rolls back without persisting. Returns the would-be TAPIStatus. Used by bulk-write preview workflows.
- **Read-only session** — `lacerte_set_context(..., readOnly: true)` hard-blocks every write tool with `9001 FieldIsReadOnly` before any side effect. Hard, session-level safety gate.
- **Sim mode / Live mode** — see Section 15. Two-mode discipline: observationally identical for the happy path.
- **AutoReconnect** — the optional one-shot reconnect on idempotent reads when raw SDK `NotSignedIn (203)` slips past the proactive expiry probe. Does **not** refresh the 24h ticket.
- **WrapToolHandler** — the decorator in `Errors/WrapToolHandler.cs` that formats success/error envelopes as JSON and maps `LacerteSDKError` to consistent error shapes. Any tool that bypasses it is a bug.
- **LacerteSessionManager** — the singleton that owns registration lifecycle, context, read-only / dry-run / idempotency gates, and dispatches reads to ODBC, writes to COM, both to simulation when in sim mode.

---

*Document version: tracks v0.1.x of the Lacerte MCP. Generated against the current source tree under `C:/Users/VR/Projects/LacertMCP/`. For corrections, edit this file and submit a PR.*
