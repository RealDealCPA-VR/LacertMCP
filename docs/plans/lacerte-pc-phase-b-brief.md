# Phase B brief: the Individual (1040) return, end to end

For the agent on the PC that has Lacerte installed, and the operator working with it. Phase A proved the plumbing on this PC (stages 0–6.5). Phase B maps the 1040 input lines the firm uses most, then prepares one test return through the MCP as a proposal, has it reviewed and approved on the control page, and commits it.

The roadmap is `docs/plans/ai-preparation-roadmap.md` (Phase B). The first return type is **Individual (1040)**, decided 2026-12-15.

## What this is

- **Mapping** is most of the work. The MCP writes only lines in its field dictionary, and each entry is recorded on this PC: type a value on a test client, diff the data before and after, record which row changed. Today four 1040 lines are mapped: taxpayer first name and W-2 boxes 1, 3 and 5.
- **The exit** (roadmap): at least 90% of the input lines on last year's returns have a verified mapping, and one return is prepared, approved and committed end to end. `lacerte-mcp line-usage` measures the first part.
- **Mapping goes by screen**: one snapshot pair per Lacerte screen, with every field on it typed once, then one `map-diff record-batch` for the pair (since v0.2.30; before, one `record` per field).

## Rules

Everything in the Phase A brief's **Rules** and **Hands-off runs** sections applies: <https://raw.githubusercontent.com/RealDealCPA-VR/LacertMCP/master/docs/plans/lacerte-pc-phase-a-brief.md>. In particular:

- **Typing and writing only on test clients** (`ZZTEST3`, or a new `ZZTEST4` OPERATOR makes in Lacerte). Never `ZZTEST1` or `ZZTEST2`. Never type into, write to, rename or delete a real client's return.
- **No real client data leaves this PC.** Test-client values, Series:Code numbers, screen titles, field labels and counts are fine in the report. A real client's name, SSN, address, amount or client number is not.
- **Never set, reset, ask for or type the approval PIN.** Never type the operator's Intuit password.
- **Live detail writes stay off** except in Stage B4, which turns them on and off again.
- **Minimize every window running as Administrator** before screen control starts (OPERATOR).
- **Never write, copy, move, rename or delete Lacerte's files.** Reading option and `.ini` files is fine.
- **Data handling (§7216).** Until the operator says the compliance review is done, Phase B uses test clients and made-up documents only. `line-usage` (Stage B1) reads every return in a folder but prints only counts. If the operator hasn't cleared even that, skip B1 and map in the order of Stage B2's list.

## Stage B0: ready (OPERATOR)

1. `lacerte-mcp update`, then `lacerte-mcp login` in a normal PowerShell window until it ends with "lacerte-mcp commands can read Lacerte". Record both.
2. `lacerte-mcp doctor`. Record any row that isn't green.
3. Record the tax years installed on this PC, and which one has last season's returns (most likely TY2024). Mapping uses the current year (TY2025, where `ZZTEST3` is). The usage count uses last season's folder.

## Stage B1: which lines the returns use (read-only)

`line-usage` reads each client's detail file in one data folder and counts, per Series:Code, how many clients have a value there (typed or calculated, from ImportSrc). It also counts the DATA1 columns with a value. It marks which lines are mapped and prints the coverage. It prints only counts, never an amount, a name or a client number, and leaves out `ZZTEST` clients.

1. Time it on 20 clients of last season's Individual folder (`--data-path` is that folder; the default is the folder Lacerte's settings use for the year):

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" line-usage --tax-year 2024 --limit 20
   ```

   Record the output and how long it took. If Lacerte is open and the read stops with 9207 or takes much longer, ask OPERATOR to close Lacerte and run it again.

2. Work out the time for all clients. Under an hour: run it on all of them. Longer: ask OPERATOR whether to run it now, overnight, or on 300 clients (`--limit 300`).

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" line-usage --tax-year 2024 --top 120 --out "$env:USERPROFILE\Desktop\line-usage-ty2024.json"
   ```

   Record the full output in the report. It is counts only, so it can go in verbatim. Keep the JSON file on this PC: OPERATOR may paste it to me.

3. Run it once on TY2025 too (`--tax-year 2025 --limit 50`) and record whether the top Series numbers match TY2024. Codes can move between years.

**Reading the list.** The *typed* column is what a preparer enters, which is what Phase B maps. *Calculated*-only lines (codes 6 and 8 on a W-2) are Lacerte's work. They are mapped only when a source document carries them, like W-2 boxes 4 and 6. Series is not the screen number: the W-2 screen is "Screen 10" in Lacerte, and its rows are Series 11. Stage B2 finds each screen's Series the first time it is mapped.

## Stage B2: map one screen at a time (on ZZTEST3)

For each screen in the order below, as the B1 list adjusts it (screens holding the most used unmapped Series first):

1. Snapshot `before.json` (the Phase A brief's Stage 5 item 1 command, `--client ZZTEST3`, TY2025, in an empty scratch folder). Since v0.2.29 `snapshot` refuses while ZZTEST3 is open in Lacerte: Lacerte saves some rows only when the client is closed.
2. OPERATOR opens `ZZTEST3`, goes to the screen, and types **a different value into each field** to be mapped:
   - amounts `100101`, `100102`, `100103`, … in field order;
   - text `MAPA01`, `MAPA02`, … (no real names);
   - dates `01/02/2001`, `01/03/2001`, …;
   - for a checkbox or a choice, one field per snapshot pair, on its own.

   For each field, OPERATOR presses F1 and notes the screen and code Lacerte's Help shows. Use the screen's **Add** button for a new form instance (not Ctrl+A). OPERATOR closes the client.
3. Snapshot `after.json`, then `map-diff compare --before before.json --after after.json`. Record the full output (test data). Note the Series the screen's rows went to.
4. One `map-diff record-batch` for the pair (v0.2.30 or later), with one row per field; `Schema/FieldDictionary/README.md` has the file's format. Or one `map-diff record` per field; the row keys and the options mean the same. Use `--expect` for the value typed, `--code <series>:<code>` with the code F1 showed, and `--screen` and `--label` exactly as Lacerte shows them. Add `--data-type text|date|integer|bool|percent|decimal` and `--max-length` for a non-amount field (`percent` is percentage points, 23 for 23%; `decimal` is any other number that isn't money, such as an exchange rate or a rate Lacerte stores as a fraction, with `--notes` saying which). For a value with a line break, put it in a file and pass `--expect-file <file>` instead of `--expect`. For example:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" map-diff record --before before.json --after after.json --id 1040.int.amount --concept "1099-INT box 1 interest income" --form 1099-INT --line 1 --expect 100101 --code <series>:<code> --screen "<screen title>" --label "<field label>"
   ```

   A DATA1 field (the client screen) has no `--code`. When the pair changed other columns too, `record` names them: add `--ignore <column>` for each other field typed in this pair. If `record` refuses, record its full message and go on with the next field: it is a finding.

   Ids: `1040.<form>.<field>` in lower case with underscores, e.g. `1040.w2.federal_withholding`, `1040.int.amount`, `1040.div.qualified`, `1040.taxpayer.ssn`, `1040.spouse.first_name`, `1040.dependent.first_name`.
5. Delete the snapshots. Leave the typed values in `ZZTEST3`; the next pair has new values, so they don't get in the way.
6. After each screen: `lacerte_field_dictionary` (module `I`) lists the new entries. Record their ids, Series:Code, screen and label.

**Screens, in a starting order** (B1 decides the real order; skip a field Lacerte calculates and no document carries):

1. **W-2, the rest:** employer EIN and name, box 2 federal income tax withheld, boxes 4 and 6 (Social Security and Medicare tax withheld), box 12 code and amount (the first row), boxes 15–17 state, state ID, state wages and state withholding, taxpayer/spouse.
2. **Interest (1099-INT):** payer, box 1 interest, box 3 U.S. bond interest, box 4 federal withholding, box 8 tax-exempt interest.
3. **Dividends (1099-DIV):** payer, box 1a ordinary, 1b qualified, 2a capital gain distributions, 4 federal withholding, 5 section 199A dividends.
4. **Client information:** taxpayer last name, middle initial, SSN, date of birth, occupation; spouse the same; address, city, state, ZIP; filing status; phone and email. Text and date fields: one screen, several pairs if needed.
5. **Dependents:** first and last name, SSN, relationship, date of birth, months lived in the home.
6. **Pensions and IRAs (1099-R):** payer, box 1 gross distribution, 2a taxable amount, 4 federal withholding, 7 distribution code.
7. **Social Security (SSA-1099):** box 5 net benefits, box 6 voluntary withholding.
8. **Federal estimated payments:** each quarter's amount, and last year's overpayment applied.
9. **Itemized deductions:** 1098 mortgage interest, real estate taxes, personal property tax, cash charitable contributions, non-cash charitable contributions.
10. **Schedule C:** business name, principal business code, gross receipts, returns and allowances, and the expense lines B1 shows in use.
11. Then the top of the B1 list that is still unmapped: likely 1099-B / capital gains, Schedule E rentals, K-1s, IRA contributions, education, state items.

Stop after each screen and report. I copy the entries into the shipped dictionary in the next release, as with the W-2 entries in v0.2.24.

**What B2 found** (state per field, value columns, grid rows, owner codes, dropdown and country codes, fields not on the 2025 screens) is kept in `docs/plans/phase-b-b2-findings.md`. It decides how Stage B4 writes.

## Stage B3: coverage

After each release with new entries: `update`, then `line-usage --tax-year 2024` again, and record the coverage lines. The aim is 90% of typed detail lines.

## Stage B4: one test return end to end (later; its own prompt)

When the lines on a simple set of made-up documents are all mapped (a W-2, a 1099-INT, a 1099-DIV and estimated payments), I write the prompt for this. The outline:

- OPERATOR makes `ZZTEST4` in Lacerte (or uses `ZZTEST3`), and OPERATOR sets the approval PIN on the console if it isn't set.
- The agent prepares the return from the made-up documents with the `lacerte_individual_return_entry` prompt, as a proposal.
- OPERATOR reviews it on the control page and approves it with the PIN. Live detail writes are on for the commit only.
- The MCP commits, verifies each line by reading it back, and OPERATOR checks the lines on Lacerte's screens.
- `detail-restore` takes it back out.

A real client's return follows only after the §7216 review.

## Stage B5: calculated results (finish Phase A Stage 6.2, read-only)

Can Lacerte's computed figures be read back? Phase A's answer for exports was "different": Print > Tax Return > File (PDF) on `ZZTEST3` ran the e-file check and said "Done", but no PDF was found.

1. Read Lacerte's option and `.ini` files (read only) for any key with `PDF` or `Export` in its name. Record the file, the key and its value (paths only).
2. OPERATOR prints `ZZTEST3`'s return to PDF (Print > Tax Return > File (PDF)) and notes the time. Search for `*.pdf` files changed in the last 10 minutes under the user profile, `C:\LACERTE`, the TY2025 program folder and the data folder. Record where it landed, or that it didn't.
3. With no client open, OPERATOR tries the client list's Export, and any "print to file" or client-summary report. Record each menu path, its options, and where the file lands and in what format. Use `ZZTEST3` only. Don't copy a file with real client data off this PC.

## Report format

A new run section at the top of `lacerte-pc-phase-a-report.md` (one report file for both phases), headed `## Phase B run <n> (v<version>), <date>`, with:

- **Stage results:** each stage and item: PASS, DIFFERENT (what differed) or NOT RUN (why).
- **line-usage:** the full output, and the time it took.
- **Each screen:** the compare output, each `record` output, and the new entries (id, Series:Code, screen, label).
- **Every error,** with the command that caused it.
- **Left on this PC:** what was typed into the test clients, and live detail writes on or off.
