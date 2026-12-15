# Resume prompt for the agent on the Lacerte PC (round 16: v0.2.26, login's read check, then brief Stage 6.5)

Paste everything below the line to the agent on the PC that has Lacerte installed. Earlier rounds' prompts are in git history.

---

Thank you for Run 20. Your findings are built into v0.2.26. I'm the operator and I'm at the keyboard. As far as I know the PC is as you left it: v0.2.25, the server signed in, live detail writes off, and `ZZTEST3` untouched since Run 19 (W-2 #1 only, its codes 5 and 7 typed as 123457). If any of that is not so, tell me before step 1.

**What changed in v0.2.26.** None of it has run against a real Lacerte yet. This run is the first check.

- **The "0 seconds" was a bug.** From v0.2.13 to v0.2.25 the server's sign-in waited 0 s instead of 60 s, because of the order in which two settings were set when the server started. It gave up at once, and signed in only when the call it had given up on answered late. It now waits 60 s.
- **`lacerte-mcp login` checks with a read.** After the SDK's refresh it makes a one-row read of the Individual data folder Lacerte uses:
  - if Lacerte's data driver asks for an Intuit sign-in, its "Sign In" window is **not** closed. `login` brings it to the front, says so, and waits up to 180 s (`--wait <seconds>` for more) while I finish it;
  - a "Sign In" window that is already open (often the server's, behind other windows) is brought to the front first, and the read waits until it is finished;
  - exit 0 only when the read answered ("lacerte-mcp commands can read Lacerte"); exit 4 when still not signed in; exit 5 when the read got no answer and no window opened.
- **The "CLI sign-in (lacerte-mcp)" row comes from reads only.** A login no longer records "signed in". An old v0.2.25 login record shows "Not confirmed". The `login` the server starts by itself (every 30 minutes when not signed in, or from Reconnect) skips the read check and records nothing: those runs were the phantom "Signed in by `lacerte-mcp login` at 11:08" rows.
- **The SDK's refresh no longer says "the ticket is live".** It says the SDK accepted the sign-in, and that the driver can still ask for one of its own.
- **`setup` runs the same read** and says "Ready" only when it answered. Otherwise "Not ready: … lacerte-mcp commands can't read Lacerte yet", exit 4.
- **The server's "Lacerte sign-in" row names any open Intuit "Sign In" window** and says to run `lacerte-mcp login` to bring it to the front. `update` adds a "Note, Lacerte sign-in" line when the restarted server isn't signed in.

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
- **Sign-in.** Never type my Intuit password or click through Intuit's windows yourself. Signing in is an OPERATOR step.
- **Failures.**
  - A `9207` means: record it, and I close Lacerte. Never retry in a loop.
  - Don't change code or work around a failure.
  - Stop at every OPERATOR step and wait for me.

**Steps.**

1. Update:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" update
   ```

   Record the whole output and the exit code. Expected: "Updated v0.2.25 -> v0.2.26". If a "Note, data root" line offers `data-root --from-lacerte`, record it and don't run it (brief Stage 1). Record any "Note, Lacerte sign-in" line.

2. About a minute after the update, record the control page's "Lacerte sign-in" and "CLI sign-in (lacerte-mcp)" rows, with their summary and fix text.
   - Expected on "Lacerte sign-in": no "within 0 seconds" anywhere. If an Intuit "Sign In" window is open, the fix names it.
   - Expected on the CLI row: "Not confirmed" (the v0.2.25 login record) or the last read's result. Never "Signed in by `lacerte-mcp login`".
   - Also record whether you can see an Intuit "Sign In" window on screen, and the AccountServer processes (`Get-Process AccountServer`).

3. OPERATOR, in a normal (not Administrator) PowerShell window:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" login
   ```

   OPERATOR finishes any Intuit window it brings to the front. Record the whole output and the exit code. Say in particular:
   - whether a "Sign In" window came to the front, and whether it was one already open (the server's) or one the read caused;
   - whether it ended with "lacerte-mcp commands can read Lacerte" and exit 0.

   If it exits 4, OPERATOR runs it again and finishes the window while it waits. Record each run. After three runs that exit 4, stop and record.

4. Once `login` exits 0: `& "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" doctor`. Record the "CLI sign-in (lacerte-mcp)" and "Lacerte sign-in" rows. Expected: both green. Then record the control page's two rows. Expected: the CLI row says a read worked.

5. `lacerte_detail_read` for `ZZTEST3`, `series: 11`, with the client closed. Record each row's Prefix, Code, Amount, ImportSrc and `Entry`. Expected on W-2 #1: codes 3, 5 and 7 `typed`; codes 6 and 8 `calculated`.

6. Brief **Stage 6.5**, all of it, in order. Every MCP write call there is `dryRun: true`. Never send `dryRun: false` in this run. OPERATOR adds and later deletes the throwaway W-2, turns live detail writes on at item 7, and turns them off at item 9. If a CLI command there stops with exit 4, OPERATOR runs `lacerte-mcp login` as in step 3, then you run the command again.

**Report.** Add a new run section at the top of `lacerte-pc-phase-a-report.md`. Number it after your last one and use the same shape as the earlier runs; keep the earlier runs as they are. For each step give the result, and say plainly where something did not match the "Expected" line. Say in particular:
- what the update printed about the sign-in, and the "Lacerte sign-in" row a minute later;
- each `login` run (step 3): what it printed, whether a window came to the front, and the exit code;
- which status the writes-off dry run (Stage 6.5 item 6) returned;
- what deleting a *calculated* amount did to code 7 (Stage 6.5 item 4): `isDeleted` like a typed one, or something else;
- every Stage 6.5 item 8 dry run: status, and `alreadyAtPlace` / `warning` / `verificationNote` where they are given;
- whether the final compare (item 11) showed no changes.

Leave live detail writes off at the end.
