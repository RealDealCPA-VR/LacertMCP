# Resume prompt for the agent on the Lacerte PC (after the first real-data run on v0.2.12, 2026-12-09)

Paste everything below the line to the agent on the PC that has Lacerte installed.

---

Your round-3 fix brief is built into v0.2.13. I'm the operator and I'm at the keyboard.

**What changed in v0.2.13.** None of it has run against a real Lacerte; this run is the first check.

- **Created clients are checked.** `lacerte_client_create` no longer returns a bare success. A real create comes back with `verified`, `verification` (`inRoster`, `hasStatusRow`, `hasDetailTables`) and, when the record is incomplete, a `warning` that starts "Created as an incomplete record". The server does not try to complete the record and never writes Lacerte's data files.
- **Table names.** Subclient and state reads for TY21+ use the per-client tables (`<ClientNumber>-Detail-SubClientInfo`, `-Detail-ClientStateInfo`, `-Detail-SubClientStateInfo`); `DATA6-Tax Info` is read for table 6. A table that does not exist is an error (`DBNotSupported` with `tablesTried`), never 0 rows.
- **Individual names.** First name `C1_2`, last name `C1_4`, email `C1_57`; `lacerte_client_find` also matches `C1_22` and `C1_37`. Entity modules still use `C1_1`.
- **Sign-in.** The server waits 60 seconds for a sign-in, then says "No live Intuit sign-in: run `lacerte-mcp login`" in `/healthz`, on the control page and in `activity.jsonl`. It then opens the sign-in on the desktop by itself (at most every 30 minutes), and reconnects when `login` finishes. New command: `lacerte-mcp setup`.
- **After the SDK install.** The driver error `[CLIDSI] (90) … 8007007e` is now `DataDriverNotLoaded (9204)` with "restart Windows". Doctor and `/healthz` have a "Lacerte data access" row.
- **Doctor** says "running, not ready: <check>" when the server answers 503. The wire log no longer goes to `C:\WINDOWS\system32\logs`. `lacerte_field_access_map` names a missing argument.

**The rules have not changed.** The brief: <https://raw.githubusercontent.com/RealDealCPA-VR/LacertMCP/master/docs/plans/lacerte-pc-phase-a-brief.md>. In short:

- Write only to the test client. **The test client for this run is `ZZTEST2`**, wherever the brief says `ZZTEST1`. Do not reuse the ID `ZZTEST1`: that skeleton record is still there and a create would fail with DuplicateClient. Never write to, rename or delete a real client's return.
- No real client's name, SSN, EIN, address, amount or client number goes into the report, or into anything that leaves this PC. Don't commit, push or open an issue.
- Never set, reset, ask for or type the approval PIN. Don't run the installer with `-RequireApproval`; leave `-LiveDetailWrites` off.
- Never write to Lacerte's data files directly (`PTDATAI25.db` or any other). Reading them to compare is fine.
- Don't change code or work around a failure. Stop at every OPERATOR step and wait for me.

**Steps.**

1. Update, with nightly auto-update still off:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" update
   ```

   Record the whole output and the exit code. If it says there is nothing newer than v0.2.12, stop and tell me: the release isn't out yet.

2. OPERATOR restarts Windows and signs in again. (The SDK was installed since the last restart only if I say so; restart anyway, so the next steps test a clean logon.) After the restart, wait 90 seconds and touch nothing.

3. Without running any other command first, record:

   - `Invoke-WebRequest -UseBasicParsing http://localhost:8767/healthz`: the status and the JSON (names removed).
   - If the status is 503: which check is `bad`, and its `summary` and `fix`. Did an Intuit sign-in window open on the desktop by itself? If one is open, OPERATOR finishes it; wait 60 seconds and record `/healthz` again. Expected: 200 without pressing Reconnect.
   - The last 15 lines of `%APPDATA%\lacerte-mcp\activity.jsonl` (names removed).

4. Run `setup` and record the output and the exit code. Expected: it ends with `Ready` and exit 0.

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" setup
   ```

5. Run `doctor` and record the full output and exit code. Expected: no red row. "Lacerte data access" is green and names a component (record the name exactly: its year form is something the developer could not check). If that row is missing, record that.

6. Reads, module I, tax year 2025 (record shapes and counts only, no client data):

   - `lacerte_client_find` with the last name of a client I give you. Expected: found, with `firstName`, `lastName` and `email` filled.
   - `lacerte_subclient_read` for a client I give you that has dependents. Expected: its dependents. Record the row count and the column names.
   - `lacerte_state_read` for a client with a state return, and `lacerte_table_read(table: 4)` for the same client. Record row counts and column names.
   - `lacerte_subclient_read` for `ZZTEST1` (the skeleton). Expected: an error `DBNotSupported` whose context lists `tablesTried`, not 0 rows. Record the full error.
   - `lacerte_table_read(table: 6)` for one client: row count and column names.
   - Repeat the subclient and state reads once on tax year 2024, and record which table names answered (`LACERTE_DEBUG_WIRE=1` is not needed: an error lists `tablesTried`; a success means one of the candidate names exists).

7. `lacerte_field_access_map` with only `module: "I"`. Expected: an error that names `table` and `taxYear` as missing. Then the full call for module I, table 1, 2025; record the `ReadWrite` fields.

8. Create the test client: `lacerte_client_create` with client ID `ZZTEST2`, tax type Individual, first name `Test`, last name `McpClient`, a placeholder email. First `dryRun: true`, then for real. Record both responses in full.

9. OPERATOR looks in Lacerte 2025: is `ZZTEST2` in the client list, and does it open? Record the answer next to the tool's `verified` and `warning`.

   - **Listed and opens:** `ZZTEST2` is the test client. Go to step 10.
   - **Not listed:** that is the known SDK behaviour; the tool should have said `verified: false` with the "incomplete record" warning (record whether it did). Do not write to `ZZTEST2`. OPERATOR creates a new Individual client in Lacerte by hand, client number `ZZTEST3`, name Test McpClient, and closes it. `ZZTEST3` is the test client from here on. Record that this happened.

10. Continue with the brief at Stage 4 item 3 (`lacerte_field_access_map`), then item 4: `lacerte_field_write` to `C1_G13` on the test client, `dryRun: true` first, then for real. Expected: `verified: true`. Then carry on with the brief in order.

**Report.** Add a new run section at the top of `lacerte-pc-phase-a-report.md`, numbered after your last one and in the same shape as the earlier runs, and keep the earlier runs as they are. For each step give the result, and say plainly where something did not match the "Expected" line.
