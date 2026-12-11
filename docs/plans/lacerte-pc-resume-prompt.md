# Resume prompt for the agent on the Lacerte PC (round 13: v0.2.23, the CLI's sign-in, older items, W-2 codes 5 and 7)

Paste everything below the line to the agent on the PC that has Lacerte installed. Earlier rounds' prompts are in git history.

---

Stage 5 passed on v0.2.22 (your Run 17b), thank you. Your items from that run are built into v0.2.23. I'm the operator and I'm at the keyboard. As far as I know the PC is as you left it: v0.2.22, live detail writes off, `ZZTEST3` at its 92 rows with only the hand-entered W-2. If any of that is not so, tell me before step 1. Live detail writes stay off for this whole run.

**What changed in v0.2.23.** None of it has run against a real Lacerte; this run is the first check.

- **No more waiting on Intuit's "Sign In" window.** In Run 17b the window belonged to Intuit's `AccountServer` process, not to the CLI, so the CLI didn't see it and stopped only at 120 s. Each run also left one more window open. Now `map-diff snapshot`, `detail-restore plan / apply`, `lock-check` and `doctor`:
  - refuse to start a read while an `AccountServer` window is already open ("STOPPED: not signed in … already open", exit 4, nothing read);
  - stop at once (exit 4) when one opens during a read, and close that window;
  - leave windows that were open before alone, naming them.
  - The DELETE / INSERT worker does the same.
- **The CLI's sign-in is shown on its own.** The server signs in in its own process, and that sign-in does not carry over to `lacerte-mcp` commands. A new row, "CLI sign-in (lacerte-mcp)", shows the CLI's sign-in:
  - on the control page and `/healthz` it is the last recorded outcome of a CLI read or `lacerte-mcp login`, plus any Intuit sign-in window open now;
  - in `doctor` it is a one-row read that decides.
  - `lock-check` now tells a missing sign-in apart from Lacerte holding the file.
- **The installer keeps the saved data root** without asking: `-DataRoot` is no longer needed on a re-run. When Lacerte's settings name another folder it prints a note instead of asking.
- **Brief:** TeamViewer notes in "Hands-off runs"; "already gone" in step 10; the new row; Stage 6 item 4 maps W-2 codes 5 and 7.
- Already fixed, to retest:
  - `update --schedule off` with no task (v0.2.19);
  - `field-access list` showing `C1_2` writable (v0.2.18);
  - `map-diff record` leaving `C1_42` out (v0.2.18; no step here unless a record lists it).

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

1. Before the update, read-only. Record:
   - the control page's "Lacerte sign-in" row;
   - the Intuit windows open now: `Get-Process AccountServer -ErrorAction SilentlyContinue | Select-Object Id, MainWindowTitle, StartTime`.
   
   If "Sign In" windows are left from Run 17b, OPERATOR closes them (the X on each). Record how many there were.

2. Update:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" update
   ```

   Record the whole output and the exit code. Expected: "Updated v0.2.22 -> v0.2.23", and this PC's `1040.w2.wages` kept. Then record the control page's "Lacerte sign-in" row and the new "CLI sign-in (lacerte-mcp)" row.

3. The CLI's sign-in, with Lacerte open at the client list:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" doctor
   ```

   Record the "CLI sign-in (lacerte-mcp)" and "Lacerte open on this PC" rows, how long `doctor` took, and the `AccountServer` windows afterwards (the command from step 1).
   - **"signed in":** go to step 4.
   - **"not signed in":** that is the case Run 17b hit; check it before signing in:
     1. Run `detail-restore plan --journal <the journal from Run 17b>`. Record its output, exit code and duration, and the `AccountServer` windows before and after. Expected: "STOPPED: not signed in" within seconds, exit 4. The window it caused is closed ("closed the sign-in window it caused"), and the number of `AccountServer` windows is no higher than before.
     2. Run it once more with a "Sign In" window left open on purpose, if one is. Expected: "already open … This command read nothing", exit 4 at once.
     3. Then OPERATOR closes any "Sign In" windows and runs `& "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" login` in a normal PowerShell window and finishes the Intuit window. Run `doctor` again and record the row (expected: "signed in"), and the control page row (expected: "Signed in by `lacerte-mcp login` …").

4. Older items, read-only:
   1. `field-access list --module I --table 1`: record the `C1_2` line. Expected: `effective=ReadWrite` and "writable: screen …".
   2. Run `schtasks /Query /TN "LacertMCP auto-update"`. Only if it says the task does not exist, run `& "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" update --schedule off`. Expected: "There is no "LacertMCP auto-update" scheduled task to remove: nightly updates were already off.", exit 0. If the task exists, don't run it (it would remove my nightly updates). Just record that the task exists.

5. "Reads hang while Lacerte runs" (Run 10), a targeted check. Run `& "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" lock-check --wait 30` in each of these states, in this order:
   1. Lacerte open at the client list;
   2. `ZZTEST3` open in Lacerte;
   3. just after OPERATOR saves in `ZZTEST3` without changing anything (Ctrl+S, or the menu's save);
   4. `ZZTEST3` closed, Lacerte at the client list again.

   For each, record the "One-row read" lines and the "Result:" line. A "not signed in" result means the read waited on a sign-in, not on Lacerte: OPERATOR signs in (step 3) and you repeat that state. Don't exit Lacerte for this check (closing it ended the sign-in in round 12).

6. Brief Stage 6 item 4: map W-2 Social Security wages (code 5) and Medicare wages (code 7), with writes off. Follow the brief exactly: snapshots with `map-diff snapshot`, OPERATOR's entries on W-2 #1, compare, F1 for each field, the two `map-diff record` commands, then OPERATOR types both fields back to 123457. Record the compare and both record outputs whole. Expected for each record: exit 0, "added '1040.w2.ss_wages' -> detail Series 11 Code 5 Suffix 1000" (and `medicare_wages` / Code 7), and `C1_G84` and the Series 95 rows in "Left out". Then:
   - `lacerte_reload_schema` and `lacerte_field_dictionary(module: "I")`: record the three W-2 entries.
   - Delete the snapshots.

   If a `record` refuses, record its output and go on to the report. Don't force it with `--ignore` or `--replace`.

**Report.** Add a new run section at the top of `lacerte-pc-phase-a-report.md`. Number it after your last one and use the same shape as the earlier runs; keep the earlier runs as they are. For each step give the result, and say plainly where something did not match the "Expected" line. Say in particular:
- whether any read waited on a sign-in window, and every window left open (title, process, which command);
- the two "CLI sign-in (lacerte-mcp)" rows (control page and `doctor`) and whether they matched what the CLI then did;
- the four `lock-check` results;
- the three W-2 dictionary entries.

Leave live detail writes off.
