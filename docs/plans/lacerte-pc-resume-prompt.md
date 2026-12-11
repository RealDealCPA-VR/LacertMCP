# Resume prompt for the agent on the Lacerte PC (round 11: v0.2.21, retry the undo, brief Stage 5.10)

Paste everything below the line to the agent on the PC that has Lacerte installed. Earlier rounds' prompts are in git history.

---

Your fix brief from the v0.2.20 run (Stage 5.10's `detail-restore apply` stopped twice) is built into v0.2.21. I'm the operator and I'm at the keyboard. The PC is as you left it: v0.2.20, live detail writes on, `ZZTEST3` holding the hand-entered W-2 and the MCP's W-2 #2, its journal `%APPDATA%\lacerte-mcp\detail-snapshots\20261211-114057-I25-ZZTEST3.journal.jsonl` (backup of 92 rows), and your MCP context set read-only.

**What changed in v0.2.21.** None of it has run against a real Lacerte; this run is the first check.

- **The byte order mark.** On .NET Framework the stdin pipe to the worker started with a UTF-8 byte order mark when the console was on code page 65001; the worker now skips it. `apply` should work whatever `chcp` says.
- **The DELETE that hung.** The cause isn't known. What changed:
  - Before each DELETE and re-insert, `apply` closes the ODBC connections its own reads left open (on .NET Framework they stay pooled, holding the client's detail file).
  - `apply` prints the DELETE's SQL, its timeout, how long it took, and on a timeout the worker's last step: "connecting" (the driver never connected) or "connected in … ms; running the DELETE" (the DELETE itself waited).
  - `--timeout <seconds>` (10–600, default 60). With `LACERTE_DEBUG_WIRE=1` the wire log gets a `DetailWorker.Delete` line with the statement's shape (client, text and amount masked), the time taken and the outcome.
  - When the driver doesn't finish a DELETE, `apply` says so and how to remove the row by hand in Lacerte.
  - It says to close Lacerte completely first: an open Lacerte has made ODBC calls on this PC wait before (the 9207 reads).
  - Our reading of the Amount question: a WHERE that didn't match would return at once ("the DELETE ran but removed nothing"), not hang; 2345.6700000000001 is how the double 2345.67 prints at 17 digits.
- **Write tools refuse arguments they don't take** (`9017 InvalidArgument`, `context.unknownArguments`, a "did you mean" hint), before anything runs. A misspelled `"trueRun": true` can no longer run as a real write.
- **A 9102 says nothing was written** and that a new key is safe after it.
- Already in earlier releases, from the "small items": `/healthz` counts detail codes (v0.2.19), `update --schedule off` with no task exits 0 (v0.2.19), `map-diff record` retries a locked dictionary file (v0.2.20). Step 2 re-checks the first two.
- Not in this release: W-2 codes 5 and 7 (Social Security and Medicare wages). That needs those codes mapped on this PC first; it's on the list for later.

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

   Record the whole output and the exit code. Expected: "Updated v0.2.20 -> v0.2.21", and this PC's `1040.w2.wages` kept. If a "Conflict" line appears, record it word for word.

2. Quick checks, read-only.
   1. The `settings` value in `%APPDATA%\lacerte-mcp\server-run.json` contains `liveDetailWrites=on`. If it says `off`, stop and tell me.
   2. Open `/healthz` and record the "Writable fields" line. Expected: "… 1 detail code(s) can be written (live detail writes are on); other detail codes are refused."
   3. Run `& "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" update --schedule off`. Expected: exit 0 and "There is no "LacertMCP auto-update" scheduled task to remove: nightly updates were already off." Record the output and the exit code.

3. The unknown-argument check. Keep your context **read-only** for this, so that even if something is wrong the write is refused. Call `lacerte_detail_write` to `ZZTEST3` with Series 11, Code 3, Prefix 2, Suffix 1000, State `US`, amount `1`, description `MCP TEST`, and `"trueRun": true` (no `dryRun`). Expected: `9017 InvalidArgument`, `context.unknownArguments` = `["trueRun"]`, and the reason suggests `dryRun`. Record the whole response. If you get `9001` (read-only) instead, the check didn't run: record it and tell me.

4. Brief Stage 5.10, the undo.
   1. OPERATOR closes Lacerte completely (not just the client).
   2. Open a normal PowerShell window and `cd` to your scratch folder. Run `chcp` and record it. If it doesn't say 65001, run `chcp 65001`: this checks the byte order mark fix. Then turn on the wire log for this window only: `$env:LACERTE_DEBUG_WIRE = "1"`.
   3. Run:

      ```powershell
      & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" detail-restore plan --journal "$env:APPDATA\lacerte-mcp\detail-snapshots\20261211-114057-I25-ZZTEST3.journal.jsonl"
      & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" detail-restore apply --journal "$env:APPDATA\lacerte-mcp\detail-snapshots\20261211-114057-I25-ZZTEST3.journal.jsonl" --confirm
      ```

      Record both outputs whole, and the exit codes. Expected from `apply`:
      - "Each DELETE and re-insert runs in its own worker process and is stopped after 60 s";
      - "DELETE (timeout 60 s): DELETE FROM [ZZTEST3-Detail] WHERE Series = 11 AND Prefix = 2 AND Code = 3 …";
      - "the DELETE ran (rows affected: 1) in … s";
      - "removed and verified", exit 0.
   4. Record the `DetailWorker.Delete` line(s) from the newest file in `logs\` under your scratch folder.
   5. If `apply` stops: record everything, especially the worker's last step. Run `apply` once more with `--timeout 180`. If it stops again, OPERATOR deletes W-2 #2 (wages 2,345.67, "MCP TEST") by hand in Lacerte and closes the client; then run `detail-restore plan` (expected: the row is already gone) and `apply --confirm` (it records that). Don't run it again after that.
   6. OPERATOR opens `ZZTEST3` in Lacerte: only the hand-entered W-2 is left, and total wages are back to 123,457.

5. Brief step 11: OPERATOR re-runs the installer with `-LiveDetailWrites:$false`. Then read `server-run.json` again: `liveDetailWrites=off`. Your context stays read-only. Delete the `logs` folder and anything else in your scratch folder.

**Report.** Add a new run section at the top of `lacerte-pc-phase-a-report.md`. Number it after your last one and use the same shape as the earlier runs; keep the earlier runs as they are. For each step give the result, and say plainly where something did not match the "Expected" line. Say in particular:
- what `chcp` showed and whether `apply` read its request (step 4.2);
- whether the DELETE ran, and how long it took, or the worker's last step if it was stopped (step 4);
- the unknown-argument response (step 3);
- the "Writable fields" line and the `--schedule off` output (step 2).
