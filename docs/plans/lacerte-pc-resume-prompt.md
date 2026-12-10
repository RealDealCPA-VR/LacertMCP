# Resume prompt for the agent on the Lacerte PC (round 5: v0.2.15, Lacerte's data on the file server)

Paste everything below the line to the agent on the PC that has Lacerte installed. The round-4 prompt is in git history.

---

Your round-5 fix brief (Lacerte's data lives on a network share) is built into v0.2.15. I'm the operator and I'm at the keyboard.

**What changed in v0.2.15.** None of it has run against a real Lacerte; this run is the first check.

- **`lacerte-mcp data-root`** shows the server's data root next to the data folders Lacerte's own settings name, says whether they agree and which copy is older. `--from-lacerte` (or `--set <folder>`) changes the data root and restarts the server, without Administrator. It stores a mapped drive as its network path (`\\server\share\...`) and writes `LACERTE_ALLOW_UNC=1`, which now allows network paths **only under the data root**.
- **How it reads Lacerte's settings:** Intuit does not document this. It reads, never writes, the option files in `C:\Lacerte\25tax\OPTION25` (`OPT*.w5`, `OPMaster.w5`: sections `[IND]`, `[PAR]`, … key `1`), the option folder named in `C:\Lacerte\25tax\NetDir.w5`, and `%APPDATA%\Lacerte\w25tax.ini`. That layout comes from third-party sources: this run is its first check. `WTaxDBValidatorConfig.ini` is not used.
- **Installer:** without `-DataRoot` it uses the folder Lacerte's settings name, asks when that differs from the saved one, and stores the network path. New switch `-AllowSdkCreate` (off unless given; `-AllowSdkCreate:$false` turns it off).
- **`lacerte_set_context`** accepts a path on the mapped drive (`B:\...`) and uses its network form; network paths outside the data root are refused.
- **Doctor:** new rows "Lacerte data path" (red when the data root is not Lacerte's folder, or the share can't be opened) and "Endpoint access" (no key or token; per-device grants). **`/healthz`:** "Data root" (can the server open it, and how long after start it first answered), "Data folders", "Lacerte data path". The server checks them in the background, every 30 seconds.
- **`lacerte_list_datapaths`** has `configured`: Lacerte's own folders, with `underRoot`.
- **Reads time out:** a live read that takes over 120 s fails with `9206 DataReadTimeout` instead of hanging.

**Rules.** The brief: <https://raw.githubusercontent.com/RealDealCPA-VR/LacertMCP/master/docs/plans/lacerte-pc-phase-a-brief.md>. In short, plus what is new:

- Write only to the test client, `ZZTEST3` (and `ZZTEST4` only if step 9 creates it). Never write to `ZZTEST1` or `ZZTEST2`, and never write to, rename or delete a real client's return.
- No real client's name, SSN, EIN, address, amount or client number goes into the report, or into anything that leaves this PC. Folder paths and counts are fine. Don't commit, push or open an issue.
- Never set, reset, ask for or type the approval PIN. Don't run the installer with `-RequireApproval`; leave `-LiveDetailWrites` off until the brief's Stage 5 says otherwise.
- Never set `LACERTE_ALLOW_SDK_CREATE` and never pass `-AllowSdkCreate` yourself: step 9 is mine to decide and to run. Never call `lacerte_client_create` or `lacerte_client_create_bulk` without `dryRun: true`, except where a step says so.
- Never write, copy, move, rename or edit any of Lacerte's files: its data files, its option files (`OPT*.w5`, `OPMaster.w5`, `OPINDEX`, `NetDir.w5`), anything on the share or in `C:\Lacerte`. Don't delete or "sync" the old `C:\Lacerte` copy. Reading them is fine.
- Don't change code or work around a failure. Stop at every OPERATOR step and wait for me.

**Steps.**

1. Update, with nightly auto-update still off:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" update
   ```

   Record the whole output and the exit code. If it says there is nothing newer than v0.2.14, stop and tell me: the release isn't out yet.

2. Before changing anything, run `data-root --verbose` and record the whole output and the exit code:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" data-root --verbose
   ```

   Expected: "The MCP's data root: C:\Lacerte (install.json …)"; under "Lacerte's data folders", 2025 Individual (and any other modules) as network paths, "written as B:\…"; then "WRONG FOLDER: …", ideally with "is an older copy"; exit 1.

   OPERATOR opens Lacerte 2025 and reads its data path for each module listed (Settings > Options > Setup, Data Path, or wherever this Lacerte shows it), and tells you. Record whether each one matches the folder `data-root` listed. If `data-root` found nothing ("none found"), record its "looked in" list, the file names (names only) in `C:\Lacerte\25tax\OPTION25` and `C:\Lacerte\25tax`, and the text of `C:\Lacerte\25tax\NetDir.w5` if it exists (it holds a folder path, no client data). Then go on with step 3 and use `--set` in step 4.

3. Run `doctor`; record the "Lacerte data path" and "Endpoint access" rows in full, and the exit code. Expected: "Lacerte data path" red with the same finding as step 2; "Endpoint access" green, "no API key or token", with the devices that have a grant.

4. Fix the data root:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" data-root --from-lacerte
   ```

   If step 2 found nothing, use instead `data-root --set "<the folder above 25TAX that Lacerte shows, as I give it to you>"`. Record the whole output and the exit code. Expected: "Lacerte 2025 keeps its data under \\…", a mapped drive stored as its network path, "install.json: data root …", "Startup launcher: data root …" and "LACERTE_ALLOW_UNC=1 …", "Restarting the server …", "The server is running with the new data root", exit 0. Then record `data-root` again (no options). Expected: "OK: Lacerte 2025 keeps its data under the data root …", exit 0.

5. Run `setup` and `doctor`, and record both outputs and exit codes, plus `Invoke-WebRequest -UseBasicParsing http://localhost:8767/healthz` (status and JSON, names removed). Expected: `setup` ends with `Ready`; doctor's "Lacerte data path" is green; `/healthz` is 200 with "Data root", "Data folders" and "Lacerte data path" all `ok`.

6. Reads on the real data, module I, tax year 2025. Record shapes, counts and paths only, no client data:

   - `lacerte_list_datapaths`: `root`, `count`, the `configured` entries (`path`, `underRoot`), `hint`. Expected: every `underRoot: true`, `hint` null.
   - `lacerte_set_context` with the 2025 IDATA path from `rows`. Then again with the same folder written with the drive letter (`B:\…\25TAX\IDATA`): expected accepted, and the response (and `lacerte_session_status`) shows the network path. Then a path outside the data root, `C:\Lacerte\25Tax\IData`: expected `9013` "outside LACERTE_DATA_ROOT". Set the context back to the network IDATA path.
   - `lacerte_client_list`: the number of clients only. OPERATOR says how many clients Lacerte 2025 Individual lists; record both numbers.
   - `lacerte_client_find` with last name `McpClient`. Expected: `ZZTEST3` found. Record whether `ZZTEST1` or `ZZTEST2` come back (expected: neither, as they were created in the old `C:\Lacerte` copy).
   - `lacerte_client_check` for `ZZTEST3`: record the response in full (column names and counts only).

7. Reads and writes while Lacerte is open (locking and speed over the share). OPERATOR opens `ZZTEST3` in Lacerte 2025 and leaves it open; if another workstation can open Lacerte too, OPERATOR opens any client there as well. Then:

   - `lacerte_client_list` and `lacerte_client_read` for `ZZTEST3`: record how long each took (seconds, roughly) and the result shape. Expected: no `9206 DataReadTimeout`.
   - Continue with the brief at Stage 4 item 4 (`lacerte_field_access_map`), then its field write to `ZZTEST3`, while `ZZTEST3` is open in Lacerte. Record the full write response (expected `verified: true`, or a clear error). OPERATOR closes `ZZTEST3` in Lacerte, reopens it and says whether the value shows; then the same write again with `ZZTEST3` closed, and record it.

8. OPERATOR restarts Windows and signs in again; wait 90 seconds and touch nothing. Then, before any other command, record `/healthz` (status and JSON, names removed). Expected: 200, "Data root" `ok` (it may say how long after start the share first answered), "Lacerte data path" `ok`. If "Data root" is `bad`, record its summary, wait 2 minutes and record `/healthz` again.

9. The SDK create retest, against Lacerte's real data folder. **OPERATOR decides whether to run it**; if I say no, record "skipped by the operator" and go to step 10. If I say yes:

   1. OPERATOR, in the unzipped v0.2.15 release folder, PowerShell as Administrator: `powershell -ExecutionPolicy Bypass -File .\install-http.ps1 -AllowSdkCreate`, then `lacerte-mcp setup` in a normal PowerShell. Record the installer's summary lines ("Data root: …", "SDK client creates: ON …").
   2. `lacerte_client_create` with `dryRun: true`: client ID `ZZTEST4`, tax type Individual, first name `Test`, last name `McpCreate`, a placeholder email. Expected `statusName: "Success"`, `dryRun: true`.
   3. The same call once for real (no `dryRun`). Record the full response (expected `confirmedInLacerte: false`, a `warning`, `checks`). Never repeat it, whatever it returns.
   4. OPERATOR, in Lacerte 2025 (close and reopen the client list or Lacerte first): is `ZZTEST4` listed, and does it open? Record exactly what Lacerte shows or says.
   5. `lacerte_client_check` for `ZZTEST4`; record it in full.
   6. OPERATOR turns creates off again at once: `install-http.ps1 -AllowSdkCreate:$false` (as Administrator, from the release folder), then `lacerte-mcp setup`. Then `lacerte_client_create` for real with client ID `ZZGATE1`, tax type Individual, a first name of 60 letters `X`, last name `Gate`, a placeholder email. Expected `9025 ClientCreateDisabled` (it cannot create anything: the refusal comes first, and the 60-character name is rejected before Lacerte). If it returns anything else, record it and stop.

10. Continue with the brief at Stage 5 (map-diff and the detail write, on `ZZTEST3`) and Stage 6, in order.

**Report.** Add a new run section at the top of `lacerte-pc-phase-a-report.md`, numbered after your last one and in the same shape as the earlier runs, and keep the earlier runs as they are. For each step give the result, and say plainly where something did not match the "Expected" line. Say in particular: whether the folders `data-root` read from Lacerte's settings are the ones Lacerte shows (step 2), and, if step 9 ran, whether `ZZTEST4` shows in Lacerte.
