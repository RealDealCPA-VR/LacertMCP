# Resume prompt for the agent on the Lacerte PC (round 7: v0.2.17, map-diff on a real entry, Lacerte holding the data file)

Paste everything below the line to the agent on the PC that has Lacerte installed. The round-6 prompt is in git history.

---

Your round-7 fix brief is built into v0.2.17. I'm the operator and I'm at the keyboard.

**What changed in v0.2.17.** None of it has run against a real Lacerte; this run is the first check.

- **map-diff record handles a real entry.** It leaves out, by itself:
  - Lacerte's bookkeeping row, Series 95 Code 799;
  - Lacerte's detail-row copy of the field: Series 1 with Code `1000100000 + n` for DATA1 `C1_n` (so `C1_2` is `1000100002`), or a row with exactly the field's new text;
  - the name columns Lacerte fills in (Individual `C1_22`, `C1_37`).

  `--ignore` now also takes a detail row as `series:code` (e.g. `95:799`, or `95:*`). An ignored column's copy is left out with it. When `record` refuses, it names the `--ignore` values that would leave the rest out. `compare` lists everything left out, with the reason. Your kept v0.2.16 snapshots can be used as they are.
- **Lacerte holding the data file.** While Lacerte (`W25TAX.EXE`) runs on this PC, the server first tries a one-row read (15 s at most). If that gets no answer, it returns `9207 DataHeldByLacerte` ("Lacerte is holding the data file") instead of waiting 120 s. A folder that still has a read waiting fails at once.
- **`lacerte-mcp lock-check`** (read-only) records what holds the file:
  - the Lacerte programs running on this PC;
  - the `PTDATA*` files and any SQLite side files (`-journal`, `-wal`, `-shm`) in the folder Lacerte uses;
  - whether `PTDATAI25.db` opens for reading alongside Lacerte, with its SQLite header;
  - how long a one-row read takes.
- **Doctor** has a new row, "Lacerte open on this PC". When Lacerte is running, the row tries a one-row read.
- **Why the server stopped** goes into the activity log and `%APPDATA%\lacerte-mcp\server-run.json`. `update`, `data-root` and the installer leave a note saying they stopped it.

**Rules.** The brief: <https://raw.githubusercontent.com/RealDealCPA-VR/LacertMCP/master/docs/plans/lacerte-pc-phase-a-brief.md>. In short, plus what is new:

- **Test client only.**
  - Write only to `ZZTEST3`. Never write to `ZZTEST1` or `ZZTEST2`.
  - Never write to, rename or delete a real client's return.
- **Client data stays on this PC.**
  - No real client's name, SSN, EIN, address, amount or client number goes into the report, or into anything that leaves this PC. Folder paths and counts are fine.
  - Write `<share>` for the file server's name. Leave out the firm's client count; "matches Lacerte" is enough.
  - Don't commit, push or open an issue.
- **Approval PIN and installer switches.**
  - Never set, reset, ask for or type the approval PIN.
  - Don't run the installer with `-RequireApproval` or `-AllowSdkCreate`.
  - Never set `LACERTE_ALLOW_SDK_CREATE`.
  - Never call a create tool without `dryRun: true`.
- **Lacerte's files.**
  - Never write, copy, move, rename or delete any of Lacerte's files. That covers its data files (`PTDATA*.db` and anything next to them), option files, `.ini` files and lock files (`*.IL5`, even a stale one). Reading them is fine.
  - If something looks stuck, tell me. I close Lacerte or the client; you never touch the files.
- **When Lacerte holds the file.** If a tool returns `9207`, record it, and I close Lacerte on this PC; then retry once. Never retry in a loop.
- **Failures.**
  - Don't change code or work around a failure.
  - Stop at every OPERATOR step and wait for me.

**Steps.** OPERATOR keeps Lacerte **closed** on this PC unless a step says otherwise.

1. Update, with nightly auto-update still off:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" update
   ```

   Record the whole output and the exit code. If it says there is nothing newer than v0.2.16, stop and tell me.

2. Set both data roots (carried over from round 6):

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" data-root --from-lacerte
   ```

   Record the output and exit code. Expected:
   - "keeps its return types in more than one place".
   - Both roots (`<share>…;C:\LACERTE`) in install.json and the launcher.
   - A restart. Exit 0.

   Then run `doctor` and record it. Expected: no red, and "Lacerte open on this PC: no".

   Then record the activity log's newest entries. Use the control page, or `Get-Content "$env:APPDATA\lacerte-mcp\activity.jsonl" -Tail 8`, and remove anything that names a client or device. Expected: "The server had been stopped by lacerte-mcp data-root (a new data root)", then "Lacerte MCP started".

3. Find what holds the data file. Run this command in each state below:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" lock-check
   ```

   For each state, record the whole output (replace the server name with `<share>`), the exit code, and the state's letter.

   - **a.** Lacerte closed.
   - **b.** OPERATOR opens Lacerte 2025 and leaves it at the client list, touching nothing; wait 1 minute.
   - **c.** OPERATOR opens `ZZTEST3` and leaves it open, typing nothing.
   - **d.** OPERATOR closes `ZZTEST3` (back at the client list).
   - **e.** OPERATOR opens `ZZTEST3`, types one character into a note field and deletes it again, then closes the client so Lacerte saves. Lacerte stays open at the client list.
   - **f.** OPERATOR closes Lacerte.

   In the first state where the read hangs (exit 1, "Result: Lacerte is holding the data file"), before going on:

   1. Call `lacerte_client_list`. Expected: `9207 DataHeldByLacerte` in about 15–20 s, naming `W25TAX`. Record the response and how long it took.
   2. Call it again. Expected: `9207` at once, "An earlier read … has been waiting".
   3. Run `doctor`. Record the "Lacerte open on this PC" row. Expected: yellow, "Lacerte is holding the data file".

   Then continue through the remaining states. In state **f**, `lacerte_client_list` works again within a minute; record how long it took.

   If `lock-check` shows no Lacerte program while Lacerte is open, record the program's name from Task Manager (Details tab). The check depends on that name.

4. Record the first-name entry with the kept v0.2.16 snapshots (the before and after files of the entry on `ZZTEST3`). Use the first name that was typed then as `<name>`.

   1. Without `--ignore`:

      ```powershell
      & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" map-diff record --before "<before file>" --after "<after file>" --id 1040.taxpayer_first_name --concept "Taxpayer first name" --form 1040 --expect "<name>" --screen "1 - Client Information" --label "Taxpayer first name"
      ```

      Expected:
      - Exit 1. The output shows `C1_2` with "(Lacerte's copy as a detail row: Series 1 … Code 1000100002 …)" and `C1_42: 0 -> 1`.
      - A "Left out" list: `C1_22` and `C1_37` ("Lacerte fills it in from the name fields"), Series 95 Code 799 ("Lacerte's own bookkeeping"), and Series 1 Code 1000100042.
      - The last line suggests `--ignore C1_42`.

      Record the output.
   2. The same command with `--ignore C1_42` added. Expected:
      - Exit 0.
      - "added '1040.taxpayer_first_name' -> DATA1 C1_2".
      - `Lacerte: screen "1 - Client Information", label "Taxpayer first name", holds N characters`, and "Lacerte also keeps it as detail row …".

      Record the output, including N.
   3. Call `lacerte_reload_schema`, then `lacerte_field_access_map` (module I, table 1, 2025). Expected: `C1_2` in `writable`, with its screen, label and `maxLength` N in `lacerteFields`.

5. Writes to `C1_2` on `ZZTEST3` (Lacerte closed):

   1. A dry run with a value of N+1 letters (e.g. `Zq` followed by `x`s). Expected: `9027 ValueTooLong` with `maxLength` N.
   2. A real write of `Zqtest`, with an `idempotencyKey`. Expected: `verified: true`, with `lacerteField` naming the screen and label. Record the full response.
   3. OPERATOR opens Lacerte, opens `ZZTEST3` and checks "1 - Client Information": does the taxpayer first name show `Zqtest`? **Leave the client open.**
   4. With `ZZTEST3` open: a dry-run write of `Zqtwo`. Expected: `9028 ClientOpenInLacerte` naming `ZZTEST3.IL5`. If it returns `9207` instead, record that.
   5. OPERATOR closes `ZZTEST3` and Lacerte. Then a real write of the first name as it was before this run (`<name>`). Expected: `verified: true`.

6. OPERATOR restarts Windows and signs in; wait 90 seconds. Then record the activity log's newest entries, names removed. Expected: one of these, then "Lacerte MCP started":
   - "Server stopping: Windows is shutting down or restarting";
   - "The server had stopped without recording why", with when it was last seen.

   Also record `/healthz` (status and JSON, names removed).

7. Continue with the brief at Stage 5, the detail write on `ZZTEST3`, and then Stage 6, in order. Live detail writes stay off unless the brief's checks have passed.

**Report.** Add a new run section at the top of `lacerte-pc-phase-a-report.md`. Number it after your last one and use the same shape as the earlier runs; keep the earlier runs as they are. For each step give the result, and say plainly where something did not match the "Expected" line. Say in particular:
- in which `lock-check` states the read hung (step 3), and what `lock-check` showed about `PTDATAI25.db` in those states compared with the others: whether it opened, its journal mode and change counter, and any side files;
- whether `record` accepted the first-name entry, and the width it recorded (step 4);
- whether the write was verified and visible in Lacerte (step 5);
- what the activity log said about each stop (steps 2 and 6).
