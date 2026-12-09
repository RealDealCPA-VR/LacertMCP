# Resume prompt for the agent on the Lacerte PC (round 4: v0.2.14, test client ZZTEST3 made by hand)

Paste everything below the line to the agent on the PC that has Lacerte installed.

---

Your round-4 fix brief is built into v0.2.14. I'm the operator and I'm at the keyboard.

**What changed in v0.2.14.** None of it has run against a real Lacerte; this run is the first check.

- **No more creates through the SDK.** `ZZTEST1` and `ZZTEST2` showed that a client created through the SDK on TY2025 passes every check the server can make over ODBC and still does not show in Lacerte, and nothing can remove it. So a real `lacerte_client_create` or `lacerte_client_create_bulk` is now refused with `9025 ClientCreateDisabled` unless the server runs with `LACERTE_ALLOW_SDK_CREATE=1` (it does not, and must not, on this PC). Dry runs still work. Even when allowed, a create is never called verified: it returns `confirmedInLacerte: false` and a warning that the operator must check Lacerte before any write.
- **New read-only tool `lacerte_client_check`.** It compares one client's client-list row and status rows with those of up to 20 other clients and lists the columns that are filled for (nearly) all of them but empty for this one. Column names and counts only: no values, no other client's number.
- **The test client is made by hand.** `ZZTEST3`, created in Lacerte by the operator, is the test client for this run and for the brief's Stage 4 onward.
- **`/healthz` checks the sign-in year.** The "Lacerte data access" check uses the sign-in year rule before the first sign-in (it checked a 2026 component before), and checks again when the year changes.
- **The server patches its own Startup launcher** when it starts (the sign-in tax year and the working folder). Doctor has a new "Startup launcher" row that says what is missing, or why the server could not write it.
- **A per-client table that does not exist** is now `TableNotFound (9205)` instead of `DBNotSupported`, with the same context (`table`, `tablesTried`, `reason`, `clientNumber`).

**The rules have not changed.** The brief: <https://raw.githubusercontent.com/RealDealCPA-VR/LacertMCP/master/docs/plans/lacerte-pc-phase-a-brief.md>. In short:

- Write only to the test client, `ZZTEST3`. Never write to `ZZTEST1` or `ZZTEST2` (SDK records Lacerte does not show), and never write to, rename or delete a real client's return.
- No real client's name, SSN, EIN, address, amount or client number goes into the report, or into anything that leaves this PC. Don't commit, push or open an issue.
- Never set, reset, ask for or type the approval PIN. Don't run the installer with `-RequireApproval`; leave `-LiveDetailWrites` off until the brief's Stage 5 says otherwise.
- Never set `LACERTE_ALLOW_SDK_CREATE`. Never call `lacerte_client_create` or `lacerte_client_create_bulk` without `dryRun: true`, except the one call in step 8, which cannot create anything.
- Never write to Lacerte's data files directly (`PTDATAI25.db` or any other), and never edit them to remove or repair `ZZTEST1` or `ZZTEST2`. Reading them to compare is fine.
- Don't change code or work around a failure. Stop at every OPERATOR step and wait for me.

**Steps.**

1. Update, with nightly auto-update still off:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" update
   ```

   Record the whole output and the exit code. If it says there is nothing newer than v0.2.13, stop and tell me: the release isn't out yet.

2. Wait 30 seconds, then run `doctor` and record the "Startup launcher" row in full, and whether `%APPDATA%\lacerte-mcp\launcher-patch.txt` exists (if it does, its whole text). Expected: the row is green, "up to date: sign-in tax year 2025, working folder set". If it is yellow, record its detail and remediation, then run `setup` once (step 5's command), record its output, and run `doctor` again.

3. OPERATOR restarts Windows and signs in again. After the restart, wait 90 seconds and touch nothing.

4. Without running any other command first, record:

   - `Invoke-WebRequest -UseBasicParsing http://localhost:8767/healthz`: the status and the JSON (names removed). Expected: 200. The "Lacerte data access" check names the component it loaded: record that name exactly. Expected: the 2025 component (a name ending in `.2025` or `.25`), not 2026.
   - If the status is 503: which check is `bad`, and its `summary` and `fix`. Did an Intuit sign-in window open on the desktop by itself? If one is open, OPERATOR finishes it; wait 60 seconds and record `/healthz` again.
   - The last 15 lines of `%APPDATA%\lacerte-mcp\activity.jsonl` (names removed).

5. Run `setup` and `doctor`, and record both outputs and exit codes. Expected: `setup` ends with `Ready` and exit 0; doctor has no red row, "Startup launcher" is green, and "Lacerte data access" names the same 2025 component as step 4.

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" setup
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" doctor
   ```

6. Reads, module I, tax year 2025 (record shapes and counts only, no client data):

   - `lacerte_subclient_read` for `ZZTEST1`. Expected: an error `TableNotFound` (9205), not `DBNotSupported` and not 0 rows. Record the full error (it holds only table names and `ZZTEST1`).
   - `lacerte_subclient_read` for `ZZTEST2`: record the result (row count, or the full error).
   - `lacerte_client_find` with the last name of a client I give you. Expected: found, with `firstName`, `lastName` and `email` filled.

7. OPERATOR creates the test client in Lacerte 2025, Individual module, by hand: client number `ZZTEST3`, first name `Test`, last name `McpClient`, nothing else; then closes it. If `ZZTEST3` already exists and opens, use it as it is and record that. Record anything Lacerte asked for during the create.

8. The create refusal. Call `lacerte_client_create` once for real (no `dryRun`): client ID `ZZGATE1`, tax type Individual, first name of 60 letters `X`, last name `Gate`, a placeholder email. Expected: `9025 ClientCreateDisabled`. This call cannot create anything: the refusal comes first, and a 60-character first name is rejected before anything reaches Lacerte. Then the same call with `dryRun: true` and a first name `Test`: expected `statusName: "Success"` with `dryRun: true` (a dry run creates nothing). Record both responses in full. If the first call returns anything but 9025, record it and stop.

9. `lacerte_client_find` with last name `McpClient`. Record which of `ZZTEST1`, `ZZTEST2`, `ZZTEST3` come back.

10. `lacerte_client_check` for `ZZTEST3`, then `ZZTEST1`, then `ZZTEST2`. Record each response in full: it holds column names and counts only. Expected:

    - `ZZTEST3`: `finding: "nothing found"`.
    - `ZZTEST1` and `ZZTEST2`: `finding: "gaps"`, with columns listed under `emptyHereFilledElsewhere`, or a status table with `clientHasRows: false`.
    - If `ZZTEST1` and `ZZTEST2` also come back "nothing found", the driver does not show the difference. That is a finding, not a failure: record it.
    - If `ZZTEST3` shows gaps, a client made by hand is also missing those columns, so they can't tell a skeleton apart: record them.

    OPERATOR then confirms in Lacerte 2025: `ZZTEST3` is listed and opens; `ZZTEST1` and `ZZTEST2` are still not listed.

11. Continue with the brief at Stage 4 item 4 (`lacerte_field_access_map`), then the field write to `ZZTEST3`, then Stage 5 (map-diff and the detail write, on `ZZTEST3`) and Stage 6, in order.

**Report.** Add a new run section at the top of `lacerte-pc-phase-a-report.md`, numbered after your last one and in the same shape as the earlier runs, and keep the earlier runs as they are. For each step give the result, and say plainly where something did not match the "Expected" line.
