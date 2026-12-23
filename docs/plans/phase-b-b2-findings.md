# Phase B, Stage B2: what the mapping run found

From the PC's B2 update of 2026-12-16 (ZZTEST3, TY2025, v0.2.28). This file keeps the findings that change how the MCP must write a 1040, so Stage B4 (one test return end to end) is designed from them. Everything here comes from test-client values; no real client data.

## B2 finished (the PC's report of 2026-12-23, v0.2.28)

- All nine modules' dictionaries are recorded on the PC with `map-diff record`: **58,665 entries**, 8-12 MB per large module, backups taken. They reach this repository only when the operator copies them here.
- 38 rows were refused as "Lacerte's copy" (list under round 21 below) and are recorded again from the PC's saved specs (`phaseB-work`) on v0.2.30 or later.
- `1041.client.state_return` stays out on purpose: that row was a side effect of a test. Its `--expect --` was refused on v0.2.28 (fixed in round 21).
- **Speed.** 45-170 rows an hour; the last 30,000 rows took about three days. Two causes, both paid on every `record`: v0.2.28's slow dictionary parse (fixed in v0.2.29, which the PC did not have yet), and a compare of the two snapshots that searched row by row (1.8 s here for 13,000 rows with 500 added; 0.06 s since round 22). `map-diff record-batch` (round 22) pays both once per pair and writes the file once: 500 rows into 13,000 entries take about 0.6 s here.

## Where the mapping stood on 2026-12-16 20:50

- Every hand-entry field on the 2025 personal-return screens has been typed into ZZTEST3 and has a recording table (about 170 tables). ID numbers (SSNs, EINs, account numbers and the like) are left for the operator.
- The PC's installed `individual.json` holds **6,630 entries**. About 6,300 more rows are queued in background chains (about 12 s per row), so the file will hold about 13,000.
- 8 rows failed to record: 6 Schedule A rate rows (no `decimal` type; queued again as `percent`), and 2 W-2 rows refused with no workaround (`1040.w2.wages.states` and `1040.w2.electronic_filing_w_2_employee_if_different_client.e_name`; the refusal mentions Prefix 2, Code 810, Suffix 1000, ImportSrc `isCalculated`). The full refusal text is needed to say why.
- Only 4 entries ship today (taxpayer first name, W-2 boxes 1, 3 and 5). The rest reach this repository only when the operator copies the PC's `individual.json` here.

## Fixed in round 19 (v0.2.29)

- **Speed.** Parsing the dictionary compared every entry with every other one. At 6,630 entries that took about 11 s, and `record` parses the file twice, which is most likely the 12 s per row. At 13,000 entries it was 44 s per parse. Parsing, `record` and the update merge are now linear: 13,000 entries parse in about 0.2 s, and `record` into them takes about 0.6 s.
- **`decimal` data type**, for numbers that are not money: exchange rates, and rates Lacerte stores as fractions (`0.01234` for 1.234%). `percent` means the percentage points Lacerte stores (`23` for 23%). The six Schedule A rows should be recorded again as `decimal`, with a note that they are fractions.
- **`map-diff snapshot` refuses while the client is open in Lacerte** (its lock file, `ZZTEST3.IL5`), because Lacerte saves some rows only on close (screen 24 lost 31). `--allow-open` is only for a lock file left behind after Lacerte closed.
- **`snapshot --out s68a`** now writes `s68a.json`.
- **`record --expect-file <file>`** takes the value from a file, for a value with a line break (the Ctrl+E heading 5200:504:0). Line breaks match whether Lacerte stored CR, LF or CRLF. The write path still refuses line breaks, so that field can be recorded but not written.
- **`lacerte_field_dictionary` pages.** With no search it returned every entry: several MB at 13,000 entries. It now returns 100 at a time (`limit`, `offset`, `hasMore`, `nextOffset`), names the forms matched (`byForm`) when there is more, and its search matches every word against the screen and label as well.

## What a writer must know that entries don't say yet

These decide whether a B4 write lands on the right row. Today they are only in each entry's free-text notes, or nowhere. Each needs a decision before B4. The proposals are mine; none is built.

1. **State (StateAbbr).** Every detail row the PC has seen has a state: `US`, or the client's "Assign entries to" state for state-allocatable fields (`KY` on ZZTEST3). Dates, codes and text are `US`, with exceptions (25:48 US; 32:65 a date on KY; 32:83/85/88 US). Some federal rows are stored on KY too (5200:452, 453, 501–512; Form 2848 Rep #3/#4 flags; Form 7205, 4547, 8805, 8288-A amounts). So:
   - `needsState` is true for every detail entry recorded so far (the row had *some* state), so it tells a writer nothing;
   - `lacerte_detail_write` defaults `stateAbbrev` to blank, which the PC hasn't seen Lacerte store;
   - the write gate ignores the state.

   *Proposal:* `record` keeps the row's StateAbbr as seen. An entry seen on the assigned state is "assigned"; one seen on `US` is `US`. The MCP reads the client's "Assign entries to" state and fills it in. A blank, or a state that contradicts the entry, is refused. *Needed from the PC:* where "Assign entries to" is stored (toggle it on a test client and compare).
2. **Which column holds the value.** A detail row has an Amount and a Description. `record` accepts the value in either, but the entry doesn't say which. `lacerte_detail_write` requires both. *Proposal:* the entry records the column. *Needed from the PC:* how dates, checkboxes and dropdown codes are stored (Amount or Description).
3. **Grid rows (Suffix).** Single fields are Suffix 1000. Grid and Supporting Detail (Ctrl+E) rows are Suffix = row number (1, 2, …), and the Supporting Detail header is Suffix 0. An entry recorded from row 1 keeps Suffix 1, and the write gate matches the Suffix exactly, so **row 2 of every grid is refused** (the same problem the Prefix had in round 9). The DCN grid (75:52) stored rows as Suffix 2 and 3, with no 1. *Proposal:* an entry recorded from a grid row matches any row 1–999; Suffix 0 and 1000 stay exact. *Needed from the PC:* which recorded tables are grids.
4. **Owner (T / S / J) is a code on the screen, not the TSJ column, and its values differ by screen:**
   - K-1s, 2441, 3903, general business credits: blank = T, 1 = S, 2 = J;
   - oil & gas, depreciation: 1 = T, 2 = S, blank = J;
   - 8283: 1 = T, 2 = S.

   The return-entry prompt says "set the detail row's `tsj`", which is wrong for these screens. *Proposal:* owner codes are entries like any other, with their value list (see 6).
5. **Spouse columns** are mostly the taxpayer's code + 50. Exceptions: the KY-only columns on screen 24 are consecutive (123/124), the 2441 prior-year pair is 73/74, and statement flags are 170/171. They are separate entries already. Each entry's label must say taxpayer or spouse, so a writer picks the right one.
6. **Dropdowns, option groups and countries store codes, not the text shown:**
   - option groups store the option's number (3468 Q7–Q11: 916–920; 8835: 1030/1032/1033);
   - combos store a list position or a Lacerte code. Form combos differ per screen (8829 Sch C = 3; 2106 Form 2106 = 0; 4562 Oil & Gas = 15). Form 56 "Other" stored 6, not 8, so the values are not positions. Form 2848's designation stores the letter (a, b, c);
   - countries: IRS two-letter codes on most screens and on 5471; full names on Foreign Wages, 2441 provider, 3468 lessee, Form 4720 and Form 4547; 2-letter codes on Form 926 and 8621. 1042-S mixes both on one form (15f code, 12f/13b names). The 1040-NR treaty dropdown stores country code + position in that country's list ("AU - 17" → `AU3`), not the article;
   - currencies: ISO codes (AWG, AUD).

   *Proposal:* an entry whose stored value is a code carries its value list (stored value → what the screen shows), and a write takes the meaning and stores the code. Until then, B4 avoids these fields or the operator confirms each one.
7. **Range checks Lacerte enforces:** HSA amount -1..9,550; 2441 MFS flags 0..1; 4562 state AMT type 1..2. The write path doesn't know them.
8. **Laid out in a way no rule infers:** the 1040-NR Schedule NEC grid is stored column by column (US withholding 71:32–43, 10% 44–55, 15% 56–67, 30% 68–79, Other 1 80–91, Other 2 92–103, rows in screen order; the 871(m) row is at 71:143–148; gambling rows are scattered, 128–137). Schedules C and M and Schedule E-1 of Form 5471 don't follow screen order either. Writers must use the entries, never code arithmetic.
9. **Percent values:** some fields store fractions (Schedule A rates, 0.01234 = 1.234%), others whole points (Wks H-1 pro-rata share: typed 23.4567, stored 23). The entry's type and notes must say which (see "decimal" above).
10. **Values the write path can't carry:** a description with a line break (the write refuses line breaks); combo boxes that keep 7 characters (5471 Sch O 87:801); numeric-only line numbers ("2B" kept 2, Form 4720 4200:25/125/225); a 5471 foreign tax year that needs a full date, not a year.

## Not mapped, and why (not gaps)

The PC checked every input-sheet code not in the dictionary against the 2025 screens. None of these are fields that can be mapped by typing:

- **Not on the 2025 screens:** partnership K-1 993/2992, 474/475, 999/994 and the partnership Section 965 block (series 55, 1239–1277); S corp 993/2992, 474/475; estate/trust 254/256/28; Sch F 71; old Schedule B codes 808, 809, 822, 823 (3115); sheet codes whose field the 2025 screen stores under another, already mapped code (26.1 p3, KY 53.295, 45.6, 24 p3 DPAD, 20.2 p5, 3.2 p2, 38.2 p4, 42). Depreciation 279 and 80 appear only with several assets.
- **Display-only:** the PRIOR YEAR AMOUNTS pages (sheet codes 1000+), shown greyed and filled by proforma.
- **Left for the operator:** IDs (SSNs, ITINs, EINs, GIINs, foreign TINs, account numbers, KY LLET/NRWH numbers, SSA/RRB claim numbers, driver's licence data, PINs, transferee tax IDs), Form 2439's shareholder SSN (filled from the client record), and e-file PDF attachments (a file picker only).
- **Not shown for a 1040 client:** Form 4547's Withholding Agent section.

*Proposal:* these go in a separate list (the PC's `sheet_codes` work, with a reason per code), not as dictionary entries, because an entry grants a write. `line-usage` can then report a used code that is on this list as "known, not mappable" instead of a gap.

## Lacerte's input sheets are not reliable labels

The printed sheets (`ind\usinputsheets.i25`, `ky\kyinputsheets.i25`) often put a code on a different line from its prompt (3115, 5471, 2848 Rep #4, 1040-NR "Days in 2025" holds the 2024 count, the W-4 block), leave out 2025 fields (7400:263/264/266/267, 7400:148, 5100:1714/1795/1888/1890, 5200:455/456, 5300:516/517, 2729:1/373/374/375/381; Form 2120's grid; 3115's 75:189–192, 336/337, 824/825, 76:801), and mangle grid sub-codes. The PC labelled entries from the screen and from the unique value typed in each field, and confirmed doubtful ones by changing one value and snapshotting again. Any import of sheet labels needs that check.

The PC's second note (2026-12-17, from the 1120-S and K-3 work) adds more of the same:

- **A code printed one line off its prompt:** K-3 code 544, Form 8883 Part IV, Form 8697 codes 10 and 14, and the 8858 Schedule G and M rows.
- **Fields not on the blank sheets at all:** 8858 codes 283–286, 809, 810 and 812; 8621 codes 101 and 109; the K-3 Section 267A grid codes 535, 536 and 836.

## A Series means a different form in another module

Series 71 is Schedule K-2 in 1120-S but 1040-NR in Individual; 2300, 2600, 6900 and 7900 differ between those modules too. So a label, a value rule or a dictionary entry is never carried to another module by its Series and Code alone. The dictionary already keeps one file per module and looks labels up by module. Round 20 changed the two CLI rules that were learned on Individual returns:

- `map-diff compare` still leaves out Series 95 code 799/798 and the Series 1 counter and checksum in every module, but outside Individual the reason says it was seen on Individual returns, so a row typed on purpose isn't silently lost.
- `line-usage` leaves out all of Series 95 only in Individual; in another module only those four rows.

Other modules' facts: screen 100 (Manual Entry Forms) has no forms for a Kentucky S corporation.

## A typed row with the same text as a changed table cell (round 21)

On Estate, Exempt and Fiduciary returns `record --code` refused typed rows as "a row Lacerte changes by itself (Lacerte's copy of …)": a changed table cell (DATA2 `C2_5` = "OH") held the same text as the typed row (5100:817 Prefix 1, or 4600:90 Suffix 1000), and the same text alone made the row that cell's copy. Since round 21 a row is a copy only in Series 1 or 2 with a Code of 1000000000 or more. An `--expect` value of `--` is now read as the value.

The PC's B2 report has the full list: 38 rows, among them Benefit's 8822-B countries (AL, DZ, AD against DATA1 `C1_14`, `C1_71` and `C1_37`). To record again on v0.2.30 or later, from the same snapshot pairs:

- Fiduciary (9): `1041.misc.seller_financing.state_1`, `1041.int.payer_address.state`, `1041.pension.payer_state`, `1041.pension.efile_state`, `1041.disp.rp200920_responsible_party_state`, `1041.schh.sec_b.secondary.state`, `1041.elections.sec663b.beneficiary_name`, `1041.f2848.rep2_licensing_jurisdiction`, `1041.f2848.rep3_licensing_jurisdiction`.
- Exempt (25): `990.misc.principal_officer`, `990.misc.signing_officer_name`, `990.efile.business_rep_officer`, `990.efile.business_rep_officer_title`, `990.sch_r.exempt.domicile_state`, `990.sch_r.pship.domicile_state`, `990.sch_n.asset.recipient_city`, `990.sch_b.exclusive.recipient_state`, `990.disp.disaster_revocation_state`, `990.f2439.ric_state`, `990.f2439.shareholder_state`, `990.f990pf.grant_application.state`, `990.f3468.city`, `990.f3468.lessee.city_1`, `990.sch_a.medical_research.hospital_city`, `990.elections.f990pf.borrowed_funds.lender1.foreign_country`, `990.ss4.state`, `990.ss4.state_incorporated`, `990.f8822b.old_mailing.city`, `990.f8822b.old_mailing.state`, `990.f5471.branch.foreign_country`, `990.f5471.sch_o.part2_sec_a.state`, `990.f5471.sch_e.treaty_country`, `990.f926.transferee.city`, `990.f8886t.other_party.state`.
- Benefit (3): `5500.f8822b.old_mailing.country`, `5500.f8822b.new_mailing.country`, `5500.f8822b.new_business.country`.
- Estate (1): `706.f8275.passthrough_state`.

A row that is still refused as "Lacerte's copy" on v0.2.30 or later sits in Series 1 or 2 with a Code of 1000000000 or more; its Series and Code are needed to tighten the rule further.

## Hands-off notes for the brief

- Ctrl+A in Lacerte can create a blank record: never send it (the brief already says to use **Add**).
- F1 can open Intuit's Sign In window (session expiry), which blocks screen work.
- `map-diff snapshot` (and every CLI read) needs the CLI's own sign-in; `map-diff record` and `compare` read only snapshot files and need none. Signing in inside Lacerte didn't clear the CLI's "not signed in" stop; running `lacerte-mcp login` did, even with two leftover Intuit Sign In windows still open. Since round 20 the stop message says so.
- Dropdowns whose list opens with the first item highlighted: Down N lands on item N+1.
- Ticking a "same as" box (W-7 6900:71, 4547 9200:4) did not clear address rows already typed. 14039-B accepted two boxes ticked though the screen says one.

## Open with the PC

- The two W-2 refusals: the full `record` output and the pair's `compare` output.
- Assumptions to confirm when convenient: 1040-NR 871(d) boxes 71:149/150 (ticked together; order from the screen); 3115 75:189 and 75:336 (by elimination); 5471 Sch E-1 column (viii) shown with the same label as (vii).
- The DCN grid (75:52) rows starting at Suffix 2.
