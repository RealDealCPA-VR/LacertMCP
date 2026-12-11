# Resume prompt for the agent on the Lacerte PC (round 8: v0.2.18, record the W-2 wages, finish Stage 5, retest the lock)

Paste everything below the line to the agent on the PC that has Lacerte installed. Earlier rounds' prompts are in git history.

---

Your fix brief from the 2026-12-11 run is built into v0.2.18. I'm the operator and I'm at the keyboard.

**What changed in v0.2.18.** None of it has run against a real Lacerte; this run is the first check.

- **`map-diff record --code`.** When one entry changes several detail rows, `--code <series>:<code>` (e.g. `--code 11:3`) records the row you typed the value in. The other changes are listed as "Also changed by this entry" and not recorded. When `record` refuses, it names the `--code` values of the rows that hold `--expect`.
- **Left out by themselves:**
  - Lacerte's save counter: Series 95 Code 798 and Series 1 Code 1000110084.
  - The checksum: Series 1 Code 1000110082.
  - `C1_42`, next to the Series 95 Code 799 row, `C1_22` and `C1_37` that were already left out.
- **The first-name entry ships in the release** (`1040.taxpayer_first_name`, DATA1 `C1_2`, TY2025, 20 characters), as `record` wrote it here except that `verifiedOn` no longer names this PC. `update` reports that the release now ships this PC's entry.
- **`field-access list`** uses the server's own lookup. That is the base map, the year's overlay and the fields recorded with `map-diff`. It marks which fields can be written.
- **MCP connections:**
  - An idle connection is kept 24 hours (it was 60 minutes).
  - A call on a closed connection gets "Session not found" with the reason and what to do.
- **`update` prints a "Note, data root" line** when the server's data root leaves out folders Lacerte uses.

**Rules.** The brief: <https://raw.githubusercontent.com/RealDealCPA-VR/LacertMCP/master/docs/plans/lacerte-pc-phase-a-brief.md>. Read its new "Hands-off runs" section if you drive Lacerte's screens yourself. In short:

- **Test client only.**
  - Write only to `ZZTEST3`. Never write to `ZZTEST1` or `ZZTEST2`.
  - Never write to, rename or delete a real client's return.
- **Client data stays on this PC.**
  - No real client's name, SSN, EIN, address, amount or client number goes into the report, or into anything that leaves this PC. Folder paths and counts are fine.
  - Write `<share>` for the file server's name. Leave out the firm's client count.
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

1. Update, with nightly auto-update still off:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" update
   ```

   Record the whole output and the exit code. Expected: "Updated v0.2.17 -> v0.2.18".
   - Expected about the dictionary: "1 of this PC's dictionary entry is now shipped by the release", plus "Kept …" for any other entries recorded here.
   - If a "Conflict" line appears, record it word for word.
   - If a "Note, data root" line appears, record it and leave the data root as it is. I decide separately whether the other return types are needed.

2. Check that the CLI and the server agree.
   1. Run:

      ```powershell
      & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" field-access list --module I --table 1 --year 2025
      ```

      Expected: a `C1_2` line with `effective=ReadWrite` and `writable: screen "1 - Client Information", label "Taxpayer first name", 20 characters`, and a last line `# 1 field(s) can be written here: C1_2.` (or more, if more were recorded).
   2. Call `lacerte_field_access_map` (module I, table 1, 2025) and compare its `writable` list with the CLI's.
   3. Record both, and say plainly whether they agree.

3. Record the W-2 wages with the snapshots from the 2026-12-11 run (Stage 5.1–5.3, before and after the W-2 entry).
   - If those files are gone, redo Stage 5.1–5.3 of the brief first.
   - OPERATOR presses F1 in the Wages field on the W-2 screen. Record what Help shows (expected "Screen 10; Code 3"), and the screen's title and the field's label as Lacerte shows them.

   1. Without `--code`:

      ```powershell
      & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" map-diff record --before "<before file>" --after "<after file>" --id 1040.w2.wages --concept "W-2 box 1 wages" --form W-2 --line 1 --expect 123457 --screen "<screen title>" --label "<field label>"
      ```

      Expected:
      - Exit 1, naming `--code 11:3, --code 11:5, --code 11:7`.
      - No `--ignore` suggestion.
      - A "Left out" list holding Series 95 Codes 798 and 799, and Series 1 Codes 1000110082 and 1000110084.

      Record the output.
   2. The same command with `--code 11:3` added. If F1 or the compare output point to a different row, use that series and code, and say why. Expected:
      - Exit 0, "added '1040.w2.wages' -> detail Series 11 Code 3 Prefix 1 Suffix 1000".
      - "Also changed by this entry (--code 11:3; not recorded)" listing codes 5, 6, 7, 8, 800, 810 and 850.

      Record the output.
   3. If the first-name snapshots from the v0.2.16 run are still on this PC, run their `record` again without `--ignore`, with the same `--id`, `--screen`, `--label` and `--expect` as before. Expected:
      - Exit 0, "updated '1040.taxpayer_first_name'".
      - `C1_42` in the "Left out" list as "a flag Lacerte sets by itself".

      If the files are gone, skip this and say so.
   4. Call `lacerte_reload_schema`, then `lacerte_field_dictionary(module: "I")`. Record both entries.

4. Continue the brief's Stage 5 from step 5. That covers live detail writes on, the detail write to `ZZTEST3`, the replay, `detail-restore`, and live detail writes off again. Follow the brief's stop rules. In step 7, use the Series, Code, Prefix and Suffix from the `1040.w2.wages` entry.

5. Retest the lock. Lacerte open, reading `ZZTEST3`.
   1. **a.** OPERATOR opens Lacerte 2025 and leaves it at the client list, with no client open.
   2. **b.** OPERATOR opens a client other than `ZZTEST3`, and closes it again after this case without changing anything. Use a test client if Lacerte lists one; a real client is fine to open and close without changes.
   3. **c.** OPERATOR opens `ZZTEST3`.

   In each case:
   1. Call `lacerte_table_read` (table 1, client `ZZTEST3`) and record the time it took and the result (status and error code only, no values).
   2. Run `lacerte-mcp lock-check` and record its exit code, the read time and the result line.

   In case **c**, also make a dry-run `lacerte_field_write` to `C1_2` on `ZZTEST3`. Expected: `9028 ClientOpenInLacerte`.

   OPERATOR closes the client and Lacerte afterwards. Report a small table: case, read time, result, lock-check result.

6. Connections.
   - If any call during this run failed with "Session not found", record the whole message (it now says why).
   - At the end, if the agent has been idle for more than an hour at some point, say whether calls still worked afterwards.

7. Print to PDF (lower priority, read-only; skip if time is short). Find out where Lacerte writes a return as a file, without changing any Lacerte setting.
   1. Read `%APPDATA%\Lacerte\w25tax.ini` and record the `[PDF]` section's `PDFFolder=` value (a path only).
   2. OPERATOR, from the client list with no return open, selects `ZZTEST3` and tries Client > Export > Export to File…. What does it offer, does it ask for a folder, and what file appears where?
   3. OPERATOR opens `ZZTEST3`, lets Lacerte calculate the return, then Print > Tax Return… with only File (PDF) ticked. Does a PDF appear in `PDFFolder`, in Documents, or next to the data? Does Lacerte ask for a Save As? Record the menu path and the dialogs (no client data).
   4. Delete any PDF or export file of `ZZTEST3` this step made, once it is recorded. Never delete anything Lacerte made before this run.

**Report.** Add a new run section at the top of `lacerte-pc-phase-a-report.md`. Number it after your last one and use the same shape as the earlier runs; keep the earlier runs as they are. For each step give the result, and say plainly where something did not match the "Expected" line. Say in particular:
- whether `field-access list` and the server agree (step 2);
- whether `record --code` accepted the W-2 wages, and what F1 showed (step 3);
- how far Stage 5 got (step 4);
- the lock table (step 5);
- where Lacerte wrote the PDF or export, if anywhere (step 7).
