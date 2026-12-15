# Resume prompt for the agent on the Lacerte PC (round 15: v0.2.25, the place check, brief Stage 6.5)

Paste everything below the line to the agent on the PC that has Lacerte installed. Earlier rounds' prompts are in git history.

---

Thank you for Runs 18b and 19. Your findings are built into v0.2.25. I'm the operator and I'm at the keyboard. As far as I know the PC is as you left it: v0.2.24, live detail writes off, and `ZZTEST3` with only the hand-entered W-2 (#1), its codes 5 and 7 typed as 123457. If any of that is not so, tell me before step 1.

**What changed in v0.2.25.** None of it has run against a real Lacerte yet. This run is the first check.

- **A detail write checks the place it would go** (the same Series, Prefix, Code and Suffix), dry run included. A detail write only adds rows, so:
  - a row Lacerte calculates there (`isCalculated`) is refused with `9029 FieldCalculatedByLacerte`, as in v0.2.24. Its message now says that typing over it can't be undone from Lacerte's screen;
  - a row deleted on Lacerte's screen (`isDeleted`) is refused with the new `9030 FieldDeletedInLacerte`. So is an ImportSrc this version doesn't know;
  - a typed row there is not refused. The response lists it in `alreadyAtPlace` and says so in `warning`;
  - a passing dry run to an empty place says "no row is at that place on the form yet".
- **`lacerte_detail_read`** gives each row an `Entry`: `typed`, `calculated`, `deleted` or `other`, read from ImportSrc.
- **`map-diff compare`** names the deleted state ("deleted on Lacerte's screen: the row stays, with amount 0, and Lacerte does not calculate it again").
- **`detail-restore plan`** marks a row NOT REMOVABLE when Lacerte has since marked it (ImportSrc it can't put back), and warns "CAN'T PUT BACK" when the backup had a mark at that place that is gone now.
- **With live detail writes off, the writes-off refusal (`9202`) comes first.** So 9029 and 9030 show only with writes on: Stage 6.5 turns them on for dry runs only, then off again.
- **Brief:** new Stage 6.5. F1 is an OPERATOR step. Add and Delete for a W-2. Don't run `data-root --from-lacerte` during Phase A. Stage 6 item 4 is done on this PC.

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

1. Update:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" update
   ```

   Record the whole output and the exit code. Expected: "Updated v0.2.24 -> v0.2.25". If a "Note, data root" line offers `data-root --from-lacerte`, record it and don't run it (brief Stage 1). Then record the control page's "Lacerte sign-in" and "CLI sign-in (lacerte-mcp)" rows. If the CLI isn't signed in, OPERATOR runs `& "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" login` and finishes the Intuit window.

2. `lacerte_detail_read` for `ZZTEST3`, `series: 11`, with the client closed. Record each row's Prefix, Code, Amount, ImportSrc and `Entry`. Expected on W-2 #1: codes 3, 5 and 7 `typed`; codes 6 and 8 `calculated`.

3. Brief **Stage 6.5**, all of it, in order. Every MCP write call there is `dryRun: true`. Never send `dryRun: false` in this run. OPERATOR adds and later deletes the throwaway W-2, turns live detail writes on at item 7, and turns them off at item 9.

**Report.** Add a new run section at the top of `lacerte-pc-phase-a-report.md`. Number it after your last one and use the same shape as the earlier runs; keep the earlier runs as they are. For each step give the result, and say plainly where something did not match the "Expected" line. Say in particular:
- which status the writes-off dry run (Stage 6.5 item 6) returned;
- what deleting a *calculated* amount did to code 7 (Stage 6.5 item 4): `isDeleted` like a typed one, or something else;
- every Stage 6.5 item 8 dry run: status, and `alreadyAtPlace` / `warning` / `verificationNote` where they are given;
- whether the final compare (item 11) showed no changes.

Leave live detail writes off at the end.
