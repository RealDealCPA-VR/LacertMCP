# Resume prompt for the agent on the Lacerte PC (round 19: v0.2.29, between B2 recording chains)

Paste everything below the line to the agent on the PC that has Lacerte installed. Earlier rounds' prompts are in git history.

---

Thank you for the B2 update. Mapping every hand-entry field on the 2025 personal screens is far more than run 1 asked for, and the notes on the input sheets, owner codes, states and country fields are exactly what the write path needs. I'm the operator and I'm at the keyboard.

**What's new in v0.2.29, from your update:**
- **Recording is faster.** Parsing the dictionary compared every entry with every other one: about 11 s at 6,630 entries, and `record` parses it twice, which is most likely your 12 s per row. It also got slower with every row. It is linear now: 13,000 entries parse in about 0.2 s here.
- **`--data-type decimal`** for numbers that aren't money: exchange rates, and rates Lacerte stores as fractions. `percent` means percentage points (23 for 23%). Say which in `--notes`.
- **`map-diff snapshot` refuses while the client is open in Lacerte** (its lock file, e.g. `ZZTEST3.IL5`). `--allow-open` is only for a lock file left behind after Lacerte closed. Never delete a lock file.
- **`--out s68a` writes `s68a.json`.**
- **`record --expect-file <file>`** takes the value from a file, for a value with a line break. CR, LF and CRLF all match.
- **`lacerte_field_dictionary` pages:** 100 entries at a time (`limit`, `offset`, `hasMore`, `nextOffset`), with `byForm` when there is more. `search` matches every word against the id, concept, form, line, screen, label and notes.

Everything else in your update is written up in `docs/plans/phase-b-b2-findings.md` (in the repository) for Stage B4. Nothing about how entries are recorded changes in this release.

**Rules.** The Phase A and Phase B briefs' rules still apply: <https://raw.githubusercontent.com/RealDealCPA-VR/LacertMCP/master/docs/plans/lacerte-pc-phase-b-brief.md>. In short: test clients only (`ZZTEST3`, or `ZZTEST4` if I make one), no real client data in the report, never the approval PIN or my Intuit password, never write, move or delete Lacerte's files (lock files included), live detail writes stay off, don't commit or push, and stop at every OPERATOR step.

**Steps.**

1. **Update between chains.** `update` replaces `lacerte-mcp.exe`, so don't run it while a chain is recording. Let the running chain finish, and hold the next one. Then:
   - Before the update, record the entry count of the installed `individual.json`.
   - `lacerte-mcp update` (expected "Updated v0.2.28 -> v0.2.29"). Record the output in full, in particular the field-dictionary lines. The update is run by the installed v0.2.28 CLI, whose merge still has the slow parse: it may sit for a minute or so after "Backing up current install". That is expected; don't interrupt it.
   - Check: the count after the update is the same as before, and no `individual.this-pc-conflicts.json.txt` appeared.
   - `lacerte-mcp login` if `doctor` says CLI reads aren't signed in.

2. **Resume the chains.** Record the time per row for the first 20 rows and compare it with the 12 s before.

3. **Record the failed rows again:**
   - The six Schedule A rate rows (400:501, 503, 511, 531, 551, 571) with `--data-type decimal` and `--notes "Stored as a fraction: 0.01234 = 1.234%"` (in your own words). Recording the same id again updates its data type.
   - inv51 (5200:504:0) with `--expect-file` holding the two-line heading.
   - The two W-2 rows (`1040.w2.wages.states` and `1040.w2.electronic_filing_w_2_employee_if_different_client.e_name`): run each `record` once more and record its **full** output, and the `compare` output of that snapshot pair. Don't work around them.

4. **The new checks** (OPERATOR opens and closes the client):
   - With ZZTEST3 open in Lacerte, `map-diff snapshot` for ZZTEST3: expect a refusal naming `ZZTEST3.IL5`. Record it.
   - With ZZTEST3 closed: the same command with `--out s19check` writes `s19check.json`. Delete it afterwards.
   - `lacerte_field_dictionary` (module `I`, no search): record `count`, `returnedCount`, `hasMore`, `nextOffset` and the first few `byForm` lines. Then `search: "W-2 state"`: record the ids it returns.

5. **Three questions for Stage B4.** Read-only, apart from (a), which is on a test client.
   - **(a) Where "Assign entries to" is stored.** This one is OPERATOR-driven. If OPERATOR makes `ZZTEST4`, use it; otherwise ask me before touching ZZTEST3's setting.
     1. Type one state-allocatable amount (for example a 1099-INT box 1) and close the client.
     2. Snapshot.
     3. Change "Assign entries to" to another state, close, snapshot, and record the `compare` output.
     4. Change it back.

     Say whether the amount's row moved to the new state, and which column or row holds the setting.
   - **(b) Which column holds the value.** From the entries and snapshots you already have: for dates, checkboxes, integer codes, dropdown codes and text, whether the value sat in Amount or Description. A small table is enough, with any exceptions.
   - **(c) Grids.** Which recording tables are grid or Supporting Detail rows (Suffix = row number). List the table names and Series. Say whether row 2 of a grid ever used a different Code from row 1.

6. **When every chain has finished:**
   - Take one final snapshot of ZZTEST3 (closed) and keep it on this PC: it is the source for back-filling the answers to step 5. Don't send it.
   - Run `lacerte_field_dictionary` with `limit: 0` and record `count` and `byForm`.
   - Tell me the full path of the installed `individual.json` and its size. I'll copy it from this PC to ship it in a release.

**Report.** A new section at the top of `lacerte-pc-phase-a-report.md`, headed `## Phase B run 2 (v0.2.29), <date>`, with:
- each step: PASS, DIFFERENT (what differed) or NOT RUN (why);
- the update output and the entry counts before and after;
- the time per row;
- every `record` that refused, with its full message;
- the answers to step 5.

Live detail writes stay off for this whole run. Never send `dryRun: false`.
