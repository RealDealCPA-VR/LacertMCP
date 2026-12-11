# Resume prompt for the agent on the Lacerte PC (round 12: v0.2.22, the undo again, brief Stage 5.10–5.11)

Paste everything below the line to the agent on the PC that has Lacerte installed. Earlier rounds' prompts are in git history.

---

Your four items from the v0.2.21 run are built into v0.2.22. I'm the operator and I'm at the keyboard. As far as I know the PC is as you left it: live detail writes on, `ZZTEST3` holding the hand-entered W-2 and the MCP's W-2 #2 (the DELETE removed nothing), its journal `%APPDATA%\lacerte-mcp\detail-snapshots\20261211-114057-I25-ZZTEST3.journal.jsonl`, and your MCP context set read-only. If any of that is not so, tell me before step 1.

**What changed in v0.2.22.** None of it has run against a real Lacerte; this run is the first check.

- **The DELETE** matches the way the driver stores the row: a blank text column as `(CityAbbr = '' OR CityAbbr IS NULL)`, and the amount within half a cent (`Amount >= 2345.665 AND Amount <= 2345.675`). Before deleting, `apply` runs `SELECT COUNT(*)` with exactly the same conditions and prints it. It deletes only when the driver's count equals the number of copies it expects; otherwise it stops with nothing changed.
- **No more waiting on a sign-in window.**
  - `map-diff snapshot`, `detail-restore plan` and `apply` run each read under a watch. If the Lacerte driver opens a window in the CLI (its Intuit sign-in), the command stops at once with "STOPPED: not signed in" (exit 4), and the window closes with it.
  - A read with no answer after 120 s stops too (exit 5), naming any sign-in window open on the desktop. `LACERTE_CLI_READ_SECONDS` changes the limit; 0 means none.
  - The DELETE / INSERT worker answers "Not signed in" the same way.
  - `detail-restore list` only reads files in the backup folder. It can't open a sign-in window: one seen while it ran came from somewhere else.
- **The server's sign-in.** The server marks itself signed out only when a sign-in attempt fails or times out, or 24 hours after its last sign-in. A sign-in attempt runs at a server start, on Reconnect or Sign in on the control page, and after the `lacerte-mcp login` the server opens on the desktop by itself, every 30 minutes, while it has no live sign-in. Nothing in the server watches Lacerte. My reading of 12:48 is in the next bullet. Step 2 checks it against the activity log, and from v0.2.22 the log also records Lacerte opening and closing on this PC.
- **My reading of 12:48** (not confirmed): the server and the CLI's reads ride the Intuit sign-in that was live on this PC; closing Lacerte ended it. The server then found out at its next sign-in attempt. The window you saw was most likely the CLI's own ODBC driver asking for a sign-in (`plan`), or the `lacerte-mcp login` the server opens by itself.
- **The installer** refuses to install an older release over a newer install (`-AllowDowngrade` to do it on purpose). Brief steps 5 and 11 now download the installed version's zip and call its `install-http.ps1` by full path with `&`.
- Not in this release: W-2 codes 5 and 7.

**Rules.** The brief: <https://raw.githubusercontent.com/RealDealCPA-VR/LacertMCP/master/docs/plans/lacerte-pc-phase-a-brief.md>. Its "Hands-off runs" section applies if you drive Lacerte's screens yourself. In short:

- **Test client only.**
  - Write only to `ZZTEST3`. Never write to `ZZTEST1` or `ZZTEST2`.
  - Never write to, rename or delete a real client's return.
- **Client data stays on this PC.**
  - No real client's name, SSN, EIN, address, amount or client number goes into the report, or into anything that leaves this PC. Folder paths and counts are fine.
  - Write `<share>` for the file server's name. Leave out the firm's client count and this PC's name.
  - Don't commit, push or open an issue.
- **Approval PIN and installer switches.**
  - Never set, reset, ask for or type the approval PIN.
  - Don't run the installer with `-RequireApproval` or `-AllowSdkCreate`.
  - Never set `LACERTE_ALLOW_SDK_CREATE`.
  - Never call a create tool without `dryRun: true`.
- **Lacerte's files.**
  - Never write, copy, move, rename or delete any of Lacerte's files. That covers its data files (`PTDATA*.db` and anything next to them), option files, `.ini` files and lock files (`*.IL5`, even a stale one). Reading them is fine.
  - If something looks stuck, tell me. I close Lacerte or the client; you never touch the files.
- **Failures.**
  - A `9207` means: record it, and I close Lacerte. Never retry in a loop.
  - Don't change code or work around a failure.
  - Stop at every OPERATOR step and wait for me.

**Steps.**

1. Sign-in first. Open the control page and record the "Lacerte sign-in" row. If it does not say "Signed in", OPERATOR runs `& "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" login` in a normal PowerShell window and finishes the Intuit window; record the row again. Keep Lacerte open (at the client list) from here to the end of step 4.

2. The 12:48 evidence, read-only. From `%APPDATA%\lacerte-mcp\activity.jsonl`, record every `"system"` entry (time, title, detail) from the v0.2.21 run, from the update until you stopped. Those entries are about the server, not client data. Say in particular:
   - whether the server restarted between 12:40 and 13:30 ("Server stopping", "The server had stopped…", "Lacerte MCP started");
   - which sign-in entries appear and when ("Signed in to Lacerte", "No live Intuit sign-in…", "Lacerte sign-in failed", "No live Intuit sign-in: opened the sign-in window on this PC", "Reconnected…").
   Also record `%APPDATA%\lacerte-mcp\server-run.json` as it is now.

3. Update:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" update
   ```

   Record the whole output and the exit code. Expected: "Updated v0.2.21 -> v0.2.22", and this PC's `1040.w2.wages` kept. Then record the "Lacerte sign-in" row again (the update restarts the server, which signs in again).

4. Brief Stage 5.10, the undo, with Lacerte open and `ZZTEST3` closed. In a normal PowerShell window:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" detail-restore plan --journal "$env:APPDATA\lacerte-mcp\detail-snapshots\20261211-114057-I25-ZZTEST3.journal.jsonl"
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" detail-restore apply --journal "$env:APPDATA\lacerte-mcp\detail-snapshots\20261211-114057-I25-ZZTEST3.journal.jsonl" --confirm
   ```

   Record both outputs whole, and the exit codes. Expected from `apply`:
   - `COUNT: SELECT COUNT(*) FROM [ZZTEST3-Detail] WHERE Series = 11 AND Prefix = 2 AND Code = 3 AND Suffix = 1000 AND StateAbbr = 'US' AND (CityAbbr = '' OR CityAbbr IS NULL) … AND Amount >= 2345.665 AND Amount <= 2345.675 AND Description = 'MCP TEST'`;
   - "the driver counts 1 matching row(s); 1 expected.";
   - "the DELETE ran (rows affected: 1) in … s";
   - "removed and verified", exit 0.

   If it stops, record everything and don't retry, except: a "STOPPED: not signed in" means OPERATOR signs in (step 1) and you run `apply` once more. A count of 0 means the driver still doesn't match the row. Then OPERATOR removes W-2 #2 (wages 2,345.67, "MCP TEST") by hand in Lacerte and closes the client. Run `detail-restore plan` (expected: the row is already gone) and `apply --confirm` (it records that).

   Then OPERATOR opens `ZZTEST3`: only the hand-entered W-2 is left, and total wages are back to 123,457. OPERATOR closes the client.

5. Closing Lacerte and the sign-in: an experiment to settle the 12:48 question.
   1. Record the "Lacerte sign-in" row and the time. OPERATOR exits Lacerte completely and tells you the time.
   2. Wait 60 s. Record the "Lacerte sign-in" row and the newest `activity.jsonl` entries (expected: "Lacerte closed on this PC").
   3. Run `detail-restore plan` on the same journal and record the output, exit code and how long it took. Expected: either it reads (the sign-in survived), or "STOPPED: not signed in" within a few seconds (exit 4). It must not wait.
   4. Press Reconnect on the control page and record the result and the "Lacerte sign-in" row.
   5. OPERATOR signs in again if needed (step 1) and reopens Lacerte.

6. Brief step 11: OPERATOR turns live detail writes off with the installed version's installer by its full path, in an Administrator PowerShell window:

   ```powershell
   $v = (Get-Item "$env:LOCALAPPDATA\LacertMCP\server\LacertMCP.Server.exe").VersionInfo.ProductVersion -replace '[+ ].*$', ''
   $dir = Join-Path $env:TEMP "LacertMCP-v$v"
   Invoke-WebRequest "https://github.com/RealDealCPA-VR/LacertMCP/releases/download/v$v/LacertMCP-v$v.zip" -OutFile "$dir.zip"
   Expand-Archive "$dir.zip" -DestinationPath $dir -Force
   Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force
   & "$dir\install-http.ps1" -LiveDetailWrites:$false
   ```

   Record `$v` (expected 0.2.22) and the output. Then `server-run.json`'s `settings` must say `liveDetailWrites=off`. Your context stays read-only. Delete the zip, `$dir`, and anything in your scratch folder.

**Report.** Add a new run section at the top of `lacerte-pc-phase-a-report.md`. Number it after your last one and use the same shape as the earlier runs; keep the earlier runs as they are. For each step give the result, and say plainly where something did not match the "Expected" line. Say in particular:
- the activity entries around 12:48 (step 2) and what step 5 showed: did closing Lacerte end the sign-in, and did `plan` stop at once or read;
- the COUNT line and the driver's count (step 4), and whether the DELETE removed the row;
- any window that opened, with its title, and which command was running.
