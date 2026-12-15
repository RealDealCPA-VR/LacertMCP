# Resume prompt for the agent on the Lacerte PC (round 18: v0.2.28, Phase B run 1: line usage, exports, the first two screens)

Paste everything below the line to the agent on the PC that has Lacerte installed. Earlier rounds' prompts are in git history.

---

Thank you for Run 22. Phase A is done on this PC. Phase B starts now, with the **Individual (1040)** return. I'm the operator and I'm at the keyboard. As far as I know the PC is as you left it: v0.2.27, both sign-ins held, live detail writes off, auto-update off, and `ZZTEST3` with W-2 #1 only. If any of that is not so, tell me before step 1.

**Your open items from Run 22, closed or moved:**
- `field-access list` C1_2, `map-diff record` C1_42 and "Session not found" were fixed in v0.2.18. Idle sessions are now kept 24 h, and the 404 says why. Reopen one only if you see it again on v0.2.18 or later.
- "Reads hang while Lacerte runs" is closed. Reads take about 7 s, and Run 10's hang was most likely the driver's sign-in wait, which is now reported.
- 9208 stays on the checklist until a sign-in comes up by itself. Record the response when it does.
- 6.2 exports is now Phase B Stage B5.
- The non-Individual folders under `C:\LACERTE`: leave them. Phase B is Individual only. `data-root --from-lacerte` comes before any other return type.

**What's new in v0.2.28:** `lacerte-mcp line-usage`. It counts, for one data folder, how many clients use each input line (Series:Code, and DATA1 columns), and which lines are mapped. It prints the coverage. It prints only counts, never an amount, a name or a client number, and it leaves out `ZZTEST` clients. Nothing else changed.

**The brief:** <https://raw.githubusercontent.com/RealDealCPA-VR/LacertMCP/master/docs/plans/lacerte-pc-phase-b-brief.md>. Read it all first. Its Rules add to the Phase A brief's.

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

1. Phase B **Stage B0**: update to v0.2.28 (expected "Updated v0.2.27 -> v0.2.28"), `login` until "lacerte-mcp commands can read Lacerte", `doctor`, and the tax years installed.

2. **Stage B1**, items 1–3: `line-usage` on last season's Individual folder, 20 clients first, then all of them if that takes under an hour (otherwise ask me), then 50 clients of TY2025. Record every output in full and the times.

3. **Stage B5** (read-only): where Print to PDF writes, and what Export and the reports give. `ZZTEST3` only.

4. **Stage B2**, screens 1 and 2 only: the rest of the W-2, then Interest (1099-INT). Follow the order B1 suggests only if it puts another screen far ahead, and tell me why.

Stop after screen 2. Live detail writes stay off for this whole run. Never send `dryRun: false`.

**Report.** Add a new section at the top of `lacerte-pc-phase-a-report.md` headed `## Phase B run 1 (v0.2.28), <date>`, in the brief's report format. Say in particular:
- the `line-usage` coverage lines, the top 30 typed lines, and the time per client;
- where a PDF landed, if anywhere, and what Export gave;
- each new dictionary entry: id, Series:Code, screen and label;
- every `record` that refused, with its full message.

Leave live detail writes off at the end.
