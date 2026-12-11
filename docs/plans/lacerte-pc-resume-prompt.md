# Resume prompt for the agent on the Lacerte PC (round 10: v0.2.20, retry Stage 5.7 with one key)

Paste everything below the line to the agent on the PC that has Lacerte installed. Earlier rounds' prompts are in git history.

---

Your fix brief from the v0.2.19 run (Stage 5.7 stopped on a 9102) is built into v0.2.20. I'm the operator and I'm at the keyboard. The PC is as you left it: v0.2.19, live detail writes on, `1040.w2.wages` with no prefix (after the `record --replace`), `ZZTEST3` holding the one hand-entered W-2, and your MCP context set read-only.

**What changed in v0.2.20.** None of it has run against a real Lacerte; this run is the first check.

- **A dry run no longer uses up the idempotency key.** A dry run is not stored in the idempotency cache, so the real call with the same key and arguments writes the row. A real write still replays under its key, and a real write with different arguments under a used key is still refused with `9102` before anything is written. The brief's step 7 now says to use one key for both calls, and when a `9102` allows one retry with a new key.
- **The server reads a recorded detail entry for every instance.** A `map-diff record` detail entry that still lists a Prefix (as v0.2.18's update left `1040.w2.wages` here) is read without it, whichever CLI ran the update. A hand-written entry keeps its Prefix. Your entry has no prefix already, so nothing changes here.
- **`map-diff record` retries a locked dictionary file.** When the file is held for a moment (the server reloading it, or an antivirus scan), `record` tries 5 times over about 3 seconds. If it is still held, it prints "Could not write … Nothing was changed: run the same command again." and exits 1, with no stack trace.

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

1. Update, with nightly auto-update still off:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" update
   ```

   Record the whole output and the exit code. Expected: "Updated v0.2.19 -> v0.2.20", and the dictionary lines keeping this PC's `1040.w2.wages`. No "Now for every instance" line (the entry has no prefix). If a "Conflict" line appears, record it word for word.

2. Check the update kept live detail writes on: read the `settings` value in `%APPDATA%\lacerte-mcp\server-run.json`. It should contain `liveDetailWrites=on`. If it says `off`, stop and tell me.

3. Check the entry: call `lacerte_reload_schema`, then `lacerte_field_dictionary(module: "I")`. Record the `1040.w2.wages` entry. Expected: Series 11, Code 3, Suffix 1000, and **no** `prefix`.

4. Finish the brief's Stage 5 from step 7.
   1. Your context is read-only. Call `lacerte_set_context` again for `ZZTEST3`'s Individual folder and year, with `readOnly: false`.
   2. Record `lacerte_detail_read` for `ZZTEST3`: the number of rows (92 at the end of the last run) and the Series 11 rows.
   3. Brief step 7: `lacerte_detail_write` to `ZZTEST3` as a **second W-2**:
      - Series 11, Code 3, **Prefix 2**, Suffix 1000, State `US`;
      - amount `2345.67`, description `MCP TEST`;
      - `idempotencyKey: "phase-a-5.7-r10"` (a new key; use it for both calls).

      Send it with `dryRun: true` first, then the same call with `dryRun: false`. Record both responses in full. Expected: the dry run succeeds and writes nothing; the real call returns `verified: true` and a `snapshot` path.
   4. Continue with brief steps 8 (OPERATOR checks the second W-2 in Lacerte, and that the first is unchanged), 9 (the same real call again with the same key: a replay, no new row) and 10 (`detail-restore list` / `plan` / `apply`; OPERATOR confirms only the hand-entered W-2 is left).
   5. Brief step 11: OPERATOR re-runs the installer with `-LiveDetailWrites:$false`. Then read `server-run.json` again: `liveDetailWrites=off`.
   6. Call `lacerte_set_context` with `readOnly: true` again.

   Follow the brief's stop rules. If the real call fails or returns `9022 WriteNotVerified`, record the whole response and have OPERATOR check in Lacerte whether a row landed anyway; do not retry with a new key. If it returns `9102`, nothing was written: follow the brief's one-retry rule (check the row count is unchanged, then once more with a new key, dry run then real under that key).

5. Only if the earlier runs didn't get to them, do these too. They are read-only; skip them if time is short.
   - **The lock retest.** Read `ZZTEST3` (`lacerte_table_read`, table 1) and run `lacerte-mcp lock-check` with Lacerte (a) at the client list, (b) on another client (opened and closed without changes), and (c) on `ZZTEST3`. Report a table: case, read time, result, lock-check result.
   - **Print to PDF.** Record `PDFFolder=` from the `[PDF]` section of `%APPDATA%\Lacerte\w25tax.ini`, without changing anything. Then OPERATOR tries:
     - Client > Export > Export to File… from the client list, with no return open;
     - Print > Tax Return… with only File (PDF) ticked, after Lacerte has calculated `ZZTEST3`.

     Report where a file appeared, if anywhere, and which dialogs came up. Delete any `ZZTEST3` file this made, once it is recorded.

**Report.** Add a new run section at the top of `lacerte-pc-phase-a-report.md`. Number it after your last one and use the same shape as the earlier runs; keep the earlier runs as they are. For each step give the result, and say plainly where something did not match the "Expected" line. Say in particular:
- the update output (step 1) and the entry (step 3);
- whether the dry run and the real call under one key both went through (step 4.3);
- how Stage 5 went from step 8 to 11 (step 4).
