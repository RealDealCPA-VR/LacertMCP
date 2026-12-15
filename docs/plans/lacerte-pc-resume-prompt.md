# Resume prompt for the agent on the Lacerte PC (round 17: v0.2.27, the server's reads and Intuit's Sign In window; argument types)

Paste everything below the line to the agent on the PC that has Lacerte installed. Earlier rounds' prompts are in git history.

---

Thank you for Run 21, and for Stage 6.5. Your three follow-ups are built into v0.2.27. I'm the operator and I'm at the keyboard. As far as I know the PC is as you left it: v0.2.26, the server signed in, live detail writes off, and `ZZTEST3` back to W-2 #1 only (the Stage 6.5 W-2 deleted). If any of that is not so, tell me before step 1.

**What changed in v0.2.27.** None of it has run against a real Lacerte yet. This run is the first check, and it is short.

- **The server's reads watch for Intuit's Sign In window**, as v0.2.26's CLI does. While a read (or the 15 s check read with Lacerte open) waits, a new AccountServer "Sign In" window stops it at once with the new **`9208 DataSignInRequired`**, not `9207`. The same happens when a Sign In window is open as the wait runs out, and for a later call while that read is still waiting. The context names the window (`signInWindows`) and says whether it came to the front (`broughtToFront`). The window is left open for me to finish, and the server brings it to the front. With no Sign In window, a hold is still `9207`.
- **Argument types.** Every tool compares its arguments with its schema before it runs.
  - A whole number where text is expected is taken as its digits, so `series: 11`, `code: 5`, `prefix: 2`, `suffix: 1000` now work.
  - Numeric text where a number is expected is taken as that number.
  - Any other mismatch is refused with `9017 InvalidArgument`, and `context.wrongTypes` names the argument, the expected type and the type sent. A switch such as `dryRun: "true"` (text) is refused, never guessed.
- **Brief:** "Hands-off runs" now says OPERATOR minimizes every window running as Administrator before screen control starts.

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

1. OPERATOR minimizes (or closes) every window running as Administrator. Then update:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" update
   ```

   Record the whole output and the exit code. Expected: "Updated v0.2.26 -> v0.2.27". If a "Note, data root" line offers `data-root --from-lacerte`, record it and don't run it.

2. With Lacerte open and `ZZTEST3` closed, as soon as the control page says "Signed in": `lacerte_detail_read` for `ZZTEST3`, `series: 11`. This is the call that opened the hidden Sign In window in Run 21. Record what came back, and how long it took.
   - If it answered: record the rows' Prefix, Code, Amount and `Entry`. Expected on W-2 #1: codes 3, 5 and 7 `typed`; codes 6 and 8 `calculated`.
   - If it returned `9208 DataSignInRequired`: record the whole response, and whether the Sign In window came to the front on screen (or only flashed on the taskbar). Expected: within a few seconds, not after 15 s. Then OPERATOR finishes the window, and you call `lacerte_detail_read` again. Expected: it answers.
   - A `9207` here, while a Sign In window is open on screen, is a finding. Record it, and what `Get-Process AccountServer` shows.

3. Argument types. Live detail writes stay **off** for the whole run.
   - `lacerte_detail_write` for `ZZTEST3` with `series: 11`, `code: 5`, `prefix: 1`, `suffix: 1000` as JSON **numbers**, `stateAbbrev "US"`, `amount: 1`, `description "MCP 17"`, `dryRun: true`. Expected: `9202 SimulationOnly` (writes off), not "An error occurred invoking …".
   - The same call with `dryRun` sent as the **text** `"true"`. Expected: `9017 InvalidArgument`, `context.wrongTypes` naming `dryRun`, expected `boolean`, got `string`. Nothing run.
   - `lacerte_detail_read` for `ZZTEST3` with `series` sent as the **text** `"11"` (this tool takes a number). Expected: the same rows as step 2.

   Never send `dryRun: false` in this run.

4. Record the control page's "Lacerte sign-in" and "CLI sign-in (lacerte-mcp)" rows.

Then stop. I'll choose the next stage.

**Report.** Add a new run section at the top of `lacerte-pc-phase-a-report.md`. Number it after your last one and use the same shape as the earlier runs; keep the earlier runs as they are. For each step give the result, and say plainly where something did not match the "Expected" line. Say in particular:
- whether step 2 produced a Sign In window; if so, the `9208` response, how long it took, and whether the window came to the front;
- each step 3 response in full.

Leave live detail writes off at the end.
