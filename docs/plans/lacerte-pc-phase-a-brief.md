# Brief for the agent on the Lacerte PC: Phase A, prove the plumbing

Paste this whole file to the agent on the PC that has Lacerte installed. It is self-contained.

## What this is

Lacerte MCP is an MCP server that lets an AI agent read and write Intuit Lacerte tax returns. It is built and tested in simulation only. **Nothing has ever run against a real Lacerte install.** Your job is to run it against this PC's Lacerte for the first time, on a test client, and report exactly what happened. The developer session that receives your report has no access to this PC, so the report is its only evidence.

- Repository (public): `https://github.com/RealDealCPA-VR/LacertMCP`
- Release to install: the latest (`v0.2.18` or later), asset `LacertMCP-v<x>.zip`
- Full checklists, if you need more detail on a step: `REGRESSION_CHECKLIST.md` in the release zip

## Rules

1. **Test clients only.** Every write goes to the test client made by hand for this test (`ZZTEST3`, Stage 4). Never write to, rename or delete a real taxpayer's return. Reading real clients is allowed only where a step says so.
2. **No taxpayer data leaves this PC.** The report must contain no names, SSNs, EINs, addresses, amounts or client numbers of real clients. Report column names, row counts, status codes and error text. The repository is public: do not commit, push, or open an issue with anything from this PC.
3. **Do not change code or work around a failure.** If a step fails, record the exact command, the full error and the exit code, then follow that stage's "if it fails" line. Do not edit the server, the schema files or Lacerte's data files by hand.
4. **Stop for the operator** at every step marked OPERATOR. Those need a person at the keyboard: admin rights, Intuit sign-in, or looking at Lacerte's own screens. Do not try to do them yourself.
5. **Do not run** `LacertMCP.FieldAccessDumper.exe --live` (it is a stub that always fails), and do not set or reset the approval PIN.
6. Snapshot and backup files hold return data. Delete the ones you create (Stage 5 says where) when the stage is finished.

## Hands-off runs (screen control)

When you drive Lacerte's screens yourself (screen control) instead of asking the operator at each step:

- **The PC must stay unlocked.** A locked screen or the sign-in screen stops every click. Ask the operator to turn off the screen lock for the run, and turn it back on afterwards.
- **TeamViewer:** while a TeamViewer session is connected, its window blocks clicks on Lacerte unless it is minimized. Worse, in Run 17b:
  - TeamViewer's black screen (the remote screen blanked) hid everything from screenshots;
  - in one session, clicks and keys sent from this PC were dropped even with TeamViewer minimized;
  - ending the TeamViewer session locked the PC once ("Lock remote computer" on session end).

  What worked: OPERATOR sets TeamViewer's lock on session end to Never, disconnects TeamViewer, and drives the session over Claude Remote Control. Ask for that before a hands-off run.
- **Minimize every window running as Administrator before screen control starts** (OPERATOR step). In Run 21 an elevated PowerShell window was blacked out in the agent's screenshots even while it sat behind Lacerte, and Windows did not let the agent minimize it. The agent can't see or move such a window: OPERATOR minimizes it (or closes it) first, and restores it only after the run.
- **Ctrl+A in Lacerte adds a form instance** (on the W-2 screen, a new W-2). It is not "select all". Don't press it to select a field's text: select with the mouse or Shift+arrow keys. If an extra instance appears, tell the operator. Don't try to remove it yourself. When a step asks for a new W-2, use the screen's **Add** button, not Ctrl+A.
- **Removing a form instance:** the screen's **Delete** button, then confirm. In Run 18b that left no rows behind (a later snapshot compare showed none).
- **F1 is an OPERATOR step.** Lacerte's Help opens on the main monitor, behind any window running as Administrator, where screen control can't read it (Run 19). OPERATOR presses F1 and reads the screen and code from the Help window. Read it yourself only after OPERATOR has brought the Help window to the front, on the monitor you can see.
- **The Intuit sign-in lasts 24 hours** and must be renewed by a person: the operator runs `lacerte-mcp setup` (or `lacerte-mcp login`) and finishes the Intuit window (from v0.2.26 both end with a read check; see below). Check `/healthz` ("Lacerte sign-in") before a long run, and stop and ask when it says the sign-in has run out. Never type the operator's Intuit password.
- **The server's sign-in is not the CLI's.** "Lacerte sign-in" on the control page is the server's. `lacerte-mcp` commands that read Lacerte (`map-diff snapshot`, `detail-restore plan / apply`, `lock-check`) need a sign-in of their own: in Run 17b the control page said "Signed in (23 h left)" while they needed `lacerte-mcp login`. Since v0.2.23 the control page and `doctor` show it on a row of its own, "CLI sign-in (lacerte-mcp)" (`doctor` tries a one-row read). Check that row before the CLI steps.
- **When `login` refreshes without a window but CLI reads still stop with exit 4** (Run 20): from v0.2.26 that can't happen silently. After the SDK's refresh, `lacerte-mcp login` makes a one-row read. If Lacerte's data driver asks for an Intuit sign-in, its "Sign In" window is **not** closed: `login` brings it to the front and waits up to 180 s (`--wait <seconds>` for more) while OPERATOR finishes it. `login` exits 0 only when that read answered; exit 4 means still not signed in, so OPERATOR runs `login` again and finishes the window while it waits. A "Sign In" window already open (often the server's after a restart, behind the other windows) is brought to the front first, and the read waits for it to be finished. So the command is always **`lacerte-mcp login`**, run by OPERATOR in a normal PowerShell window, until it ends with "lacerte-mcp commands can read Lacerte". Only a read sets the "CLI sign-in" row to signed in; a v0.2.25 login record shows "Not confirmed". `setup` runs the same read and no longer says "Ready" while it fails.

## Stage 0: inventory (read-only)

Record:

- Windows version, and whether your shell is elevated.
- Lacerte tax years installed and the data root (usually `C:\Lacerte`, or a file share). List the per-year folders, names only.
- Whether the 64-bit Lacerte SDK is installed: does `C:\Program Files\Common Files\Lacerte Shared\LacerteSDK` exist, and is there a `LacerteDSII` entry under System DSN in the 64-bit `C:\Windows\System32\odbcad32.exe`?
- Whether an earlier Lacerte MCP install exists at `%LOCALAPPDATA%\LacertMCP`, and its version (`cli\lacerte-mcp.exe status`).
- Whether Tailscale is installed and connected.

If the SDK is missing: OPERATOR installs the 64-bit Lacerte SDK MSI from Intuit's developer portal, then continue.

## Stage 1: install

- No earlier install: download the latest `LacertMCP-v<x>.zip` (v0.2.18 or later) from the release page, unzip it, and OPERATOR runs this in the unzipped folder, PowerShell as Administrator (add `-DataRoot <path>` if the data is not under `C:\Lacerte`):

  ```powershell
  powershell -ExecutionPolicy Bypass -File .\install-http.ps1
  ```

- Earlier install present: `& "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" update`. If it rolls back ("did not answer ... /healthz"), record the output and `%APPDATA%\lacerte-mcp\startup-error.txt`, then install over the top with the zip route above.
- After `update`, a "Note, data root" line may offer `lacerte-mcp data-root --from-lacerte`. **Don't run it during Phase A.** It rewrites the server's settings and restarts the server in the middle of the run, and every Phase A step uses Individual returns, which the saved data root already covers. Record the note. `doctor`'s warning about non-Individual data under `C:\LACERTE` is expected for the same reason.
- Either way, turn nightly auto-update off for the length of this test so the version cannot change under you: `& "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" update --schedule off` (the tailnet hub one-liner turns it on by default).

Then run `& "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" doctor` and record the full output and exit code. Expected at this point: everything green except "AppID GUID" and a warning on "FieldAccessMap shards". That includes "Lacerte COM ProgID" (it should name `LacerteSDK.Access.LacerteAccess`) and "Always-on server" (answering on port 8767, configured for Live). If "Always-on server" is red, it shows the Windows error the server recorded: record the row and `%APPDATA%\lacerte-mcp\startup-error.txt` in full. If "Always-on server" is a warning, do what its remediation line says once, record exactly what happened (including any Windows message about VBScript or Windows Script Host), and run doctor again.

Then run this and put the whole output in the report (it is type information about the SDK only: no client data):

```powershell
& "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" sdk-inspect --factories --out "$env:TEMP\sdk-inspect.txt"
```

If it fails: record and stop. Nothing else works without a clean install.

## Stage 2: sign in (OPERATOR)

OPERATOR runs this in a normal, non-elevated PowerShell on the desktop and clicks through Intuit's consent and sign-in windows:

```powershell
& "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" register
```

Record the printed status line and exit code (expected: `AccessGranted (201)`, exit 0). Re-run `doctor` and record it (expected: exit 0 or 2, no red probes).

Then connect yourself to the server on this PC: `claude mcp add --transport http lacerte http://localhost:8767/mcp` (or your harness's equivalent). Call `lacerte_session_status` and record the result with any names removed. Open `http://localhost:8767/` and record what the health panel shows.

## Stage 3: reads

1. `lacerte_list_datapaths`. Record the folder names and which year and module each one is.
2. Pick the most recent tax year that has clients, and the Individual module. `lacerte_set_context` to it. Use that year for the rest of this brief and state it in the report.
3. OPERATOR picks one real client they know well. For that client run `lacerte_client_read`, `lacerte_subclient_read`, `lacerte_state_read`, `lacerte_status_read`, `lacerte_forms_read`, `lacerte_detail_read` and `lacerte_ef_status`. For each: did it succeed, how many rows, and which column names came back. OPERATOR compares three or four values against Lacerte's screen and says whether they match. Do not copy the values into the report.
4. Specifically record:
   - the name of the subclient id column in DATA2 and DATA4 rows (the code expects `C2_1` / `C4_1`);
   - whether a client with no dependents returns an empty list or an error from `lacerte_subclient_read`;
   - whether the state abbreviation is in `C3_G1`;
   - the distinct Series values present in `lacerte_detail_read` and the row count per Series (numbers only);
   - how long `lacerte_client_list` takes, and the total client count.
5. Repeat items 1 to 3 briefly for one entity module the firm uses (S, P, C or F): which DATA1 column holds the entity name (the code assumes `C1_1`)?

If a read fails: record it and carry on with the other reads. Stop before Stage 4 only if `lacerte_client_read` itself fails.

## Stage 4: the test client, and one field write

Do not create clients through the MCP. On TY2025 a client created with `lacerte_client_create` passed every check the server can make over ODBC and still did not show in Lacerte, and there is no way to remove one (`ZZTEST1` and `ZZTEST2` are such records and stay on this PC: never write to them, and never edit Lacerte's data files to remove or repair them). Since v0.2.14 the server refuses a real create with `9025 ClientCreateDisabled`. The test client is made by hand in Lacerte instead.

1. OPERATOR creates a new client in Lacerte, Individual module, for the tax year from Stage 3, by hand: client number `ZZTEST3`, first name `Test`, last name `McpClient`, nothing else; then closes it. If `ZZTEST3` already exists and opens in Lacerte, use it as it is. Record anything Lacerte asked for during the create. `ZZTEST3` is the test client for the rest of this brief.
2. `lacerte_client_find` with last name `McpClient`. Record which test clients come back.
3. `lacerte_client_check` for `ZZTEST3`. Record the response in full: it holds column names and counts only. Expected: `finding: "nothing found"`. If `ZZTEST1` or `ZZTEST2` exist, check them too: expected `finding: "gaps"`. If they come back "nothing found", the driver does not show the difference; record it (a finding, not a failure).
4. `lacerte_field_access_map` for module I, table 1 and the tax year: record which fields are `ReadWrite`. Pick one (expected: one of `C1_G4`, `C1_G12`, `C1_G13`).
5. With the client closed in Lacerte: `lacerte_field_write` to `ZZTEST3`, that field, a harmless value, `dryRun: true` first, then for real. Record both. Expected: `verified: true`. OPERATOR confirms the value in Lacerte.
6. OPERATOR opens `ZZTEST3` in Lacerte and leaves it open. Repeat the write with a different value. Expected: a clean error (for example `DBFNotAccessable`), not success. OPERATOR closes the client; confirm the value did not change.

If item 5 returns anything other than `verified: true`: record the full response and stop before Stage 5.

## Stage 5: map one line, write one amount, undo it

Live amount writes are refused unless the target is in the field dictionary. Since v0.2.24 the release ships the W-2's wages, Social Security wages and Medicare wages (Series 11 Codes 3, 5 and 7, TY2025, recorded on the office PC). On another PC or tax year, record the wages mapping first anyway: it confirms the code. Recording the same mapping again only merges it.

1. Snapshot (`<dataPath>` is the Individual data folder from Stage 3; work in an empty scratch folder):

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" map-diff snapshot --data-path <dataPath> --year <yyyy> --module I --client ZZTEST3 --out before.json
   ```

2. OPERATOR opens `ZZTEST3` in Lacerte, goes to the W-2 input screen, enters employer name `MAPTEST` and wages `123457`, nothing else, and closes the client.
3. Snapshot again with `--out after.json`, then:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" map-diff compare --before before.json --after after.json
   ```

   Record the full compare output. This is test data, so include it verbatim: it is the most valuable thing in the report. Note every row and column that changed, including Prefix and Suffix.
4. Record the wages row. One W-2 entry changes several detail rows: on TY2025 the wages went into Series 11 Prefix 1 Suffix 1000 codes 3, 5 and 7 (wages, Social Security wages, Medicare wages), Lacerte set codes 6 and 8 (the taxes it works out) and added description rows 800, 810 and 850 (the employer). `--code` names the row you typed in. First, OPERATOR puts the cursor in the Wages field on the W-2 screen and presses F1: Lacerte's Help shows the screen and code (on TY2025, "Screen 10; Code 3"). Record the screen's title and the field's label as Lacerte shows them, and the code. The screen number is not the series; the series comes from the compare output (11 on TY2025). Then:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" map-diff record --before before.json --after after.json --id 1040.w2.wages --concept "W-2 box 1 wages" --form W-2 --line 1 --expect 123457 --code 11:3 --screen "<the screen's title as Lacerte shows it>" --label "<the field's label as Lacerte shows it>"
   ```

   Expected: exit 0, "added '1040.w2.wages' -> detail Series 11 Code 3 Suffix 1000", a line saying Prefix 1 is the form's instance number and is not recorded (since v0.2.19: the entry applies to every W-2), an "Also changed by this entry" list (codes 5, 6, 7, 8, 800, 810, 850) and a "Left out" list (Lacerte's save counter `C1_G84`, Series 1 Codes 1000110082 / 1000110084, and the Series 95 rows). `--screen`, `--label` and `--expect` are required. Use the code F1 showed, with the series from the compare output, if they differ from 11:3.

   If `record` refuses, record its full output and stop this stage here. Do not use `--ignore`, `--replace` or another `--code` to force it: `--ignore` is only for changes Lacerte makes by itself, and `--code` only for the row you typed the value in.
5. OPERATOR turns live detail writes on by running the installer of the INSTALLED version, by its full path, in a PowerShell window opened as Administrator. Don't run `.\install-http.ps1` from whatever folder the window is in: outside the release folder it fails. Don't run an older unzipped release either (for example the one first installed from): it would put its old version back. Since v0.2.22 the installer refuses that. Get the installed version's own zip and call its installer with `&`:

   ```powershell
   $v = (Get-Item "$env:LOCALAPPDATA\LacertMCP\server\LacertMCP.Server.exe").VersionInfo.ProductVersion -replace '[+ ].*$', ''
   $dir = Join-Path $env:TEMP "LacertMCP-v$v"
   Invoke-WebRequest "https://github.com/RealDealCPA-VR/LacertMCP/releases/download/v$v/LacertMCP-v$v.zip" -OutFile "$dir.zip"
   Expand-Archive "$dir.zip" -DestinationPath $dir -Force
   Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force
   & "$dir\install-http.ps1" -LiveDetailWrites
   ```

   Record `$v` and the installer's output. The always-on server runs hidden, so its startup banner goes nowhere you can see. Since v0.2.19 the same line is kept in two places: the `settings` value in `%APPDATA%\lacerte-mcp\server-run.json`, and the detail of the newest "Lacerte MCP started" entry in `%APPDATA%\lacerte-mcp\activity.jsonl` (the control page's activity list shows it too). Record the line; it must contain `liveDetailWrites=on`.
6. Call `lacerte_reload_schema`, then `lacerte_field_dictionary(module: "I")`: record the entry.
7. `lacerte_detail_write` to `ZZTEST3` as a second W-2: the Series, Code and Suffix from that entry, **Prefix 2** (the Prefix is the form's instance number: the hand-entered W-2 is Prefix 1, so Prefix 2 makes a second W-2 and leaves the first alone), State `US` as the compare output showed, amount `2345.67`, description `MCP TEST`, and one `idempotencyKey` (for example `phase-a-5.7`) used for both calls: `dryRun: true` first, then the same call with `dryRun: false`. Since v0.2.20 a dry run is not stored under the key, so the real call with the same key writes the row. Record both responses in full. Expected: the dry run succeeds and writes nothing; the real call returns `verified: true` and a `snapshot` path. A `9012` that names an entry "limited to Prefix 1" means the entry still pins the first W-2: stop and report it (since v0.2.20 the server reads a recorded entry for every instance, so this should not happen).
8. OPERATOR opens `ZZTEST3` in Lacerte: is there a second W-2 with wages 2,345.67? Does Lacerte recalculate without errors? Anything odd on the screen?
9. Re-send the identical real call with the same `idempotencyKey`. Expected: a replay, no new row.
10. Undo, with the client closed in Lacerte. Lacerte itself may stay open: on this PC closing Lacerte ended the Intuit sign-in (round 12), and the reads need one. If Lacerte was closed, check the control page's "Lacerte sign-in" row first; if it isn't signed in, OPERATOR runs `& "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" login` in a normal PowerShell window and finishes the Intuit window. Run the commands in a normal PowerShell window. Before v0.2.21, `apply` failed in a console on code page 65001 (UTF-8; `chcp` shows it) with "Unreadable request … unexpected character 'ï'": on v0.2.20 or earlier run `chcp 437` first.

    ```powershell
    & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" detail-restore list
    & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" detail-restore plan --journal <file>
    & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" detail-restore apply --journal <file> --confirm
    ```

    Record all three outputs. OPERATOR confirms in Lacerte that the MCP-written W-2 is gone and the hand-entered one is still there.

    A journal whose row was already removed by hand is fine: `apply` records the row as "already gone" and ends with exit 0 and "Removed 0". That is not a failure.

    Since v0.2.22 `apply` first prints `COUNT: SELECT COUNT(*) …` with exactly the DELETE's conditions, then "the driver counts N matching row(s); M expected". Only when N equals M does it delete. A blank text column matches blank or NULL, and the amount matches within half a cent. Since v0.2.22, too, a read never waits on a sign-in window. If the Lacerte driver opens one, the command stops at once with "STOPPED: not signed in" (exit 4); a read that gets no answer stops after 120 s (exit 5). Then sign in as above and run the command again. Since v0.2.23 the CLI also refuses to start a read while an Intuit "Sign In" window (process `AccountServer`) is already open (exit 4, nothing read). It closes the sign-in window its own read caused, and the message says so. In Run 17b each stopped run left one behind.

    If `apply` stops: record its whole output. Every STOPPED message says whether anything changed; a re-read that "shows nothing was changed" means the row is still there and nothing else moved. Since v0.2.21 the output also gives the DELETE's SQL, its timeout, how long it took and the worker's last step ("connecting", or "connected in … ms; running the DELETE"). Don't run `apply` again in a loop: once more at most, with `--timeout 180`. If it still stops, OPERATOR removes the MCP's W-2 by hand in Lacerte (the output names it; Prefix 2 is W-2 #2), closes the client, and you run `detail-restore plan` to confirm it is gone.
    The installer keeps the data root saved in `install.json` without asking (since v0.2.23), so `-DataRoot` isn't needed. On v0.2.22 or older it asks "Use … from now on? [Y/n]" when Lacerte's settings name another folder: answer `n` to keep the saved one.
11. OPERATOR turns live detail writes off the same way as step 5: the installed version's installer by its full path, as Administrator (`& "$dir\install-http.ps1" -LiveDetailWrites:$false`, with `$v` and `$dir` set as in step 5). Delete `before.json`, `after.json`, the downloaded zip and folder, and your scratch folder.

If item 7's real call fails or returns `9022 WriteNotVerified`: record the full response, have OPERATOR check whether a row landed in Lacerte anyway, and stop. Do not retry with a new idempotency key: a new key could append a second copy of a row that did land.

One exception: a `9102 IdempotencyConflict` is refused before anything is sent to Lacerte, so nothing was written. Record the full response (its `existingEntryAgeMs` says how old the entry is). If ZZTEST3's detail rows are unchanged (`lacerte_detail_read`, the same count as before item 7), you may repeat item 7 once with a new `idempotencyKey`, dry run first, then for real under that same new key. A second `9102` means stop and report.

## Stage 6: three investigations (read-only, on ZZTEST3)

1. **Calculated results.** `lacerte_table_read(table: 6)` for `ZZTEST3` before and after OPERATOR opens and closes the return with the W-2 in it. Did any column change, and does any column look like a computed figure (AGI, tax, refund)? Column names and the test values only.
2. **Exports.** OPERATOR checks Lacerte's menus: is there a way to print or export the forms, a client summary, or the diagnostics list to a file (PDF, text, Excel) without e-filing? Record the menu path and where the file lands.
3. **Mapping shortcuts.** On a W-2 input screen in Lacerte, does the help, a status bar, or a right-click show a field or code number for the input under the cursor? Record what it shows for the wages field and compare it with the Series/Code from Stage 5.
4. **W-2 Social Security and Medicare wages (codes 5 and 7).** When the operator types wages on the W-2 screen, Lacerte fills codes 5 and 7 with the same amount. A W-2 the MCP writes gets only the codes it is given, so with only `1040.w2.wages` mapped, its Social Security and Medicare wages stay blank (seen in Run 15). Map both, writes off. Use the same steps as Stage 5 items 1–4:
   - Snapshot `before.json`.
   - OPERATOR opens `ZZTEST3`'s hand-entered W-2 (#1) and types Social Security wages `120001` and Medicare wages `121001`, then closes the client.
   - Snapshot `after.json` and compare.
   - OPERATOR uses F1 on each field to get its screen, label and code (F1 is an OPERATOR step: see "Hands-off runs"). Then:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" map-diff record --before before.json --after after.json --id 1040.w2.ss_wages --concept "W-2 box 3 Social Security wages" --form W-2 --line 3 --expect 120001 --code 11:5 --screen "<screen title>" --label "<field label>"
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" map-diff record --before before.json --after after.json --id 1040.w2.medicare_wages --concept "W-2 box 5 Medicare wages" --form W-2 --line 5 --expect 121001 --code 11:7 --screen "<screen title>" --label "<field label>"
   ```

   Use the codes F1 shows if they differ. Record both outputs. The compare shows each change with the column that changed (since v0.2.24). For codes 5 and 7 that is `ImportSrc "isCalculated,,," -> (blank)`: Lacerte had calculated them from the wages, and a typed amount clears that flag.

   Done on the office PC (Runs 17 to 19), and v0.2.24 ships both entries: skip this item there. On another PC it types over Lacerte's calculated amounts on W-2 #1 for good (see below), which is fine only on a test client. What those runs found:
   - **ImportSrc has three states.** `isCalculated,,,`: Lacerte works the amount out (codes 5 and 7 from box 1; codes 6 and 8 always). Blank: the amount was typed. `isDeleted,,,`: someone deleted a typed amount on Lacerte's screen; the row stays with amount 0, and Lacerte does not calculate it again. Since v0.2.25 `lacerte_detail_read` shows each row's state as `Entry` (`typed`, `calculated`, `deleted`, or `other`).
   - **Typing over a calculated amount is permanent.** Deleting the typed value gives `isDeleted` and 0; closing and reopening the client, or retyping box 1, doesn't bring `isCalculated` back. If box 1 changes later, the typed boxes don't follow it. The MCP can't set ImportSrc either.

   Delete the snapshots.

   Writing codes 5 and 7 (since v0.2.25): a detail write only adds rows, so it checks the place it would go (the same Series, Prefix, Code and Suffix). A calculated row there is refused with `9029 FieldCalculatedByLacerte`, a deleted one with `9030 FieldDeletedInLacerte`, dry run included, and nothing is written. A typed row there is not refused: the response lists it in `alreadyAtPlace` and says so in `warning`, because the new row would go next to it. A W-2 the MCP adds (a new Prefix) has no rows yet, so its codes 3, 5 and 7 can all be written.

## Stage 6.5: the place check on a real install (dry runs only, on ZZTEST3)

The refusals above have only run against test data. ZZTEST3's W-2 #1 no longer has a calculated code 5 or 7 (Runs 18b and 19 left them typed, 123457), so this stage adds a throwaway W-2 that has them. It needs v0.2.25 or later. **Every MCP call in this stage is `dryRun: true`.** Nothing is written to Lacerte except what OPERATOR types and then deletes. Work in an empty scratch folder, with the client closed in Lacerte for every snapshot and MCP call.

For each `lacerte_detail_write` below, use `clientNumber` `ZZTEST3`, Series `11`, Suffix `1000`, State `US`, amount `1`, description `MCP 6.5`, the Prefix and Code given, and `dryRun: true`. Record every response in full.

1. Snapshot `start.json` (the same command as Stage 5 item 1).
2. OPERATOR opens `ZZTEST3`, goes to the W-2 screen and adds a W-2 with the screen's **Add** button (not Ctrl+A). Employer `CALCTEST`, box 1 wages `54321`, nothing else. OPERATOR closes the client.
3. Snapshot `calc.json`, then `map-diff compare --before start.json --after calc.json`. Record the output. Expected: a new Prefix (call it P; most likely 2) with code 3 typed (blank ImportSrc) and codes 5 and 7 at 54321 with `ImportSrc "isCalculated,,,"`. If codes 5 and 7 aren't `isCalculated`, record that and skip items 7 and 9.
4. OPERATOR opens the new W-2 (Prefix P), deletes the amount in box (5) Medicare wages only (code 7), and closes the client. Snapshot `del.json` and compare `calc.json` with `del.json`. Record it. Run 19 deleted a *typed* amount; this deletes a *calculated* one. Does code 7 become `isDeleted,,,` with amount 0 too?
5. `lacerte_detail_read` for `ZZTEST3`, `series: 11`. Record each row's Prefix, Code, Amount, ImportSrc and `Entry` (test data, so the values are fine).
6. **Live detail writes still off.** Dry run to code 5 on Prefix P. Expected: `9202 SimulationOnly`: the writes-off refusal comes before the place is checked, so 9029 can't show while writes are off. Record which status came back.
7. OPERATOR turns live detail writes on (Stage 5 item 5: the installed version's installer by its full path, `-LiveDetailWrites`). Record the `liveDetailWrites=on` line.
8. The dry runs. Expected results are in brackets:
   - code 5, Prefix P [`9029 FieldCalculatedByLacerte`; context `importSrc "isCalculated,,,"`, `entry "calculated"`, `calculatedAmount` 54321];
   - code 7, Prefix P [`9030 FieldDeletedInLacerte` if item 4 gave `isDeleted`; otherwise record what came back];
   - code 3, Prefix P [success; `alreadyAtPlace` lists the typed 54321, plus a `warning`];
   - code 5, Prefix 1 [success; `alreadyAtPlace` lists the typed 123457, plus a `warning`];
   - codes 3, 5 and 7 on Prefix P+1, a W-2 that doesn't exist [each succeeds; `alreadyAtPlace` is null and `verificationNote` says no row is at that place yet].
9. OPERATOR turns live detail writes off (Stage 5 item 11). Record the `liveDetailWrites=off` line.
10. OPERATOR opens `ZZTEST3`, selects the `CALCTEST` W-2, removes it with the screen's **Delete** button and confirms, and closes the client.
11. Snapshot `end.json` and compare `start.json` with `end.json`. Expected: no changes. Record the output. Then delete every snapshot from this stage.

If any dry run in item 8 returns something other than the brackets say, record it and go on with the rest; it is a finding, not a failure. If a call comes back with `dryRun: false` or a `snapshot` path, stop and tell the operator at once.

## Report format

Write one Markdown file, `lacerte-pc-phase-a-report.md`, and give it to the operator to paste back. Use exactly this shape:

```markdown
# Phase A report
PC: <Windows version> | Lacerte years installed: <...> | Tax year used: <yyyy>
MCP version installed: <...> | Agent: <which agent ran this> | Date: <...>

## Stage results
| Stage | Step | Result (PASS / FAIL / SKIPPED / DIFFERENT) | Notes |

## Verbatim output
### doctor (after install)
### sdk-inspect --factories
### doctor (after register)
### register status line
### map-diff compare
### map-diff record
### field dictionary entry
### lacerte_client_check (ZZTEST3, and ZZTEST1 / ZZTEST2 if present)
### each write response (dry run and real), field and detail
### detail-restore list / plan / apply
### Stage 6.5: compares, detail read, each dry run
### every error, with the command that caused it

## Observations
- DATA2 / DATA4 subclient id column:
- State column:
- Entity-name column per entity module:
- Detail Series present and row counts:
- Prefix / Suffix behaviour for a first and second W-2:
- client_list timing and client count:
- DATA6 before / after:
- Export options found:
- Field or code numbers visible in Lacerte's UI:

## Left on this PC
- Test client ZZTEST3 (state it was left in)
- ZZTEST1 and ZZTEST2 (SDK records; confirm they were not written to)
- liveDetailWrites setting
- Any files not cleaned up

## Anything that did not match this brief
```

Use DIFFERENT when a step worked but not the way this brief said to expect. Those are as important as failures.
