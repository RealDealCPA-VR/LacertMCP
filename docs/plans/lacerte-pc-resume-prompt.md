# Resume prompt for the agent on the Lacerte PC (round 9: v0.2.19, retry Stage 5.7 as a second W-2)

Paste everything below the line to the agent on the PC that has Lacerte installed. Earlier rounds' prompts are in git history.

---

Your fix brief from the v0.2.18 run (Stage 5.7 refused with 9012) is built into v0.2.19. I'm the operator and I'm at the keyboard. The PC is as you left it: v0.2.18, live detail writes on, `ZZTEST3` holding the one hand-entered W-2, and your MCP context set read-only.

**What changed in v0.2.19.** None of it has run against a real Lacerte; this run is the first check.

- **The Prefix is the form's instance number.**
  - `map-diff record` no longer stores the Prefix of the row typed. A detail entry then applies to every instance of the form: Prefix 1 is the first W-2, Prefix 2 a second one.
  - `update` drops the Prefix from detail entries that `record` wrote before v0.2.19. That fixes `1040.w2.wages` here. The update output says so: "Now for every instance of the form: 1040.w2.wages (was Prefix 1)".
- **The 9012 for a detail row** now says the same thing in `userMessage`, `remediation` and `context.reason`:
  - the row must be in the verified field dictionary;
  - which entry nearly matched, and why it didn't;
  - `map-diff record` adds a code;
  - `field-access set` does not apply to detail rows.
- **The startup settings are kept.** The banner line (`liveDetailWrites=`, `requireApproval=`, `sdkCreate=` and the rest) is now also written in two places:
  - the `settings` value in `%APPDATA%\lacerte-mcp\server-run.json`;
  - the detail of the "Lacerte MCP started" entry in `%APPDATA%\lacerte-mcp\activity.jsonl`.
- **`/healthz` "Writable fields"** counts the mapped detail codes too, and says whether live detail writes are on.
- **`update --schedule off`** with no scheduled task says there is nothing to remove, and exits 0.
- **`C1_G84`**, Lacerte's save counter (the same count as Series 1 Code 1000110084), is left out by `map-diff record` with the other bookkeeping.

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

   Record the whole output and the exit code. Expected:
   - "Updated v0.2.18 -> v0.2.19".
   - About the dictionary:
     - "Kept 1 field-dictionary entry recorded on this PC." (the W-2 wages);
     - "1 of this PC's dictionary entry is now shipped by the release" (the first name);
     - "Now for every instance of the form: 1040.w2.wages (was Prefix 1). …".
   - If a "Conflict" line appears, record it word for word.

2. Check the update kept live detail writes on.
   1. Read the `settings` value in `%APPDATA%\lacerte-mcp\server-run.json`, and the detail of the newest "Lacerte MCP started" entry in `%APPDATA%\lacerte-mcp\activity.jsonl`. Record the line. It should contain `liveDetailWrites=on`. If it says `off`, stop and tell me.
   2. Open `/healthz` and record the "Writable fields" line. Expected: "1 field(s) can be written: … 1 detail code(s) can be written (live detail writes are on); other detail codes are refused."

3. Check the entry.
   1. Call `lacerte_reload_schema`, then `lacerte_field_dictionary(module: "I")`.
   2. Record the `1040.w2.wages` entry. Expected: Series 11, Code 3, Suffix 1000, and **no** `prefix`.
   3. If it still has `"prefix": 1`, stop and report.

4. Check the new 9012 wording without writing anything: call `lacerte_detail_write` to `ZZTEST3` with Series 11, **Code 99**, Prefix 2, Suffix 1000, State `US`, amount `1`, `dryRun: true`.
   - Expected: `9012`.
   - `userMessage`, `remediation` and `context.reason` should all speak of the field dictionary and `map-diff record`. None should tell you to run `field-access set`.
   - Record the whole response. (If the context is still read-only you get `9001` instead: do step 5.1 first, then this.)

5. Finish the brief's Stage 5 from step 7.
   1. Your context is read-only. Call `lacerte_set_context` again for `ZZTEST3`'s Individual folder and year, with `readOnly: false`.
   2. Brief step 7: `lacerte_detail_write` to `ZZTEST3` as a **second W-2**:
      - Series 11, Code 3, **Prefix 2**, Suffix 1000, State `US`;
      - amount `2345.67`, description `MCP TEST`;
      - an `idempotencyKey`.

      Send it with `dryRun: true` first, then for real. Record both responses in full. Expected: `verified: true` and a `snapshot` path.
   3. Continue with brief steps 8 (OPERATOR checks the second W-2 in Lacerte, and that the first is unchanged), 9 (same-key replay) and 10 (`detail-restore list` / `plan` / `apply`; OPERATOR confirms only the hand-entered W-2 is left).
   4. Brief step 11: OPERATOR re-runs the installer with `-LiveDetailWrites:$false`. Then read `server-run.json` again: `liveDetailWrites=off`.
   5. Call `lacerte_set_context` with `readOnly: true` again.

   Follow the brief's stop rules. If step 7 fails or returns `9022 WriteNotVerified`, record the whole response and have OPERATOR check in Lacerte whether a row landed anyway. Do not retry with a new idempotency key.

6. Small checks.
   1. Run:

      ```powershell
      & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" update --schedule off
      ```

      Expected: exit 0 and "There is no "LacertMCP auto-update" scheduled task to remove: nightly updates were already off." Record the output.
   2. If the W-2 snapshots (`before.json` / `after.json`) are still here, run the brief's step 4 `record` command again. Expected:
      - exit 0, "updated '1040.w2.wages'";
      - the Prefix line;
      - `C1_G84` in the "Left out" list as a save counter, not in "Also changed".

      Then delete the snapshots, as the brief says.

7. Only if the v0.2.18 run didn't get to them, do these too. They are read-only; skip them if time is short.
   - **The lock retest.** Read `ZZTEST3` (`lacerte_table_read`, table 1) and run `lacerte-mcp lock-check` with Lacerte (a) at the client list, (b) on another client (opened and closed without changes), and (c) on `ZZTEST3`. Report a table: case, read time, result, lock-check result.
   - **Print to PDF.** Record `PDFFolder=` from the `[PDF]` section of `%APPDATA%\Lacerte\w25tax.ini`, without changing anything. Then OPERATOR tries:
     - Client > Export > Export to File… from the client list, with no return open;
     - Print > Tax Return… with only File (PDF) ticked, after Lacerte has calculated `ZZTEST3`.

     Report where a file appeared, if anywhere, and which dialogs came up. Delete any `ZZTEST3` file this made, once it is recorded.

**Report.** Add a new run section at the top of `lacerte-pc-phase-a-report.md`. Number it after your last one and use the same shape as the earlier runs; keep the earlier runs as they are. For each step give the result, and say plainly where something did not match the "Expected" line. Say in particular:
- whether the update dropped the Prefix (steps 1 and 3);
- the `liveDetailWrites` line (step 2);
- the 9012 wording (step 4);
- how Stage 5 went from step 7 (step 5).
