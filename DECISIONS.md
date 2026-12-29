# Decisions

Log meaningful technical tradeoffs here. Every entry: **what was chosen**, **why**, **alternatives rejected**, **downstream tradeoffs**. Dated.

---

## 2026-05-30 — Cross-tool naming conventions (X_naming_xtool cluster, P16 preflight)

**Chosen:** Single canonical name for every tool parameter, response field, error-context key, and prompt name on the MCP wire surface. v0.1.0 pre-release breaking change (no installed user base to migrate).

Wire conventions:
- **Tax year** → `taxYear` on every input parameter, response field, and error-context key. Replaces `year` in MetadataTools.LacerteFieldAccessMap, FieldWriteBulkTools.LacerteFieldWriteBulk preflight, SessionTools.LacerteSessionStatus context + LacerteSetContext response + LacerteListDatapaths per-row shape. Error-context keys `expectedYear` / `actualYear` → `expectedTaxYear` / `actualTaxYear`.
- **State abbreviation** → `stateAbbrev` on every wire parameter. Replaces `stateAbbr` in DetailsTools.LacerteDetailWrite (model field `DetailRow.StateAbbr` stays — maps to the DBF column).
- **Field name** → single-write tools use `field`; bulk-write's `BulkWriteEntry` renames `FieldName` → `Field`. One canonical name across the write surface so an LLM refactoring single → bulk doesn't fail every row with empty-field errors.
- **Module character** → typed as `string` (length-1) on every tool that accepts it. MetadataTools.LacerteFieldAccessMap previously typed `char module` (JSON binding trap — clients send `"I"` not `'I'`); aligned with the existing SessionTools.SetContext + CanUseNewApis pattern.
- **Identity acronyms** → camelCase with `Id` mixed-case suffix (Microsoft Framework Design Guidelines): `clientId`, `emailId`, `subClientId`. Replaces ALL-CAPS suffix `clientID`, `emailID`, `subClientID` on every wire parameter, response envelope field, error-context key, and ripples to `CreateClientArgs` / `SimulateCreateClientArgs` / `BridgeInputValidation` / `ILacerteBridge` / `Writer` / `LacerteAccessClient` for internal consistency.

Response envelope conventions:
- **Canonical collection key** → `rows` for tabular reads (matches `Pagination.Page<T>().Rows`). Domain aliases (`clients`, `forms`, `subclients`, `states`, `stateSubclients`, `statuses`, `efStatuses`, `modules`, `datapaths`, `codes`) retained as v0.1 back-compat siblings; new consumers target `rows`. Removed in v0.2 per pagination cleanup window.
- **Inner `success` removed** → SchemaReloadTools.LacerteReloadSchema no longer returns `{success: true, ...}` inside `result`. WrapToolHandler's outer envelope already supplies `success`; the inner duplicate created a `response.success` / `response.result.success` ambiguity.
- **Error envelope `origin`** → wire-envelope error now surfaces `origin: "sdk"` or `"synthetic"` derived from `LacerteSDKError.Origin` (P15-037 was documented but the code never landed; P16-053 finishes the landing). Matches the `originGroup` column added to `lacerte_return_codes` so consumers can filter `originGroup == envelope.origin`.

Tool-method / prompt-name alignment:
- **`lacerte_bulk_field_update`** prompt renamed to **`lacerte_field_write_bulk`** to match the tool method name. The noun-first family (`lacerte_field_write` + `lacerte_field_write_bulk`) is canonical; verb-first names are legacy.

Documentation:
- **Remediation strings** referencing the phantom MCP tool `lacerte_register` replaced with `lacerte-mcp register` (CLI command, backticked). Affects SyntheticStatusCodes (AppNotRegistered/LoginExpired/ReAuthRequired) + StatusCodes (ConsentDenied/RegVersionBlocked/NotSignedIn). A regression test in `StatusCodesTests.Remediations_NeverNameNonexistentMcpTool_LacerteRegister_P16_011` pins the invariant.
- **`lacerte_client_read` description** corrected — it returns `{ clientNumber, found, client }` (envelope is never null, check `found`), not "null if no such client".

Optional-default surface:
- **`LacerteDetailWrite`** — the seven row-key segments (`prefix`, `suffix`, `stateAbbrev`, `cityAbbr`, `source`, `tsj`, `importSrc`) now default to `""`. Only `clientNumber`, `series`, `code`, `amount`, `description` are required. The W-2 happy path drops from 12 args to 5. Reorder is a breaking change for positional callers, but MCP wire calls are JSON-named so no wire callers break; in-repo test fixtures already used named arguments.

**Why:** Round-3 audit P16 surfaced the cross-tool drift as one of the dominant friction sources for the LLM-facing surface — an LLM learning `taxYear` from `lacerte_set_context` then guessing `year` for `lacerte_field_access_map` produces a binding-error retry loop with no actionable hint. Same pattern repeated across `stateAbbr/stateAbbrev`, `field/fieldName`, `clientID/clientId`. v0.1.0 has no installed user base — the cost of fixing now is just code churn; the cost of preserving drift is every future LLM interaction.

**Alternatives rejected:**
- **Add input aliases** (accept both `year` and `taxYear`): MCP tool schemas don't support param aliases without a custom binder; an LLM that hits "year not allowed; did you mean taxYear?" learns the right name on retry; the alias mechanism would add binding complexity for marginal LLM benefit.
- **Defer to v0.2**: nothing forces v0.2 to land sooner than now and the cluster is already cross-cutting — punting compounds the migration cost when more tools / consumers land in the interim.
- **Keep ALL-CAPS suffix for SDK-mirroring identifiers**: `ClientID` matches the Intuit C# SDK signature but the MCP wire is its own contract — every other camelCase param uses Microsoft's `Id` convention and the inconsistency was the bug.

**Downstream:**
- Regression suite gains `NamingConventionsTests` with reflection-driven sentinels — any future tool with `int year` / `int? year` / `string clientID` / `char module` / `string FieldName` will trip the build.
- README tool tables updated to surface the canonical param names + the new `lacerte_field_write_bulk` and `lacerte_reload_schema` rows; prompts table updated for `lacerte_field_write_bulk` rename.
- WireLog redaction keysets continue to scrub email-bearing values — comparer is case-insensitive so `emailId` matches the existing `EmailID` entry; no key list update needed.
- Internal sim helper `SimulationStore.SimulateFieldWrite(subClientID:)` keeps its parameter name for now — it's not on the wire and the renaming surface stops at the bridge boundary.

**Source:** `audit-findings-r3.json` cluster `X_naming_xtool` (P16-008, P16-011, P16-024, P16-025, P16-026, P16-027, P16-045, P16-052, P16-053, P16-054, P16-069, P16-070, P16-071, P16-079, P16-080).

---

## 2026-05-30 — Project bootstrap & operating-system pattern adoption

**Chosen:** Mirror the operating-system pattern from the sibling `Quickbooks MCP Desktop` project — `HANDOFF.md` + `Todo.md` + `ARCHITECTURE.md` + `DECISIONS.md` + `REQUIREMENTS.md` + `REGRESSION_CHECKLIST.md` + `ACCEPTANCE_CRITERIA.md` + `CLAUDE.md`.

**Why:** Proven across 90+ landed tasks on the QB MCP. Same operator, same workflow expectations, same need for cross-session continuity.

**Alternatives rejected:** Single README + ad-hoc notes (drifts after 3 sessions). Inline todos in source comments (invisible to handoff). Single ARCHITECTURE.md with everything (loses separation of product vs structural truth).

**Downstream:** Every implementation session must read `HANDOFF.md` + `Todo.md` first and write a fresh `HANDOFF.md` before stopping.

---

## 2026-05-30 — Language/runtime stack: C# / .NET Framework 4.8 (replaces tentative TS entry)

**Chosen:** Pure C# / .NET solution targeting **.NET Framework 4.8** for the bridge exe, using the official **`ModelContextProtocol` NuGet SDK** (Microsoft + Anthropic, GA Feb 2026, v1.3.0). MCP transport: stdio. ODBC: `System.Data.Odbc` built-in. COM: direct references to `LacerteSDK_Access.dll`, `LacerteSDK_Interfaces.dll`, `LacerteSDK_SharedInterfaces.dll`.

**Why:** Lacerte SDK requires (a) loading the `LacerteSDK_Access` .NET assembly via COM CCW and (b) an `<exe>.config` with `useLegacyV2RuntimeActivationPolicy="true"` + `supportedRuntime v4.0 / .NETFramework v4.6`. Node's `winax` is classic-COM IDispatch only, has no documented CLR-hosting story, and `node.exe` doesn't naturally honor the runtime-activation shim. .NET 4.8 satisfies both requirements for free. C# MCP SDK is feature-equivalent to the TS SDK we use on QB MCP (`WithStdioServerTransport()` + `[McpServerTool]` attribute routing).

**Alternatives rejected:**
- **TypeScript + Node + winax (mirror QB MCP):** No documented path to load `LacerteSDK_Access` .NET assembly. `node.exe` config story for the runtime shim is undocumented. QB MCP's own `winax` dep is `optionalDependencies` and its live COM path is **stubbed** — so the pattern is unproven even for the easier QBXMLRP2 case.
- **Hybrid TS-MCP + C#-helper:** Extra IPC surface, two languages, two build pipelines, marginal velocity gain over single-language C#.
- **.NET 8 host:** Mixed-mode CLR loading is a .NET Framework concept; .NET 8 can do COM interop but the `useLegacyV2RuntimeActivationPolicy` shim is read by the .NET Framework loader, not the .NET 8 loader. Falling back to net48 sidesteps the entire ambiguity.

**Downstream:**
- `src/` directory becomes a .NET solution: `LacertMCP.sln`, `LacertMCP.Server.csproj` (net48), `LacertMCP.Tests.csproj` (xUnit).
- Tool layer uses `[McpServerTool]` attributes instead of `server.tool(...)` registrations.
- Zod equivalent is the SDK's JSON-Schema attribute generation + manual parameter `[Description]`.
- TS snippets in research reports 03–06 must be translated to C# during implementation — pattern stays, syntax changes.
- AI-pair-programming velocity slightly lower in C# than TS; bounded scope (finite SDK surface) limits impact.

**Source:** `docs/research/agents/01-stack-decision.md`.

---

## 2026-05-30 — ODBC is reads-only; all writes go through COM (corrects spec §1)

> **Superseded for detail rows** by "2026-11-18 — Live detail-row writes go through ODBC, out of process, off by default (FP-2)" below. Still in force for DATA1–DATA7 writes and client creation.

**Chosen:** The MCP's `src/Odbc/` namespace exposes only read operations. All writes (`UPDATE`, `INSERT`, `DELETE`, `CreateClient`) go through the COM bridge (`WriteToDBFDatabase` pre-TY21, `UpdateTaxReturn` TY21+, `IClient.CreateClient` for new clients).

**Why:** The source spec §1 line "full read/write of tables 1–7 plus read/write of tax detail files, via SQL over ADO/ADO.Net" is aspirational. Intuit's own moderator confirmed on the Lacerte SDK community that **INSERTs through ODBC are unsupported** ("we can't create a client using the ODBC driver"), and the 32-bit `LacerteDSIIDriver` is known to **crash the host process on INSERT**. UPDATE may work for a subset of fields but isn't the SDK's supported path.

**Alternatives rejected:** Trying ODBC writes opportunistically as an optimization — too risky (host crash on the 32-bit driver), no upside (COM path works for everything).

**Downstream:**
- Update spec §1 wording in a future doc pass (note in `HANDOFF.md` to do this when convenient).
- `LacertMCP.Server/Odbc/LacerteDsnReader.cs` exposes only `ExecuteReader` style methods, no `ExecuteNonQuery`.
- Acceptance criteria for write tools never reference ODBC.

**Source:** `docs/research/agents/03-odbc-dbf-access.md` §6.

---

## 2026-05-30 — 64-bit host process and 64-bit Lacerte SDK MSI required

**Chosen:** The MCP host runs as 64-bit. Operators must install the **64-bit Lacerte SDK MSI**.

**Why:** ODBC drivers are bitness-bound to the host process. The 32-bit `LacerteDSIIDriver` has a known crash on `INSERT`. 64-bit is the modern path; community evidence supports it as the default for SDK consumers.

**Alternatives rejected:** 32-bit MCP — would inherit the INSERT crash even on reads-only ODBC (the bridge writes through COM, but a 32-bit `LacerteSDK_Access` instance behaves differently from the 64-bit one). Both-bitness host — twice the maintenance, no win.

**Downstream:** `LacertMCP.Server.csproj` sets `<PlatformTarget>x64</PlatformTarget>`. `REQUIREMENTS.md` install section names the x64 MSI explicitly.

**Source:** `docs/research/agents/03-odbc-dbf-access.md` §1.

---

## 2026-05-30 — One-time CLI `lacerte-mcp register`, not lazy first-call

**Chosen:** Registration + login are CLI ceremonies (`lacerte-mcp register`, `lacerte-mcp login`) the operator runs in an interactive PowerShell. The MCP server process never calls `Register()` in a way that would surface a dialog to a headless host.

**Why:** Lacerte's `Register()` triggers a consent dialog AND an Intuit sign-in window — both GUI. The MCP runs under headless clients (Claude Desktop, Cursor) that can't see, dismiss, or time out these dialogs. Lazy first-call would block whatever tool the agent calls behind two modal windows the agent has no idea exist; the agent appears hung.

**Alternatives rejected:**
- **MCP launches a helper window:** Intuit's sign-in window is owned by Lacerte's process; we can't reparent or control it.
- **Require Lacerte already open:** Lacerte being warm doesn't bypass SDK-scoped Register/Login consent.

**Downstream:**
- `LacertMCP.Cli/` project carries `register`, `login`, `status` subcommands.
- At MCP startup, attempt `Register()` once silently (rides 24h cache if warm); on `NotSignedIn`, all tools return synthetic 9007 with remediation pointing to `lacerte-mcp login`.
- Never auto-re-Register inside a tool call — would fire the Intuit dialog in the wrong process.

**Source:** `docs/research/agents/02-auth-flow.md` §1–3.

---

## 2026-05-30 — AppID GUID in Windows Credential Manager, never hard-coded

**Chosen:** One AppID GUID per install, minted on first `lacerte-mcp register`, stored in Windows Credential Manager under service `lacerte-mcp` / account `app-id`. Fallback to `%APPDATA%/lacerte-mcp/config.json` (user-only ACL) if Credential Manager is unavailable.

**Why:** GUID is installation-identifying and must survive reinstalls; permanent per the SDK spec (changing forces a fresh consent ceremony). Hard-coded would mean every operator's install shares an identity, breaking Intuit-side abuse blocking. `.env` files leak. Keychain is encrypted + OS-ACL'd. The CLI prints the GUID on `register --reset` for backup.

**Alternatives rejected:** Hard-coded GUID (single identity for all operators), `.env` file (leakage surface), no GUID (the SDK requires one).

**Downstream:** C# Credential Manager wrapper via `CredentialManagement` NuGet or P/Invoke to `advapi32.dll`. CLI refuses to mint a new GUID if one exists unless `--reset` is passed.

**Source:** `docs/research/agents/02-auth-flow.md` §4.

---

## 2026-05-30 — Synthetic statusCode range: 9001–9099 for validation gates, 9100–9199 for auth

**Chosen:** Mirror QB MCP's 9001–9008 synthetic range, extend to two sub-ranges. **9001–9099** for validation/preflight gates (field access, length, missing context). **9100–9199** for auth-lifecycle (registration, 24h expiry, GUID missing). **9200–9299** reserved for COM bridge / runtime failures.

**Why:** Operators benefit from category-by-numeric-range when triaging errors. QB's 9001 (read-only), 9002 (idempotency), 9003 (edition gate) etc. work because each one is memorable in its problem domain. Lacerte has more pre-flight surface (per-field access map, TY-version gates, sub-client/state requirements), so we widen the range.

**Alternatives rejected:** Reusing QB's exact codes — collisions confuse operators who use both MCPs.

**Downstream:** `src/Errors/SyntheticStatusCodes.cs` enumerates all codes with `[Description]` attributes. `wrapToolHandler` decorator emits these consistently.

**Source:** `docs/research/agents/05-error-mapping.md` §6.

---

## 2026-05-30 — Flat-keyed sharded-JSON field access map; introspection is the only realistic path to full coverage

**Chosen:** Field access map is **flat string-keyed** (`"${module}|${table}|${field}"` → entry), **sharded one JSON file per module** under `src/Schema/FieldAccessMap/base/*.json`, with per-TY overlay files under `overlays/`. Default behavior on `Unknown` access: **refuse write** with a `force:true` escape hatch.

**Why:** Flat keying is ~30% smaller than nested, single lookup, trivially shardable. Sharded JSON avoids tsc-equivalent memory blowups, lazy-loadable per module, diffable in PRs. No public Intuit document ships a complete `C{table}_{n}` access map; honest coverage path is runtime introspection of the installed SDK (write-probe to detect `7 NotExposed` / `8 ExposedForRead` / `1 Success`). Hard-coded v1 ships only what the spec documents.

**Alternatives rejected:** Nested `Record<>`s (slower, balloons JSON), TypeScript const (build-cost), SQLite (overkill, native dep), YAML (10x parse cost), monolithic JSON (bad PR diffs).

**Downstream:**
- `LacertMCP.Server/Schema/FieldAccessMap/` shipped with hard-coded entries from spec.
- `scripts/dump-field-access.csx` (a `dotnet script` runner) for bulk introspection later.
- `lacerte-mcp field-access set ...` CLI for one-off discoveries.
- `assertWritable(...)` helper in every write tool runs before any COM call.

**Source:** `docs/research/agents/04-field-access-map.md`.

---

## 2026-05-30 — Simulation store: single canonical shape, query form branches on year

**Chosen:** The simulation store keeps **one canonical shape** for DATA2/3/4. The simulated query entry point branches on `(year >= 2021)` before formatting the result — pre-TY21 returns the global flat-table shape; TY21+ returns the per-client-prefixed shape. Both branches read from the same store.

**Why:** Lacerte's TY21+ change was a *query form* change, not a *data* change — the underlying DBF is the same. Pre-building two shapes doubles write paths and invites drift. One canonical store mirrors how the live ODBC driver works internally.

**Alternatives rejected:** Storing both shapes (double-write footgun); per-year stores (massive duplication).

**Downstream:** `SimulationStore.cs` exposes one `ProcessQuery(sql, ctx)` method that internally calls `QueryNewForm` or `QueryOldForm` based on context. Tests cover both forms against the same seed.

**Source:** `docs/research/agents/06-simulation-mode.md` §3.

---

## 2026-05-30 — Two-mode parity rule (non-negotiable)

**Chosen:** "**Simulation and live must be observationally identical** for the happy path of every tool. A tool can't tell which mode it's running in by reading the response — same status values, same row shape, same column names, same TY21+ branching, same access-map rejections."

**Why:** Adapted directly from QB MCP `ARCHITECTURE.md` Boundary Invariant #2. Proven across 90+ tasks. Lacerte has more surface (TY-version-aware) so the rule is more load-bearing, not less.

**Alternatives rejected:** Letting sim be a "good enough" shape with documented differences — drift accumulates within 3 sessions; the rule's value is operational, not aspirational.

**Downstream:** Parity tests (`bothModes(name, body)` harness) run every behavioral test twice — once against `SimulationStore`, once against a record-replay live adapter (until real Windows CI exists). Any divergence fails CI.

**Source:** `docs/research/agents/06-simulation-mode.md` §9–10 + QB MCP `ARCHITECTURE.md` Boundary Invariant #2.

---

## 2026-05-30 — Per-year access-map overlay semantic (full-replace, not cumulative)

**Chosen:** Each overlay file under `Schema/FieldAccessMap/overlays/` (e.g. `ty21-not-supported.json`, `ty22-not-supported.json`, …) is scoped to its **exact** tax year. `FieldAccessMapLoader.LoadOverlay(taxYear)` reads exactly one file — `ty{yy}-not-supported.json` — and does NOT walk prior years or merge them. Each TY ships its own complete list of fields not supported in that build, even if a field was already dropped in an earlier year.

**Why:** Matches the design in `docs/research/agents/04-field-access-map.md` §6: "Overlays are keyed by exact taxYear. A TY22 entry does not inherit from TY21 — each year's 'not supported' list is shipped explicitly." The alternative (cumulative deltas walked back to a baseline year) would require the loader to read N files per call, merge them in a deterministic precedence order, and add a manifest-managed baseline year — all to encode information that is already trivially expressible by checking in N independent files. The author-time cost of duplicating "C1_99 = NotSupported" across `ty21`, `ty22`, `ty23` files is small; the runtime cost of merging N overlays per write is paid on every write.

**Alternatives rejected:**
- **Cumulative deltas inherited from a baseline year** (walk `ty21` → `ty22` → `ty23` when asked for TY24): adds loader complexity and turns "field dropped in TY22 and re-supported in TY24" — a real Intuit scenario — into an awkward override-the-override file rather than just an explicit TY24 entry that says ReadWrite.
- **Single multi-year file**: harder to diff across releases; harder for the CLI helpers to upsert; loses the file-per-year audit trail that maps cleanly to Intuit's annual SDK build cycle.

**Downstream:**
- File naming and the loader behavior are now locked. Any test that pins this semantic should seed `ty{yy}-not-supported.json` with a NotSupported entry for year `yy` and assert that `GetFieldAccess(..., yy)` returns `NotSupported` while `GetFieldAccess(..., yy+1)` falls through to the base map.
- README at `Schema/FieldAccessMap/README.md` and the `LoadOverlay` xmldoc explicitly call out the per-exact-year semantic so future contributors don't add inheritance assuming it was an oversight.
- Authoring discipline: every year that drops fields ships its own full overlay file. The `manifest.json#overlays` array is the authoritative list of years that ship an overlay.

**Source:** `docs/research/agents/04-field-access-map.md` §6.

---

## 2026-05-30 — MCP SDK version pinning: `ModelContextProtocol` 0.3.0-preview.4 (not 1.x)

**Chosen:** Pin `ModelContextProtocol` NuGet to **`0.3.0-preview.4`** in `LacertMCP.Server.csproj`. The earlier research report (`docs/research/agents/01-stack-decision.md`) cited "v1.3.0 as of May 8, 2026" — that was incorrect.

**Why:** The highest version actually published on NuGet at Phase-0-implementation time was `0.3.0-preview.4`. The SDK has not yet reached 1.x stable. The 0.3.x API is feature-equivalent for our needs (`WithStdioServerTransport()`, `[McpServerTool]`, `WithToolsFromAssembly()`) — build verified end-to-end with 105 tests passing.

**Alternatives rejected:** Waiting for 1.x — uncertain timeline, blocks the build today. Pinning to a private fork — overkill.

**Downstream:**
- Carry follow-up F9 in `Todo.md` to bump to 1.x when it ships.
- Watch SDK release notes for breaking changes between 0.3.x and 1.x — minimal blast radius (a handful of attribute usages).
- The research report's claim of "feature-equivalent to TS SDK" holds; only the version number was wrong.

---

## 2026-05-30 — WireLog format + PII redaction policy

> **Superseded by:** "2026-05-30 — WireLog redaction: HashSet walker, two scopes (P15-001/P15-006 supersedes prior single-regex / 4-field policy)" — see entry appended at the bottom of this file. The HOW-IT-WORKS prose below describes the pre-P15-001 design (single regex, four fields, FirstName/LastName/Address/EmailID NOT redacted). The current implementation is a `JsonNode` walker over two `HashSet<string>` keysets (disk + wire), and identity + address fields ARE redacted on disk scope. Do NOT edit `WireLog.cs:62-64` to add a sensitive field — those lines are XML doc comments now; the keysets live at `WireLog.cs:176` (`_diskRedactionKeys`) and `WireLog.cs:222` (`_wireRedactionKeys`).

**Chosen:** Debug wire log is **one JSON object per line** with the shape `{ts, op, args, durationMs, result | error}`, written to `logs/lacerte-YYYYMMDD.log` (dir overrideable via `LACERTE_DEBUG_LOG_PATH`), activated only when `LACERTE_DEBUG_WIRE=1`. Before every line hits disk, a single compiled regex in `src/LacertMCP.Server/Logging/WireLog.cs` (line 62-64) redacts the values of four field names: **`SSN`, `EIN`, `BankAccountNumber`, `RoutingNumber`** — case-insensitive, covering string / numeric / boolean / null literal forms. Operationally needed but lower-sensitivity fields (`FirstName`, `LastName`, `Address`, `EmailID`, dollar amounts, ClientNumber, dataPath) are **intentionally NOT redacted** — they are required to triage a wire trace and the log file is local-only with a user-only ACL implied by `%CWD%/logs/`.

**Why:** Regex-over-serialized-JSON covers arbitrary nested object shapes (sim/live envelopes, error context dicts, idempotency snapshots) with one rule — a structured-tree redactor would have to walk every `Dictionary<string, object?>`, `JsonElement`, and anonymous-object shape the codebase emits. SSN/EIN are statutory PII; BankAccount/RoutingNumber are direct-deposit credentials. The four were picked because they appear in DATA1/DATA2 field-name conventions and (per the source spec §1) are the credential surface the operator can leak by tailing a log. Mirrors QB MCP's `QB_DEBUG_QBXML` pattern per agent 07 §11.

**Alternatives rejected:**
- **Structured-tree redactor:** Forces every emitter to declare which dict keys are sensitive — drifts as new fields are added. The regex catches new emit sites by default.
- **Encrypt the log file:** Defeats the operational point (operator needs to grep it during a hang).
- **Redact everything by default, opt-in to expose:** Operators can't debug a 9008 `LengthExceeded` if the offending value is `***` — debug context is the log's reason to exist.
- **Off-by-default + emit at INFO when on:** That's what `LACERTE_DEBUG_WIRE=1` already is. Default-off keeps log files out of the support-bundle attack surface.

**Downstream:**
- Any new tool or session-manager call that handles a PII-carrying field **MUST** be threaded through `WireLog.Record(...)` so the redaction regex sees it (currently every chokepoint in `LacerteSessionManager` + `LacerteDsnReader` + `Bridge/LacerteAccessClient`/`Writer` per follow-up F11).
- Adding a new sensitive field name (e.g. a future `TaxIdNumber`) requires editing the regex in `WireLog.cs` (line 62-64) AND adding a test in `tests/Logging/`. Do **not** widen the regex to be a free-form `(?i)(ssn|ein|bank|account|routing).*` — false positives on legitimate field names (e.g. `BankName` is not a number) would silently corrupt log records.
- The lazy `WireLogConfig` cache is read once at process start — a test that needs a different dir uses `WireLog.EnableForTests(dir)` + `DisableForTests()` rather than mutating env mid-process.
- `Redact(json)` is `public` for tests by design — callers that emit ad-hoc log lines outside `Record(...)` should still pass them through `Redact` first.

**Source:** `Todo.md` task #75 + follow-up F11; `src/LacertMCP.Server/Logging/WireLog.cs` XML doc lines 33-38.

---

## 2026-05-30 — AutoReconnect retry policy: 3 attempts at [250, 500, 1000]ms on whitelisted transient HRESULTs

**Chosen:** `src/LacertMCP.Server/Resilience/AutoReconnect.cs` retries a wire call **at most 3 times** with a fixed schedule of **[250, 500, 1000]ms** between attempts (4 calls total including the initial). The retry trigger is a tight whitelist of **four** HRESULTs:
- `0x800706BA RPC_S_SERVER_UNAVAILABLE` — "The RPC server is unavailable"
- `0x80010108 RPC_E_DISCONNECTED` — "The object invoked has disconnected from its clients"
- `0x8001010A RPC_E_SERVERCALL_RETRYLATER` — "The message filter indicated that the application is busy"
- `0x80010001 RPC_E_CALL_CANCELED` — "Call was canceled by the message filter"

Anything else propagates **immediately** without retry. Any `LacerteSDKError` (TAPIStatus-bearing exception like `NotSignedIn`, `ConsentDenied`, `SessionExpired`) is **NEVER** retried — those need re-auth, not retry (`AutoReconnect.cs` line 138). On exhaustion the original last exception is rethrown with `Exception.Data["AutoReconnect.Exhausted"]=true` and `Attempts=4` for diagnostics. Wired into the live branch of every `_bridge.<method>(...)` call site in `LacerteSessionManager` per follow-up F12; sim path is untouched (sim never throws transient COM).

**Why:** The four HRESULTs are the canonical Windows COM/RPC "the other side blinked" set — pulled from QB MCP's `isTransientLiveError` per agent 07 §11 and confirmed against Lacerte SDK community traces. The `[250, 500, 1000]ms` schedule is exponential-ish (matches the QB MCP pattern that's landed across 90+ tasks) and totals **1.75s** of worst-case retry latency — short enough to stay under any reasonable MCP client timeout, long enough to ride out a Lacerte UI repaint or a RPC reconnect. Live-only because (a) sim doesn't throw COM exceptions and (b) wrapping sim calls in retry would mask logic bugs in the test harness with sleeps.

**Alternatives rejected:**
- **Wider HRESULT whitelist (every `0x8001xxxx`):** Would retry permanent errors like `RPC_E_ACCESS_DENIED`, lengthening the failure path with no upside.
- **Retry `LacerteSDKError`:** Would retry `NotSignedIn` 3 times, then fail with the same code 4 seconds later — actively worse UX than failing fast and pointing the operator at `lacerte-mcp login`.
- **Longer / unbounded backoff:** MCP tools have a perceived-latency budget; >2s of silent retry feels like a hang to the agent.
- **Tunable from env:** Adds a foot-gun for operators who'd raise the count to "fix" a non-transient bug. The whitelist is small + tight on purpose.
- **Jittered delays:** Single operator, sequential tool calls, no thundering-herd surface — pure overhead.

**Downstream:**
- Do **not** tune `BackoffMs` or `MaxRetries` without a corresponding `REGRESSION_CHECKLIST.md` live regression item — these constants are observed-good on the QB MCP and changing them silently shifts perceived latency.
- Adding a new transient HRESULT requires (a) an entry in `TransientHResults` with the symbolic name comment, (b) a new test under `tests/Resilience/AutoReconnectTests.cs`, and (c) a brief justification in this DECISIONS entry (amend, don't overwrite).
- `WithRetry` and `WithRetrySync` are both wire-call API — never wrap pure-CPU code in them.
- When Phase 9 lands the live bridge, all `_bridge.X(...)` call sites in `LacerteSessionManager` are wrapped via F12; new bridge call sites added later MUST use `AutoReconnect.WithRetry` or they bypass the policy.

**Source:** `Todo.md` task #76 + follow-up F12; `src/LacertMCP.Server/Resilience/AutoReconnect.cs` XML doc lines 10-30.

---

## 2026-05-30 — Pagination envelope: offset-based with `{rows, total, limit, offset, hasMore, nextOffset}` plus additive legacy keys through v0.1.x

**Chosen:** All paginated tools (`lacerte_client_list`, `lacerte_table_read`, future list-shaped tools) emit a single envelope shape via `src/LacertMCP.Server/Pagination/Pagination.cs`:

```
{ "rows": [...], "total": N, "limit": L, "offset": O,
  "hasMore": bool, "nextOffset": int? }
```

Pagination is **offset-based** (not cursor-based). `DefaultLimit=100`, `MaxLimit=1000` (hard ceiling — anything larger clamps). Negative `offset` is normalized to 0; `offset > total` clamps to `total`. The page is materialized in-memory via `Enumerable.ToList<T>()` so `total` is exact. Each tool currently retains legacy sibling keys for additive backwards-compatibility — `lacerte_client_list` keeps `{count, clients}` (per `ClientsTools.cs:35-37`), `lacerte_table_read` keeps `{count}` (per `TablesTools.cs:37`). **Those legacy keys are removed in v0.2.**

**Why:** Lacerte data is **bounded and materializable** — even the largest practical client roster fits in process memory (single-firm, single-operator, no streaming need); a cursor protocol would add wire complexity (opaque tokens, server-side state, expiration semantics) with no concrete upside. Offset-based pages compose with `limit/offset` URL-param conventions every operator already knows. The `MaxLimit=1000` cap prevents a runaway tool from materializing an unbounded result while leaving room for the documented "give me the whole module" pattern. Legacy keys preserved because **pre-pagination consumers were already in the wild** when F13 landed (test fixtures + downstream agents reading `result.count` directly) — additive carries them forward without forcing a coordinated upgrade.

**Alternatives rejected:**
- **Cursor-based pagination:** No streaming requirement (operator queries are bounded), server-side cursor state collides with the stateless tool model.
- **Page-number + page-size (1-indexed):** Loses precision when `total` shifts mid-pagination; offset-based is unambiguous when callers care about a specific row range.
- **Hard-remove legacy keys at F13 landing:** Would have broken in-flight consumers; the additive approach lets v0.1.x ship and gives v0.2 a clean breaking-change window.
- **Per-tool envelope shapes:** Drift within 3 tools — `Pagination.Page<T>` is the single source of truth.

**Downstream:**
- **v0.2 removal target:** Drop the legacy `count`/`clients` keys from `ClientsTools.cs:46-49` and the legacy `count` key from `TablesTools.cs:50-52` when v0.2 ships. Tracked under follow-up **F15** in `Todo.md` so the deferred breakage isn't lost.
- New paginated tools MUST route through `Pagination.Page<T>(...)` rather than rolling their own envelope; tests for new tools assert the full key set (`rows/total/limit/offset/hasMore/nextOffset`).
- `Page<T>` is purposely a value-type-shaped class (immutable, readonly props) — do not mutate after construction; tools serialize directly to JSON.
- Tools whose `_session` returns an `IEnumerable<T>` should pass a generous server-side ceiling (e.g. `int.MaxValue`) into the session call so the in-tool `Pagination.Page` does the only truncation — splitting truncation across two layers causes confusing `total < expected` results (see `ClientsTools.cs:32`).
- `total` is exact-on-materialize; if a future tool sources from a streaming live SQL path, it MUST count separately or document that `total = rows.Count` (not full result size).

**Source:** `Todo.md` task #77 + follow-up F13; `src/LacertMCP.Server/Pagination/Pagination.cs`; `src/LacertMCP.Server/Tools/ClientsTools.cs:35-49`; `src/LacertMCP.Server/Tools/TablesTools.cs:34-52`.

---

## 2026-05-30 — `.env.example` does not include `LACERTE_APP_ID` (CredMan + file-fallback are the only sources of truth)

**Chosen:** `.env.example` documents `LACERTE_APP_NAME` but explicitly does **not** include a `LACERTE_APP_ID=...` line. The line previously present (`LACERTE_APP_ID=00000000-0000-0000-0000-000000000000`) was removed and replaced with a comment block that points to the real source of truth: Windows Credential Manager (target `lacerte-mcp`, account `app-id`) minted by `lacerte-mcp register`, with a file-store fallback at `%APPDATA%/lacerte-mcp/config.json` (auto-on off-Windows or when `LACERTE_MCP_FORCE_FILE_STORE=1`).

**Why:** The .env.example is the literal first-contact onboarding artifact and documenting `LACERTE_APP_ID` there falsely implies the env var is read at runtime — it is not. `AppIdStore.Get()` (LacertMCP.Cli/Storage/AppIdStore.cs) and `Registration.GetStoredAppId()` (LacertMCP.Server/Bridge/Registration.cs) read only from Credential Manager / file. Adding env-var support (env > CredMan > file precedence) was rejected because it would (i) break the "registration happens once from a single source of truth" boundary invariant, (ii) re-open an AppID-leak surface that the 2026-05-30 "AppID GUID in Windows Credential Manager" decision explicitly closed, and (iii) invent a new contract for a one-operator personal tool. Removing the zero-GUID example also prevents new operators from pasting it and wondering why `register` still complains.

**Alternatives rejected:**
- **Add env-var support with documented env > CredMan > file precedence:** Violates single-source-of-truth, re-opens leak surface, adds maintenance for zero operator benefit (single-operator personal tool).
- **Keep the existing zero-GUID line and add a warning comment:** Confuses new operators; the existing "do NOT change AppID after first registration" comment already misled them once.

**Downstream:**
- README.md:94 and ARCHITECTURE.md:174 already correctly label `LACERTE_APP_ID` as runtime read-only / Credential Manager source-of-truth — no edits needed there.
- If a future contributor proposes re-adding `LACERTE_APP_ID` to `.env.example` or to the env-read paths, reject and cite this entry.
- No code change, no test change. Pure docs alignment.

**Source:** Phase 15 audit finding P15-005; `.env.example` lines 4-10; README.md line 94; ARCHITECTURE.md line 174; cross-reference 2026-05-30 "AppID GUID in Windows Credential Manager" entry above.

---

## 2026-05-30 — Status messages are en-US only (no localization seam) — P15-068

**Chosen:** `StatusCodes.StatusTable`, `SyntheticStatusCodes.StatusTable`, and the
`GetStatusInfo` unknown-code fallback emit hardcoded English `UserMessage`
and `Remediation` strings. `StatusInfo` has no `CultureInfo` overload.

**Why:**
- Single-operator English-speaking US deployment per `CLAUDE.md` "Single operator".
- The wire envelope already mixes our en-US strings with whatever the SDK
  echoes into `context.reason` / `context.rawError`. Localizing only the
  MCP layer would not produce a fully-localized response; we would still
  emit mixed-language output. Either fully translate (out of scope for a
  personal tool) or accept en-US for both layers (what we do).
- LLMs handle en-US technical strings reliably; routing through a
  `CultureInfo` plumbing layer would add complexity for zero current
  operator benefit.

**Alternatives rejected:**
- **`StatusInfo.UserMessage(CultureInfo)` overload + per-culture StatusTable
  dictionaries:** Real refactor (every throw site stays numeric, but the
  table grows N× per supported culture) for a benefit the operator does
  not need. Over-engineering for v1.

**Downstream:**
- New `StatusInfo` entries continue to be authored in en-US.
- Revisit only if the operator deploys against a non-en-US Lacerte install
  and observes `context.reason` text the LLM mishandles.

**Source:** `audit-findings-r2.json` P15-068; `src/LacertMCP.Server/Errors/StatusCodes.cs`; `src/LacertMCP.Server/Errors/SyntheticStatusCodes.cs`; `REQUIREMENTS.md` Locale bullet.

---

## 2026-05-30 — Error envelope carries `origin: "sdk" | "synthetic"` discriminator — P15-037

**Chosen:** `LacerteSDKError` exposes an `Origin` property derived from
`StatusCode >= 9000` (`"synthetic"`) vs `< 9000` (`"sdk"`). The wire-envelope
`SerializeError` adds an `"origin"` field next to `statusCode` /
`statusName` so consumers don't have to memorize the 9000+ numeric
threshold to know whether a remediation lives MCP-side (`synthetic`,
pre-flight / auth / bridge runtime) or operator-side (`sdk`, real Lacerte
TAPIStatus / TPSDKStatus state — look it up in Intuit's SDK docs).

**Why:**
- The 9000+ threshold is a load-bearing convention. Surfacing it
  explicitly in the envelope avoids relying on consumers (LLM or human)
  knowing the range allocation defined under the 2026-05-30 "Synthetic
  statusCode range" entry above.
- Derived once at the `LacerteSDKError` boundary so the existing ~25
  throw sites and constructors need no change; the wire serializer just
  reads `err.Origin`.
- LLMs route to the right remediation strategy faster: `synthetic` =
  "fix the MCP call args / flip a config flag"; `sdk` = "talk to the
  Lacerte install / operator".

**Alternatives rejected:**
- **Per-code lookup tool (`lacerte_explain_status_code(code)`):** Already
  covered by `lacerte_return_codes` (which emits an `origin` discriminator
  in its catalog). An in-envelope field beats a round-trip mid-failure.
- **Encode origin into `statusName`:** Names like `"DBError"` /
  `"SimulationOnly"` are not range-uniform; pattern-matching would be
  fragile.

**Downstream:**
- `WrapToolHandler.SerializeError` reads `err.Origin` and emits it in the
  error envelope (wired in tandem with the A_logging cluster's owned file).
- Document the `origin` field in `README.md`'s Errors subsection so MCP
  consumers know to expect it.
- New synthetic codes MUST stay in the 9000–9299 range so the
  discriminator stays correct without per-code overrides.

**Source:** `audit-findings-r2.json` P15-037; `src/LacertMCP.Server/Errors/LacerteSDKError.cs`; `src/LacertMCP.Server/Errors/WrapToolHandler.cs:93-106`.

---

## 2026-05-30 — Detail-row + whole-row writes are outside the access-map gate — P15-003

**Chosen:** Two write paths — `LacerteSessionManager.WriteDetail` (~line 784) and `LacerteSessionManager.CreateClient` (~line 874) — deliberately skip the `assertWritable(module, table, field, year)` access-map check that every `WriteField` call goes through. Both still run `RejectIfReadOnly(op)` (the universal `C{t}_0` read-only fail-closed rule from ARCHITECTURE.md is preserved). Safety for these paths comes from purpose-built client-side gates instead: `DetailsTools.ValidateDetailWrite` (Series/Code/StateAbbr/TSJ shape checks) for detail rows, and `CreateClientTools` (8-char ClientID cap + `^[A-Z0-9]+$` regex + TaxType↔Module match) for whole-row creates.

**Why:** The access map is keyed by the triple `{module}|{table}|{field}` — a shape that fundamentally cannot address (a) detail-row writes, which target a multi-column row (Series/Code/Amount/Description/...) with no single field name to look up, or (b) whole-row creates, whose individual field set isn't enumerable from outside the SDK (the SDK assigns the row + populates derived fields atomically inside `IClient.CreateClient`). Forcing a synthetic key (e.g. `module|table|*`) would either (i) be permanently `Unknown`, hitting the default-refuse path with `force:true` as the only escape — degrading every legitimate detail write into a force-flagged call, or (ii) be permanently `ReadWrite`, providing zero gate. Neither is honest. The purpose-built validators do the real work for these shapes; the access map remains the canonical gate for per-field writes only.

**Alternatives rejected:**
- **Synthesize an access-map row-level key** (e.g. `{module}|{table}|__row__`): hides the shape mismatch behind an opaque convention; future contributor reading the map can't tell row-level from field-level entries.
- **Run `assertWritable` on every field of the row pre-CreateClient**: SDK doesn't expose the canonical field set until after creation; would either over-block (refuse fields that exist in the bound DBF but not in our map) or under-block (no signal for fields the SDK auto-derives).
- **Move the gate to the bridge layer**: bridge already runs `BridgeInputValidation` (defense-in-depth alphabet/length checks); the access map is a *semantic* gate (is this field write-supported in this TY?) that belongs at the session-manager layer, not the wire layer.

**Downstream:**
- The two carve-out sites in `LacerteSessionManager.cs` (lines ~792-797 and ~881-886) carry inline comments pointing at this entry — keep both pointer comments in sync with this title if the entry is ever renamed.
- `ARCHITECTURE.md` Invariant #7 is tightened to read "consulted before every per-field write (`WriteField`)" with an explicit pointer to this entry for the row-level carve-out.
- Any new write entry point that targets a row-level or multi-field shape MUST either (a) extend the explicit-gate pattern (a new `Validate*Write` helper in the tool layer, mirroring `DetailsTools.ValidateDetailWrite`), or (b) document why it can ride the per-field access-map gate. Silently adding a third carve-out without a validator is a regression.
- Future schema work (per-DBF write-supported flag) could one day cover row-level writes; until then, the per-field map is the right shape and the carve-outs are the right answer.

**Source:** `audit-findings-r2.json` P15-003 (P14-002 carve-out documentation); `src/LacertMCP.Server/Session/LacerteSessionManager.cs:792-797, 881-886`; `src/LacertMCP.Server/Tools/DetailsTools.cs` (`ValidateDetailWrite`); `src/LacertMCP.Server/Tools/CreateClientTools.cs`.

---

## 2026-05-30 — COM lifetime: try/finally + Marshal.ReleaseComObject on every dynamic dispatch — P15-003

**Chosen:** Every `dynamic` COM dispatch site in `Bridge/` follows the canonical lifetime pattern: allocate the late-bound COM instance inside a `try` block, perform the dispatch, and release the RCW (Runtime Callable Wrapper) in the `finally` block via `System.Runtime.InteropServices.Marshal.ReleaseComObject(...)` wrapped in a best-effort `try/catch`. Per-call allocation + per-call release is the *only* allowed pattern — no caching, no static singletons, no shared instance across dispatches.

**Why:** `LacerteSDK_Access` exposes only static utility methods through its late-bound COM interface; caching an instance has no performance benefit (SDK does its own internal warm-up across calls) but would change lifecycle semantics (an in-flight call holds the RCW past expected scope, defeating GC pressure measurement and making test-time Mode switching ambiguous). The default CLR finalizer eventually releases an RCW, but only after a GC cycle — which can be tens of seconds under low memory pressure, and `LacerteSDK_Access` holds OS-level handles (file locks on DBFs, Intuit session cookies) that need prompt release. Explicit `ReleaseComObject` decrements the RCW refcount immediately. The `try/catch` around release is for the rare case where the RCW has already been Disconnected by a prior RPC failure — release would throw `InvalidComObjectException`, which is non-fatal at that point.

**Alternatives rejected:**
- **Cached COM instance reused across dispatches**: hides per-call OS handle lifetime, makes Live↔Sim mode switches in tests dirty (the cached instance survives the manager's Dispose), and provides no measurable speedup.
- **`using` + IDisposable wrapper**: `LacerteSDK_Access` doesn't implement `IDisposable` on its dynamic facade — a wrapper would need to swallow `ReleaseComObject`'s rare exception inside `Dispose`, defeating the standard `using` contract.
- **Forget the release and let GC handle it**: 10-30s release latency unacceptable under DBF lock pressure; observable as file-busy errors on the next operator action.
- **Release without try/catch**: a Disconnected RCW throws on release; eats the surrounding business logic's exception and confuses diagnostics.

**Downstream:**
- The canonical template lives in `Bridge/CanUseNewApisProbe.cs:96-103` — copy this shape for every new dynamic dispatch site.
- Current call sites: `Bridge/Writer.cs` (3 sites: `WriteToDBFDatabase`, `UpdateTaxReturn`, `WriteDetail`), `Bridge/Reader.cs` (1 site: `ReadFromDBFData`), `Bridge/CanUseNewApisProbe.cs` (1 site). A future site missing the pattern is a CI-failable lint candidate (Todo F-followup).
- Do NOT relax this rule for "trivial" dispatches — even a single-line late-bound call needs the `try/finally` shape because the dispatch itself can throw mid-call leaving an allocated RCW unreferenced.
- The `Bridge/LacerteAccessClient.cs` wrapper centralizes the allocation entry point but each Writer/Reader/Probe call site still does its own RCW release — wrapper does NOT track instance ownership across boundaries (intentional — bridge methods are short-lived; cross-method ownership would invite leaks).

**Source:** `audit-findings-r2.json` P15-003 (P14-004 invariant documentation); `src/LacertMCP.Server/Bridge/CanUseNewApisProbe.cs:96-103` (canonical template); `src/LacertMCP.Server/Bridge/Writer.cs`; `src/LacertMCP.Server/Bridge/Reader.cs`.

---

## 2026-05-30 — Idempotency cache: per-key SemaphoreSlim + 24h TTL + 10k entry cap — P15-003

**Chosen:** `LacerteSessionManager` serializes concurrent same-key writes via `ExecuteWithIdempotencyLock<T>(key, body)` (line 1317) using a `ConcurrentDictionary<string, SemaphoreSlim>` (`_idempotencyLocks`, lines 105-106). Each unique idempotency key gets its own `SemaphoreSlim(1, 1)` created lazily via `GetOrAdd`. Null/empty key bypasses locking entirely (no idempotency contract, no serialization). Cache entries themselves live in `_idempotencyCache` with `IdempotencyTtl = 24h` (line 115) and `IdempotencyCacheMaxEntries = 10_000` (line 114). Eviction is lazy/opportunistic — expired entries are dropped on the next `TryReplay` hit; over-cap pruning runs only inside `StoreIdempotent` when `_idempotencyCache.Count > MaxEntries` (drops expired-first then the single oldest).

**Why:**
- **Per-key beats one global lock**: two concurrent calls with different keys remain fully concurrent. Only same-key callers serialize, which is the actual contract the lock exists to enforce (TryReplay → execute → StoreIdempotent must be atomic per key, or duplicate executions slip through the cache miss window).
- **Semaphores never removed on release**: removing the semaphore from `_idempotencyLocks` after the last waiter releases opens a classic recreate-race trap (Thread A removes after release; Thread B does `GetOrAdd` and gets a disposed/orphaned reference). Leaving them in is a cheap memory cost (one `SemaphoreSlim` per ever-used key).
- **TTL = 24h matches the Intuit auth window**: entries created before re-auth are semantically stale (different session context, different operator state), so the cache lifetime tracks the auth ticket lifetime rather than an arbitrary number.
- **10k entry cap is empirically generous**: an operator running 100 idempotent writes/minute for an 8-hour day produces 48k entries; the 10k cap forces eviction long before memory becomes a concern but is high enough to avoid eviction during normal interactive sessions.
- **Lazy eviction (no timer, no background thread)**: a background scrubber would need its own lifetime management vs. the session, would burn CPU during idle periods, and would surface as a stray task in diagnostics; opportunistic-on-store is zero-overhead until the cache is actually full.

**Alternatives rejected:**
- **One global lock for the cache**: serializes all writes regardless of key — pathological under concurrent write tools.
- **No eviction (unbounded cache)**: long-running sessions leak memory; an operator who runs a multi-day batch script could OOM the server.
- **Eager removal of semaphores on release**: introduces the recreate-race trap; the memory savings are not worth the correctness cost.
- **Tunable from env**: opens the constants to operator-side tuning that silently changes the idempotency contract (lower TTL → spurious replay misses; higher cap → memory pressure). Constants live in source.
- **Active background scrubber thread**: extra moving part, extra Dispose surface, no measurable win.

**Downstream:**
- Do NOT remove a semaphore from `_idempotencyLocks` after release — the recreate-race is the load-bearing reason it stays. If memory pressure ever becomes real (millions of unique keys over many days), add a periodic scan that removes only semaphores whose `CurrentCount == 1` AND whose corresponding cache entry has been evicted; do NOT change the release-time behavior.
- Adding a new write path that needs idempotency MUST route through `ExecuteWithIdempotencyLock` — rolling a new lock-and-cache pair would defeat both the contract and the eviction budget.
- Tuning `IdempotencyTtl` or `IdempotencyCacheMaxEntries` requires a corresponding `REGRESSION_CHECKLIST.md` item — these constants encode a contract observable from the wire (same key + same payload → replay; same key + different payload → conflict 9002).
- `StoreIdempotent`'s eviction loop is intentionally a single LINQ-shaped scan over ~10k entries — cold path on the over-cap branch, fine to be O(n).

**Source:** `audit-findings-r2.json` P15-003 (P14-005 invariant documentation); `src/LacertMCP.Server/Session/LacerteSessionManager.cs:105-115, 1317-1334, 1364-1395`.

---

## 2026-05-30 — Bridge input validation layer fires before WireLog + COM dispatch — P15-003

**Chosen:** Every late-bound `dynamic` COM dispatch in `Bridge/Writer.cs` and `Bridge/Reader.cs` runs `BridgeInputValidation.Validate*Args(...)` as the FIRST statement of the method, before WireLog records anything and before any RCW is allocated. Four call sites currently route through this layer: `Reader.ReadFromDBFData` (line 43), `Writer.WriteToDBFDatabase` (line 41), `Writer.UpdateTaxReturn` (line 94), `Writer.WriteDetail` (line 156). Validators throw `LacerteSDKError` with a specific synthetic / SDK status code BEFORE the dynamic invocation — `ValidateAppId`, `ValidateDataPath`, `ValidateDbfName`, `ValidateClientNumber`, `ValidateFieldName`, `ValidateStateAbbrev`, `ValidateValue`, `ValidateNumericString`, and the per-entrypoint composites `ValidateWriteToDBFDatabaseArgs` / `ValidateUpdateTaxReturnArgs` / `ValidateWriteDetailArgs` / `ValidateReadFromDBFDataArgs`.

**Why:** Three ordering rationales, in priority order:
- **No PII in the log file from rejected calls.** WireLog redacts SSN/EIN/BankAccountNumber/RoutingNumber but not other fields (FirstName, dataPath, ClientNumber). A rejected call that NEVER should have been logged (e.g. a `dataPath` containing control chars from a misconfigured environment, or an `appId` with embedded braces from a malformed config) would otherwise be persisted to disk with all its values. Bridge validation fires first so the log file only carries calls that got past the structural gate.
- **No COM RCW allocation for trivially-bad inputs.** `LacerteSDK_Access` allocation is a few-ms cold-start cost; allocating and then immediately releasing for a request that was always going to be rejected (NUL in a string, oversized field name, garbage DBF name) wastes both the allocation cycle and the operator's perceived latency on what should be a fast-fail.
- **The validation message is the operator-actionable surface.** A rejected call returns a structured error with `field`, `value` (where safe), `reason` — much more useful than a deep COM stack trace from the SDK rejecting a marshalled value 4 layers down.

Defense-in-depth: higher tool-layer gates (`DetailsTools.ValidateDetailWrite`, `FieldWriteTools` access-map, `ConnectionStringBuilder`, `SqlTemplates`) already validate the public surface. Bridge-layer validation catches a future caller that bypasses the tool layer entirely — a script, a regression harness, a refactor that calls `_bridge.X(...)` directly — and still cannot push a malicious string into the late-bound COM marshaller.

**Alternatives rejected:**
- **Validate inside WireLog**: would mix logging with validation; logging concerns (redaction, format) are orthogonal to structural validation and combining them couples otherwise-independent failure modes.
- **Validate AFTER WireLog records the call**: leaks would-be-rejected inputs into the log file (PII surface).
- **Validate inside the SDK call (let COM reject)**: deeper stack trace, harder operator triage, RCW allocation cost paid for invalid calls.
- **Validate only at the public tool boundary** (tools-only, no bridge layer): leaves the bridge exposed to direct callers and to any future code path that constructs `_bridge.X(...)` calls outside the tool layer.
- **Loose validation (regex-only, no length caps)**: caps + alphabet are independent gates; regex alone misses the oversize-string class of attacks.

**Downstream:**
- Every NEW dynamic bridge method MUST call its composite validator (`Validate{MethodName}Args`) as the FIRST statement of the method body — adding it later is a regression that bypasses the security gate silently.
- Adding a new validator (a new field shape, a new length cap) lives in `Bridge/BridgeInputValidation.cs` only — do NOT scatter validation logic across Writer/Reader. Length-cap constants (`AppIdMaxLength`, `DataPathMaxLength`, `ShortStringMaxLength`, `DescriptionMaxLength`, `StringValueMaxLength`) are intentionally `internal const` so tests can pin them; widening one without a test update is the canonical landmine.
- The four current call sites are the audit-confirmed coverage list. If a fifth `dynamic` dispatch is added to `Bridge/` without a matching `Validate*Args` call, the bridge has a silent hole — treat as a CI-failable lint target (Todo F-followup).
- BridgeInputValidation throws `LacerteSDKError` (the bridge boundary's normal error type) so the existing `WrapToolHandler` envelope path surfaces validation failures with the standard `{success: false, statusCode, ...}` shape — no special handling needed at the tool layer.

**Source:** `audit-findings-r2.json` P15-003 (P14-050 invariant documentation); `src/LacertMCP.Server/Bridge/BridgeInputValidation.cs`; `src/LacertMCP.Server/Bridge/Writer.cs:41, 94, 156`; `src/LacertMCP.Server/Bridge/Reader.cs:43`.

---

## 2026-05-30 — WireLog redaction: HashSet walker, two scopes (P15-001 / P15-006 supersedes prior single-regex / 4-field policy)

**Chosen:** WireLog redaction is **NOT** a single regex over four field names. It is a `JsonNode` walker (`RedactNode` / `ScrubFieldValuePairs` in `src/LacertMCP.Server/Logging/WireLog.cs`) over **two** `HashSet<string>` keysets selected by a `RedactionScope` enum:

- **`_diskRedactionKeys`** at `WireLog.cs:176` — BROAD keyset (~25 keys) used for the on-disk debug log via `WireLog.WriteRecord`. Covers true secrets PLUS identity (`FirstName`, `LastName`, `MiddleName`), address (`Address1`, `Address2`, `StreetAddress`, `City`, `Zip`, `ZipCode`), free-form notes (`Description`), and error-context echoes (`rawError`, `reason`, `odbcMessage`, `message`). Suitable for an archived log that may be attached to a bug report.
- **`_wireRedactionKeys`** at `WireLog.cs:222` — NARROW keyset (~17 keys) used by `WrapToolHandler` for the MCP wire envelope. Covers ONLY true secrets — `BankAccountNumber`, `RoutingNumber`, every `SSN`/`TIN`/`EIN` variant (`SSN`/`TaxpayerSSN`/`SpouseSSN`/`DependentSSN`/`TIN`/`ITIN`/`PTIN`/`EIN`/`EmployerEIN`/`FederalID`/`FedEIN`), `DateOfBirth`/`DOB`/`BirthDate`, `EmailID`/`Email`, all phone variants, and `odbcMessage`. `reason` / `rawError` / `Description` / `City` / `Zip` pass through on the wire so the LLM consumer still sees actionable diagnostics and operator-facing detail rows.
- **`_piiFieldCodes`** at `WireLog.cs:262` — Lacerte DATA1-Individual field codes (`C1_14`, `C1_15`, `C1_19`, `C1_21`, `C1_27`, `C1_28`, `C1_29`, `C1_32`, `C1_71`, `C1_72`). Consulted in BOTH passes: as a KEY name in `RedactNode` (catches the ODBC dict-row shape `{"C1_15":"111-22-3333"}`) and as the VALUE of a sibling `field` key in `ScrubFieldValuePairs` (catches the WriteField payload `{"field":"C1_15","value":"111-22-3333"}`).
- **Fallback regex** at `WireLog.cs:285` — fires ONLY when input fails `JsonNode.Parse` (malformed JSON). Mirrors the broad disk-scope keyset plus the PII field codes. Not the primary mechanism.

**Why:** A `HashSet`-keyed `JsonNode` walk covers nested objects, arrays, and dict-row shapes the regex couldn't reach without fragile pattern accretion (P14-018 / P14-019 / P15-018 / P15-019 series). Splitting wire from disk (P15-001) lets the LLM consumer see error prose without seeing taxpayer identity, while the on-disk log — which may leave the host — gets the wider scrub. Adding identity + address keys to the disk scope (P15-006) was the foundational round-2 fix; the prior 4-field policy was insufficient because Lacerte responses inline `FirstName`/`LastName`/`Address` in routine read paths.

**Alternatives rejected:**
- **Single keyset for both scopes** (the pre-P15-001 design): forces a choice between "scrub the LLM-facing error prose" and "leak taxpayer identity to disk." P14-018 / P14-019 collapsed to one set and immediately re-introduced the wire-side prose loss; P15-001 split them back out.
- **Regex-only redactor over serialized JSON** (the pre-P14-018 design): cannot reach the ODBC dict-row shape (`{"C1_15": ...}` keyed by raw column name) or the WriteField pattern (`{"field": "C1_15", "value": ...}`) where the secret is keyed by a name carrying no PII semantics. The walker handles those; regex remains only as a malformed-JSON fallback.

**Downstream:**
- **Adding a new sensitive field**: pick the correct scope (or both), append to `_diskRedactionKeys` (`WireLog.cs:176`) and/or `_wireRedactionKeys` (`WireLog.cs:222`), add the field name to the fallback `_redactRegex` alternation (`WireLog.cs:285`) if disk-scope, and add a test under `src/LacertMCP.Tests/Logging/WireLogRedactionTests.cs`. Do **NOT** add a new regex. Do **NOT** edit `WireLog.cs:62-64` — those lines are XML doc comments now (the line numbers in the superseded entry above are stale).
- **Adding a new PII Lacerte field code** (e.g. a future `C1_NN` that holds an SSN/DOB/etc.): append to `_piiFieldCodes` (`WireLog.cs:262`) and to the fallback regex alternation so BOTH the dict-row shape AND the WriteField shape are scrubbed.
- **Line-number drift policy**: this entry cites line ranges with a member-name anchor (`_diskRedactionKeys at line 176`) rather than a bare line range so future refactors that shift code by ±20 lines don't break the citation the way the superseded entry's bare `line 62-64` reference broke.

**Source:** `audit-findings-r3.json` P16-034; `src/LacertMCP.Server/Logging/WireLog.cs:176, 222, 262, 285`; supersedes the 2026-05-30 "WireLog format + PII redaction policy" entry above; round-2 work cross-references P14-018 / P14-019 / P15-001 / P15-006 / P15-017 / P15-018 / P15-019.

---

## 2026-06-10 — AutoReconnect transient-retry is unsafe for append-only wire ops — retry anyway, verify after (R6-41)

**Chosen:** `AutoReconnect.WithRetry` / `WithRetrySync` retry transient COM/RPC failures (the four whitelisted HRESULTs) for EVERY wrapped wire op, **including the append-only ones** — `WriteDetail` (SDK `WriteToDetailFile` only appends, spec §2), `CreateClient` (appends a DATA1 row + mints a ClientNumber), and `Register` (mints/refreshes the 24h ticket). There is no write-op carve-out from the retry policy.

This entry documents the policy that three code comments have cited since P18 (`Session/LacerteSessionManager.cs` Register ~"P18 — opName threads through…", WriteDetail ~"P18 — opName=\"WriteDetail\" surfaces in the retry log…", CreateClient ~"P18 — opName surfaces in retry log records…", and `Resilience/AutoReconnect.cs` `WithRetry` XML doc). The entry did not previously exist (audit R6-41); the comments were referencing intent that was never written down. The short reference phrase those comments use — "AutoReconnect transient-retry is unsafe for append-only wire ops" — names THIS entry.

**The hazard being accepted:** a transient HRESULT can surface AFTER the SDK has already committed the write (e.g. the RPC channel drops between the SDK's commit and the marshalled return). The retry then re-executes a committed op:
- `WriteDetail` — re-append → duplicate detail row (no primary key, so the SDK happily appends twice);
- `CreateClient` — attempt 2 hits the duplicate-ClientID rejection, which can MASK the fact that attempt 1 succeeded (the operator sees DuplicateClient and may assume the client never got created);
- `Register` — benign (idempotent re-auth).

**Why the risk is accepted (rather than excluding writes from retry):**
1. The whitelisted HRESULTs (`RPC_S_SERVER_UNAVAILABLE`, `RPC_E_DISCONNECTED`, `RPC_E_SERVERCALL_RETRYLATER`, `0x80010001`) overwhelmingly fire at call DISPATCH (server gone, busy, filter rejection) — i.e. before the SDK ever ran — not on the post-commit return path. The double-commit window is real but narrow.
2. Every retry is observable: P15-014/P18 emit `AutoReconnect.retry` and `AutoReconnect.exhausted` WireLog records carrying `opName`, so a forensic grep distinguishes a retried read (ignorable) from a retried append-only write (verify). `StatsRegistry` counters surface aggregate retry pressure via `lacerte_request_stats`.
3. The alternative — never retrying writes — converts every transient COM blip into an operator-visible failure on exactly the highest-stakes ops, and the operator's natural reaction (manually re-running the tool) carries the SAME double-commit risk with less telemetry.
4. The idempotency layer (P14-005/P17-004) absorbs the operator-level retry path: a keyed retry of an already-Succeeded write replays from cache instead of touching the wire again.

**Operator guidance (the load-bearing part):** when a retry-exhausted error (`Exception.Data["AutoReconnect.Exhausted"]=true`) — or any `AutoReconnect.retry` log line — follows a `WriteDetail` or `CreateClient`, do NOT blindly re-issue the write. Verify with a read-after-write first: `lacerte_detail_read` (count + inspect the target rows) after `WriteDetail`; `lacerte_client_list` / `lacerte_client_read` (look for the ClientID) after `CreateClient`. Re-issue only if the write demonstrably did not land; if a duplicate landed, the recovery is `replaceIndex` row correction in sim (live row correction is still gated by 9019 LiveReplaceIndexUnsupported — see the missing-tools list).

**Downstream:** any NEW append-only bridge op wrapped in `AutoReconnect.WithRetry` MUST pass `opName` so its retries are greppable, and its tool docs should repeat the read-after-write guidance. If live verification (Phase 9+) shows post-commit transients are more common than assumed, revisit with a write-specific policy (e.g. retry only `RPC_E_SERVERCALL_RETRYLATER` for writes).

**Source:** audit `audit-findings-r6.md` R6-41; `src/LacertMCP.Server/Resilience/AutoReconnect.cs`; `src/LacertMCP.Server/Session/LacerteSessionManager.cs` (Register / WriteDetail / CreateClient AutoReconnect call sites).

## 2026-06-11 — Explicit-context `*At` read overloads; ContextScanGate retired (R6-D2)

**Chosen:** `LacerteSessionManager` gains four explicit-context read overloads — `ListClientsAt` / `ReadClientAt` / `ReadDetailAt` / `ReadEFStatusAt` — each taking `(dataPath, taxYear, module)` per call and resolving a **read-only per-call `SessionContext`** that never touches the global `Context`. Tuple validation is the shared `ValidateContextTuple` extracted from `SetContext`, so an invalid tuple produces the identical structured error on either surface. The two multi-tuple scan tools (`lacerte_firm_dashboard`, `lacerte_year_over_year`) now read exclusively through these overloads; the snapshot/set/restore shims and the `Tools/Internal/ContextScanGate` semaphore are deleted.

**Why:** The gate only serialized the two tools that opted in. A concurrent NON-scan call (e.g. `lacerte_field_write`) could still observe a scan-flipped read-only tuple mid-fan-out and fail 9001 FieldIsReadOnly — or worse, read the wrong year/module. Per-call contexts make the scans true pure reads; there is no longer any window in which the operator's context is not their own.

**Shape decisions:** (1) The `*At` surface is **reads-only by design** — writes must continue through the active context so the read-only session flag and idempotency fingerprints stay anchored to one tuple; do not add `WriteFieldAt`. (2) Each overload records under its own WireLog op name (`ListClientsAt` etc.) with the tuple in args; `lastNameFilter` keeps its canonical key so the R6-12 disk-scope scrub applies unchanged. (3) Live mode: the overloads sit behind the same `ThrowIfLiveUnwired` gate as the active-context reads; when Phase 9 wires ODBC, both surfaces wire up together (the `*At` form maps naturally onto a per-query connection string).

**Test contract:** reference-equality (`Assert.Same`) on `SessionStatus().Context` before/after a scan — `SessionContext` is an immutable record the manager only replaces wholesale, so same-reference proves no `SetContext` happened. `SessionManagerAtOverloadsTests` pins parity, isolation, validation, and the NotSignedIn gate.

**Source:** audit-findings-r6.md R6-09/R6-D2; Todo.md Phase 20 P20-001/P20-002.

## 2026-06-11 — MCP SDK 1.4.0 bump (F9) + System.Text.Json 10.0.7 floor

**Chosen:** `ModelContextProtocol` 0.3.0-preview.4 → **1.4.0** (first-party stable line; netstandard2.0 TFM works on net48). `System.Text.Json` 8.0.6 → **10.0.7** in Server + FieldAccessDumper — NU1605 floor imposed by `ModelContextProtocol.Core` 1.4.0 (STJ 10.x still targets net462+/netstandard2.0). `Microsoft.Extensions.Hosting` stays 8.0.1; NuGet unifies the abstractions packages (Hosting.Abstractions / Logging.Abstractions / DI.Abstractions / Options / Primitives) up to 10.0.7 transitively — mixed 8.x runtime + 10.x abstractions verified by the full suite, server boot, and the discovery-roundtrip harness.

**Server-code API impact: zero.** `WithStdioServerTransport()` / `[McpServerTool]` / `WithToolsFromAssembly()` / `WithPromptsFromAssembly()` all unchanged. Test-harness client API renames only: `IMcpClient` → concrete `McpClient`, `McpClientFactory.CreateAsync` → static `McpClient.CreateAsync`, list/get calls take an optional `RequestOptions` before the token (pass `cancellationToken:` named).

**Behavioral trap worth remembering:** Hosting.Abstractions 10.x **schedules `BackgroundService.ExecuteAsync` asynchronously** instead of running it synchronously up to the first await inside `StartAsync`. `HeartbeatWriter` relied on the old behavior for its "file on disk by the time startup returns" contract — the startup sweep + immediate `TryWrite` now live in a `StartAsync` override (the only correct place once the 8.x quirk is gone). Audit any future `BackgroundService` for the same assumption.

**Source:** Todo.md Phase 20 P20-003/P20-004; NuGet flatcontainer metadata for ModelContextProtocol[.Core] 1.4.0 + System.Text.Json 10.0.7.

## 2026-11-11 — Live reads wired; writes verified by read-back; live failures throw

**Found:** every live read threw 9201 (the ODBC layer was never connected), the server never called `Register()` (every data tool returned 203 NotSignedIn in both modes when run as a real MCP server), and a non-Success status from the live bridge was *returned* — `lacerte_field_write_bulk` counted e.g. DBFNotAccessable as a success.

**Decision:**
- `LacerteSessionManager.Live.cs` answers every read from ODBC. Rows are normalized to the sim shape (right-trimmed DBF strings, ISO dates, `clientNumber`/`stateAbbrev`/`subClientId` meta). Filters sim applies case-insensitively in memory are applied in memory in live too (the driver's LIKE is case-sensitive). One cached reader per (dataPath, year, module), locked per reader.
- Field writes (single + bulk) re-read the cell over a **fresh** ODBC connection and fail with **9022 WriteNotVerified** on mismatch. Leading zeros are significant; case-only, numeric-format and date-format differences count as matches with a note. `verified:null` when the target row can't be identified (no claim made).
- A non-Success live status throws `LacerteSDKError` (sim parity), in WriteField / WriteDetail / CreateClient.
- `StartupRegistration` hosted service calls `Register()` once at startup (Boundary Invariant 8 as written).

**Live-verify:** real column names for DATA2/4 subclient id, TY21+ per-client table names, client-number format (`^[A-Z0-9]{1,8}$`), and whether the driver needs a fresh connection to see COM writes.

## 2026-11-11 — HTTP transport + control page on the Lacerte PC

The SDK is local-only, so the shared office deployment is the server itself on the Lacerte PC (`--http`), not a hub. HttpListener + the SDK's `StreamableHttpServerTransport` (netstandard2.0; ModelContextProtocol.AspNetCore needs net8). Bound to loopback + the PC's Tailscale IPv4 (re-resolved every 30s); callers identified by `tailscale whois`; a whois failure is a 503 that names the cause and is never cached (lesson from the QuickBooks hub outage of 2026-11-11). Per-device access pinned to StableID. Per-connection context via `SessionScope` (AsyncLocal, flowed by `FlowExecutionContextFromRequests`) — stdio behaviour unchanged. Runs as a Startup-folder launcher in the user's session (not a service) because the SDK and Intuit sign-in need the desktop.

## 2026-11-15 — Round-7 deep review: live write failures raise; content rules run in both modes

**Chosen:** `LacerteSessionManager.WriteField` / `WriteDetail` convert a non-Success TAPIStatus **returned** by the live bridge into a structured `LacerteSDKError` (after the Success-only idempotency store, so failures are still never cached). The bridge's content rules (`BridgeInputValidation.ValidateValue` / `ValidateDetailRowContent` / `ValidateCreateClientText`: 255/50-char caps, C0 control characters, NaN/Infinity, non-scalar) now run at the session chokepoint in **both** modes. Field-write content violations report `9015 FieldWriteInvalid`, create-client text violations report `24 InValidClientName` (was `9008 DetailWriteInvalid`, whose message is about detail-row shape). A live `dryRun` applies the same pre-TY21 refusal (`9202`) and identifier-shape checks as the commit.

**Why:** the `ILacerteBridge` contract says "failures throw" and the sim throws, but `Bridge.Writer` returned raw ints. The single-write tools and `lacerte_field_write_bulk` reported `success:true, statusCode:2` (DBFNotAccessable) for a rejected live write, which an LLM reads as a landed write. That broke the two-mode rule in the most dangerous direction. Sim also accepted values live rejected, and a live preview passed writes the commit would refuse.

**Source:** round-7 review (Todo.md Phase 21 R7-01/R7-12/R7-13).

## 2026-11-15 — Idempotency fingerprint includes the backend mode; sim cache file is separate

**Chosen:** `BuildPayload` canonicalizes `{op, mode, args}` (mode between op and args), and the default persisted cache for simulation is `idempotency-cache.sim.json`; live keeps `idempotency-cache.json`. An explicit `LACERTE_IDEMPOTENCY_PERSIST_PATH` shared by both modes now yields `9102 IdempotencyConflict` on cross-mode reuse instead of a silent replay.

**Why:** sim seeds use the real install datapaths (`C:\Lacerte\24Tax\IData`). A sim session on the operator's box could cache `CreateClient(..., key)` → `(Success, "1003")`, and a live process within 24h replayed it. The wire never fired, and the returned number could name a different real client.

**Consequence:** fingerprints persisted before this change no longer match. Within their 24h TTL, a byte-identical retry surfaces 9102 instead of replaying. This is accepted because live mode has not run against a real Lacerte box yet, and the sim file moved anyway. The R6-01 cross-process test helper mirrors the new canonical form.

## 2026-11-15 — Error-envelope mapping: ArgumentException → 9017; cancellation propagates

**Chosen:** `WrapToolHandler.Run` maps `ArgumentException` (incl. `ArgumentOutOfRangeException`) to `9017 InvalidArgument` with `{argument, reason[, value]}`, and **rethrows** `OperationCanceledException` instead of wrapping it.

**Why:** Pagination's negative-limit guard, `lacerte_client_find`'s blank-name / limit checks, ClientResourceTools and ConnectionStringBuilder all throw `ArgumentException`. These are caller errors, but they reached the LLM as `9203 InternalServerError` ("set LACERTE_DEBUG_WIRE=1 and file an issue"). A host cancellation (`notifications/cancelled`) is not a server fault; the MCP SDK owns cancellation semantics. Bulk tools still catch per-row cancellation themselves and return their partial `stoppedEarly` envelope.

## 2026-11-15 — LACERTE_DEFAULT_TAX_YEAR: honored by set_context; invalid values ignored

**Chosen:** `lacerte_set_context`'s `taxYear` is optional (`int? taxYear = null`, placed after `module`; MCP binds by name) and falls back to `LACERTE_DEFAULT_TAX_YEAR`, else `9017`. An invalid value (non-integer, < 2018, > UtcNow.Year+1) is **ignored** (treated as unset), matching EnvValidator's "… — ignored" warning. Previously it was a fail-loud throw.

**Why:** the docs, HelpTools and the code 11/25 remediation all promised the fallback, but nothing read it. The fail-loud throw ran inside the singleton HeartbeatWriter resolves at host start, so a typo killed the server before the MCP handshake. That happened right after stderr had told the operator the value was ignored.

## 2026-11-15 — Wire redaction: PII value slots in diff/audit shapes; FieldAccess labels exempt

**Chosen:** when an object's `field` is a true-secret code (`_piiFieldCodes`), every value-slot sibling is masked. Value slots are `a`/`b`, before/after, old/new, from/to, prior/current, original/updated, `delta`, and any `*Value` / `*Values`; addressing keys like `clientNumber` and `reason` are left alone. Separately, a PII-code **key** whose value is exactly a `FieldAccess` enum name (`ReadWrite`, `ReadOnly`, …) is not masked.

**Why:** `lacerte_diff_clients` (`{field, a, b}`) and `lacerte_year_over_year` (`{field, fromValue, toValue}`) returned SSN/DOB/email/bank values unmasked, because only a sibling literally named `value` was scrubbed. Conversely, `lacerte_field_access_map` is keyed by field code, so the LLM saw `"C1_15":"***"`. That hid writability for exactly the fields where it matters most. No SSN/DOB/email/bank value can equal an access-enum literal.

## 2026-11-15 — Bulk batches: context pinned per row; in-batch duplicate clientIds rejected up front

**Chosen:** the three bulk write tools pass the context they validated as `expectedContext` to every per-row session call, and the chokepoint throws `9016 ContextMismatch` if the active context changed (value equality, so re-setting the identical tuple is fine). `lacerte_client_create_bulk` rejects an `entries[]` that repeats a clientId (case-insensitive) with `9017` (`context.duplicates`) before any row runs, in dry-run and commit alike.

**Why:** a mid-batch `lacerte_set_context` silently retargeted the remaining rows. Dry-run rows are applied then undone one at a time, so `[SMITH, smith]` previewed as two successes, and the commit then half-applied and stopped on DuplicateClient.

## 2026-11-15 — AutoReconnect sees through the bridge's 9201 wrapper

**Chosen:** `AutoReconnect.IsTransient` treats `LacerteSDKError(BridgeUnavailable 9201)` as transient iff its `InnerException` is (non-SDK and) one of the four whitelisted HRESULTs. Every other TAPIStatus-bearing error is still never retried.

**Why:** every live Bridge method wraps all exceptions as 9201, so the retry policy chosen on 2026-05-30 (and R6-41, retry-then-verify for append-only ops) never ran against the real bridge, only against test fakes. Companion fix: `LacerteAccessClient.CreateClient` reads the assigned `ClientNumber` best-effort *after* the commit. A failed property read now returns Success with a null number instead of 9201, which a retry would have turned into DuplicateClient.

## 2026-11-15 — Simulation visibility gate (reader/writer) replaces the per-op dry-run locking

**Chosen:** a single `ReaderWriterLockSlim _simGate` (SupportsRecursion). It is taken **exclusive** for sim client creation and for every sim dry-run (field / detail / create), and **shared** for every sim read core (ListClients, ReadClient, ReadTable, ReadDetail, ReadEFStatus). Real field/detail writes do not take it; they keep the per-client lock. Lock order: `_simGate` → per-client write lock → `lock(list)`. The gate is entered and exited only around synchronous bodies, never across an `await`.

**Why:** sim dry-run is "apply, then undo". The per-client lock serialized dry-runs against writers, but readers never took it, so a concurrent read could return a dry-run value, a phantom detail row, or a phantom client. Live has no such window. A shared/exclusive gate makes every read see either before or after a dry-run, never the middle, without serializing reads against each other.

**Also (second pass):** `WrapToolHandler` maps `ArgumentException` to 9017 **only** when this server's own code threw it (`TargetSite` namespace `LacertMCP.Server*`). BCL-thrown ones are in-server bugs and stay 9203. The idempotency lock acquirer re-checks that it holds the semaphore still registered for the key.

## 2026-11-15 — The Intuit SDK Developer Instructions PDF is the primary source; the bridge follows it

**Chosen:** the live bridge, the ODBC builder and the detail-row validation now follow the public Intuit *Lacerte Software Development Kit Developer Instructions* (https://static.developer.intuit.com/resources/Lacerte_SDK_Developer_Instructions.pdf). Where `Lacerte_MCP_Structure_Spec.md` or the `docs/research` notes disagree, the PDF wins; the spec now carries a "Corrections from the primary source" section. Specifically:
- Objects come from `LacerteAccess` factories, not undocumented ProgIDs.
- TPSDKStatus raw values 0..4 map to 200..204.
- The documented `ReadFromDBFData` / `WriteToDBFDatabase` / `UpdateTaxReturn` / `CreateClient` signatures are used, with String values.
- The connection string uses `DataDir` and a 4-digit `TaxYear`.
- TY21+ state tables are named `-Detail-ClientStateInfo` / `-Detail-SubClientStateInfo`.
- Detail-file column constraints are enforced in both modes. TSJ is stored as Taxpayer/Spouse/Joint.

**Fail-closed where the PDF documents no COM API:** live detail-row writes return `9202 SimulationOnly`. The SDK writes detail files through its ODBC driver, whose write path is not wired yet. A live create returns Success with a null ClientNumber because the SDK returns none.

**Inference flagged:** the `TaxModule` enum's integer values are not printed. The .NET sample's `(TaxModule)(SelectedIndex + 1)`, together with the documented module order (Individual … Benefit), gives ordinal = index + 1 (`Modules.TaxModuleOrdinal`). TPSDKStatus 1..4 follow the same C# enum-position rule from the documented `ConsentDenied = 0`.

## 2026-11-15 — PDF field-access rows: literal entries only, I/P scope, no fail-open across years

**Chosen:** the PDF appendix's literal access rows ship as `source: "sdk-pdf"` entries. The documented DATA1/DATA5 global-field rows go in the Individual and Partnership shards. The structural DATA2–DATA4 rows go in all nine. The TY21 not-supported lists form the exact-year TY21 overlay. Range rules ("remaining non-global fields") are not encoded, so the 2026-05-30 fail-closed default stands. **No base entry may be ReadWrite when the PDF removes that field in a later year without a per-year overlay**: `C1_G38` is omitted for this reason. Doctor Warns until entries beyond the `sdk-pdf` baseline exist.

**Why:** the 2026-05-30 decision said the map ships with the spec's hard-coded entries, but the shards had shipped empty. Encoding ranges or other modules from a non-module-scoped table would widen the write surface beyond what the source states literally.

## 2026-11-16 — Workstations connect through a PowerShell bridge, not mcp-remote

Claude Desktop's config file only starts local (stdio) programs, and its remote "connectors" go through Anthropic's cloud, which can't reach a tailnet IP. The usual fix (`npx mcp-remote`) needs Node on every workstation. Instead, the Lacerte PC serves `bridge.ps1`, a ~100-line relay that runs on the Windows PowerShell 5.1 every Windows PC already has. It opens a new connection per message (a pooled one hung after a server restart in testing), replays `initialize` when the server says the session is gone, and answers every request even on failure so the app never waits forever. Claude Code skips the bridge (it speaks HTTP). Setup and bridge are served by the server itself, so they always match its version and address, and they carry no data, so any identified tailnet device may fetch them; access is still decided per device on `/mcp`.


## 2026-11-16 — Self-update: `lacerte-mcp update` pulls GitHub releases in place

**Chosen:** a CLI verb (`src/LacertMCP.Cli/Commands/UpdateCommand.cs` + `src/LacertMCP.Cli/Update/`) that reads the GitHub Releases API for `RealDealCPA-VR/LacertMCP`, downloads `LacertMCP-v*.zip`, verifies size + the SHA-256 GitHub publishes per asset, and swaps `server\`, `cli\`, `dumper\` in place after copying them to `backups\`. When `install-http.ps1`'s Startup launcher runs the install it is stopped (wscript loop first, then the server) only after the download is verified, and restarted afterwards — including after a rolled-back swap — then `/healthz` is polled. Locked files (the CLI's own exe; a server under `--allow-running`) are renamed to `*.old-update` and swept on the next run. `--schedule daily` adds a per-user "Interactive only" scheduled task; no elevation is needed for any of it, because the URL ACL and firewall rule persist from the install. From a git working copy the verb fast-forwards to upstream instead.

**Revised 2026-11-17 (review fixes):**
- *Field map: per-entry merge, not per-file keep.* The old rule kept any installed base shard over 2 bytes that differed from the release's; releases ship non-empty curated shards (and v0.1.0 shipped 3-byte `{}\n`), so every install froze its shards and curated safety fixes (ReadWrite → ReadOnly) never arrived. Now `Update/FieldMapMerge.cs` starts from the release's shard, adds installed entries the release lacks, and lets installed entries whose `source` is not a curated release source (`sdk-pdf`, `spec`) override; curated installed entries are replaced by the release's. `install-http.ps1` calls the same code through the hidden verb `lacerte-mcp field-access merge --from <old base> --into <new base>`, so there is one rule. Rejected: a source allow-list of PC sources (`live-probe`, `manual`, ...) — an operator's custom `field-access set --source` tag would then lose to the release.
- *Rollback on a bad new version.* A swap whose server doesn't report the release's ProductVersion, or that doesn't answer `/healthz`, is restored from its backup and restarted (`rolled back to vX` in `update.log`, exit 1), so the next run doesn't call it up to date. Only the exact `LacertMCP-v<version>.zip` asset is accepted, and tags with `-` publish as GitHub prereleases (skipped by `/releases/latest`).
- *Interrupted swaps.* `.update-pending` (backup dir + versions) exists only while files are being swapped; a run that finds it restores that backup first (under the update lock).
- *Launcher start/stop.* The launcher is started through `explorer.exe <vbs>` by both the installer and the updater: Explorer hands it to the signed-in user's shell, so it runs exactly as at logon — non-elevated (an elevated launcher can't be inspected or stopped by a later non-elevated update), with the logon environment (no `LACERTE_SIMULATION` or `GITHUB_TOKEN` from a dev shell), the profile as cwd, normal priority, and outside a scheduled task's job object. The updater falls back to a scrubbed-environment `wscript.exe` only when no new launcher appears within 15 s (no shell, or `.vbs` re-associated); the installer instead tells the operator to sign out/in, since its own fallback would be elevated. Rejected: `ProcessStartInfo` alone (inherits rights and the task's job), a one-shot scheduled task (leaves a task behind), `runas /trustlevel` (a restricted, not a normal, token). Stopping plans first and kills nothing if anything is unstoppable (then it asks for a sign-out); it kills only the wscript whose command line names the full launcher path and the server whose parent is that wscript (or whose parent is gone), in the current session; other servers from the install get the stdio refusal. Process paths come from `QueryFullProcessImageName` with limited-query rights, which works on elevated same-user processes; an unreadable one is not counted as ours.
- *Scheduled task from XML.* `schtasks /SC DAILY` can't set `StartWhenAvailable`, so a PC asleep at 03:00 never updated; the task is now registered with `/XML` (StartWhenAvailable, interactive token, least privilege, AC or battery, normal priority, 1 h limit).
- *Installer.* Refuses to run from the install folder (it would delete `server\` before copying it; the updater no longer copies it there and removes an old copy), always writes `LACERTE_DATA_ROOT` (default `C:\Lacerte`), remembers `-DataRoot` / `-Port` / `-Simulation` in `install.json`, fails on a `netsh http add urlacl` error, writes the `.vbs` as UTF-16, and `-Uninstall` also removes the scheduled task and saves the field map to `%APPDATA%\lacerte-mcp\fieldmap-backup-<time>`.

**Why:** updating meant downloading a zip, unzipping and re-running the admin installer. Startup registration never runs the interactive Intuit ceremony, so an unattended restart is safe.

**Rejected:** (1) re-running `install-http.ps1` from the update — it needs Administrator every time; (2) having the server update itself — it can't replace its own files and would restart mid-tool-call; (3) hourly checks — a mid-day restart drops in-flight agent calls, so the schedule is daily at a quiet hour; (4) keying updates on master commits — releases are what is built, tested and checksummed, so only a pushed `v*` tag ships.

**Tradeoff:** an entry the operator built on this PC keeps beating a later curated correction for the same field (`--reset-field-map --force` takes the release's map as-is; the old one stays in the backup); and a curated entry a release drops stays on PCs that already had it.

## 2026-11-17 — Round-8 review: verification semantics, startup sign-in, HTTP fail-closed

**Write read-back.** A field write is `verified: true` only when the stored value matches. A mismatch is 9022 and now also drops the write's idempotency entry, so a retry with the same key re-executes instead of replaying the cached Success forever. A read-back that *cannot run* (ODBC error, field not exposed as a column) is `verified: null` with a note, never 9022: the SDK already accepted the write, and absence of evidence is not a mismatch. Write and read-back are pinned to one context. JSON `true`/`false` compares as a checkbox (X/Y/1/blank).

**Startup sign-in runs in the background in HTTP mode only.** The live `Register` is the same SDK call as `lacerte-mcp login`; with a cold 24h ticket the SDK may show its sign-in window, and AutoReconnect adds back-off. Hosted services start sequentially, so awaiting it kept the HTTP listener (and the control page's Reconnect) down; in HTTP mode it now runs in the background and tools return NotSignedIn/LoginExpired until it lands. Under stdio it is still awaited, so a client's first tool calls never race it. Register attempts are single-flight (startup, Reconnect and the post-login re-attach share one in-flight call). (This corrects the 2026-11-16 self-update note that a startup "never runs the interactive ceremony": an unattended restart is safe because nothing waits on it, not because no window can appear.)

**HTTP mode fails closed without a connection scope.** Per-device read-only and per-connection context isolation depend on the MCP SDK flowing `SessionScope` (AsyncLocal) into tool calls. `SessionScope.Required` is set in HTTP mode; a tool call without a scope gets no shared context and every write is refused, rather than silently falling back to one process-wide context.

**GET /mcp answers 405.** The server never sends unsolicited messages, and an open SSE GET kept its session "busy" forever (HttpListener can't see a dead client), so sessions were never reaped and the cap filled. Streamable HTTP clients treat 405 as "no standalone stream".

**Rejected:** fixing the bridge's one-message-at-a-time loop now (needs runspaces in Windows PowerShell 5.1 — not contained); partitioning the idempotency cache per device (a cross-device replay needs identical key + args + context, i.e. the same write).

## 2026-11-18 — Live detail-row writes go through ODBC, out of process, off by default (FP-2; supersedes "ODBC is reads-only" for detail rows)

**Chosen:** `lacerte_detail_write` / `lacerte_detail_write_bulk` write live detail rows with an ODBC `INSERT INTO [<client>-Detail]` (the same table name the read path uses), built by `Odbc/DetailRowWriter.cs` from an already-validated row: Series/Prefix/Code/Suffix as invariant integer literals (blank Prefix/Suffix omitted so the driver applies its default), Amount as an invariant decimal literal (never exponent form; omitted when null), strings single-quoted with `'` doubled, every control character rejected, ImportSrc never written. The rules, in order:
- **Off by default.** Runs only when the server starts with `LACERTE_LIVE_DETAIL_WRITES=1`; otherwise 9202 with a reason saying the path is built but off until verified on the Lacerte PC (REGRESSION_CHECKLIST "FP-2 live items") and how to turn it on. The dry run refuses identically.
- **Out of process.** The server never runs the INSERT itself. It starts its own exe with `--detail-write-worker` (no window, redirected streams), sends `{connectionString, sql}` on stdin and reads one `{ok, rowsAffected, error, sqlState}` line from stdout; the worker accepts only a single detail-row INSERT and starts nothing else (it branches off before the host, logging or the startup banner). 60 s timeout, then kill. A crash, hang or garbled output becomes 9201 "the Lacerte ODBC driver failed or crashed during the INSERT; the MCP server is unaffected"; a driver SQLSTATE goes through `OdbcErrorMapper`. After an ambiguous failure the rows are re-read once and the error says whether the row landed (`rowWritten: yes/no/unknown`), so nobody retries blindly. The INSERT is never retried (append-only: a retry after a commit duplicates the row), so it is not wrapped in AutoReconnect.
- **Backup before the first write.** Under a per-client lock, the client's detail rows are read over a fresh connection; before the first live write to that client (dataPath + year + module + client) in this process they are saved to `%APPDATA%\lacerte-mcp\detail-snapshots\<yyyyMMdd-HHmmss>-<module><yy>-<client>.json` (`LACERTE_DETAIL_SNAPSHOT_DIR` overrides, absolute paths only). If the read or the save fails, the write is refused and nothing is written. The path is returned as `snapshot`.
- **Read-back.** After the INSERT the rows are re-read over a fresh connection; the write is `verified: true` only when the number of rows equal to the written row (all written columns; integers and Amount compared numerically, strings trimmed and case-insensitive) grew by exactly one. Anything else is 9022 and drops the idempotency entry (same rule as field writes). A read-back that can't run is `verified: null` with a note, not a failure.
- Dry run validates and builds the INSERT only (no read, no backup, no worker). Idempotency and the live `replaceIndex` → 9019 rule are unchanged. Simulation is unchanged; its outcome carries the same keys with `snapshot`/`verified` null.

**Why:** the 2026-05-30 entry made ODBC reads-only on the strength of a community answer about creating *clients* over ODBC and a report of the 32-bit driver crashing on INSERT. The primary source (the SDK Developer Instructions, "Working with Detail Files") says detail files are read **and written** through the ODBC driver and the COM library has no detail-write method — so without ODBC there is no live detail write at all, and return preparation (FP-1..FP-6) needs one. This server is 64-bit; the crash report was the 32-bit driver, and the worker process contains it anyway. Because the driver does not validate detail rows and a bad row corrupts a return silently, every write is validated, backed up first and read back.

**Scope of the supersession:** detail rows only. DATA1–DATA7 writes and client creation still go through COM; `LacerteDsnReader` stays reads-only (the INSERT runs only in the worker).

**Rejected:** (1) running the INSERT on the server's own ODBC connection — one driver crash would drop every agent's connection and the in-memory Intuit sign-in; (2) a long-lived worker — a per-write process is simpler and a crash affects one write; (3) parameterized `OdbcParameter` values — the driver's support is unverified and the table name can't be parameterized anyway; the literal builder is fully validated and unit-tested; (4) on by default — nothing has been verified against a real Lacerte install yet; (5) treating `rowsAffected` as proof — the read-back is the proof.

**Tradeoffs / open (verify on the Lacerte PC):** what the driver stores for omitted Prefix/Suffix and whether Lacerte accepts it; per-field Description length limits (a truncation shows up as 9022 after the row is written); whether Lacerte's UI holding the client open blocks the INSERT; a concurrent writer outside this process (Lacerte's UI, a second server instance) can make the count check report 9022. A restore command from the backup file and "bulk writes require a dry run first" (decision 2 of the filing-preparation plan) are not built yet.


## 2026-11-18 — Bulk detail writes need a preview token; restore removes only the MCP's own rows

**Preview token.** A real `lacerte_detail_write_bulk` call must carry the `previewToken` from a dry run over the same entries (normalized as written), context, mode and continueOnError; a dry run issues one only when every row passes. Tokens last 30 minutes and are reusable in that window so a half-failed batch can be resubmitted with the same idempotency key; in HTTP mode a token is usable only on the connection that issued it. Applies in both modes (two-mode discipline). Single-row writes are unchanged. **Why:** an LLM can't "accidentally" commit a batch nobody saw; the dry run is where validation and the operator's approval happen.

**Restore = undo the MCP's writes, not rewind the client.** Every live detail row the MCP inserted (verified, unverified, or found after a worker failure) is appended to `<backup>.journal.jsonl`. `lacerte-mcp detail-restore apply --journal <f> --confirm` removes exactly one copy per journaled row still present. Rewinding to the backup was rejected: it would also delete rows the operator entered in Lacerte afterwards. Because a DBF DELETE removes every identical row, apply deletes the n identical copies and re-inserts n−1, verifying before and after; it refuses a row when the DELETE could also match anything that isn't an identical copy (driver comparison rules — trimming, case, prefix — are unverified) or when there are more than 25 copies, and stops at the first failure saying exactly what to re-enter. **The DELETE runs in the out-of-process worker as a separate, strictly validated request type** (the exact `BuildDeleteSql` shape, checked by rebuilding it); the INSERT allow-list is unchanged. ODBC DELETE on the Lacerte driver is unverified: REGRESSION_CHECKLIST "FP-2 restore live items" first, on a TEST client.

## 2026-11-18 — Approval model: Claude proposes, a person approves, then the return is written

**Chosen (operator decision):** for return preparation, Claude prepares a *proposal* per client and year: every intended entry with its target, value, source citation and reasoning, plus the dry-run result, the lines that must be entered by hand, and open questions. Nothing reaches the return until a person approves that exact proposal version. Approval is only possible through a human channel: the control page (owner or this computer) or the `lacerte-mcp proposal` CLI on the Lacerte PC. **No MCP tool can approve.** Any edit after approval invalidates it. Only approved lines of an approved, unchanged proposal are committed, through the existing guarded write paths (dictionary gate, backup, read-back, journal, duplicate protection), with idempotency keys derived from the proposal so a re-commit never duplicates. The approval (who, when, version hash, per-line decisions) is stored with the proposal as the review record.

**Rejected:** direct writes with review afterwards. Faster to build, but approval would come after the data is already in the return.

**Threat model note:** a remote agent (HTTP mode) can't reach the approval channels. An agent running on the Lacerte PC itself with shell access could tamper with files; keep AI agents off the Lacerte PC's shell, or accept that risk knowingly.

## 2026-11-18 — Approval PIN, which also confirms the target return

**Context:** the approval channels (control page from this computer or the owner's device, `lacerte-mcp proposal` on the Lacerte PC) can be reached by an AI agent with shell access on those computers. The operator asked for a PIN that verifies BOTH that a person approved and that the data goes into the right client return.

**Chosen:**
- An approval PIN, set only by a person typing in a console on the Lacerte PC (`lacerte-mcp approval-pin set`; piped input refused). Stored as PBKDF2-SHA256 (310k iterations, random salt) in `approval-pin.json`; 5 wrong attempts lock approvals for 15 minutes, shared by the server and the CLI. Approving and resolving an Uncertain line need it; reject / return / line decisions don't (they write nothing). No MCP tool can set, check or use it.
- Target return identity: a proposal captures the client number and name (Individual: C1_1 + C1_2; other modules: C1_1, the same columns the client tools use), module, year and data folder when it's created; it is part of the content hash. Approving shows it ("Entries go into: …"), requires the client number typed back, and records the target with `pinVerified`. The commit re-reads the client in the proposal's own context and refuses (9024, nothing written) if it is gone or its name differs.
- No new status codes: PIN refusals are 9024 with `context.pinCheck` (HTTP: 403 wrong, 429 locked, 409 not set).

**Rejected:** a cryptographic seal over the approval keyed by the PIN. The commit would need the PIN again to verify it, and a same-user agent that can edit the proposal file can also edit the PIN file, so it would add complexity without closing that gap.

**Remaining risk (accepted, documented):** an agent running as the operator's Windows user can still delete or replace `approval-pin.json` or drive a pseudo-terminal. The "PIN last changed" time on the Proposals tab and `approval-pin status` make that visible. Fully separating agents needs a different Windows account for them.

## 2026-12-07 — First live run: the SDK's real COM name, and reflection instead of `dynamic` for SDK calls

**Context:** the first run against a real install (Lacerte SDK 64-bit 1.0.505.0) stopped at `doctor`. The MSI registers the class as `LacerteSDK.Access.LacerteAccess` (CLSID {50E77414-BD76-4F14-AC12-2DB7BE5971D2}); the code used `LacerteSDK_Access.LacerteAccess` from the Developer Instructions, which is not registered. No `TPRegistration` / `DBFReader` / `DBFWriter` ProgIDs exist, which confirms the factory-method route (R7-SRC). The SDK is a set of .NET assemblies in the GAC registered for COM.

**Chosen:**
- One place for the name (`Bridge/SdkProgIds.cs`): the registered name first, the documented spelling as a fallback for an SDK build that registers it that way. Bridge, health panel and doctor all use it.
- SDK calls go through `Bridge/SdkInvoke.cs` (reflection), not C# `dynamic`. Because the SDK is managed code, the CLR can hand a .NET caller the managed objects themselves, and the objects its factory methods return may be non-public classes behind public interfaces. `dynamic` refuses to call members of an inaccessible type; reflection against the object's interfaces does not, and it still works through IDispatch when the object is a true COM object. A call that matches nothing throws with the list of members the object does offer, so one failed live call reports the real names.
- `TPSDKStatus` from a managed object is mapped by member name, not number.
- `lacerte-mcp sdk-inspect` prints the SDK's types, methods and enum values so the remaining assumptions (method names, argument types, status values) are checked in one pass on the Lacerte PC.

**Rejected:** referencing the SDK assemblies at compile time. It would give compile-time checking, but the SDK is not on the build machine or in CI, and the release has to build without it.

**Not verified:** everything past name resolution. Method names and signatures are still the documented ones until the `sdk-inspect` output comes back.

## 2026-12-07 — A listener that can't start does not stop the always-on server

**Context:** on the first live install `HttpListener.Start()` threw on every launch. The hidden server crashed, the launcher restarted it every 15 seconds (about 925 times), and the only trace was the exception type in the Windows event log.

**Chosen:** the server stays running when it can't listen, retries every 30 seconds, and records the Windows error code, message, addresses tried and running user in `startup-error.txt` in its data folder; `lacerte-mcp doctor` shows it. Same idea as the existing tailnet-address retry: a server started before its address is available becomes reachable on its own.

**Rejected for now:** falling back to `http://+:<port>/` (what the installer's URL reservation is written for). It would make the server listen on every address of the PC instead of loopback plus the tailnet address, which the firewall rule and Host check then have to carry alone. Decide once the real error code is known.

## 2026-12-08 — The always-on server listens on the reserved address `http://+:port/`

**Context:** on the first live install the server could not listen at all: `HttpListenerException` code 5 on `localhost:8767` and `127.0.0.1:8767`. The office agent tested plain `HttpListener` as the same non-elevated user: `http://+:8767/` works, `localhost:8767` is denied, `localhost:8799` (a port with no reservation) works. Windows grants a non-admin user only the exact address a URL reservation names; the installer reserves `http://+:8767/`, so its own reservation blocked the server's `localhost` prefixes. The code's comment ("localhost needs no reservation") is true only while no reservation covers the port.

**Chosen:** try `http://+:port/` first; fall back to `localhost` (+ `127.0.0.1`) only when that is refused (a dev or stdio-adjacent run with no reservation). On the wildcard, no per-tailnet-IP prefix is added. Because the wildcard hears every network interface, each request is checked for the address it arrived on: loopback or one of this PC's tailnet addresses, otherwise 403. That check runs in every mode. The Host allowlist, the caller identification by remote address (loopback or tailnet, verified with Tailscale whois) and the forwarding-header refusal are unchanged; the installer's firewall rule (inbound from 100.64.0.0/10 only) stays as a second layer. This supersedes "Rejected for now" in the 2026-12-07 entry.

**Rejected:** reserving `http://localhost:port/` and `http://127.0.0.1:port/` in the installer as well. The tailnet IP would also need its own reservation, it can change, and adding one needs Administrator each time.

**Not built:** an updater that hands the install step to the new release's CLI. It cannot help a PC already on an old updater, and the stuck PC is expected to update normally now that the server answers. Recovery path if not: the release zip's `install-http.ps1` (README).

## 2026-12-09 — One rule for the sign-in tax year: configured, else the newest installed Lacerte year

**Context:** `lacerte-mcp register` / `login` defaulted `--tax-year` to last calendar year; the server's `Register` defaulted to the current calendar year. In December 2026 that is 2025 against 2026, so the console and the always-on server asked Lacerte for different years. The SDK's answer for a year that isn't installed (`LacerteTaxSetupRequired`) was reported as "Install Lacerte TY18+", with no year in it. The installer never wrote `LACERTE_DEFAULT_TAX_YEAR`.

**Chosen:** `Session/TaxYearDefault` is the only place that picks the year, for the server and the CLI: a named year (`--tax-year`, session context), else `LACERTE_DEFAULT_TAX_YEAR`, else the newest year installed under the data root, else last calendar year then this one. "Installed" is read from disk: a `{YY}Tax` folder holding `OPTION{YY}` or `Setup{YY}` (the office PC's report shows both in `24tax` and `25tax`, and only data folders in `26TAX`). The SDK is the check on that guess: for a year nobody chose, `LacerteTaxSetupRequired` moves sign-in to the next candidate (at most three); any other answer stops, so a sign-in window is never opened twice. A configured or named year is asked once. Every failure carries "Tried tax year(s) ... (source)". `install-http.ps1` writes the year into the launcher and `install.json` (`-DefaultTaxYear` pins it; otherwise it is looked up again on each installer run with `lacerte-mcp default-year --installed`), and the CLI reads `install.json`, since a console does not share the launcher's environment.

**Rejected:** asking the SDK which years are installed before signing in. The SDK surface in `Lacerte_MCP_Structure_Spec.md` has no call that lists installed years (`sdk-inspect` on the office PC may show one; revisit then); `CanUseNewApis(year, module)` answers a different question and needs a signed-in session. Trying a year and reading the status is the SDK check available at sign-in.

**Not changed:** `lacerte_set_context` still needs `taxYear` or `LACERTE_DEFAULT_TAX_YEAR`; it does not fall back to the detected year. On an installer-made install the launcher now sets the variable, so there it has a default.

**Unverified:** that the SDK returns `LacerteTaxSetupRequired` (and not another status, or a dialog) for a year that isn't installed; the folder rule on a network data root.

## 2026-12-09 — Round 3 (first real-data run): check a created client; per-client tables; the server gives up on a sign-in that never answers

**Context:** v0.2.12 ran against real TY2025 data on the Lacerte PC for the first time. Five things were wrong: a client created through the SDK was in DATA1 but not in Lacerte; tables 2 to 4 do not exist as shared tables in TY2025; Individual names are not in `C1_1`/`C1_2`; with no live Intuit sign-in the hidden server's `Register` never returned; and right after the SDK install every read failed with a driver error that looked like a missing table.

**Chosen:**

- **Create.** `lacerte_client_create` (and the bulk tool) look at what was created (roster, status row, detail tables) and report `verified` plus a `warning`; a real create is never a bare success. The MCP does not try to complete the record: the missing values live in Lacerte's own data file (`PTDATAI25.db` for TY2025 Individual), which the MCP never writes. The question for Intuit is in `docs/plans/intuit-question-create-client.md`.
- **Tables.** `Odbc/LiveTables` holds the candidate names; for TY21+ tables 2 to 4 are read from per-client tables only, unless the driver's table list shows a shared one. A missing table is `DBNotSupported` with `tablesTried`.
- **Names.** One class (`Schema/ClientColumns`) maps name and email columns per module; the simulator's Individual seed moved to the real layout so both modes read alike.
- **Sign-in.** One attempt is waited for 60 seconds (`LACERTE_SIGNIN_TIMEOUT_SECONDS`); then it is given up on with "No live Intuit sign-in: run `lacerte-mcp login`". Reconnect and the post-login re-attach start a new attempt instead of joining the old one. The COM call cannot be cancelled, so it is left running; after 3 unanswered calls no more are started. The always-on server starts `lacerte-mcp login` on the desktop itself (no live sign-in: at most every 30 minutes; under 4 hours left: at most hourly), and `login` tells the server to reconnect.
- **Driver.** The `[CLIDSI] (90) … 8007007e` failure is its own status, `DataDriverNotLoaded (9204)`, with "restart Windows"; the connection and the "no table list" answer are not kept after it. `/healthz` and doctor try to load the component (`ClientDataAccess.ClientDataAccess.<year>`) themselves.
- **Working directory.** The server moves out of a Windows folder at startup (to the folder holding `install.json`), so `./logs` no longer lands in `System32`. The installer's launcher sets it too.

**Rejected:**

- A Windows scheduled task for `login` at logon and every 20 hours. A logon-triggered task needs an Administrator console to create, and the PC is updated with the non-admin `lacerte-mcp update`. The server already runs in the user's session, so it starts `login` itself; nothing has to be installed.
- Writing the missing values into the return record after a create. That means writing Lacerte's SQLite file directly.
- Falling back from a missing per-client table to a shared table. A driver that answers a missing table with no rows would turn "this client's table is missing" into "0 rows".

**Unverified (no Lacerte on the dev PC):** everything live in this entry. In particular: that the driver's `GetSchema("Tables")` list is usable in-process; the table names for TY2021 to TY2024; the entity email column; whether a second `Register` call works while an earlier one hangs; whether `login` with a live ticket extends it; the name form of the ClientDataAccess component (the probe tries `.2025` and `.25`); what table name the SDK expects for field writes to tables 2 to 4.

## 2026-12-09 — Round 4: live SDK creates off by default; a create is never "verified"; `lacerte_client_check`

**Context:** `ZZTEST2` was created on the office PC with v0.2.13's checks. It passed all three (client-list row, status row, per-client detail tables) and Lacerte 2025 still did not show it. So no ODBC existence check can tell an SDK skeleton from a real client, and `verified: true` said more than the server knows. Each create leaves a record nobody can remove (the SDK has no delete), and the bulk tool can leave 100. Also from that run: `/healthz` checked a 2026 component (its first check ran before sign-in and the success was kept for good); the Startup launcher was never patched (the patch runs in the updater, and the updates so far were run by older CLIs); a missing per-client table said `DBNotSupported`, which reads like an unsupported module.

**Chosen:**

- **Creates off in live.** A real `lacerte_client_create` / `lacerte_client_create_bulk` is refused with `9025 ClientCreateDisabled` (bulk: before any row) unless the server runs with `LACERTE_ALLOW_SDK_CREATE=1`, exactly `1`. Dry runs and simulation are unchanged, so the two modes still answer alike on the happy path (simulation has no skeleton problem). The operator creates clients in Lacerte by hand; the test client for the PC runs is `ZZTEST3`, made by hand. Approved by the operator in the round-4 plan.
- **Never "verified".** When creates are allowed, the result is `confirmedInLacerte: false` with a warning that starts "Created; not confirmed visible in Lacerte. The operator must check…", plus the `checks` (they can still find a problem). Same in both modes. `verified` and `verification` are gone from the create results; bulk reports `createdCount` and an envelope `warning`.
- **`lacerte_client_check` (read-only).** Compares a client's DATA1 row and DATA5 rows with up to 20 other clients spread over the roster, and lists columns filled for at least 90% of them but empty for this one, plus "no status rows". Column names and counts only. "nothing found" keeps the step-1 wording: it does not prove Lacerte shows the client. 90% rather than 100% so one other skeleton in the sample (the PC has two) can't hide every gap.
- **Health check year.** `/healthz` probes the component for `SignInTaxYear`: the year signed in to, else the sign-in rule (`TaxYearDefault`). The result is kept per year; a failure is re-checked after 30 s; a new year is always checked.
- **Launcher.** The always-on server patches its own Startup launcher when it starts (only a launcher that starts this exe), so it no longer depends on which CLI ran the update. When it can't write the file it records why in `%APPDATA%\lacerte-mcp\launcher-patch.txt`; doctor's new "Startup launcher" row shows what is missing and that reason. `LauncherPatch` moved from the CLI to the server (`Startup/`), which the CLI already references.
- **`TableNotFound (9205)`** for every `LiveTables.Missing` case (per-client and shared tables), with the same context (`table`, `tablesTried`, `reason`, `clientNumber`). The whole-firm walk skips it as it skipped `DBNotSupported`.

**Rejected:**

- Reading `PTDATAI25.db` from the server as the real check. It ties the server to an undocumented file Lacerte holds open, for one year and one module.
- One more experimental create (`ZZTEST4`) with SocialSecurity, DisplayName or MultiYearGUID set. It might settle the question, but a failure is another permanent skeleton. Waiting for Intuit (`docs/plans/intuit-question-create-client.md`, now with the `ZZTEST2` result and those questions).
- A strict 100% rule in `lacerte_client_check`. With `ZZTEST1` in the sample, `ZZTEST2` would show no gaps.

**Unverified (no Lacerte on the dev PC):** everything live in this entry. In particular: whether the columns that differ between a skeleton and a real client are visible over ODBC at all (if not, `lacerte_client_check` says "nothing found" for `ZZTEST1`/`ZZTEST2`); that the server can write the launcher on the PC; the component name form for 2025.

## 2026-12-09 — Round 5: Lacerte's data on a network share

**Context:** the round-4 run on the office PC found that Lacerte 2025 keeps its data under a mapped drive (`B:\…\25TAX\IDATA`, `B:` = a file-server share), while the MCP's data root was `C:\Lacerte`, an old local copy (most of the clients, not all). Every earlier read, and the `ZZTEST1` / `ZZTEST2` creates, went to that copy; a client added in Lacerte (`ZZTEST3`) exists only on the share. `lacerte_set_context` refused both the drive-letter path (outside `LACERTE_DATA_ROOT`) and the UNC path (no `LACERTE_ALLOW_UNC`). `OPTION25\WTaxDBValidatorConfig.ini` had pointed at the wrong place.

**Chosen:**

- **Read Lacerte's own setting** (`Session/LacerteDataPaths`, read-only): the option files in `C:\Lacerte\{YY}tax\OPTION{YY}` (`OPT*.w{Y}` per user, `OPMaster.w{Y}`; INI sections `[IND]` `[PAR]` `[COR]` `[SCO]` `[FID]` `[EXM]` `[EST]` `[GFT]` `[BFT]`, key `1` = the module's data folder), the option folder named in `NetDir.w{Y}` (network installs keep options on the server), the data root's own option folders, and `%APPDATA%\Lacerte\w{YY}tax.ini`. Any value shaped `…\{YY}TAX\{M}DATA` in those files also counts, so a slightly different layout still turns something up. Every path keeps the file (and key) it came from; `OPINDEX` (which user uses which option file) is not decoded, and option files that disagree make the verdict yellow, not a guess. The layout comes from third-party tools and a user forum, not Intuit: unverified until the PC run.
- **Store UNC.** A drive letter is one Windows sign-in's view and may not be connected when the server starts at logon. The installer, `lacerte-mcp data-root` and `lacerte_set_context` translate a mapped drive with `WNetGetConnection`, falling back to `HKCU\Network\<letter>\RemotePath` (an elevated installer console, or a remembered drive not yet reconnected). The data root in `install.json` and the launcher is the UNC path; a context set with `B:\…` holds the UNC path.
- **`LACERTE_ALLOW_UNC=1` only under the data root.** Before, it allowed any `\\server\share` path when no root was set. Now a UNC path also needs `LACERTE_DATA_ROOT` set, and the existing root check confines it there. The launcher patch adds `LACERTE_ALLOW_UNC=1` for a UNC root that lacks it (so `update` and the server's self-patch keep it); `WithDataRoot` removes it for a local root.
- **Installer:** without `-DataRoot`, the folder Lacerte's settings name (`data-root --lacerte-root`); when that differs from the saved root it asks (Read-Host, default yes); when nothing can be told and nothing is saved it asks for the folder. An explicit `-DataRoot` is used as given, with a note when it differs.
- **`lacerte-mcp data-root`** (no Administrator): shows both and the verdict; `--from-lacerte` / `--set` refuse a folder that can't be opened or holds no `{YY}TAX\{M}DATA` folder, then rewrite `install.json` (other settings kept, UTF-8 with BOM for Windows PowerShell), the launcher's env lines, and restart the launcher loop the way `update` does (the loop sets the environment once, so restarting only the server would keep the old root).
- **Red, not yellow,** when the data root is not Lacerte's folder: doctor's "Lacerte data path" row fails, and `/healthz` answers 503 with "Lacerte data path" `bad`, so `setup` says Not ready with the fix. Reading a stale copy is wrong answers, not a degraded mode. The verdict says which copy is older (newest file in each module folder), with a 10 s limit per folder.
- **`/healthz` never touches the share inline.** `DataRootWatch` checks reachability at start and on every 30 s maintenance pass in the background, records when the share first answered (the "at logon" question), and re-reads Lacerte's setting every 10 minutes. Live mode on Windows only; simulation keeps the old "Data folders" row.
- **`lacerte_list_datapaths`** adds `configured` (Lacerte's folders, `underRoot`), empty in simulation (same shape), and a `hint` not to read client data when any is outside the root.
- **Read timeout.** Each live ODBC read (and the driver's table list) runs with a watchdog, `LACERTE_READ_TIMEOUT_SECONDS` (default 120): past it the call fails with `9206 DataReadTimeout`, the stuck connection is dropped from the cache and disposed when the driver returns. The driver is not known to honour ODBC's own query/login timeouts, and disposing mid-call could crash it.
- **Sign-in year** falls back to installed years under `C:\Lacerte` when the data root (a share) holds no `OPTION{YY}` / `Setup{YY}` folders: the program stays local.
- **Endpoint access, reported honestly:** `/mcp` has no API key or token. A tailnet caller needs a per-device grant (Tailscale identity, default none → 403); loopback callers write. Doctor's "Endpoint access" row lists the grants and recommends a Tailscale ACL limiting the port to the AI server's device (README "Tailscale ACL").
- **Create retest stays off by default:** installer `-AllowSdkCreate` (remembered, `:$false` turns it off) for one operator-run create (`ZZTEST4`) against the real folder. The Intuit question is on hold until then.

**Rejected:**

- Keeping the drive-letter path and requiring the drive at logon. It is exactly what fails when the server starts before the drive reconnects.
- Copying or syncing the share into `C:\Lacerte`, or editing Lacerte's option files. The MCP never writes Lacerte's files.
- Decoding `OPINDEX` to pick the one option file in use. Its format is undocumented (hex user index); listing every file's paths and flagging disagreement is enough to catch a stale root.
- Adding a bearer token now. It is a change to every agent's connection setup and the device grants already require Tailscale's authenticated identity; left as an open decision for the operator (Todo).
- Making the data-root mismatch a warning. Reads from the stale copy look normal and are wrong.

## 2026-12-10 — Round 6: writes only to fields with a known Lacerte screen; per-type data folders; open-client lock

**Context:** the v0.2.15 run on the office PC (data root switched to the file-server share; `client_list` matches Lacerte). The first real field write went to `ZZTEST3` (made in Lacerte, nothing entered) and found: the three Individual fields the SDK manual lists as writable (`C1_G4`, `C1_G12`, `C1_G13`) are "Global field (documented access)" only; the operator could not find any of them in Lacerte; `C1_G12` looks like the client's create date; `C1_G13` = "MCPTEST1" was stored as "MCP" (the read-back caught it: 9022). Lacerte 2025 keeps Individual on the share (a user's option file, `OPTION25\OPT001.W5` on the share, names it) and every other return type on `C:\LACERTE\25TAX*` (`OPMASTER.W5`); the share's other type folders are empty or old. So the data-path check never went green. `data-root --from-lacerte` refused ("more than one root") and read `C:\LACERTE\25TAX\TDATA,C:\LACERTE` (a `w25tax.ini` `[DataPathHistory]` value) as one path. `lacerte_client_check` called the blank `ZZTEST3` "gaps" (name and address columns, `C5_G7`). Opening a client creates a 0-byte lock file next to the data (`ZZTEST3.IL5`).

**Chosen:**

- **A write needs the field's Lacerte screen and label** (`Schema/FieldLabels`; `9026 FieldNotIdentified`), from a field-dictionary entry (`screen`, `label`, recorded by `map-diff record --screen --label`, both required) or an access-map entry (`screen`, `label`). Access stays as it was (the SDK manual's fields are still `ReadWrite` in the map); writability is access AND a label. `lacerte_field_access_map` adds `writable`, `lacerteFields` (a list: the response redactor masks values keyed by sensitive field codes such as `C1_15`) and `readWriteWithoutLabel`; `lacerte_field_write` results carry `lacerteField` (screen, label, width). The control page's "Writable fields" check counts labelled fields.
- **Width and type before the wire.** `maxLength` comes from the after snapshot (new `columnWidths`: the ODBC schema table's `ColumnSize` for text columns only; numeric precision is not a character limit) or `--max-length`; a value longer than it, or not a plain number for an `amount` / `percent` / `integer` field, is `9027 ValueTooLong`, in both modes, dry run and real. A field with a label but no known width is written without a length check (the read-back still catches truncation).
- **Refuse writes while the client is open** (`Session/LacerteLock`; `9028 ClientOpenInLacerte`): the observed pattern `{client}.{module}L{year digit}` in the data folder, field and detail writes, dry run included. The remediation never tells anyone to delete it (a stale lock: open and close the client once in Lacerte, else ask the operator). Only that one pattern is known.
- **One data folder per return type and year** (`LacerteDataPathScan.InUse`): the strongest setting decides: a user's option file in the option folder `NetDir` names (rank 1), another user option file (2), `OPMaster` named by NetDir (3), another OPMaster (4), any other value (5). History sections (`[...History]`) never decide. Values are split at commas. Equal-rank disagreement is a conflict (yellow).
- **Several data roots**, `;`-separated in `LACERTE_DATA_ROOT` / install.json / the launcher (`Session/DataRoots`). `RootsFromLacerte` returns one root per place, Individual's first; `data-root --from-lacerte` explains the split and sets them all. Path validation, `lacerte_list_datapaths`, the firm dashboard, the sign-in year, the doctor and `/healthz` take the list. Verdict: green when every type's in-use folder is under a root; yellow when some are outside (the MCP can't open those types); red when none is.
- **`lacerte_set_context` refuses a folder Lacerte does not use** for that type and year (9013 with the reason; live on Windows only, scan cached 60 s, 15 s limit, no setting means no refusal). This is what makes "outside the roots" a warning rather than red: the stale copies under a root can't be opened by mistake. `lacerte_list_datapaths` rows carry `lacerteUses`; the firm dashboard skips the others.
- **Doctor reads the configured root** (the Startup launcher, else install.json) when its console doesn't set `LACERTE_DATA_ROOT`, and checks every root opens.
- **`lacerte_client_check`** splits gaps into `not entered yet` (Individual name and address columns plus `C5_G7`, from the blank `ZZTEST3`) and `setup`; `finding: "not entered yet"` when only those are empty. Other return types: no list yet, every gap counts as set-up.
- **`lacerte_client_find`** also matches the client number (exact, then a 2+ character prefix), number matches first.

**Rejected:**

- Demoting `C1_G4` / `C1_G12` / `C1_G13` to read-only in the shipped map. The manual says they are writable; what is missing is knowing what they are. The label gate covers them and every future field the same way.
- Taking the width from the access map's `MaxLength` alone. Nothing fills it today; the driver's own column width is the observed truth.
- Truncating a too-long value to fit, or warning and writing. A cut value is a wrong value on a return.
- Picking a single root for the mixed layout, or copying the share's types to `C:`. Lacerte itself uses both places; the MCP never writes Lacerte's files.
- Deleting or ignoring a lock file. It is Lacerte's; a write under it races Lacerte's own save.

**Unverified (no Lacerte here):** the ODBC driver's `ColumnSize` for Lacerte text columns (does it give 3 for `C1_G13`?); the lock-file name for other modules and years, and whether another workstation's lock is visible on the share; that the `OPT001` / `OPMASTER` ranking matches what Lacerte does for every user; the `C5_G7` meaning.

## 2026-12-10 — Round 7: map-diff records one Lacerte entry; Lacerte holding the data file; why the server stopped

**Context:** the v0.2.16 run on the office PC. `/healthz` 200, doctor no red, the data-path check steady, every write to an unlabelled field refused with 9026, map-diff snapshots work on the share (about 28 s each). Three findings:

- **One Lacerte entry is several changes.** The operator typed a first name on `ZZTEST3` ("1 - Client Information", "Taxpayer first name"). It changed DATA1 `C1_2`, `C1_22` and `C1_37` (full and sort name Lacerte builds), `C1_42` (0 → 1), added detail Series 1 Code 1000100002 with the same text, changed Series 1 Code 1000100042 (0 → 1) and Series 95 Code 799 ("1026" → "1106", changes on every save). `record` refused even with `--ignore C1_22 C1_37 C1_42`: `--ignore` only covered cells.
- **Lacerte open blocked reads.** With Lacerte 2025 open on the PC, every read of the share hung: the MCP timed out at 120 s, a direct ODBC `COUNT(*)` took 530 s and finished only when Lacerte closed. With Lacerte closed the full roster took 19 s. Reads worked earlier the same morning with Lacerte open.
- The server restarted on its own at 12:02, before the update, with nothing in the activity log.

**Chosen:**

- **map-diff leaves out what Lacerte does by itself** (`MapDiff.Compute`, new `SnapshotDiff.Dropped` with a reason each, `CellChange.DetailCopies`). Left out without asking: detail Series 95 Code 799 (bookkeeping); Lacerte's detail-row copy of a changed cell (Series 1 with Code `1000100000 + n` for DATA1 `C1_n`, or an added/changed row whose description is exactly the cell's new text, not a number, matching one cell only); Individual `C1_22` / `C1_37`. `--ignore` takes `series:code` (or `series:*`) as well as a column, and an ignored column's copy goes with it. A refusal lists what is left and the exact `--ignore` values for everything that does not hold `--expect`. `compare` shows the left-out changes. Snapshot format unchanged, so the kept v0.2.16 snapshots can be re-recorded.
- **`C1_42` is not left out by itself.** Its meaning is unknown (a flag Lacerte set when the first name was typed); leaving out every 0 → 1 change would hide a real second entry. The refusal names `--ignore C1_42`.
- **"Lacerte is holding the data file", fast** (`9207 DataHeldByLacerte`). While a Lacerte program (`W{YY}TAX.EXE`, name from Lacerte's `w{YY}tax.ini`, unconfirmed) runs on this PC, a live read is preceded by a one-row check read (`LACERTE_HELD_CHECK_SECONDS`, default 15, once a minute per folder while it answers). No answer → 9207 with the program and pid. A folder with a read still waiting (past its wait, the driver still holding the thread) fails at once (9207 with Lacerte open, else 9206 "still waiting") instead of starting another stuck read; a 1 s grace covers a read that is just finishing. A read that times out with Lacerte open is 9207, not 9206.
- **`lacerte-mcp lock-check`** (read-only) records what holds the file: Lacerte programs on the PC (pid, session, start time), `PTDATA*` files and SQLite side files (`-journal`, `-wal`, `-shm`) in the folder Lacerte uses, whether the data file opens for reading with full sharing (a sharing violation means a program opened it exclusively) plus its SQLite header (journal mode, change counter), and a timed one-row ODBC read. Run in each Lacerte state on the next PC run to find the cause.
- **Doctor "Lacerte open on this PC"**: green "no"; when Lacerte runs, a one-row read (15 s) green when it answers, yellow "Lacerte is holding the data file" when not. Yellow, not red: firms run Lacerte all day, and nothing is misconfigured.
- **Why the server stopped** (`Web/ServerRunRecord`): `server-run.json` (pid, version, started, last seen every maintenance pass, end). The server records "Server stopping: …" for what it can see (host stop, Windows sign-out or shutdown via `SystemEvents.SessionEnding`, Ctrl+C, an unhandled exception, process exit). `lacerte-mcp update`, `data-root` and `install-http.ps1` write `stop-request.json` before killing it. The next start reports a run with no recorded end, with the stop note when there is one.

**Rejected:**

- Leaving out every Series 95 row, or every row that changed between the snapshots apart from the target. Only 95/799 is known to change on every save; the rest might be the real entry. Others go through `--ignore`.
- Picking the change that holds `--expect` and ignoring the rest. A second, unexplained change may mean two values were entered; the operator decides with `--ignore`.
- Taking a byte-range lock (or `PRAGMA`) on `PTDATA*.db` to test it. Even a shared lock is something Lacerte could trip over; opening for reading with full sharing and reading the 100-byte header is the most `lock-check` does.
- Making the check read shorter than the slow reads seen with Lacerte closed (the full roster took 19 s): the check reads one row.
- Treating Lacerte being open as a doctor error.

**Unverified (no Lacerte here):** Lacerte's process name; whether `PTDATAI25.db` is the file held, and in which Lacerte state; whether a one-row read is quick on the share when nothing holds the file; whether the copy-code rule holds beyond DATA1 and TY2025 Individual; whether `SessionEnding` reaches the hidden server at sign-out.

## 2026-12-11 — Round 8: record one row of a multi-row entry; Lacerte's counter and checksum; the CLI reads what the server reads; sessions kept a day

**Context:** the v0.2.17 run on the office PC (2026-12-11). Stages 0–4 passed; Stage 5 stopped at 5.4; 6.1 and 6.3 passed, 6.2 was different. Findings:

- **One W-2 entry changed many rows.** Wages 123457 went into Series 11 Prefix 1 Suffix 1000 codes 3, 5 and 7. Code 6 became 7654 and code 8 became 1790. Description rows 800, 810 and 850 were added. `record` refused correctly and had no way to say which row was meant. Lacerte's F1 Help on Wages shows "Screen 10; Code 3" (Social Security wages "Code 5", Medicare wages "Code 7"). The screen number is not the series.
- **Every save also moves a counter and a checksum:** Series 1 Code 1000110084 and its mirror Series 95 Code 798 (43 → 48 over the test), and Series 1 Code 1000110082.
- The operator wants `C1_42` left out like `C1_22` / `C1_37`. It recorded `1040.taxpayer_first_name` (`C1_2`) with `--ignore C1_42`.
- After `lacerte_reload_schema` the server and `/healthz` said `C1_2` could be written, and `field-access list` didn't list it. It printed the base shard only.
- Calls failed with "Session not found" after the agent sat idle, while the server ran (idle sessions closed after 60 minutes).
- With Lacerte open on another client, a snapshot of `ZZTEST3` took about 7 s. This weakens the round-7 reading that Lacerte open blocks every read.
- Print > Tax Return with only File (PDF) wrote no PDF anywhere.

**Chosen:**

- **`map-diff record --code <series>:<code>`** (or a bare code when only one changed row has it; `--prefix` / `--suffix` narrow it). It picks the added or changed detail row to record. That row must hold `--expect` in a column that changed. The other changes are printed ("Also changed by this entry … not recorded") and not recorded. A pick that matches a left-out row, no row or several rows is refused, with the candidates listed. Without `--code`, a refusal names `--code` for each row holding the value and no longer suggests `--ignore` when several rows hold it (ignoring them could not help).
- **Bookkeeping rows**, each left out with its own reason: (95, 798) save counter, (1, 1000110084) its mirror, (1, 1000110082) checksum, plus (95, 799).
- **`C1_42`** (Individual DATA1) is left out by itself as "a flag Lacerte sets by itself when the name is entered". It reverses round 7's "not left out by itself": the operator asked for it, and `--expect` plus the single-change rule still guard the recorded field.
- **Ship `1040.taxpayer_first_name`** in `individual.json` as the PC recorded it on 2026-12-10: TY2025, screen and label, `maxLength` 20. `record` takes the width from `--max-length` when given, else from the after-snapshot's `columnWidths`, which is the ODBC driver's `ColumnSize` for the text column (schema only, no rows read). It is not checked against Lacerte's screen, which may allow fewer characters. `verifiedOn` reads "TY2025 on the Lacerte PC, 2026-12-10": the PC's machine name stays out of the public repo. The update merge treats the release's copy as superseding the PC's (same id, same target, same years), so only `verifiedOn` changes on the PC.
- **`field-access list` asks the server's lookup.** New `FieldAccessMapLoader.ReadFrom(root)` points the access map (base, overlays) and the field dictionary next to it at another tree for the current call only (an `AsyncLocal` snapshot; the server's own snapshot and other threads are untouched). `list` prints `GetCatalogedFields` / `ResolveFieldAccess` / `FieldLabels.Find` for that tree, marks `writable` (ReadWrite with a screen and label) and counts them. This replaced the CLI's hand-copied resolver, which could only drift.
- **Sessions:** idle timeout 24 h (`LACERTE_HTTP_SESSION_IDLE_HOURS`, 1–720). The per-device and global caps already close the oldest idle session first, so a longer timeout can't lock agents out. The 404 says why: closed when and for what (the last 256 closed ids are remembered per device), or unknown to this server since its start. It also says what to do: send `initialize` without the `Mcp-Session-Id` header, which the Streamable HTTP spec requires of clients after a 404.
- **`update`** prints doctor's "Lacerte data path" verdict ("Note, data root: …") when it is not green, after the server is back. The installer already defaults to every root Lacerte uses on a fresh install, and asks (default yes) on a re-run. `update` does not change the root by itself: widening what the server may open is the operator's call (`data-root --from-lacerte`).
- **Docs:**
  - the brief's Stage 5.4 command gets `--code 11:3`, `--screen`, `--label`, F1 as the check;
  - a "Hands-off runs" section: the PC unlocked, TeamViewer minimized, the Intuit sign-in renewed by a person every 24 h;
  - "Session not found" for clients (README, SKILL.md, guide);
  - the PC prompt for round 8 (record the W-2, finish Stage 5, the lock retest in three cases, the PDF/export investigation).

**Rejected:**

- Recording whichever row holds `--expect` when several do. Codes 3, 5 and 7 all held 123457; only the operator (with F1) knows which one was typed.
- Leaving out every Series 1 `100011xxxx` row. Only 0082 and 0084 were seen changing on every save.
- A process-wide schema root switch for the CLI. A test or a second call on another thread would see the wrong tree. The scope is per call.
- Never closing idle sessions: HttpListener can't see a client that went away, and each session holds a server instance.
- Making `update` widen the data root by itself.

**Not done:** Print to PDF and Export to File. No PDF appeared, and Export is greyed out while a return is open. The round-8 PC prompt has the agent find where Lacerte writes them (the `[PDF] PDFFolder=` setting; Export from the client list) before the MCP offers any export.

**Unverified (no Lacerte here):** that the counter and checksum codes are the same in other modules and years; that `--code 11:3` is right for every W-2 (a second W-2 is Prefix 2); that clients start a new session after the clearer 404.

## 2026-12-11 — Round 9: a detail entry covers every instance of the form; one story in the detail-row 9012; startup settings kept

**Context:** the v0.2.18 run on the office PC.
- `map-diff record --code 11:3` worked, but the entry kept `"prefix": 1`, the W-2 typed. Stage 5.7 then wrote a second W-2 (Series 11 Code 3 **Prefix 2** Suffix 1000, dry run). `RequireDictionaryDetail` matched an entry's Prefix exactly, so it refused with 9012: the MCP could add rows to the first W-2 only.
- The 9012's `userMessage` and `remediation` (the catalog text) sent people to `field-access set`, which is for fields; only `context.reason` mentioned the dictionary.
- Brief step 5.5 asked for the `liveDetailWrites=` banner line, which the hidden server writes only to stderr.
- `/healthz` "Writable fields" counted fields only.
- `update --schedule off` failed (exit 1) when there was no task.
- `record` listed DATA1 `C1_G84` (43 → 48) as "also changed": the same save counter as Series 1 Code 1000110084.

**Chosen:**
- **The Prefix is the form's instance number** (W-2 #1 is Prefix 1, a second W-2 Prefix 2; the K-1 tests already called it "numbers the partner").
  - `record` no longer stores it: the entry applies to every instance. It prints the instance it saw.
  - Recording again over an entry that differs only by a pinned Prefix is an update, not a conflict.
  - `update` (FieldDictionaryMerge) drops the Prefix from this PC's `source: map-diff` detail entries ("Now for every instance of the form: … (was Prefix 1)"). That fixes the PC's `1040.w2.wages` without re-recording. It skips an entry when another entry already maps the same row for every instance (the loader would reject the file).
  - The server still honours a Prefix that is present, so a hand-written (`manual`) entry can limit itself to one instance on purpose.
- **Detail-row 9012:** a `LacerteSDKError` constructor with its own message and fix (status name, severity and origin still from the code). `DetailNotInDictionary` builds one text for `userMessage`, `remediation` and `context.reason`:
  - the row (Series, Code, Prefix, Suffix), module and year;
  - the near miss, if an entry has the same Series/Code ("limited to Prefix 1" and how that is fixed);
  - `map-diff record`, `lacerte_reload_schema`, and that `field-access set` does not apply to detail rows.
  The field-level 9012 keeps the catalog text.
- **Startup settings:** `EnvValidator.StartupSettings` keeps the banner line. HttpServer writes it as the detail of the "Lacerte MCP started" activity entry, and `ServerRunRecord` keeps it as `settings` in `server-run.json`.
- **`/healthz` "Writable fields"** adds the dictionary's detail codes: "N detail code(s) can be written (live detail writes are on)", or "mapped, but live detail writes are off". Detail codes alone that can be written make the check ok.
- **`update --schedule off`:** when `/Delete` fails, `/Query` decides. If there is no task, it says nothing is there to remove and exits 0. schtasks' text is localized, so it isn't parsed.
- **`C1_G84`** (Individual DATA1) is left out as Lacerte's save counter.
- The brief's steps 5.4 / 5.5 / 5.7 (Prefix 2 for a second W-2; read `server-run.json`) and the round-9 PC prompt.

**Rejected:**
- The server ignoring every entry's Prefix. It would make a deliberate one-instance mapping impossible, and leave the stored entry saying Prefix 1 while meaning any.
- Asking the PC to re-record the W-2 to fix the entry: the snapshots may be gone, and `update` can correct what our own tool wrote.
- Matching schtasks' "cannot find the file" text.

**Unverified (no Lacerte here):** that the Prefix means the instance for every repeating detail screen (seen for the W-2 only); that the second W-2 written with Prefix 2 shows in Lacerte as a separate W-2; that `update` keeps `LACERTE_LIVE_DETAIL_WRITES=1`.

## 2026-12-11 — Round 10: a dry run doesn't use up the idempotency key; the loader reads a recorded Prefix as unset; `record` retries a locked file

**Context:** the v0.2.19 retry on the office PC stopped at brief Stage 5.7; nothing was written.
- The brief said one `idempotencyKey`, dry run first, then for real. P18 had put `dryRun` in the payload fingerprint and cached the dry run, so the real call with the same key and arguments got 9102 (the entry was 6 s old). The brief's "do not retry with a new key" then stopped the run, though a 9102 is refused before anything is written.
- `update` runs the CLI already installed. The first update to v0.2.19 was merged by v0.2.18's FieldDictionaryMerge, which has no Unpin, so `1040.w2.wages` kept `"prefix": 1`. The operator fixed this PC with `record --replace`; other PCs would hit it too.
- `map-diff record --replace` died with an unhandled `IOException` ("Unable to remove the file to be replaced") in `File.Replace`; the second identical run worked.

**Chosen:**
- **A dry run stays out of the idempotency cache** (`LacerteSessionManager.CacheKeyFor`): no lookup, no store, no 9102, for WriteField, WriteDetail and CreateClient, in both modes. The key still serializes same-key calls. The real call's fingerprint is built with `dryRun: false`, so a real write replays only a real write, as P18 meant.
  - A dry-run entry an older version cached for the same call (the cache survives restarts for 24 h) is dropped when the real call arrives, and the real call runs ("Idempotency.dryRunEntryDropped" in the wire log).
  - The bulk tools' notes, the workflow prompts, INSTRUCTION_MANUAL and SKILL.md no longer require a different prefix for the commit pass; the `-preview` convention still works.
  - Brief 5.7 names one key for both calls, and a 9102 allows one retry with a new key once the client's rows are checked unchanged.
- **The loader reads a `map-diff` detail entry's Prefix as unset** (`FieldDictionaryLoader.Parse` → `UnpinRecordedInstances`), whichever CLI wrote or merged the file, unless another detail entry maps the same Series/Code/Suffix for overlapping years. `manual` entries keep theirs. `FieldDictionaryFile` gives `UnpinnedOnLoad` (reported by `update` and by `record`, which then writes the file without the Prefix) and `AsWritten`.
  - The update merge keeps a recorded entry limited to its Prefix when the release already maps the row for every instance (round 9's behaviour), from `AsWritten`; round 9's `Unpin` is gone.
  - The detail 9012 near miss no longer says "update to v0.2.19"; it says the entry was written by hand or shares its row.
- **`record` retries a locked dictionary file** 5 times (200, 400, 600, 800 ms), then prints "Could not write …: … Nothing was changed: run the same command again." and exits 1. Output is printed only after the write.

**Rejected:**
- Leaving `dryRun` out of the fingerprint and keeping dry runs in the cache: the cached dry-run result would then replay as the real write (the P18 hazard) unless every replay checked which kind was cached; not storing them is simpler.
- Running the merge from the new CLI after the swap: it would fix later updates, but not a PC that has already updated with the old merge; reading the Prefix as unset at load covers both.
- Retrying in `record` forever, or deleting the target file first (not atomic).

**Unverified (no Lacerte here):** the same-key dry run → real write on the PC; that the Prefix-2 W-2 shows in Lacerte as a second W-2 (still outstanding from round 9).

## 2026-12-11 — Round 11: the restore worker reads a request with a BOM; the DELETE's timing is visible; write tools refuse unknown arguments

**Context:** the v0.2.20 run on the office PC passed Stage 5.7–5.9: W-2 #2 written and verified, shown by Lacerte, total wages 125,802.67, the same-key replay added nothing. Stage 5.10's `detail-restore apply` stopped twice, safely (a re-read showed nothing changed; `plan` found the one row):
- In a console on code page 65001 the worker refused the request: "Unreadable request … unexpected character 'ï'".
- Under `chcp 437` the DELETE timed out (60 s) and the worker was stopped.
- Also: a `lacerte_detail_write` with `"trueRun": true` and no `dryRun` ran as a real write (the SDK binds by name and drops the rest).
- For later: Lacerte fills W-2 codes 5 and 7 (Social Security and Medicare wages) only when box 1 is typed on screen.

**Chosen:**
- **BOM:** on .NET Framework `Process.Start` builds the child's stdin writer from `Console.InputEncoding` and sets `AutoFlush = true`, which writes the encoding's preamble at once. Under code page 65001 that is EF BB BF before our bytes (we write to `BaseStream`, too late to avoid it). net48's `ProcessStartInfo` has no `StandardInputEncoding`, so the worker skips leading BOMs (`DetailWriteWorker.WithoutByteOrderMark`). The worker exe updates with the CLI, so one release fixes both.
- **The DELETE hang (cause unknown):**
  - Most likely a lock. System.Data.Odbc turns on Driver Manager connection pooling per process (`SQL_CP_ONE_PER_HENV`), so the read `apply` makes just before the DELETE leaves a connection to the client's detail file open in the CLI. An open Lacerte has also made ODBC calls wait on this PC (the 9207 reads). An INSERT worked under the same conditions, so a DELETE may need a stronger lock.
  - `apply` calls `OdbcConnection.ReleaseObjectPool()` before each worker (`Deps.ReleaseReadConnections`) and tells the operator to close Lacerte completely.
  - The worker writes "[worker] connecting / connected in N ms; running the DELETE / … finished in N ms" to stderr; the runner keeps the last step (`Progress`) and the time (`Elapsed`), also on a timeout.
  - `apply` prints the SQL, the timeout (`--timeout`, 10–600 s), the time taken, and on a stop the by-hand fallback (delete the form in Lacerte, then `plan`).
  - The wire log gets `DetailWorker.Insert` / `DetailWorker.Delete` with `DetailRowWriter.MaskForLog` (client key, text and amount masked), the timeout and the outcome. The full SQL stays out of the log (its `sql` key is redacted on purpose) and appears only on the PC's console.
  - The WHERE is unchanged. A non-matching exact Amount returns 0 rows at once ("ran but removed nothing"), it doesn't hang; 2345.6700000000001 is the double 2345.67 at 17 digits, so the literal matches. `CouldDeleteMatch` already treats ±1.00 as possibly matched, so a range would add risk with no evidence for it.
- **Unknown arguments:** a call-tool filter (`Tools/ToolArgumentCheck`, both transports, after the activity filter) compares argument names with the tool's published input schema. For write tools (an explicit list: create, write, update-return, proposal changes, `lacerte_set_context`; plus any tool whose schema takes `dryRun` or `idempotencyKey`), an unknown name returns the usual error envelope: 9017 InvalidArgument, `unknownArguments`, `allowedArguments`, a closest-name hint. Nothing runs. Read tools are unchanged.
- **9102** says nothing was written and that a new key is safe after it.
- The "small items" `/healthz` detail count, `--schedule off` and the record lock were already fixed (v0.2.19, v0.2.19, v0.2.20); the round-11 PC prompt re-checks the first two.

**Rejected:**
- Writing the request to the worker another way (a temp file, a handle argument): the BOM skip is enough and keeps the protocol.
- Changing `Console.InputEncoding` in the parent: it changes the console's code page for the whole process.
- Refusing unknown arguments on read tools too: not asked, and it would change how every read behaves for hosts that add names.
- A range or ROUND() on Amount in the DELETE (see above).

**Unverified (no Lacerte here):** whether the DELETE completes with the pool released and Lacerte closed; whether the LacerteDSII driver supports DELETE at all. W-2 codes 5 and 7 are left for later: they need mapping on the PC first.

## 2026-12-11 — Round 12: the DELETE matches as the driver stores; CLI reads never wait on a sign-in window; the installer won't downgrade

**Context:** the v0.2.21 run on the office PC. `detail-restore apply`'s DELETE ran but matched no row: it compared `Amount = 2345.67` exactly and `= ''` on the blank text columns. When Lacerte was exited at 12:48 the server lost its sign-in. `detail-restore plan`, `list` and `map-diff snapshot` then waited forever on an interactive "Intuit Sign In" window. Re-running `.\install-http.ps1` fails outside the release folder, and an older unzipped release would downgrade the install.

**Chosen:**
- **DELETE** (`DetailRowWriter.MatchConditions`, shared by `BuildDeleteSql` and the new `BuildCountSql`):
  - a blank text column is `(Col = '' OR Col IS NULL)`;
  - the Amount is `Amount >= a - 0.005 AND Amount <= a + 0.005` (decimal arithmetic on the INSERT's literal).
  - `TryParseDeleteSql` reads the new form and still accepts a statement only when the canonical rebuild is byte-identical, so the worker runs nothing else.
  - `apply` runs `SELECT COUNT(*)` with the same WHERE through its read path first and deletes only when the count equals the identical copies it found. Otherwise it stops before changing anything (0: "matches no row"), with the by-hand fallback.
  - The safety check (`CouldDeleteMatch`: ±1.00, prefix text) stays a superset of the new WHERE.
- **CLI reads** (`Cli/Commands/OdbcReadGuard`, used by `map-diff snapshot` and `detail-restore plan / apply`): each read runs on its own thread while the caller polls every 250 ms.
  - A visible top-level window owned by this process (`Odbc/SignInWindows.OwnVisibleWindow`) is the driver's, since a console program has none. The command prints "STOPPED: not signed in" and ends the process at once (`TerminateProcess`, exit 4); the window goes with it.
  - No answer within `LACERTE_CLI_READ_SECONDS` (default 120, 0 = none) → exit 5, naming any sign-in-like window on the desktop.
  - The process is ended because the read thread is stuck inside the driver.
  - The detail-write worker watches the same way and answers `ErrorType: NotSignedIn` with its last step.
  - `detail-restore list` only reads its own files.
- **The server's sign-in** (explained, not changed): it is marked lost only by a failed or timed-out sign-in attempt, or 24 hours after the last one. An attempt runs at a server start, on Reconnect or Sign in, and after the `lacerte-mcp login` the server itself opens every 30 minutes while it has no live sign-in. Nothing watched Lacerte. Most likely reading, unconfirmed: the server and the CLI rode the Intuit sign-in live on the PC, closing Lacerte ended it, and the next sign-in attempt found none. Round 11's "close Lacerte completely" advice led into it. The activity log now records "Lacerte opened / closed / restarted on this PC" (30-second maintenance pass) so the next occurrence lines up. The restore note now says to close the client, and that closing Lacerte can end the sign-in.
- **Installer:** refuses when the folder's release is older than the installed server (`ProductVersion` without `+sha`), before stopping or copying anything; `-AllowDowngrade` overrides. The brief and the PC prompt download the installed version's zip and call its `install-http.ps1` by full path with `&`.

**Rejected:**
- Reading through the server's session (an HTTP read API for the CLI): new surface and access control for a restore tool.
- Matching window titles from any process as the trigger: a browser tab titled "Sign in" would stop reads. Other processes' sign-in-like windows are only named in the timeout message.
- Watching Lacerte's process to re-sign the server automatically: the cause isn't confirmed yet.
- Copying the installer into the install: running it from there deleted `server\` (the retired root copy).

**Unverified (no Lacerte here):** that the driver accepts `IS NULL`, the parentheses and `COUNT(*)` with this WHERE; that the window the driver opens belongs to the CLI process (if it belongs to a helper process the read stops at the 120 s limit instead); that closing Lacerte ends the sign-in.

**Outcome (Run 17b, v0.2.22):**
- The DELETE and COUNT worked: count 1, 1 row removed in 1.3 s, verified.
- The sign-in window belonged to a helper process (Intuit's `AccountServer`), so the read stopped at 120 s, and each run left a window open (round 13).

## 2026-12-11 — Round 13: Intuit's sign-in window, the CLI's own sign-in, the installer's data root

**Context:** Run 17b on v0.2.22 passed Stage 5 end to end. Three things were left:
- Before `lacerte-mcp login`, `detail-restore plan` ran 153 s and stopped at the 120 s limit (exit 5), not at once. The "Sign In" window belonged to Intuit's `AccountServer` (pid 25812), which already had three such windows from earlier runs; the run added a fourth.
- `/healthz` said "Signed in (23 h left)" throughout, while the CLI's reads needed their own `lacerte-mcp login`.
- Re-running the installer asked about the data root, so every run passed `-DataRoot`.

**Chosen:**
- **Intuit's window** (`Odbc/SignInWindows`):
  - `IntuitSignInWindows()` is the visible, titled, non-empty top-level windows of the processes in `IntuitSignInProcesses` (`AccountServer`), with pids from `Process.GetProcessesByName`.
  - `SignInWatch` takes a baseline of those windows and reports a NEW one, or a window of this process (round 12).
  - `Close()` posts `WM_CLOSE` (what the X does) and waits up to 2 s.
- **The read guard** (`OdbcReadGuard`; also the worker, `lock-check`'s one-row read and `doctor`'s):
  - **Refuse:** before its first read, the guard refuses (exit 4, nothing read) while an `AccountServer` window is open. Those windows are named, not closed: one may be the operator's own `lacerte-mcp login`.
  - **Stop:** a new window during a read stops it at once (exit 4), and only the new windows are closed, since that read caused them.
  - `lock-check` and `doctor` no longer call a sign-in wait "Lacerte is holding the file".
- **The CLI's sign-in shown apart** (`Odbc/CliSignInState`, `%APPDATA%\lacerte-mcp\cli-signin.json`):
  - Each guarded read (first success, or a stop) and each `lacerte-mcp login` records its outcome. The control page's **Sign in to Lacerte** runs that same login.
  - The row "CLI sign-in (lacerte-mcp)" appears on the control page and `/healthz`, showing the record plus any Intuit window open now; it is never `bad`, so `/healthz` doesn't turn 503 and `update` doesn't roll back.
  - In `doctor`, the same row is decided by a one-row read under the watch.
- **Installer:** with a saved data root and no `-DataRoot`, it keeps the saved one and prints a note when Lacerte's settings name another; no question.

**Rejected:**
- **CLI reads through the server's session:** the restore and `map-diff` would need a new local endpoint for reads, COUNT and the DELETE/INSERT. The restore is the undo of last resort and must work with the server down.
- **The CLI calling `Register` itself before reading:** with no live sign-in it shows the same window, now from our own call.
- **Closing every `AccountServer` window:** one may be a sign-in the operator is in the middle of.
- **Treating any window titled "Sign in" as the trigger:** that remains the timeout message's hint only.
- **The MCP's W-2 write filling codes 5 and 7 from code 3:** boxes 3 and 5 can differ from box 1. Map them (brief Stage 6 item 4) and let the agent write each box.

**Unverified (no Lacerte here):** that closing the `AccountServer` window ends the driver's wait (if not, the process still ends); that `lacerte-mcp login` is what signs the CLI in (Run 17b suggests so).

## 2026-12-11 — Round 14: amounts Lacerte calculates (W-2 codes 5 and 7); compare names the changed column

**Context:** the v0.2.23 run mapped W-2 codes 5 and 7 (`1040.w2.ss_wages`, `1040.w2.medicare_wages`).
- When Lacerte derives them from the wages, their rows carry `ImportSrc = "isCalculated,,,"`.
- A typed value clears that flag, and the MCP can't set it back (ImportSrc is read-only).
- `map-diff compare` printed "Amount 123457 -> 123457" for a row whose only change was that flag.

**Chosen:**
- **Refuse, don't warn:** a detail write where a row at the same place (Series, Prefix, Code, Suffix; State / City where both name one) has `isCalculated` is refused with the new `9029 FieldCalculatedByLacerte`.
  - The check runs before the backup, and in the dry run too: the live dry run now reads that series' rows.
  - Simulation does the same for appends.
  - Live detail writes only INSERT, so a write there would not replace Lacerte's value. It would put a second row for that field next to it, and the flag could never come back. A warning would still have written that second row.
  - The context carries `calculatedAmount`. The message says to leave it when the document agrees, and otherwise to have the operator type it in Lacerte.
- **Not skipped silently:** a bulk write or a proposal line gets the same error. A skip would make the result differ from what was previewed, and would hide a difference from the document.
- **A W-2 the MCP adds** (a new Prefix) has no calculated rows: Lacerte doesn't fill 5 and 7 for it (Run 15), so writing them there is allowed and is how they get filled. The return-entry prompt now says so.
- **`map-diff compare`** names every changed column of a changed detail row (`DescribeColumnChanges`), shows ImportSrc when it is set, and says when Lacerte's calculated flag was cleared or set.

**Rejected:**
- **Writing 5 and 7 from code 3 automatically:** boxes 3 and 5 can differ from box 1.
- **Refusing every write to a place that already has a typed row** (the append would also duplicate it): the user asked about calculated amounts only. Whether one field can legitimately hold several rows is not known yet, so this is left as a question.

**Shipped entries:** `individual.json` now also ships `1040.w2.wages` (11:3), `1040.w2.ss_wages` (11:5) and `1040.w2.medicare_wages` (11:7). They are copied from the PC's file as the operator pasted it, except `verifiedOn`: "TY2025 on the Lacerte PC, 2026-12-11", because the PC's machine name stays out of the public repo. `update` then reports the PC's copies as now shipped by the release.

**Unverified (no Lacerte on the dev PC):** everything live in this entry. In particular: the option-file layout and key `1`; `NetDir.w5`'s contents; whether the Lacerte ODBC driver and SDK accept a UNC `DataDir` / path; read speed and locking over SMB while Lacerte is open; whether the reparse-point check treats a share (or DFS) folder as a reparse point; that the server process sees the share at logon.

## 2026-12-15 — Round 15: the place check (ImportSrc's third state, isDeleted); typing over a calculated amount is permanent

**Context:** Runs 18b and 19 on the office PC (v0.2.23 / v0.2.24, ZZTEST3, W-2 #1).
- ImportSrc has a third state, `isDeleted,,,`: someone deleted a typed amount on Lacerte's screen. The row stays, Amount is 0, and Lacerte doesn't calculate it again (reopening the client still shows 0).
- Once a calculated amount is typed over, nothing on the screen brings `isCalculated` back: deleting the typed value gives `isDeleted`; reopening the client or retyping box 1 doesn't help.
- 9029 hadn't fired on a real install: W-2 #1's codes 5 and 7 are typed now.
- The operator asked: how should a write treat an `isDeleted` row (update, refuse, warn)? Is a row already at the place a conflict, since a detail write only adds rows? And which refusal comes first with live detail writes off?

**Chosen:**
- **An `isDeleted` row at the place is refused:** the new `9030 FieldDeletedInLacerte`, checked with 9029 (before the backup, dry run included, live and simulation).
  - An "update" is not possible: live detail writes only INSERT, and ImportSrc is read-only to the MCP.
  - The deletion was made on purpose on Lacerte's screen, and a second row next to the 0 would leave Lacerte with two rows for one field.
  - An ImportSrc this version doesn't know (`other`) is refused the same way: it is a mark Lacerte set that nothing here understands.
  - When both marks are at one place, 9029 wins.
- **A typed row at the place is reported, not refused.** `DetailWriteOutcome.AlreadyAtPlace` lists it; the write and bulk responses carry `alreadyAtPlace` and `warning`; a passing dry run's `verificationNote` says whether the place was empty.
  - Trying the refusal broke about 70 tests. They show the earlier design keeps identical typed copies on purpose: `detail-restore` removes one of N identical copies, a bulk may write one row twice, and the read-back verifies by count increase.
  - Whether Lacerte can use two typed rows at one place is still unknown. Refusing would also stop legitimate writes in simulation, where the seed data repeats Series / Code with blank Prefix.
  - The return-entry prompt tells the agent to treat a `warning` as a manual item when the amount differs.
- **9029 stays strict.** Its message and remediation now say that typing over it can't be undone from Lacerte's screen and that a typed amount no longer follows its source (`DetailRowWriter.CalculatedIsPermanentNote`).
- **`lacerte_detail_read`** rows carry `Entry` (`typed`, `calculated`, `deleted`, `other`; `DetailRowWriter.EntryOf`). ImportSrc was already in the row.
- **`detail-restore plan`:** a removable row whose copies carry an ImportSrc is NOT REMOVABLE (the re-insert can't write ImportSrc, and the row is now Lacerte's). A "CAN'T PUT BACK" warning appears when the backup had a mark at the row's place that no row carries now.
- **`map-diff compare`** names the deleted state, and "typed again" when it is cleared.
- **With live detail writes off,** the writes-off refusal (`9202`) stays first. The order is unchanged: a dry run answers what the real call would, and the real call is refused for writes off before anything is read. Stage 6.5 turns writes on for dry runs only.
- **Brief:** Stage 6.5 (a throwaway W-2 with only box 1, the dry runs, deleted with the screen's Delete); F1 is an OPERATOR step (Help opens behind elevated windows); add a W-2 with the Add button; don't run `data-root --from-lacerte` during Phase A (it restarts the server mid-run; Phase A uses Individual only).

**Rejected:**
- **Refusing every write to an occupied place:** see above. Left for a PC run to show what Lacerte does with two typed rows.
- **Checking 9029 / 9030 before the writes-off refusal:** it would read Lacerte for a call that can't write. Writes off is a deployment state, and a caller has to turn writes on anyway.
- **Writing ImportSrc to restore the flag:** the SDK marks it read-only.

**Unverified (no Lacerte here):** everything live in this entry; in particular, whether deleting a *calculated* amount on screen also gives `isDeleted` (Stage 6.5 item 4), and what Lacerte does with two rows at one place.

## 2026-12-15 — Round 16: a CLI sign-in is shown by a read, not by the SDK's refresh; `login` finishes the driver's sign-in; the server's sign-in timeout was 0 s

**Context:** Run 20 on the office PC (v0.2.25). Stage 6.5 was blocked by the CLI's sign-in.
- After `update`, `/healthz` said "No live Intuit sign-in … (The Lacerte SDK did not answer the sign-in within 0 seconds.)". AccountServer had opened two "Sign In" windows a second after the server started. They never came to the front, and the operator at the PC didn't see them.
- The "CLI sign-in" row said "Signed in by `lacerte-mcp login` at 11:08" when nobody had run it, and "at 11:12 (just now)" after Reconnect, while CLI reads and `doctor` said not signed in.
- `login` and `setup` printed "AccessGranted (201) — login refresh complete … The 24-hour sign-in ticket is live" with no window. `map-diff snapshot` still stopped with exit 4: a "Sign In" window opened, and the CLI closed it. `setup` printed "Ready" after its own step 3 had said "CLI sign-in: Not signed in".
- Deadlock: the driver wants an interactive sign-in; `login` refreshes only the SDK's session; the CLI closes the driver's window at once (since v0.2.23); every fix text said "finish the Intuit window", and there was none.

**Found:**
- **The "0 seconds"** was a static-initializer order bug in `StartupRegistration` since v0.2.13 (8451f57): `RegisterTimeout` was declared, and so initialized, before `DefaultRegisterTimeout`, which it read while it was still zero. Every server sign-in was given up at once and succeeded only through the "late" path. `DefaultRegisterTimeout` now comes first and `ReadTimeout` reads a constant; a test checks the value in a fresh AppDomain.
- **The phantom login rows** came from the always-on server: with no live sign-in (and from Reconnect / Sign in) it starts `lacerte-mcp login --no-server-reconnect` on the desktop, and `login` recorded `login-ok` from the SDK's answer.

**Chosen:**
- **`login` checks with a read** (`LoginReadCheck`). After the SDK's refresh it makes a one-row read of the Individual data folder Lacerte uses for the year, as `doctor` does.
  - When the driver asks for a sign-in, the window is **not** closed. It is brought to the front (`SignInWindows.BringToFront`: restore, topmost then not, foreground with the input threads attached), and the read waits up to 180 s (`--wait`, 10..1800).
  - A "Sign In" window already open (often the server's) is brought to the front, and the read waits until it has gone.
  - Exit 0 only when the read answered, 4 when still not signed in (the window it caused is closed at the timeout), 5 for no answer and no window, 1 for a failed read. `--no-read-check` skips it.
  - This is the answer to "which command": `lacerte-mcp login`, run until it ends with "lacerte-mcp commands can read Lacerte".
- **The "CLI sign-in" row comes from reads only.** `login` no longer records `login-ok` / `login-failed`; the read check records `read-ok` / `not-signed-in` / `timed-out`. An old `login-ok` record shows as "Not confirmed" (warn).
- **The server's own `login` runs with `--no-read-check`** (`HttpServer.LoginArguments`). The server reconnects only when that process exits 0, and the SDK's refresh is what it needs. Those runs now record nothing.
- **The SDK's success text** no longer says "the ticket is live" or "MCP tools can now reach the live SDK". It says the SDK accepted the sign-in and that the driver can still ask for one of its own.
- **`setup`** runs the same read after its sign-in step. The server steps still run. It prints "Ready" only when the server is ready *and* the read answered; otherwise "Not ready: … lacerte-mcp commands can't read Lacerte yet", with the read's exit code.
- **The server's "Lacerte sign-in" row** names any open AccountServer window in its fix ("It can open behind other windows") and says to run `lacerte-mcp login`. `update` prints "Note, Lacerte sign-in: …" when the restarted server's row isn't green.

**Rejected:**
- **A separate `login --interactive`:** the SDK's refresh can't tell whether the driver wants a sign-in, so a plain `login` would keep claiming success while reads fail. One command that always checks is simpler to tell the operator.
- **Letting every CLI read wait on the driver's window:** `map-diff snapshot` and `detail-restore` run unattended in the brief's hands-off runs; a read that waits minutes on a window behind others is what v0.2.22 did. Only `login` (and `setup`), which an operator runs at the keyboard, waits.
- **Forcing Intuit's full sign-in from the SDK** (a fresh `Register` with consent): the SDK already answers AccessGranted, and the window the driver wants is AccountServer's, which only a read brings up.
- **Running the read check in the server's own `login`:** it would turn an SDK success into exit 4, and the server would not reconnect.

**Unverified (no Lacerte here):** all of it live. In particular: whether `BringToFront` brings AccountServer's window in front of elevated windows (Windows may only flash it on the taskbar), whether finishing that window lets the read answer, and whether the server, with 60 s, signs in after an update without a window.

## 2026-12-15 — Round 17: the server's reads watch for Intuit's Sign In window (9208); arguments of the wrong type are converted or named

**Context:** Run 21 on the office PC (v0.2.26). Stage 6.5 passed. `login`'s read check, the server keeping its sign-in through `update`, `Entry`, 9029 / 9030 and `alreadyAtPlace` / `warning` all worked. Three follow-ups:
- After the writes-on restart, the server's first `lacerte_detail_read` made Lacerte's driver open an Intuit "Sign In" window, hidden behind Lacerte. After 15 s the server answered `9207 DataHeldByLacerte`, which was the wrong cause. Once the operator finished the window, the same read worked.
- `series` / `code` / `prefix` / `suffix` sent as JSON numbers gave only "An error occurred invoking 'lacerte_detail_write'" (`isError`, no status code).
- A window running as Administrator is blacked out in the agent's screenshots, even behind Lacerte, and the agent can't minimize it.

**Chosen:**
- **The server watches while a read waits** (`LacerteSessionManager.WaitForRead`, used by `QueryWithTimeout` and the held check in `EnsureNotHeld`). It records the Intuit windows open at the start and looks again every 250 ms.
  - A window that wasn't there at the start stops the wait at once.
  - A window open when the wait runs out also counts: the read is most likely waiting on it, whether it opened before the read or not.
  - The answer is the new **`9208 DataSignInRequired`**, with context `signInWindows`, `waitedSeconds`, `broughtToFront` and `reason`.
  - A later call while that read still waits gets 9208 too, instead of "an earlier read … has been waiting" as 9207 or 9206.
- **The window is left open and brought to the front** (`SignInWindows.BringToFront`, from round 16). The server isn't at the keyboard; the operator is. This differs from the CLI's guarded reads, which close the window they cause.
- **The stuck read is kept, not cancelled** (as for 9207). When the operator finishes the window, it returns, and the next call works, as Run 21 saw.
- **Argument types are checked for every tool** in the call-tool filter (`ToolArgumentCheck.CheckTypes`), against the published schema, before the SDK binds them.
  - A whole number sent for a text argument is taken as its digits (`11` → `"11"`).
  - Numeric text sent for an integer or number argument is taken as that number.
  - Any other mismatch is refused with `9017 InvalidArgument`, with `context.wrongTypes` (argument, expected, got); nothing runs.
- **Brief:** OPERATOR minimizes every Administrator window before screen control starts.

**Rejected:**
- **Changing the tools' parameters to accept numbers** (`JsonElement` or `object` parameters): it would change the published schemas, and every tool would need its own parsing. The filter covers every tool, including future ones.
- **Converting `"true"` / `"false"` text for a boolean:** a switch is never guessed. `dryRun` sent as text is refused, as a misspelled `dryRun` is since round 11.
- **Converting a fractional number to text** (`1.5` for `series`): no text argument takes one; it is named instead.
- **Closing the driver's window in the server, as the CLI does:** the read would then fail for good, and the operator, who can finish it, would never see it.
- **Refusing a read up front whenever a Sign In window is open:** another program's sign-in (e.g. the operator finishing `lacerte-mcp login`) would block reads that work. The window counts only when it appears during the read, or the read doesn't answer while it is open.

**Unverified (no Lacerte here):** all of it live. In particular, whether the driver's window opens within the server's wait (Run 21 suggests about 1 s), and whether `BringToFront` from the hidden server process brings it in front of Lacerte or only flashes it on the taskbar.

## 2026-12-15 — Phase B begins: Individual (1040) first; `line-usage` ranks the lines and measures the exit

**Context:** Run 22 (v0.2.27) closed Phase A on the office PC: stages 0–5 PASS, 6.1 PASS, 6.2 DIFFERENT (exports), 6.3–6.5 PASS. The operator chose the first return type for Phase B: **Individual (1040)**. Four 1040 lines are mapped (taxpayer first name, W-2 boxes 1, 3 and 5). The roadmap's Phase B starts by ranking the lines by how often the firm uses them, and its exit is 90% of last season's input lines mapped. Nothing measured either.

**Chosen:**
- **`lacerte-mcp line-usage`** (read-only). For one data folder it reads each client's detail file (one query per client) and counts clients per Series:Code with a value (an amount or a description), split typed / calculated by ImportSrc. It counts DATA1 columns with a value, marks mapped lines from the field dictionary, and prints the coverage. Lacerte's bookkeeping (Series 95, the counter and checksum rows, the DATA1 columns Lacerte sets) and `ZZTEST` clients are left out.
- **Counts only.** It never prints or writes an amount, a description, a name or a client number, so its output can go into the report, and nothing about a real client leaves the PC.
- **The Phase B brief** (`docs/plans/lacerte-pc-phase-b-brief.md`):
  - B0 ready; B1 line usage;
  - B2 map one screen at a time on `ZZTEST3`: distinct values per field, one snapshot pair per screen, one `record` per field with `--code` from F1;
  - B3 coverage after each release; B4 one test return end to end through a proposal (its own prompt, later); B5 finishes Phase A's exports question.
- **Test clients and made-up documents only** until the operator says the §7216 review is done. B1 reads real returns but prints counts. If even that isn't cleared, B1 is skipped and B2's starting order is used.

**Rejected:**
- **Ranking by the operator's judgment alone:** the exit is a measured share of last season's lines, so a count is needed anyway.
- **Having the agent read real returns' values to work out which field a Series:Code is:** that is client data through the AI before the compliance review. F1 on the test client gives each field's code, and the first pair on a screen gives its Series.
- **One snapshot pair per field** (Phase A's routine): a screen's fields typed with distinct values in one pair, recorded one by one with `--code`, cut the snapshots from two per field to two per screen. `record` already picks one row by `--expect` and `--code`.

**Unverified (no Lacerte here):** how long one client's detail read takes on the share (Phase A saw about 7 s for a whole snapshot with Lacerte open); whether DATA1 columns with values Lacerte fills by default swamp the column list (the list says so; the detail list is the measure).

## 2026-12-16 — Round 19: the dictionary at Phase B's size; `decimal`; `snapshot` refuses an open client; `--expect-file`; the dictionary tool pages

**Context:** the PC's Phase B, B2 update (ZZTEST3, TY2025, v0.2.28). Every hand-entry field on the 2025 personal-return screens has been typed. The PC's `individual.json` holds 6,630 entries, with about 6,300 more queued at about 12 s per row. Eight rows failed: six Schedule A rates (no `decimal` type) and two W-2 rows (refusal text not sent). The PC asked for a `decimal` type, for `map-diff` to refuse or warn while Lacerte holds the client (a snapshot taken then missed 31 rows of screen 24), for `--out` without `.json` to get one, and for a way to record a value with a line break. It also listed what a writer must handle (state per field, owner codes, grid rows, dropdown and country codes), kept in `docs/plans/phase-b-b2-findings.md`.

**Chosen:**
- **Linear dictionary parsing.** The loader compared every entry's target with every earlier one, and `TargetKey` built a new string on each call. Measured here: 44 s to parse 13,000 entries, about 11 s at 6,630. `record` parses the file twice, so this was most likely the PC's 12 s per row, growing with every row. Now `TargetKey` is computed once, and the duplicate-target check, the "shares its row" check (`UnpinRecordedInstances`) and the update merge use indexes. 13,000 entries: parse about 0.2 s, `record` about 0.6 s, merge about 1.1 s. Pinned by `FieldDictionaryScaleTests` (bounds of 5–10 s, so a slow test machine doesn't flake).
- **`decimal` data type:** a number with decimals that isn't money, stored as typed (exchange rates; rates Lacerte stores as fractions, with the notes saying so). `percent` is defined as percentage points (23 for 23%). Field writes check `decimal` values are numbers (9027), as for `amount` / `percent` / `integer` (`FieldDictionaryLoader.IsNumeric`).
- **`snapshot` refuses while the client's lock file is there** (`LacerteLock.Find`, the same check the writes use, 9028). `--allow-open` takes it anyway with a warning, for a lock file left behind; the message says never to delete it. An `--out` without an extension gets `.json`.
- **`record --expect-file <file>`:** the value comes from a file (the PC's recording tables are one line per row). `ValueMatches` treats CR, LF and CRLF as the same line break, since Lacerte stored the Ctrl+E heading's break as a lone CR.
- **`lacerte_field_dictionary` pages:** `limit` (default 100, max 1000, 0 = counts only) and `offset`, with `hasMore` / `nextOffset`, and `byForm` (count per form) when there is more. `search` now requires every word to match one of id, concept, form, line, screen, label or notes. The prompts say to search per document and to page.

**Rejected:**
- **A `rate` type as well as `decimal`:** one type for non-money numbers is enough; whether a value is a fraction or points is per field, and the notes say it.
- **Changing the meaning of `percent` to "fraction":** the only `percent` entries recorded so far are the PC's, and Wks H-1 stored whole points.
- **Escape sequences in `--expect`** (`\r`): a value with a backslash would change meaning. A file carries the exact text.
- **A warning instead of a refusal for an open client:** the missing rows don't show in the diff, so a warning in a hands-off run is easy to miss and the mapping can come out wrong. A refusal names the fix.
- **Adding entry properties now** (state, value column, grid rows, value lists): they change the file format, and v0.2.28's `update` would reject a release file that uses them. They are proposals in the findings file, to be decided with the operator for B4; the PC's final ZZTEST3 snapshot can back-fill them.

**Compatibility:** `update` runs the installed CLI, whose loader rejects an unknown data type. So the release that adds `decimal` (v0.2.29) must not ship an entry using it. The PC's file has none until it records with v0.2.29; the next update is run by v0.2.29's CLI.

**Unverified (no Lacerte here):** the lock file's name for every client (only `ZZTEST3.IL5` has been seen), and that the 12 s per row was the parse (the PC's next rows will show it).

## 2026-12-17 — Round 20: rules learned on Individual returns are named as such in other modules

**Context:** the PC's second B2 note: Series 71 is Schedule K-2 in 1120-S but 1040-NR in Individual, and 2300, 2600, 6900 and 7900 differ too. Two CLI rules keyed on Series and Code alone came from Individual returns: `map-diff compare` leaves out Lacerte's bookkeeping rows (95:799/798 and two Series 1 codes), and `line-usage` left out all of Series 95.

**Chosen:**
- **`compare` still leaves those rows out in every module, but outside Individual the reason says the rule was seen on Individual returns and to report the row if it was typed.** A row left out wrongly makes `record` refuse (nothing changed) and the reason names it, so it can't map the wrong cell. Not leaving them out in other modules would make every 1120-S pair show a save counter as a change.
- **`line-usage` leaves out all of Series 95 only in Individual**; elsewhere only the four counter and checksum rows. Counting a bookkeeping row as used is visible in the report; hiding a real form's rows is not.

**Rejected:** a per-module table of bookkeeping rows: nothing has been seen outside Individual yet, so there is nothing to put in it.

**Unverified (no Lacerte here):** whether 95:799/798 are bookkeeping in 1120-S too.

## 2026-12-18 — Round 21: a detail row is Lacerte's copy of a cell only in the copy range

**Context:** the PC's note from Estate, Exempt and Fiduciary: `map-diff record --code` refused typed rows as "a row Lacerte changes by itself (Lacerte's copy of …)". Round 7's rule took any added or changed row whose description was one changed cell's new text for that cell's copy. A changed DATA2 `C2_5` = "OH" therefore claimed every typed state field holding "OH" (5100:817, 4600:90 Suffix 1000); 12 fields in three modules were refused. The note asked for copies by Series and Code only (Series 1 / 2, Code 1000000000 or more), or an override such as `--not-a-copy`.

**Chosen:**
- **A row can be a copy only in Series 1 or 2 with a Code of 1000000000 or more** (`MapDiff.IsCopyRow`). Inside that range the two round-7 matches stay: Series 1 with the cell's code (`C1_n` → 1000100000 + n), or the same text as exactly one changed cell (for cells with no known code rule: G columns, DATA2). Outside it a row is a field of its own, whatever it holds.
- **When a cell and typed rows hold `--expect`, the refusal names both ways out:** `--code` for the row, `--ignore <series>:<code>` when the cell's field was the entry. Before, a single-entry pair like that recorded the cell without asking.
- **`--expect --`:** `Program.KeepDoubleDashValues` joins a bare `--` to the free-text option before it (`--expect=--`; also `--label`, `--screen`, `--concept`, `--notes`, `--line`). System.CommandLine reads a bare `--` as the end of the options. Anywhere else `--` keeps that meaning.

**Rejected:**
- `--not-a-copy`: with the range rule nothing is left for it to override, and it would be one more flag the PC has to know when to pass.
- Dropping every changed row in the copy range, owner or not: with a table that couldn't be read (`--allow-read-errors`) it would hide the only sign of a change.
- Tying Series 2 to DATA2 cells by a code formula: only `C1_n` → 1000100000 + n has been seen.

**Unverified (no Lacerte here):** that every copy Lacerte makes is in Series 1 or 2 with such a Code (from the PC's note); a copy elsewhere now shows as a second change, and `record` asks which. The 12 refused fields were not re-recorded here (the PC has the snapshot pairs).

## 2026-12-23 — Round 22: `map-diff record-batch`; comparing two snapshots is linear

**Context:** the PC finished B2 on v0.2.28: 58,665 rows over nine modules, one `record` call per row, 45-170 rows an hour (about three days for the last 30,000). Each call reread both snapshots, compared them, and read and rewrote an 8-12 MB dictionary. The PC asked for a batch that records many rows from one pair and writes once.

**Chosen:**
- **A separate command, `record-batch --rows <json>`.** Its rows use `record`'s option names as keys, and both commands go through one check (`BuildEntry`) and one edit of the file (`DictionaryEdit`), so a batch can't accept what `record` refuses. A test compares the two outputs byte for byte.
- **Refused rows don't stop the others** (exit 2; 1 when nothing was written). That is what the PC's chains did row by row, and running the same file again is safe. A mistake in the rows file itself records nothing: a misspelled `suffix` left out silently could pick another row.
- **A row may name its own snapshot pair.** The 38 rows to record again come from many pairs. One batch still writes one module's file.
- **The dictionary is read after every row is checked,** so the time between reading and replacing the file stays about as short as `record`'s.
- **The compare counts rows by key** instead of searching the list for each one: 1.8 s → 0.06 s for 13,000 rows with 500 added. `record` and `compare` gain it too.

**Rejected:**
- **`--batch` on `record`:** `--id`, `--concept`, `--form` and the pair are required there; making them optional would weaken the single form's checks.
- **CSV or TSV input:** values with line breaks, quotes and leading zeros each need rules of their own. PowerShell turns a table into JSON in one line (dictionary README).
- **All or nothing:** one stale row would hold back hundreds of good ones, with no gain in safety, since each row is proven on its own.
- **A lock between two recorders of one module:** the PC has not reported lost rows, and a batch leaves little reason to run two at once. The README says not to.

**Unverified (no Lacerte here):** the time with the PC's own snapshots.

## 2026-12-23 — Round 23: System.Text.Json 10.0.16, ahead of the MCP SDK's floor

**Context:** the v0.2.30 release build warned (NU1903) that `System.Text.Json` 10.0.7 has two high-severity denial-of-service advisories: CVE-2026-128145 (crafted JSON uses excessive CPU) and CVE-2026-136570 (unbounded caching of property names uses up memory). Both affect 10.0.0-10.0.15. 10.0.7 was the floor `ModelContextProtocol.Core` 1.4.0 sets (2026-06-11 entry).

**Chosen:**
- **Pin 10.0.16 in the Server and the FieldAccessDumper;** the CLI and the tests get it through the Server. The server reads JSON from its clients, over stdio and from the devices allowed through Tailscale.
- **Only this package** (and the three it requires: `System.Text.Encodings.Web`, `System.IO.Pipelines`, `Microsoft.Bcl.AsyncInterfaces`). The other 10.0.7 packages have no known advisory (`dotnet list package --vulnerable --include-transitive`).

**Rejected:** a newer MCP SDK in the same change, only to raise its floor: more behavior to re-check for the same fix.

**Worth remembering:**
- **A local build can hide an advisory.** NuGet checks only when it really restores; an up-to-date restore repeats the saved result. Local builds showed 0 warnings on 10.0.7 until `restore --force`. CI and Release restore from scratch and do warn, but don't fail.
- **A package bump changes the binding redirects, and `update` runs the old CLI with the old ones.** An assembly the old CLI first needs after the swap would fail to load. Today it has loaded all four before the swap (parsing the release's JSON, merging the dictionary). Rehearse an old-to-new update when a package the CLI uses changes version.

**Unverified (no Lacerte here):** live mode with the new DLLs.

## 2026-12-24 — Round 24: the field-dictionary merge keeps what was recorded last

**Context:** the PC's nine dictionaries (58,665 entries) are about to ship. The operator asked that an install never overwrite or shrink a local dictionary with more rows than the shipped one. `update` and the installer already merged by id and kept every id the release doesn't have. But the "release wins on the same id" rule dates from when releases shipped four reviewed entries. Once a release ships everything, it put an older copy over any entry recorded again since (trial at full size: six `decimal` corrections went back to `amount`, with only a count in the output). Also: one mistake in a local file dropped the whole module (2,190 rows in the trial; the installer then deleted its only copy), `-Uninstall` saved the field map but not the dictionary, and an install that stopped after replacing `server\` left the rows in %TEMP% with no word.

**Chosen:**
- **Same id, different values: the copy recorded last is used,** by the date `record` writes in `verifiedOn`; on the same day, this PC's. With a date missing on either side, the release's. The unused copy goes to a side file and is named, except where this PC's is kept (the release has the other).
- **"Different" means this PC's copy holds a value the release's doesn't.** A release copy that only adds notes, properties or years is taken without a conflict, so entry properties added here for B4 still arrive on an entry the PC hasn't changed.
- **A local file that doesn't load is kept beside the release's,** with the reason and how to merge it back. Side files are carried through later updates; before, the next update removed them.
- **The installer's copy waits in `backups\fielddictionary-unmerged-<time>`** until it is merged; every run merges what is there, newest first. Pruning counts only the updater's own `v…` backups. `-Uninstall` saves the dictionary to %APPDATA%\lacerte-mcp.

**Rejected:**
- **This PC's copy always wins:** corrections shipped later would never reach it.
- **Keep the local file when it has more rows:** a count says nothing about which entries are right, and new shipped entries would not arrive.

**Worth remembering:**
- **`update` runs the installed CLI's merge,** so this rule applies from the first update run by v0.2.32. The update to v0.2.32 itself still takes the shipped copy on the same id: ship files copied after the PC's last recording, or release round 24 first.
- **A correction made in the source tree needs a later date in `verifiedOn`** to replace what a PC recorded itself.
- The writable-field map still waits in %TEMP% during an install.

**Unverified (no Lacerte here):** the PC's real files, and `install-http.ps1` run from start to end (its functions were run in Windows PowerShell with the built CLI).

## 2026-12-29 — Round 25: the field dictionary is encrypted at rest, and never listed

**Context:** the operator asked to protect the dictionaries (58,665 entries of mapping work): encrypt the installed files with DPAPI and decrypt in memory; let the operator choose the folder; an optional fingerprint; never print the full content in logs or tool output.

**Chosen:**
- **DPAPI, current user by default,** machine scope with `dictionary protect --scope machine`. The server, the CLI and the installer run as the same user, so nothing else has to change. The file keeps its name and is a small JSON envelope: an older version rejects it and grants nothing.
- **The server encrypts what it finds at start,** because the update to v0.2.32 is run by the old CLI, which writes plain files. That includes copies in the install's backups. An update's backup waits an hour (a failed update puts it back, and the older version can't read encrypted files); then the running server encrypts it too, since an always-on server may not start again for weeks.
- **A password-protected export** (PBKDF2-SHA256 with 600,000 rounds, AES-256-CBC, HMAC-SHA256; typed in a console only). DPAPI files die with the PC or the Windows profile, which would turn the protection into the biggest risk to the work. `doctor` and `/healthz` warn until a copy was made.
- **The folder is a setting in install.json,** or `LACERTE_DICTIONARY_DIR`. Both programs read it, so the launcher doesn't change. When the folder can't be reached nothing is mapped: falling back to the install's copy would write by mappings the operator may have corrected.
- **Fingerprint entries are listed only inside the encrypted content.** A plain export counts them without naming them, and any loader that can't tell them apart refuses the file: a made-up code must never be written to a return.
- **The tool answers searches only,** at most 200 matches and 100 per call. `lacerte_field_access_map` gives dictionary labels for the fields named; `field-access list` and `line-usage` no longer print ids and labels for everything.

**Rejected:**
- **A key or password in the settings:** whoever copies the files copies the key.
- **Encrypting the files in the repository or the zip:** every install would need the key, so it would be public too.
- **A password at each server start:** the server starts by itself at sign-in.

**Limits (say them when asked):**
- A program running as that Windows user can decrypt the files, and many narrow searches can still collect entries.
- **The repository and its releases are public.** Shipping the nine files there would publish what this round protects. They already are on the PC, which is the only place that needs them.

**Unverified (no Lacerte here):** the PC's real files, a live server, and `install-http.ps1` run from start to end (its new function was run in Windows PowerShell with the built CLI).

## 2026-12-29 — Round 26: reading a dictionary file while it is being replaced

**Context:** checking the published v0.2.32 showed that a file being swapped for its encrypted version can be missing or locked for up to seconds. The loader took that as an empty module and cached it.

**Chosen:**
- **Readers wait for the writer's lock, only after a read has failed.** The usual read costs nothing extra.
- **A failed read isn't cached.** An invalid file still is, until a reload: it stays invalid.
- **A temporary file is deleted only while the real one exists.** Windows can fail a swap after removing the old file.

**Rejected:**
- **Encrypting before the server answers its first request:** the start would wait on every backup, and `record` replaces files while the server runs, too.
