# Regression Checklist

Run before declaring any task complete. Catches silent breakage in adjacent code paths.

## Build / Compile

- [ ] `& "$env:USERPROFILE\.dotnet\dotnet.exe" build C:/Users/VR/Projects/LacertMCP/LacertMCP.sln -c Debug -p:Platform=x64` reports **0 warnings, 0 errors**.
- [ ] System-wide `dotnet` is runtime-only on this box — the user-local SDK at `$env:USERPROFILE\.dotnet` is the only one that can build the solution.
- [ ] No new C# warnings/errors in unrelated projects (`LacertMCP.Server`, `LacertMCP.Cli`, `LacertMCP.FieldAccessDumper`, `LacertMCP.Tests`).
- [ ] Before a release: `& "$env:USERPROFILE\.dotnet\dotnet.exe" list C:/Users/VR/Projects/LacertMCP/LacertMCP.sln package --vulnerable --include-transitive` reports no vulnerable packages. (A local build can stay silent about a new advisory: NuGet checks only when it really restores.)

## Tests

- [ ] `& "$env:USERPROFILE\.dotnet\dotnet.exe" test C:/Users/VR/Projects/LacertMCP/src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` reports `0 failed` with `skipped` matching the count documented in `HANDOFF.md` "Verify Before Continuing" (currently **11**, all live-only / fixture-gated). The pass count grows over time as tests land — the operative invariants are 0 failed + the documented skip set.
- [ ] The 11 skips are the 9 `[Fact(Skip = "Requires real Lacerte SDK …")]` cases under `Tests/Bridge/` (Reader, Writer, Registration, CanUseNewApisProbe, LacerteAccessClient), the one Windows-only Credential Manager P/Invoke round-trip in `Tests/Cli/AppIdStoreTests.cs`, plus `LiveLegParityPlaceholder.LiveLeg_AwaitsRecordedReplayFixture` (flips green when a parity recording lands under `tests/Parity/fixtures/`).

## Server startup

- [ ] `& C:/Users/VR/Projects/LacertMCP/src/LacertMCP.Server/bin/x64/Debug/LacertMCP.Server.exe` starts the stdio MCP server without throwing (kill after confirming startup).
- [ ] Simulation banner prints when expected (off-Windows or `LACERTE_SIMULATION=1`).
- [ ] All expected tools appear in the tool list — count matches the `[McpServerTool]`-decorated methods under `src/LacertMCP.Server/Tools/` plus `Prompts/PromptsCatalogTool.cs` (53 tools today — count the decorated methods rather than trusting a hard-coded number, since this drifts every time a tool is added; `HelpTools.ToolsByCategory()` must list the same set, enforced by the bidirectional parity test in `HelpToolsTests`).

## CLI smoke

- [ ] `& C:/Users/VR/Projects/LacertMCP/src/LacertMCP.Cli/bin/x64/Debug/lacerte-mcp.exe status` exits **0** with a JSON payload.
- [ ] `& C:/Users/VR/Projects/LacertMCP/src/LacertMCP.Cli/bin/x64/Debug/lacerte-mcp.exe doctor` is expected to exit **2** off-Windows = PARTIAL (Windows-only probes skipped, no real failures); exit 1 means a probe genuinely failed (e.g. AppID missing on a fresh checkout — run `lacerte-mcp register` to fix); exit 0 = all green, no warns (Windows + Lacerte install). Warn-only runs also exit 2 (PARTIAL) and print per-warn remediation lines (R6-29). Per DoctorCommand.cs XML doc.

## Dumper smoke

- [ ] `& C:/Users/VR/Projects/LacertMCP/src/LacertMCP.FieldAccessDumper/bin/x64/Debug/LacertMCP.FieldAccessDumper.exe` prints `no fields to probe in sim; run on Windows for live introspection.` in the dev env.

## Session / context

- [ ] `lacerte_session_status` returns a coherent payload in both modes.
- [ ] `lacerte_set_context` with a bad datapath surfaces a structured error (not a raw exception).
- [ ] `lacerte_can_use_new_apis` returns the right boolean for TY18, TY20, TY21, TY24.

## Read path

- [ ] `lacerte_client_list` returns rows for the seeded simulation dataset.
- [ ] `lacerte_table_read` works against tables 1, 2, 3 (covers TY21+ branching code).
- [ ] `lacerte_detail_read` returns the seeded series/code/amount rows.

## Write path

- [ ] `lacerte_field_write` against a ReadOnly field returns `isError: true` with the access-denied code (no SDK call attempted).
- [ ] `lacerte_field_write` against a ReadWrite field round-trips through the simulation store.
- [ ] TY21+ context routes writes to `UpdateTaxReturn` (verified via debug log).

## Create path

- [ ] `lacerte_client_create` rejects ClientID > 8 chars before any SDK call.
- [ ] `lacerte_client_create` rejects TaxYear < 2018.
- [ ] Happy path returns the newly created client number.

## Error mapping

- [ ] Every TAPIStatus value referenced by a code path has an entry in `src/LacertMCP.Server/Errors/StatusCodes.cs`.
- [ ] No tool returns a raw integer status; all wrapped in `{ success: false, error, statusCode }`.

## Handoff readiness

- [ ] `Todo.md` updated truthfully — only fully working items checked off.
- [ ] `HANDOFF.md` updated with Last Session Summary, Verify Before Continuing, Next Task, Context Notes.
- [ ] Partial work documented in Context Notes with file paths and line numbers.

---

## Manual Live-Mode Verification

Phase 9 (#62-#68) ships the COM bridge as scaffolding only — every call compiles + tests in sim mode, but the actual wire round-trip is only verifiable on a Windows + Lacerte box. Before any live release, an operator MUST run each item below end-to-end against:

- **Box:** Windows 10/11 x64 with Lacerte TY24 + LacerteSDK installed and `LacerteDSII` DSN registered.
- **Test client:** `JOHNS` (or any seeded client) in TY24 Individual module.
- **Test datapath:** `C:\Lacerte\24data` (or wherever Lacerte's installer placed the per-year `?data` directory).
- **AppID:** minted via `lacerte-mcp register` and persisted in Credential Manager.

Mark each box `[x]` only after the operator personally observed the tool succeed against real DBF files.

### Bridge wire round-trip (every method on `ILacerteBridge`)

- [ ] `LacerteAccessClient` ctor on Windows + SDK present → `IsConnected == true`. Verify via `lacerte-mcp doctor` (probe added in Phase 11).
- [ ] `BridgeInputValidation` fires PRE-wire on Writer + Reader paths. With `LACERTE_DEBUG_WIRE=1` enabled, invoke each of the four wired bridge paths with a deliberately bad input — (a) `Writer.WriteToDBFDatabase` with `dataPath` containing `\x00`, (b) `Writer.UpdateTaxReturn` with `clientNumber` > 8 chars, (c) `Writer.WriteDetail` with a detail `Source` > 50 chars, (d) `Reader.ReadFromDBFData` with `dbf` failing the `^[A-Z0-9]{1,12}\.[A-Z0-9]{1,4}$` pattern. For each: confirm the tool surfaces the structured error AND that the tail of `logs/lacerte-YYYYMMDD.log` contains NO record for the rejected call (the validator throws before `WireLog.AppendCall` runs). Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `Bridge.Registration.Register(appName, appId, 2024)` against a fresh AppID surfaces Intuit consent + sign-in dialogs; operator clicks through; returns `AccessGranted (201)`. Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `Bridge.Registration.Register` against a previously-approved AppID within 24h cache window returns `AccessGranted (201)` SILENTLY (no dialogs). Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `Bridge.CanUseNewApisProbe.Probe(appId, 2024, 'I')` returns `true`. Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `Bridge.CanUseNewApisProbe.Probe(appId, 2020, 'I')` returns `false` (pre-TY21 branch). Exercised end-to-end on `JOHNS` client / TY20 Individual / `C:\Lacerte\20data` datapath.
- [ ] `Bridge.Writer.WriteToDBFDatabase(appId, dataPath, "DATA1I20.DBF", rowNum, "C1_5", "test")` against TY20 client returns `Success (1)` and the value persists. Exercised end-to-end on `JOHNS` client / TY20 Individual / `C:\Lacerte\20data` datapath.
- [ ] `Bridge.Writer.UpdateTaxReturn(appId, dataPath, "DATA1I24.DBF", "JOHNS", "C1_5", "test", null, null)` returns `Success (1)` and the value persists. Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `Bridge.Writer.WriteDetail(appId, dataPath, "JOHNS", detailRow)` appends and persists. Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `Bridge.Reader.ReadFromDBFData(appId, dataPath, "DATA1I24.DBF")` returns non-empty XML. Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `LacerteAccessClient.CreateClient(appId, dataPath, 2024, 'I', "TST01", "Individual", "Test", "User", "test@example.com")` returns `Success (1)` + a new `ClientNumber`. Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.

### Read tools (Phase 5)

- [ ] `lacerte_session_status` returns coherent payload in both modes. Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `lacerte_client_list` returns the seeded Lacerte client roster. Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `lacerte_client_read("JOHNS")` returns the C1_* fields. Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `lacerte_table_read(table=1)` returns all DATA1 rows. Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `lacerte_table_read(table=2, clientNumber="JOHNS")` routes through the TY21+ `[JOHNS-SubClientInfo]` query form. Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `lacerte_table_read(table=3, clientNumber="JOHNS", stateAbbrev="CA")` routes through TY21+ `[JOHNS-StateClientInfo]`. Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `lacerte_subclient_read("JOHNS")` returns DATA2 rows. Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `lacerte_state_read("JOHNS")` returns DATA3 rows. Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `lacerte_status_read("JOHNS")` returns DATA5 F4 status. Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `lacerte_forms_read("JOHNS")` returns DATA7 forms. Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `lacerte_detail_read("JOHNS")` returns the per-client detail-file rows. Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `lacerte_ef_status` returns rows from `EFilings JOIN EFStatuses` (TY19+). Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.

### Write tools (Phase 6)

- [ ] `lacerte_field_write` on a writable field (e.g. C1_5 address line) persists and a subsequent `lacerte_client_read` returns the new value. Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `lacerte_field_write` against a ReadOnly field returns `9001 FieldIsReadOnly` WITHOUT touching the wire. Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `lacerte_field_write` with `dryRun: true` returns Success without persisting (verified by re-reading the unchanged value). Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `lacerte_update_return` against a TY24 client routes through `IDBFWriter.UpdateTaxReturn` (verified via `LACERTE_DEBUG_WIRE=1` log). Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `lacerte_detail_write` with a valid Series/Code/Amount (server started with `LACERTE_LIVE_DETAIL_WRITES=1`) appends a new detail row — see "FP-2 live items" below. Exercised end-to-end on a TEST client / TY24 Individual / `C:\Lacerte\24data` datapath.

### Create tools (Phase 7)

- [ ] `lacerte_client_create({clientID:"TST01", taxType:"Individual", firstName:"Test", lastName:"User", emailID:"test@example.com"})` returns a new ClientNumber and a subsequent `lacerte_client_list` includes it. Exercised end-to-end on the `C:\Lacerte\24data` datapath / TY24 Individual.
- [ ] `lacerte_client_create` rejects ClientID > 8 chars BEFORE any wire call. Exercised end-to-end.
- [ ] `lacerte_client_create` rejects TaxYear < 2018 BEFORE any wire call. Exercised end-to-end.

### Auth lifecycle (Phase 9 + R6-05 CLI ceremony wiring)

- [ ] `lacerte-mcp register` ceremony on a fresh box: GUID minted, persisted in Credential Manager, Intuit consent + sign-in dialogs pop on the interactive desktop, operator clicks through, command prints `AccessGranted (201) — consent ceremony complete.` and exits **0**. Exercised end-to-end on a fresh Windows + Lacerte install.
- [ ] `lacerte-mcp register` with the operator declining the consent dialog: command prints `FAIL: consent ceremony returned ConsentDenied (200)` with the catalog remediation on stderr and exits **1** (no exit 3 — that code is retired for register/login). Exercised end-to-end on the Windows + Lacerte box.
- [ ] `lacerte-mcp register` on Windows WITHOUT the Lacerte SDK MSI installed: command prints the `PARTIAL:` block on stderr (AppID persisted; pointer at `lacerte-mcp doctor` + the 64-bit MSI) and exits **2**. Exercised end-to-end on a Windows box with no SDK.
- [ ] `lacerte-mcp login` within a valid consent window: refreshes the 24h ticket silently (no dialogs), prints `AccessGranted (201)`, exits **0**; MCP tools reach the live SDK afterwards. Exercised end-to-end on the Windows + Lacerte box.
- [ ] `lacerte-mcp login` with no persisted AppID: prints `No AppID found. Run lacerte-mcp register first.` and exits **1**. (Sim-verifiable off-Windows; the full exit-code matrix is also pinned by `Cli/RegisterLoginCeremonyExitCodeTests.cs` via the injectable ceremony seam.)
- [ ] MCP server startup within the 24h cache window: `Register()` returns silently (no dialogs). Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] After 24h elapse OR explicit logout: every tool call that touches `RequireContext` short-circuits to synthetic `9007 LoginExpired` with the `lacerte-mcp register` / `lacerte-mcp login` remediation message; calls that bypass `RequireContext` (e.g. `lacerte_session_status`) still succeed and report `registered: false`. Exercised end-to-end.

### Round-6 tools (bulk create / bulk detail / client query)

Sim-mode behavior for all three tools is pinned by the test suite (`Tools/ClientCreateBulkToolsTests.cs` / `Tools/DetailWriteBulkToolsTests.cs` / `Tools/ClientQueryToolsTests.cs` — caps, positional per-row idempotency keys, continueOnError/skipped accounting, dry-run rollback, cancellation). The items below are the live-wire halves an operator must observe on the Windows + Lacerte box:

- [ ] `lacerte_client_create_bulk` with 3 entries + `idempotencyKey` prefix: 3 real clients created (verify via `lacerte_client_list`); resubmitting the identical batch with the same prefix replays from cache with the ORIGINAL clientNumbers and creates no duplicates. Exercised end-to-end on the `C:\Lacerte\24data` datapath / TY24 Individual.
- [ ] `lacerte_client_create_bulk` exceeding `LACERTE_BULK_CREATE_MAX` (default 100): throws `9020 BulkBatchTooLarge` BEFORE any row runs (no partial creates on disk). Exercised end-to-end.
- [ ] `lacerte_detail_write_bulk` with 3 W-2 rows + `idempotencyKey` prefix: rows append and persist (verify via `lacerte_detail_read`); resubmitting the identical batch does NOT double the rows. Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] `lacerte_detail_write_bulk` with an entry carrying `replaceIndex` in live mode: that row fails `9019 LiveReplaceIndexUnsupported`; with `continueOnError:false` the remainder is marked skipped. Exercised end-to-end.
- [ ] `lacerte_client_query(fieldName: "C1_3", op: "empty")` against the real roster returns exactly the clients with no email (spot-check 3 against `lacerte_client_read`), and `total` matches the matched count, not the table size. Exercised end-to-end on the `C:\Lacerte\24data` datapath / TY24 Individual.

### Sanity / observability

- [ ] `lacerte-mcp doctor` returns exit 0 — every probe green (canonical list in `DoctorCommand.cs` XML doc; includes Windows version, x64, App.config shim, .NET 4.8, ODBC DSN, SDK install, COM ProgID, Operating mode, LACERTE_DATA_PATH + directory, LACERTE_DATA_ROOT + directory, FieldAccessMap shards, AppID). Exercised end-to-end.
- [ ] `LACERTE_DEBUG_WIRE=1` writes a `logs/lacerte-YYYYMMDD.log` with COM call args + SQL strings (Phase 11 #75). Exercised end-to-end on `JOHNS` client / TY24 Individual / `C:\Lacerte\24data` datapath.
- [ ] No tool ever surfaces a raw `TAPIStatus` integer — every error response is the structured `{success:false, statusCode, statusName, severity, userMessage, remediation, context}` shape (Boundary Invariant #9). Exercised end-to-end.

### Round-7 live items
- [ ] A live `lacerte_field_write` while the return is open in Lacerte returns `success:false` + `statusCode 2 DBFNotAccessable` (not `success:true`).
- [ ] `lacerte-mcp register` succeeds from the CLI exe (its own `lacerte-mcp.exe.config` carries the legacy-runtime shim); `doctor` App.config probe is green for both exe configs.
- [ ] `lacerte_state_read` on a TY24 client returns rows and the state is in `C3_G1` (Todo R7-L1 — resolved from source; this is the live sanity check).
- [ ] Live `lacerte_detail_write` with `LACERTE_LIVE_DETAIL_WRITES` unset returns 9202 SimulationOnly whose reason says the path is built but off until verified, and how to enable it (FP-2; the SDK writes detail files via ODBC only — Todo R7-L2/R7-SRC8).
- [ ] `lacerte_client_create` live returns Success with `clientNumber: null` + `clientNumberHint` (the SDK returns no number — Todo R7-L3), and `lacerte_client_find` then resolves it by ClientID.
- [ ] `lacerte-mcp register` returns exit 0 on Grant (raw TPSDKStatus 1 → 201 AccessGranted — Todo R7-SRC2) and activates `LacerteSDK.Access.LacerteAccess` → `CreateTPRegister()` (R7-SRC1).
- [ ] `lacerte-mcp default-year` prints the newest Lacerte year installed on the PC (2025 on a PC with `24tax`, `25tax` and a data-only `26TAX`), `doctor` shows the same year in "Sign-in tax year", and after `install-http.ps1` the Startup launcher has an `env("LACERTE_DEFAULT_TAX_YEAR")` line with that year.
- [ ] `lacerte-mcp register` with no `--tax-year` prints that year and is granted access; the always-on server then signs in for the same year (control page shows Connected). `lacerte-mcp register --tax-year <a year that isn't installed>` fails with a message that names that year.
- [ ] `lacerte-mcp sdk-inspect --factories` exits 0, and every method and property the bridge calls (`Register`, `ReadFromDBFData`, `WriteToDBFDatabase`, `UpdateTaxReturn`, `CanUseNewApis`, `CreateClient`, `SetDataPath`, `TaxType`, `ClientID`, `EmailID`, `FirstName`, `LastName`) appears in its output with the argument count the bridge passes.
- [ ] On an `install-http.ps1` install, `lacerte-mcp doctor` shows "Always-on server" green after sign-in to Windows (the Startup launcher started the server).
- [ ] On an `install-http.ps1` install (URL reservation `http://+:8767/` for the signed-in user), the server answers `http://localhost:8767/healthz` and the control page opens from another tailnet device at `http://<Tailscale IP>:8767/`; from a device on the same LAN but not on the tailnet, `http://<LAN IP>:8767/` does not answer (firewall) or answers 403.
- [ ] `lacerte-mcp update` from v0.2.8 to the current release completes without rolling back (`update.log`: `updated`).
- [ ] With port 8767 held by another program, the installed server stays running (no crash entries in the Windows event log), `%APPDATA%\lacerte-mcp\startup-error.txt` names the Windows error code and the addresses tried, doctor's "Always-on server" row is red with that text, and the server starts answering within a minute of the port being freed.

### Round-8 live items
- [ ] TY24 `lacerte_subclient_read` / `lacerte_state_subclient_read` rows carry `subClientId` (mapped from `C2_1` / `C4_1`), and a live write to a client with 2+ dependents reports `verified: true` (not "can't identify the row"). DATA4's `C4_1` is from the SDK PDF; confirm DATA2 uses `C2_1` too.
- [ ] A live field write's read-back really is fresh: change a field in Lacerte's UI, write it back over MCP, confirm `verified` reflects the value on disk (driver-manager pooling could hand the "fresh" read a pooled connection — if so, add `Pooling=false` for the verification connection).
- [ ] Writing a checkbox field with JSON `true` / `false` returns `verified: true` and note the stored form (X / Y / 1).
- [ ] `lacerte_client_query` on table 2 for a TY24 datapath returns rows across clients (the per-client tables are walked through the roster); check how long it takes on the real firm size.
- [ ] A TY24 client with no dependents: `lacerte_subclient_read` returns an empty list, not a DBNotSupported error (if the per-client table doesn't exist, map 42S02 to empty for single-client reads too).
- [ ] The server starts and answers `/healthz` immediately even when the 24h Intuit ticket is cold (sign-in now runs in the background); note whether the SDK shows its sign-in window at startup.
- [ ] Performance on the real firm: `lacerte_client_list` now reads and sorts the whole DATA1 roster per call (sim parity); time it on the real data root (especially over a file share). If slow, try a driver-side `order by C1_0` with `top N`.
- [ ] Installer re-run on an install made by the v0.2.x installer (no install.json): the data root, port and mode carry over from the old LacertMCP.vbs.

### FP-2 live items (detail-row writes over ODBC)
Live detail writes stay OFF (9202) until every item below passes. Use a TEST client created for this (never a real taxpayer), with the return closed in Lacerte unless an item says otherwise.
- [ ] Turn it on: add `LACERTE_LIVE_DETAIL_WRITES=1` to the server's environment and restart; the startup banner shows `liveDetailWrites=on`. With the variable unset the banner shows `off` and `lacerte_detail_write` returns 9202 with the "built but off" reason.
- [ ] Dry run first: `lacerte_detail_write(clientNumber, series:"11", code:"1", amount:1234.56, description:"FP2 TEST W-2", source:"Source", tsj:"T", dryRun:true)` returns Success, `verified: null`, `snapshot: null`; no file appears in `%APPDATA%\lacerte-mcp\detail-snapshots` and `lacerte_detail_read` is unchanged.
- [ ] Write one W-2-type row (same call, `dryRun:false`, with an `idempotencyKey`): Success, `verified: true`, and `snapshot` names a new `<yyyyMMdd-HHmmss>-I24-<client>.json` holding the client's rows from BEFORE the write. A second write to the same client returns the same `snapshot` path (no second file).
- [ ] Open the client in Lacerte's UI and confirm the row is on the W-2 screen with the right amount, Taxpayer/Spouse assignment and description, and that Lacerte recalculates without errors. Note what Lacerte shows for Prefix/Suffix (the INSERT omits them when blank — confirm the driver's default is what Lacerte expects for a first W-2, or require explicit values; the SDK says standard fields' Suffix starts at 1000).
- [ ] Confirm `lacerte_detail_read` shows the new row and the read-back compared the driver's real column shapes (Series/Code numeric, TSJ stored as `Taxpayer`, Source as `Source`); if `verified` came back 9022 on a row that is correct in Lacerte, record the stored shape and fix `DetailRowWriter.RowMatches`.
- [ ] Re-sending the identical call with the same `idempotencyKey` replays (no second row in Lacerte).
- [ ] Description length: write rows whose descriptions are 20, 30, 40 and 60 characters to a couple of Series (W-2, interest, dependents). A description longer than the field allows must come back as 9022 (read-back mismatch from truncation), not `verified: true`; record each field's limit for the field dictionary (FP-3).
- [ ] Worker on its own: in PowerShell, `'{}' | & "<install>\server\LacertMCP.Server.exe" --detail-write-worker; $LASTEXITCODE` prints exactly one JSON line with `"ok":false` and exit code 2, and starts no server (no port, no sign-in window).
- [ ] Worker failure path: during a live write make the driver fail (e.g. the data share disconnected after the backup, or a datapath the driver can't open) and confirm the tool returns a clean error (9201 or a mapped ODBC code) with `rowWritten` set, and that the server keeps answering other tools afterwards (`lacerte_session_status`, `lacerte_client_list`) without a restart or a new Intuit sign-in. If the 64-bit driver ever crashes on INSERT, the error must say the driver "failed or crashed" and the server must stay up.
- [ ] With the client open in Lacerte's UI, a write returns a clean error (locked file) and no partial row appears after closing it.
- [ ] Worker visibility: no console window flashes on the desktop during a write; Task Manager shows a short-lived second `LacertMCP.Server.exe` per write and none left behind.
- [ ] Restore drill: from a `snapshot` file, re-enter (or delete) rows in Lacerte so the client matches the backup; note anything the file lacks for a scripted restore (the restore command is a follow-up).

### FP-2 restore live items (`lacerte-mcp detail-restore`)
Removing detail rows over the Lacerte ODBC driver (DELETE) is UNVERIFIED. Run every item on a TEST client (never a real taxpayer), with the return closed in Lacerte and no agent writing to that client, before using `apply` on a real return.
- [ ] Journal: after a few live `lacerte_detail_write` calls to the TEST client, `<backup>.journal.jsonl` sits next to the backup `.json`, has one line per row written (outcome `verified`), and the backup's `journal` field names it. `lacerte-mcp detail-restore list` shows the client, module, year, data path, time and the journaled row count.
- [ ] Plan: enter one extra row by hand in Lacerte and edit the amount of one MCP-written row; `detail-restore plan --journal <file>` lists the untouched MCP rows as "still present", the edited one as "already gone" with a "looks edited" warning, and never mentions the hand-entered row. Nothing changes in Lacerte.
- [ ] `apply` without `--confirm` prints the plan and changes nothing.
- [ ] DELETE semantics, one row: `apply --journal <file> --confirm` with one MCP-written row present; it reports "removed and verified", the row is gone in Lacerte's UI, every other row (including the hand-entered one) is still there, and Lacerte recalculates without errors. Record the DELETE's rows-affected and whether the driver matched the row at all (if it reports "removed nothing", the driver compares differently from the read path - e.g. TSJ/Source stored differently or case-sensitive - record what it stores).
- [ ] DELETE semantics, identical copies: enter the same row by hand so the client has 2 identical copies plus 1 MCP-written copy; `apply` removes exactly one (DELETE + 2 re-inserts), the client ends with 2 copies, and Lacerte shows both. Note whether the re-inserted copies differ from hand-entered ones in Prefix/ImportSrc (the command warns if they do).
- [ ] Over-matching guard: hand-enter a row with the same Series/Code/Suffix/amount whose Description starts with the MCP row's Description (e.g. "ACME" vs "ACME CORP"); `plan` marks the MCP row NOT REMOVABLE and `apply` skips it untouched. Then check on the driver whether `DELETE ... WHERE Description = 'ACME'` would have removed "ACME CORP" too (xBase prefix comparison) - if not, the guard is merely conservative.
- [ ] Second `apply` on the same journal is a no-op (no worker started, "Removed 0").
- [ ] Failure handling: with the client open in Lacerte's UI (or the data share disconnected), `apply` stops at the first row with a clean message saying nothing was changed (or exactly what to re-enter), and `<journal>.restored.jsonl` records it; after closing the client, `apply` finishes.
- [ ] Worker on its own: `'{"connectionString":"x","sql":"DELETE FROM [X-Detail]","op":"deleteDetailRow"}' | & "<install>\server\LacertMCP.Server.exe" --detail-write-worker; $LASTEXITCODE` prints one `"ok":false` line and exit code 2. The CLI runs the worker from its own folder (`<install>\cli\LacertMCP.Server.exe`, copied with the CLI) - confirm it is there and no console window flashes during `apply`.

### Proposal + approval PIN live items
Run on a TEST client after the FP-2 live items pass.
- [ ] `lacerte-mcp approval-pin set` in a console on the Lacerte PC works; `"1234567" | lacerte-mcp approval-pin set` (piped) is refused; `approval-pin status` shows the change time.
- [ ] Target identity per module: create a proposal for a test client in each module you use (I and at least one of C / S / P / F). `lacerte_proposal_get` shows `targetReturn.clientName` equal to the name in Lacerte (Individual: first + last from C1_1 + C1_2; entity modules: C1_1). If an entity module shows a blank or wrong name, record which DATA1 column holds the name.
- [ ] Approve on the control page with a wrong PIN (refused, attempts left shown, activity log "security" entry without the PIN), then the right PIN; the approval record says "approval PIN verified" and names the client.
- [ ] Commit writes the approved lines and reads them back. Then rename the TEST client in Lacerte, create + approve another proposal from before the rename (or edit the name after approval) and commit: refused with both names shown, nothing written.

### Round-3 live items (first real-data run, TY2025; none verified on the Lacerte PC yet)

- [ ] After `lacerte-mcp update` and a restart of Windows, `lacerte-mcp doctor` shows no red row. "Lacerte data access" is green and names the component it loaded.
- [ ] With a live Intuit sign-in, `/healthz` answers 200 after logon with no manual step.
- [ ] With no live Intuit sign-in, within about 60 seconds `/healthz` (503), the control page and `activity.jsonl` all say "No live Intuit sign-in: run `lacerte-mcp login`"; the server opens the sign-in on the desktop by itself; after the Intuit window is finished the server is signed in without pressing Reconnect.
- [ ] `lacerte-mcp setup` on a signed-out PC ends with `Ready` and exit 0.
- [ ] Doctor against a server that answers 503 says "running, not ready: <check>", not "not answering".
- [ ] The wire log (with `LACERTE_DEBUG_WIRE=1`) is written under `%LOCALAPPDATA%\LacertMCP\logs`, not `C:\WINDOWS\system32\logs`.
- [ ] `lacerte_client_find("<last name>")` finds Individual clients; `firstName` / `lastName` / `email` are filled from `C1_2` / `C1_4` / `C1_57`.
- [ ] `lacerte_subclient_read` returns a client's dependents (TY2025, from `<ClientNumber>-Detail-SubClientInfo`).
- [ ] State reads for a client return its rows; for a client with no state table the answer is an error that lists `tablesTried` (`TableNotFound (9205)` since v0.2.14, `DBNotSupported` before), never 0 rows.
- [ ] The same three reads on TY2024 (per-client or shared tables: record which).
- ~~`lacerte_client_create` with client ID `ZZTEST2`~~: done on the office PC. All three ODBC checks passed and Lacerte 2025 did not show the client, so the checks cannot confirm a create. Replaced by the round-4 items below (SDK creates off, `lacerte_client_check`, test client `ZZTEST3` made by hand).
- [ ] `lacerte_field_access_map` with an argument left out names the missing argument.
- [ ] A field write to table 2, 3 or 4 (dry run first): record the status. What table name the SDK's `UpdateTaxReturn` expects for TY2025 is not known; the bridge still sends `DATA{n}{module}{YY}.DBF`.

### Round-25 and 26 live items (v0.2.33; run on the Lacerte PC)

Run order: `docs/plans/lacerte-pc-resume-prompt.md` (round 26).

- [ ] Right after the update, `lacerte_field_dictionary` with `limit: 0` gives every module's full count and no `loadError`, with no reload or restart in between.
- [ ] After the update to v0.2.33 and one server start, `lacerte-mcp dictionary status` shows the nine modules with the counts from before, each "encrypted for this Windows account"; `Select-String` for a known label in the nine files finds nothing.
- [ ] `lacerte_field_dictionary` (module I, `search: "W-2 wages"`) still finds `1040.w2.wages`; a dry-run detail write to a mapped code is still accepted.
- [ ] A little over an hour after the update, with the server left running, `dictionary status` has no "Plain copy" line. Copies made by hand elsewhere (backup folders, `phaseB-work`) are not found by it: list them.
- [ ] OPERATOR: `dictionary export --out <file>` asks for the password twice and writes the file; `doctor`'s "Field dictionary" row is green afterwards.
- [ ] `map-diff record` of one new row keeps the file encrypted and raises the count by one.
- [ ] Optional: `dictionary location --set <folder>` moves the files, the server comes back up and finds the same entries; the next update adds to that folder.
- [ ] `install-http.ps1` re-run with a folder set: install.json keeps `dictionaryDir`.

### Round-24 live items (v0.2.32; run on the Lacerte PC)

- [ ] The update that brings the shipped dictionaries leaves every module's entry count (`lacerte_field_dictionary`, `limit: 0`) the same or higher. The merge is the one of the CLI installed before it: v0.2.31 or older takes the shipped copy of an id recorded again since the files were copied.
- [ ] The first update run by v0.2.32 or later prints "Field dictionary: N entries on this PC before, M now." with M not below N.

### Round-23 live items (v0.2.31; run on the Lacerte PC)

- [ ] After the update, the server comes back up (`lacerte-mcp doctor`, "Always-on server" row) and one live client read works: the first live run with `System.Text.Json` 10.0.16.

### Round-22 live items (v0.2.30; run on the Lacerte PC)

Run order: `docs/plans/lacerte-pc-resume-prompt.md` (round 26).

- [ ] The update from v0.2.28 keeps every module's entry count (nine files, 58,665 entries in all) and leaves no `*.this-pc-conflicts.json.txt`.
- [ ] `map-diff record-batch` records a real pair's rows in one call; the module's count goes up by exactly "added", and the same file run again says 0 added.
- [ ] Time for one batch with the PC's own snapshots and dictionary (here: 500 rows into 13,000 entries, 0.6 s).

### Round-21 live items (v0.2.30; run on the Lacerte PC)

- [ ] The 38 refused fields record from the same pairs (list in `docs/plans/phase-b-b2-findings.md`, round 21): none is refused as "Lacerte's copy".
- [ ] A client-information field typed in one of those modules still shows its Series 1 / 2 copy row under the cell ("Lacerte's copy as a detail row") in `compare`; record the Series and Code of any copy that shows as a change of its own.
- [ ] `record ... --expect -- ...` reaches the snapshots (no "was not matched" for the options after it).

### Round-19 live items (v0.2.29; run on the Lacerte PC, between recording chains)

Run order: `docs/plans/lacerte-pc-resume-prompt.md` (round 19).

- [ ] `update` from v0.2.28 runs with the PC's 6,600+ entries: the merge keeps them all ("kept"), and no `.this-pc-conflicts.json.txt` appears.
- [ ] The next chain's rows record in well under the old ~12 s each (the parse was linear-time fixed); record the time per row.
- [ ] `map-diff snapshot` with ZZTEST3 open in Lacerte refuses and names `ZZTEST3.IL5`; with it closed, it runs. `--out s99` writes `s99.json`.
- [ ] The six Schedule A rate rows record with `--data-type decimal` (and a note that they are fractions); `lacerte_field_dictionary` shows `dataType: decimal`.
- [ ] 5200:504:0 records with `--expect-file` holding the two-line heading.
- [ ] `lacerte_field_dictionary` (module I, no search) returns 100 entries with `hasMore`, `nextOffset` and `byForm`; `search: "W-2 state"` finds the W-2 state lines.

### Phase B run 1 live items (v0.2.28; run on the Lacerte PC)

Run order: `docs/plans/lacerte-pc-resume-prompt.md` (round 18) and `docs/plans/lacerte-pc-phase-b-brief.md`.

- [ ] `line-usage --limit 20` on last season's Individual folder: counts print, no client number / name / amount appears, `ZZTEST` clients left out; record the time per client.
- [ ] `line-usage` on all clients (or the agreed limit) with `--out`: the W-2 lines (11:3, 11:5, 11:7) show as mapped, and the coverage lines print.
- [ ] Stage B2: a screen typed with distinct values in one snapshot pair records one entry per field with `--code`; `lacerte_field_dictionary` lists them.
- [ ] Stage B5: where Print to PDF writes (or that it doesn't), and what Export gives.

### Round-17 live items (v0.2.27; run on the Lacerte PC)

Run order and expected answers: `docs/plans/lacerte-pc-resume-prompt.md` (round 17).

- [ ] (Run 22: no sign-in was needed, so not triggered; check the next time the driver asks for one) A server read that makes the driver open a Sign In window answers `9208 DataSignInRequired` within seconds (not `9207` after 15 s), names the window, and `broughtToFront` matches what is on screen.
- [ ] After the operator finishes the window, the same read answers.
- [ ] With no Sign In window, a hold is still `9207`. (Run 22: reads answered in about 7 s with Lacerte open; no hold to see.)
- [x] (Run 22) `lacerte_detail_write` with `series` / `code` / `prefix` / `suffix` as JSON numbers binds (with writes off: `9202`, not "An error occurred invoking …").
- [x] (Run 22, with `amount: "abc"` instead: `wrongTypes [{amount, "number or null", string}]`, "Nothing was run or written") `dryRun: "true"` (text) → `9017`, `context.wrongTypes` names `dryRun` (boolean, got string); nothing run.
- [ ] `lacerte_detail_read` with `series: "11"` (text) answers.

### Round-16 live items (v0.2.26; run on the Lacerte PC)

Run order and expected answers: `docs/plans/lacerte-pc-resume-prompt.md` (round 16), which then runs brief Stage 6.5 (the round-15 items below).

- [x] (Run 21: the server kept its sign-in through `update` and both installer restarts) After `update`, no "within 0 seconds" anywhere; the server signs in (or its "Lacerte sign-in" row's fix names an open AccountServer window).
- [ ] The "CLI sign-in (lacerte-mcp)" row never says "Signed in by `lacerte-mcp login`"; an old record shows "Not confirmed"; after the server's own login (auto or Reconnect) the row doesn't change.
- [x] (Run 21: "the read answered in 16.4 s, after the sign-in window was finished") `lacerte-mcp login` with the driver wanting a sign-in: the "Sign In" window comes to the front (record whether it did, or only flashed on the taskbar), stays open, and once finished the read answers: "lacerte-mcp commands can read Lacerte", exit 0.
- [ ] `login` with a Sign In window already open: it is named, brought to the front and waited on before the read.
- [ ] `login` with the window left unfinished: exit 4 after `--wait`, the window it caused is closed.
- [ ] After `login` exits 0: `doctor`'s CLI row green, and `map-diff snapshot` runs without exit 4.
- [ ] `setup` with reads not working: no "Ready", exit 4; with reads working: "Ready: … and lacerte-mcp commands can read Lacerte."

### Round-15 live items (v0.2.25; run on the Lacerte PC)

Run order and expected answers: `docs/plans/lacerte-pc-resume-prompt.md` (round 15), which runs brief Stage 6.5.

- [x] (Run 21, Stage 6.5 pass) `lacerte_detail_read(series: 11)` shows `Entry` per row: W-2 #1 codes 3 / 5 / 7 `typed`, codes 6 / 8 `calculated`.
- [x] (Run 21, Stage 6.5 pass) With live detail writes off, a dry run to a calculated place returns `9202 SimulationOnly` (the writes-off refusal comes first).
- [x] (Run 21, Stage 6.5 pass) A new hand-entered W-2 with only box 1: codes 5 and 7 `isCalculated`; dry run to code 5 → `9029` (its reason says typing over it can't be undone from Lacerte's screen).
- [x] (Run 21, Stage 6.5 pass) Deleting a *calculated* amount on screen (code 7 on that W-2): what ImportSrc it gets (expected `isDeleted,,,`, amount 0); dry run to it → `9030 FieldDeletedInLacerte`.
- [x] (Run 21, Stage 6.5 pass) Dry run to a typed place (code 3 on the new W-2, code 5 on W-2 #1) → success with `alreadyAtPlace` and `warning`.
- [x] (Run 21, Stage 6.5 pass) Dry runs to codes 3 / 5 / 7 on a Prefix that doesn't exist → success, `alreadyAtPlace` null, "no row is at that place" in `verificationNote`.
- [x] (Run 21, Stage 6.5 pass) Deleting the throwaway W-2 with the screen's Delete button leaves no rows (start/end compare: no changes).

### Round-14 live items (v0.2.24)

- [ ] ~~`lacerte_detail_write` dry run of code 5 on the hand-entered W-2 (#1)~~: W-2 #1's codes 5 and 7 are typed now (Runs 18b / 19), so this moved to the round-15 items on a new hand-entered W-2.
- [x] `map-diff compare` names the changed column: Run 19 printed `changed: ImportSrc (blank) -> "isDeleted,,,"; Amount 123457 -> 0`.
- [x] The shipped `1040.w2.ss_wages` / `1040.w2.medicare_wages` entries load on the PC after `update`: v0.2.24's update reported "4 of this PC's dictionary entries are now shipped by the release" (Run 19).

### Round-13 live items (v0.2.23; run on the Lacerte PC)

Run order and expected answers: `docs/plans/lacerte-pc-resume-prompt.md` (round 13).

- [ ] `doctor`'s "CLI sign-in (lacerte-mcp)" row matches what the CLI then does (signed in → reads work; not signed in → exit 4).
- [ ] With no CLI sign-in, `detail-restore plan` stops within seconds (exit 4), the "Sign In" window it caused is closed, and the count of `AccountServer` windows does not grow.
- [ ] With a "Sign In" window already open, a CLI read refuses at once ("already open … read nothing", exit 4).
- [ ] The control page's "CLI sign-in (lacerte-mcp)" row shows `lacerte-mcp login` and the last read.
- [ ] `field-access list --module I --table 1` shows `C1_2` writable; `update --schedule off` with no task says "nothing … to remove", exit 0.
- [ ] `lock-check` in four states (client list, client open, just saved, closed again): results recorded; a "not signed in" result is never reported as Lacerte holding the file.
- [x] W-2 codes 5 and 7 recorded (`1040.w2.ss_wages`, `1040.w2.medicare_wages`). Lacerte marks them `isCalculated` when it derives them: round 14.
- [ ] A re-run of the installer without `-DataRoot` keeps the saved data root and asks nothing.

### Round-12 live items (v0.2.22; run on the Lacerte PC, Run 17b)

Run order and expected answers: `docs/plans/lacerte-pc-resume-prompt.md` (round 12).

- [x] (Run 17b: COUNT "1 matching, 1 expected", 1 row in 1.3 s, verified; 93 -> 92 rows) `detail-restore apply` on `ZZTEST3`'s journal prints the COUNT with `(CityAbbr = '' OR CityAbbr IS NULL)` and `Amount >= 2345.665 AND Amount <= 2345.675`, the driver counts 1, the DELETE removes 1, "removed and verified"; Lacerte shows only the hand-entered W-2, wages 123,457.
- [ ] A CLI read with no live sign-in stops at once with "STOPPED: not signed in" (exit 4) and no window is left open; it never waits. (Run 17b: no — the window was `AccountServer`'s; exit 5 after 153 s, a fourth window left open. Round 13.)
- [ ] The activity log shows "Lacerte closed on this PC" when Lacerte is exited; whether the server's sign-in drops then is recorded.
- [ ] The v0.2.21 run's activity entries around 12:48 are recorded (server restart or not; which sign-in entries).
- [x] Brief step 11 with the installed version's installer by full path; `liveDetailWrites=off`. (Run 17b; `-DataRoot` was added to skip the data-root question: round 13.)

### Round-11 live items (v0.2.21; run on the Lacerte PC 2026-12-11)

Run order and expected answers: `docs/plans/lacerte-pc-resume-prompt.md`.

- [ ] `detail-restore apply` in a console on code page 65001 reads its request (no "Unreadable request … 'ï'"). (The DELETE then ran but matched no row: round 12.)
- [ ] With Lacerte closed, `apply` on `ZZTEST3`'s journal: the DELETE runs ("rows affected: 1 in … s"), "removed and verified"; Lacerte shows only the hand-entered W-2, wages 123,457. Or, if it stops, the worker's last step is recorded and the by-hand fallback works (`plan` then shows the row gone).
- [ ] The wire log has a `DetailWorker.Delete` line with the masked statement and the time taken.
- [ ] `lacerte_detail_write` with `"trueRun": true` returns 9017 naming `trueRun` and suggesting `dryRun` (context read-only, so nothing could be written).
- [ ] `/healthz` "Writable fields" counts the detail code; `update --schedule off` with no task exits 0.

### Round-10 live items (v0.2.20; verified on the Lacerte PC 2026-12-11 except the undo)

Run order and expected answers: `docs/plans/lacerte-pc-resume-prompt.md`.

- [ ] `lacerte-mcp update` v0.2.19 → v0.2.20 keeps `1040.w2.wages` (no prefix) and `liveDetailWrites=on` in `server-run.json`.
- [x] Brief Stage 5.7 under ONE key (`phase-a-5.7-r10`): the dry run succeeds and writes nothing; the real call with the same key writes the second W-2 (Prefix 2) with `verified: true`.
- [ ] Steps 8–11: Lacerte shows two W-2s, the first unchanged (done: W-2 #2, wages 125,802.67); the same-key real call replays (done: no new row); detail-restore leaves only the hand-entered W-2 (failed: round 11); `liveDetailWrites=off` after the installer.
- [ ] (Other PCs) a dictionary whose recorded detail entry still has `"prefix": 1` accepts Prefix 2 without re-recording.

### Round-9 live items (v0.2.19; none verified on the Lacerte PC yet)

Run order and expected answers: `docs/plans/lacerte-pc-resume-prompt.md`.

- [ ] `lacerte-mcp update` to v0.2.19 prints "Now for every instance of the form: 1040.w2.wages (was Prefix 1)", and `lacerte_field_dictionary(I)` shows the entry without `prefix`.
- [ ] `server-run.json` `settings` and the "Lacerte MCP started" activity detail show `liveDetailWrites=on` after the update.
- [ ] `/healthz` "Writable fields" counts the detail code ("1 detail code(s) can be written (live detail writes are on)").
- [ ] A dry-run detail write to an unmapped code returns 9012 whose `userMessage`, `remediation` and `context.reason` all point to the field dictionary / `map-diff record`, not `field-access set`.
- [ ] Brief Stage 5.7: a second W-2 (Series 11 Code 3 **Prefix 2** Suffix 1000) to `ZZTEST3`: dry run, then real, `verified: true`; Lacerte shows two W-2s and the first is unchanged; replay; detail-restore leaves only the hand-entered W-2.
- [ ] `update --schedule off` with no task: exit 0, "There is no … scheduled task to remove".
- [ ] `record` again on the W-2 snapshots: "updated", `C1_G84` in "Left out".

### Round-8 live items (v0.2.18; none verified on the Lacerte PC yet)

Run order and expected answers: `docs/plans/lacerte-pc-resume-prompt.md`.

- [ ] `lacerte-mcp update` to v0.2.18 reports the first-name entry as now shipped by the release (no "Conflict" line); a "Note, data root" line appears while the data root is only the share.
- [ ] `field-access list --module I --table 1 --year 2025` shows `C1_2` `writable` with screen, label and width, and its writable list matches `lacerte_field_access_map(I, 1, 2025).writable`.
- [ ] `map-diff record` on the W-2 snapshots without `--code` refuses and names `--code 11:3, --code 11:5, --code 11:7`; its "Left out" list has Series 95 Codes 798 / 799 and Series 1 Codes 1000110082 / 1000110084.
- [ ] With `--code 11:3` (F1: "Screen 10; Code 3") it records `1040.w2.wages` → detail Series 11 Code 3 Prefix 1 Suffix 1000 and lists codes 5, 6, 7, 8, 800, 810, 850 as also changed.
- [ ] The first-name snapshots record without `--ignore` (`C1_42` left out as "a flag Lacerte sets by itself").
- [ ] Brief Stage 5 steps 5–11 (live detail write to `ZZTEST3` with the `1040.w2.wages` entry, replay, detail-restore).
- [ ] Lock retest: `lacerte_table_read` of `ZZTEST3` with Lacerte (a) at the client list, (b) on another client, (c) on `ZZTEST3`: time and result each; (c) write → `9028`.
- [ ] No "Session not found" after an hour idle; if one appears, its text names the reason.
- [ ] Where Lacerte writes Print to PDF and Export to File (from the client list), with `PDFFolder` from `w25tax.ini`.

### Round-7 live items (v0.2.17; none verified on the Lacerte PC yet)

Run order and expected answers: `docs/plans/lacerte-pc-resume-prompt.md`.

- [ ] `lacerte-mcp lock-check` with Lacerte closed, open at the client list, with `ZZTEST3` open, and right after a save: which state makes the one-row read hang. Lacerte shows as `W25TAX.EXE` (if not, record the process name from Task Manager's Details tab). Record whether `PTDATAI25.db` opens alongside Lacerte, its journal mode and change counter, and any `-journal` / `-wal` / `-shm` file.
- [ ] In a state where reads hang: `lacerte_client_list` returns `9207 DataHeldByLacerte` in about 15–20 s naming `W25TAX`; a second call fails at once; doctor's "Lacerte open on this PC" row is yellow "Lacerte is holding the data file". After Lacerte closes, reads work again within a minute.
- [ ] `map-diff record` on the kept v0.2.16 snapshots (first name on `ZZTEST3`): without `--ignore` it refuses and names `--ignore C1_42`; with `--ignore C1_42` it writes one entry for `C1_2` with screen "1 - Client Information", label "Taxpayer first name" and a width ("holds N characters"), listing the left-out changes (C1_22, C1_37, the copies, Series 95 Code 799).
- [ ] After `lacerte_reload_schema`, `lacerte_field_access_map(I, 1, 2025)` lists `C1_2` in `writable`.
- [ ] A dry-run write to `C1_2` one character over the width is `9027 ValueTooLong`.
- [ ] A real write to `C1_2` on `ZZTEST3` is `verified: true`, and the operator sees the value on "1 - Client Information".
- [ ] With `ZZTEST3` open in Lacerte, the write is `9028 ClientOpenInLacerte` (or `9207` if Lacerte is holding the file; record which).
- [ ] `lacerte-mcp data-root --from-lacerte` sets both roots (carried over from round 6); after it, the activity log's next start says "The server had been stopped by lacerte-mcp data-root (a new data root)".
- [ ] After a Windows restart, the activity log shows "Server stopping: Windows is shutting down or restarting" (or, at the next start, "The server had stopped without recording why" with when it was last seen); `%APPDATA%\lacerte-mcp\server-run.json` exists.

### Round-6 live items (v0.2.16; none verified on the Lacerte PC yet)

Run order and expected answers: `docs/plans/lacerte-pc-resume-prompt.md`.

- [ ] `lacerte-mcp data-root` shows, for 2025, Individual in the share's `25TAX\IDATA` (from the share's `OPT001.W5`, a user option file) and every other type in `C:\LACERTE\25TAX\*DATA` (from `OPMASTER.W5`); "not used" lines for the overridden folders; no path with a comma in it.
- [ ] `lacerte-mcp data-root --from-lacerte` explains the two places and sets both roots (`<share>;C:\LACERTE`) in install.json and the launcher, keeps `LACERTE_ALLOW_UNC=1`, restarts the server.
- [ ] `/healthz` returns 200; its "Lacerte data path" row is ok. `lacerte-mcp doctor` shows no red; its LACERTE_DATA_ROOT rows show the launcher's value (no "not set" warning).
- [ ] `lacerte_list_datapaths`: the share's `25TAX\IDATA` and `C:\LACERTE\25TAX\CDATA` have `lacerteUses: true`; the share's `CDATA` / `PDATA` and `C:\LACERTE\25TAX\IDATA` have `false`. `lacerte_set_context` refuses a `false` folder with 9013 and the reason.
- [ ] `lacerte_field_access_map(I, 1, 2025)`: `writable` is empty and `C1_G4`, `C1_G12`, `C1_G13` are in `readWriteWithoutLabel`; a field write to `C1_G13` (dry run) is `9026 FieldNotIdentified`.
- [ ] OPERATOR records one text field with map-diff on `ZZTEST3` (snapshot, enter one value on one screen, close the client, snapshot, `record ... --screen --label`): `record` prints the screen, the label and a width ("holds N characters"). Then `lacerte_reload_schema`; the field is in `writable` with its label in `lacerteFields`.
- [ ] A dry-run write to that field with a value one character longer than its width is `9027 ValueTooLong`; nothing changes in Lacerte.
- [ ] A real write of a value that fits is `verified: true`, the result's `lacerteField` names the screen and label, and the OPERATOR sees the value on that screen in Lacerte.
- [ ] With `ZZTEST3` open in Lacerte, a write (dry run and real) is `9028 ClientOpenInLacerte` naming `ZZTEST3.IL5`; after closing it the write goes through. Record whether a client open on another workstation is refused too.
- [ ] `lacerte_client_check(ZZTEST3)` (before any data is entered) gives `finding: "not entered yet"`; `ZZTEST1` / `ZZTEST2` (old copy) are not reachable now.
- [ ] `lacerte_client_find("ZZTEST3")` finds it by number.

### Round-5 live items (Lacerte's data on a file server; none verified on the Lacerte PC yet)

Run order and expected answers: `docs/plans/lacerte-pc-resume-prompt.md`.

- [ ] `lacerte-mcp data-root --verbose` lists, for 2025, the folders Lacerte itself shows as its data path (OPERATOR compares with Lacerte's own setting), as network paths with "written as B:\…". If it finds nothing, the option-file layout is not what the third-party sources say: record what is in `C:\Lacerte\25tax\OPTION25` (names) and `NetDir.w5`.
- [ ] With the old data root (`C:\Lacerte`), `data-root` and doctor's "Lacerte data path" row are red and say the local folder is the older copy.
- [ ] `lacerte-mcp data-root --from-lacerte` stores the network path in `install.json` and the Startup launcher, adds `LACERTE_ALLOW_UNC=1`, restarts the server; `data-root` then says OK and doctor's row is green.
- [ ] `/healthz` after a Windows restart: "Data root" ok (the share answered at logon, through the network path), "Lacerte data path" ok.
- [ ] `lacerte_set_context` accepts the network IDATA path and the same folder written with the drive letter (the context holds the network path); refuses `C:\Lacerte\25Tax\IData` with 9013 "outside LACERTE_DATA_ROOT". The ODBC driver reads from a network `DataDir`.
- [ ] `lacerte_client_find("McpClient")` finds `ZZTEST3` (only on the share); `lacerte_client_list` count matches the count Lacerte shows.
- [ ] Reads and a field write to `ZZTEST3` while Lacerte has it open (and while another workstation has Lacerte open) work, with no 9206 DataReadTimeout; record how long the reads take over the share.
- [ ] Doctor's "Endpoint access" row lists the device grants and says there is no key or token.
- [ ] (Operator's decision) one SDK create, `ZZTEST4`, with `install-http.ps1 -AllowSdkCreate`, against the real folder: does Lacerte list and open it? Creates turned off again right after (`-AllowSdkCreate:$false`), and the 9025 gate check passes.

### Round-4 live items (v0.2.14; none verified on the Lacerte PC yet)

Run order and expected answers: `docs/plans/lacerte-pc-resume-prompt.md`.

- [ ] Right after `lacerte-mcp update` (before any restart), doctor's "Startup launcher" row is green ("up to date: sign-in tax year 2025, working folder set") and there is no `%APPDATA%\lacerte-mcp\launcher-patch.txt`. If the server could not write the launcher, the row is yellow and shows the reason it recorded.
- [ ] After a Windows restart, `/healthz`'s "Lacerte data access" check names the 2025 component (`ClientDataAccess.ClientDataAccess.2025` or `.25`), not 2026, and doctor's row names the same one.
- [ ] A real `lacerte_client_create` (client ID `ZZGATE1`, a 60-character first name, so nothing can be created even if the refusal failed) returns `9025 ClientCreateDisabled`. A dry run of the same create still returns Success.
- [ ] `lacerte_subclient_read` for `ZZTEST1` returns `TableNotFound (9205)` with `tablesTried`, not `DBNotSupported` and not 0 rows.
- [ ] OPERATOR creates `ZZTEST3` in Lacerte 2025 Individual by hand; `lacerte_client_find("McpClient")` finds it.
- [ ] `lacerte_client_check`: `ZZTEST3` gives "nothing found"; `ZZTEST1` and `ZZTEST2` give "gaps". If they give "nothing found" too, record it: ODBC does not show the difference, and a create stays unconfirmable.
- [ ] Field write (brief Stage 4), map-diff and detail write (Stage 5) run against `ZZTEST3`.
