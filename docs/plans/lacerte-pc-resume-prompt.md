# Resume prompt for the agent on the Lacerte PC (round 26: v0.2.33, after B2)

Paste everything below the line to the agent on the PC that has Lacerte installed. Earlier rounds' prompts are in git history.

---

Thank you for finishing B2: 58,665 rows over nine modules. All three issues you reported are fixed. The release to install is v0.2.33. I'm the operator and I'm at the keyboard.

**What's new since your v0.2.28:**
- **Typed rows are no longer taken for "Lacerte's copy".** A detail row counts as a copy of a table cell only in Series 1 or 2 with a Code of 1000000000 or more. The same text alone doesn't count anywhere else.
- **`--expect --` works.**
- **`map-diff record-batch`** records many rows in one call and writes the dictionary once. Here, 500 rows into 13,000 entries took under a second. A row may name its own snapshot pair.
- **`record` itself is much faster:** v0.2.28 compared every dictionary entry with every other one (twice per call), and searched the snapshots row by row.
- From v0.2.29: `--data-type decimal` for numbers that aren't money (rates, fractions, exchange rates; `percent` is percentage points); `--expect-file` for a value with a line break; `snapshot` refuses while the client is open in Lacerte.
- **From v0.2.32 the dictionary files are encrypted** for my Windows account. The server does it when it first starts, and `record`, `record-batch` and updates keep it that way. You can't open the nine files in an editor or a script any more. Use `lacerte-mcp dictionary status` for the counts, `dictionary show --module I --search "<words>"` or `--id <id>` for an entry, and `dictionary remove` to take a wrong one out.
- **`lacerte_field_dictionary` returns entries for a search only,** at most 200 matches, 50 per call. Without a search it gives counts. `line-usage` says whether a line is mapped, not by which entry.
- v0.2.31 replaced one library (`System.Text.Json`, two security fixes). None of these versions has run next to a real Lacerte yet, so step 1 ends with one live read.

**Rules.** The Phase A and Phase B briefs' rules still apply: <https://raw.githubusercontent.com/RealDealCPA-VR/LacertMCP/master/docs/plans/lacerte-pc-phase-b-brief.md>. In short: test clients only, no real client data in the report, never the approval PIN or my Intuit password, never write, move or delete Lacerte's files (lock files included), live detail writes stay off, don't commit or push, and stop at every OPERATOR step.

**Steps.**

1. **Update.** Make sure no recording is running.
   - Copy the nine installed dictionary files to a new, dated backup folder, and record each module's entry count.
   - `lacerte-mcp update` (expected "Updated v0.2.28 -> v0.2.33"; if it starts from another version, say which). Don't stop at v0.2.32: there, a module could read as empty right after the update until `lacerte_reload_schema` or a restart. The update is run by the installed v0.2.28 CLI, whose merge still has the slow parse. With nine large files it can sit for 10 minutes or more after "Backing up current install". That is expected; don't interrupt it.
   - Record the output in full. Then run `lacerte-mcp dictionary status` and record its output: every module's count must be the same as before, each "encrypted for this Windows account", and nothing "set aside for review". Run it again after a minute if some files are still plain; if they stay plain, record `lacerte-mcp dictionary protect`'s output. If a count differs, stop and tell me; don't record anything on top.
   - `lacerte-mcp doctor`: record the "Always-on server" row and any row that isn't green. If the row says the server isn't answering, stop and send me the row.
   - One live read: call `lacerte_client_read` with ZZTEST3's client number. If a tool or `doctor` says a sign-in is needed, that is an OPERATOR step. Record PASS, or the full error.

2. **Record the 38 refused rows again,** from your saved specs in `phaseB-work`, with `record-batch`: one batch per module (Estate 1, Benefit 3, Fiduciary 9, Exempt 25). Start with Estate.
   - The rows file is a JSON array with one object per row. The keys are `record`'s options: `id`, `concept`, `form`, `line`, `dataType`, `notes`, `screen`, `label`, `maxLength`, `expect`, `code`, `prefix`, `suffix`, and `before` / `after` for the row's own snapshot pair. From a tab-separated table with those column names:

     ```powershell
     Import-Csv table.tsv -Delimiter "`t" -Encoding UTF8 | ConvertTo-Json | Set-Content rows.json -Encoding utf8
     ```

     ```powershell
     & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" map-diff record-batch --rows rows.json
     ```

   - Exit code 0: every row recorded. 2: some were refused, each listed with its row number and reason, and the rest are recorded. 1: nothing was written.
   - Record each batch's output and the time it took. For any row still refused as "Lacerte's copy", record its Series and Code and the `compare` output of its pair.
   - Run the Exempt batch a second time: expect "0 added, 25 updated".
   - Leave `1041.client.state_return` out.

3. **Leftovers from B2,** if they are still open:
   - The six Schedule A rate rows (400:501, 503, 511, 531, 551, 571) as `decimal`, with a note that they are fractions. Recording the same id again updates its data type.
   - inv51 (5200:504:0) with `--expect-file` holding the two-line heading.
   - The two W-2 rows (`1040.w2.wages.states` and `1040.w2.electronic_filing_w_2_employee_if_different_client.e_name`): run each `record` once more and record its **full** output, and the `compare` output of that pair. Don't work around them.

4. **One new check** (OPERATOR opens and closes the client): with ZZTEST3 open in Lacerte, `map-diff snapshot` for ZZTEST3 should refuse and name its lock file. Record the message.

5. **Three questions for Stage B4.** Read-only, apart from (a), which is on a test client.
   - **(a) Where "Assign entries to" is stored.** This one is OPERATOR-driven. Ask me which test client to use before changing the setting.
     1. Type one state-allocatable amount (for example a 1099-INT box 1) and close the client.
     2. Snapshot.
     3. Change "Assign entries to" to another state, close, snapshot, and record the `compare` output.
     4. Change it back.

     Say whether the amount's row moved to the new state, and which column or row holds the setting.
   - **(b) Which column holds the value.** From the entries and snapshots you already have: for dates, checkboxes, integer codes, dropdown codes and text, whether the value sat in Amount or Description. A small table is enough, with any exceptions, and any module that differs.
   - **(c) Grids.** Which recording tables are grid or Supporting Detail rows (Suffix = row number). List the table names and Series. Say whether row 2 of a grid ever used a different Code from row 1.

6. **Check the dictionaries. Don't send them anywhere:** they stay on this PC.
   - For each of the nine modules, run `lacerte_field_dictionary` with `limit: 0` and record `count`.
   - Search the plain copies from step 1 (the installed files are encrypted now) and your specs for step 2 for anything that isn't a test value: names, SSNs, EINs, addresses or account numbers in `concept`, `label` or `notes`. Report how many you found and in which ids, not the values.
   - List every folder on this PC, or on a drive or share it uses, that holds a copy of dictionary files (the backup from step 1, `phaseB-work`, zips). Paths and dates only. v0.2.32 encrypts the copies inside the install by itself; the others are plain text and I'll decide what happens to them. Don't delete any.
   - Keep the snapshots of the test clients on this PC until the answers to step 5 are used. Don't send them.

7. **Protect the work.**
   - OPERATOR: after steps 2 and 3, I run `lacerte-mcp dictionary export --out <file>` myself, type the password, and keep the file off this PC. Never ask me for the password. Then record `doctor`'s "Field dictionary" row (expected: green).
   - `lacerte_field_dictionary` (module I, `search: "W-2 wages"`): record whether `1040.w2.wages` is found.
   - Right after the update, `dictionary status` lists "Plain copy" lines for the update's own backup; the server encrypts those after an hour, without a restart. A little over an hour after the update, run it again: expect no such line. If there are any, record them and run `lacerte-mcp dictionary protect`.
   - Don't run `dictionary export --plain`, `dictionary location` or `dictionary fingerprint` unless I ask.

**Report.** A new section at the top of `lacerte-pc-phase-a-report.md`, headed `## Phase B run 2 (v0.2.33), <date>`, with:
- each step: PASS, DIFFERENT (what differed) or NOT RUN (why);
- the update output, the nine entry counts before and after, the "Always-on server" row and the live read;
- each batch's output and time;
- every row that was refused, with its full message;
- the answers to step 5.

Live detail writes stay off for this whole run. Never send `dryRun: false`.
