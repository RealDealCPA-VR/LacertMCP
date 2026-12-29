# Field Dictionary

FP-3 of `docs/plans/filing-preparation.md`. Maps tax concepts ("1120 gross receipts", "1065 guaranteed payments", K-1 boxes) to where Lacerte stores them: a DATA1–DATA4 column or a detail-file Series/Code. Claude searches it through the `lacerte_field_dictionary(module, search?, taxYear?)` tool, which returns the entries a search matches and never the whole file.

**A file ships only entries recorded on the Lacerte PC.** `individual.json` ships four, all TY2025:
- since v0.2.18, `1040.taxpayer_first_name` (DATA1 `C1_2`, screen "1 - Client Information", label "Taxpayer first name", 20 characters), recorded with `map-diff record` on 2026-12-10;
- since v0.2.24, the W-2's boxes 1, 3 and 5, recorded on 2026-12-11. They are detail rows on screen "10 Wages, Salaries, Tips", Series 11, Suffix 1000, every W-2 (no Prefix):
  - `1040.w2.wages`: Code 3, "(1) Wages, tips, etc. (Ctrl+E if multi-state)";
  - `1040.w2.ss_wages`: Code 5, "(3) Social security wages";
  - `1040.w2.medicare_wages`: Code 7, "(5) Medicare wages and tips".

Every other file ships with zero entries. An entry is added only after the mapping has been observed with `lacerte-mcp map-diff` (below), and is shipped exactly as `record` wrote it (the PC's machine name is left out of `verifiedOn`). An `update` then reports the PC's own copy as "now shipped by the release". Never add an entry from memory, a forum post or a guess: a wrong field or code makes Claude write the wrong cell on a real return.

## Files

One file per module, named by `Modules.FileBasenameFor`: `individual`, `corporate`, `partnership`, `scorp`, `fiduciary`, `exempt`, `estate`, `gift`, `benefit` (`.json`). The csproj copies them to `bin\...\Schema\FieldDictionary`, next to `Schema\FieldAccessMap`, and `FieldDictionaryLoader` reads them from there.

```jsonc
{
  "module": "C",
  "entries": [
    {
      "id": "1120.gross_receipts",          // stable; letters, digits, . _ -
      "concept": "Gross receipts or sales",
      "form": "1120",
      "line": "1a",                         // optional
      "kind": "field",                      // "field" | "detail"
      "table": 1,                           // kind=field: 1..4
      "field": "C1_37",                     // kind=field: C{table}_{n} or C{table}_G{n}
      "needsSubclient": false,              // must be true exactly for DATA2 / DATA4
      "needsState": false,                  // must be true exactly for DATA3 / DATA4
      "dataType": "amount",                 // amount | text | date | bool | integer | percent | decimal
      "maxLength": 15,                      // optional: the most characters the field holds (from the snapshot)
      "screen": "1 - Income",               // where the value was entered in Lacerte (map-diff --screen)
      "label": "Gross receipts or sales",   // the field's label on that screen (map-diff --label)
      "notes": "optional",
      "taxYears": [2024],                   // optional; omitted = every year
      "verifiedOn": "TY2024 on LACERTE-PC, 2026-11-20",
      "source": "map-diff"                  // map-diff | manual
    }
  ]
}
```

(The example values are illustrative only — they are not a verified mapping.)

A `kind: "detail"` entry has `series` and `code` (integers) and optional `prefix` / `suffix` instead of `table` / `field`. The Prefix is the form's instance number (W-2 #1 is Prefix 1, a second W-2 Prefix 2): an entry without one applies to every instance, and one with a `prefix` is limited to that instance (the server refuses the others with 9012). Since v0.2.20 the loader reads the `prefix` of a `source: "map-diff"` detail entry as unset, unless another detail entry maps the same Series/Code/Suffix for overlapping years; only a hand-written (`manual`) entry, or one of two that share a row, is limited to its instance. For detail entries, `needsState` is true when the observed row carried a state.

The loader is strict. Any of the following rejects the **whole file**, which then loads as empty (fail-closed) and `lacerte_field_dictionary` reports a `loadError`:

- an unknown property, `kind`, `dataType` or `source`;
- a missing required property;
- a `module` that doesn't match the file;
- duplicate ids;
- two entries pointing at the same target for overlapping tax years.

Code and tests can validate a file with `FieldDictionaryLoader.ValidateFile`, which uses the loader's own parse path.

**Numbers that are not money (round 19).** `percent` is a percentage in the points Lacerte stores (`23` for 23%). `decimal` is any other number with decimals: an exchange rate, or a rate Lacerte stores as a fraction (`0.01234` for 1.234%, as on Schedule A's rate rows); say which in `notes`. `amount` is money. A release that adds a data type must not ship an entry using it: `update` runs the CLI already installed, whose loader would reject the release's file. The next release can.

**Size (round 19).** A Phase B file holds about 13,000 entries. Parsing, `record` and the update merge are linear in the number of entries (13,000 entries parse in well under a second; before round 19 the duplicate check alone took 44 s, and `record` parses the file twice).

## Encryption, location and fingerprint (round 25)

The files in this folder and in a release zip are plain JSON. **This repository and its releases are public, so a dictionary that should stay private must not be committed here.**

On an install, `FieldDictionaryStore` keeps each file encrypted with Windows DPAPI (current user by default) under the same name:

```jsonc
{ "format": "lacerte-mcp/encrypted-dictionary/1", "about": "...", "scope": "user", "data": "<base64>" }
```

- **Reading and writing** goes through `FieldDictionaryLoader` / `FieldDictionaryStore` only; no other code decrypts or encrypts these files. A write keeps the protection the file has. A file encrypted for another account or PC loads as empty (fail-closed) and is never overwritten by `record` or an update.
- **`FieldDictionaryGuard`** encrypts plain files on an install when the server starts, and with `lacerte-mcp dictionary protect`. It leaves a source checkout and build output alone.
- **`FieldDictionaryLocation`** decides the folder: `LACERTE_DICTIONARY_DIR`, else `dictionaryDir` in the install's `install.json`, else `FieldDictionary` next to `FieldAccessMap`. A named folder that can't be reached grants nothing; the install's own copy is not used in its place.
- **Fingerprint entries** are ordinary-looking entries whose ids are listed in `markers`, inside the encrypted content. The loader takes them out before anything else sees the file. A plain export says only how many there are (`markersIncluded`), and is refused wherever they can't be told apart, so that no server ever takes one for a mapping.

## What a dictionary entry changes

A dictionary entry is not just documentation. It also gates the access-map fallback (FP-1a). When a field has no literal entry in `Schema/FieldAccessMap` (base or year overlay), and the module's dictionary lists that exact table and field for the tax year, `FieldAccessMapLoader` classifies it by the SDK manual's range rules:

- `C1_n` and `C3_n` are ReadWrite.
- `C2_n` and `C4_n` with n ≥ 2 are ReadWrite, while `C2_1` and `C4_1` are ReadOnly.
- `C5`–`C7` non-global fields are ReadOnly.
- Unlisted `C1_G*`, `C2`–`C4_G2+`, `C6_G*` and `C7_G*` fields are Hidden. Unlisted `C5_G*` fields are ReadWrite.

The provenance shows as `accessSource: "sdk-range-rule"` in a refusal's context.

Literal entries and year overlays always win. For example, an overlay `NotSupported` still blocks the field. A field that is not in the dictionary stays Unknown (9012), as before.

### Writes need the Lacerte screen and label (round 6)

Access alone does not make a field writable. `lacerte_field_write` (and its bulk form and proposals) writes a field only when its Lacerte **screen** and **label** are recorded: in this dictionary (`screen` + `label`, from `map-diff record --screen --label`), or on its access-map entry. Otherwise it refuses with `9026 FieldNotIdentified`, dry run included. Why: on the office PC the first field write went to `C1_G13`, one of three Individual fields the SDK manual lists as writable. The manual calls them only "Global field"; the operator could not find the value anywhere in Lacerte, a sibling field (`C1_G12`) held the client's create date, and the field kept 3 of the 8 characters sent. `lacerte_field_access_map` lists the writable fields (`writable`) with their screen, label and width (`lacerteFields`).

The value is also checked before anything is sent to Lacerte, dry run included: longer than `maxLength`, or not a number for an `amount` / `percent` / `integer` / `decimal` field, is refused with `9027 ValueTooLong`. `maxLength` comes from the after snapshot (the data driver's width of the text column) or `--max-length`; amount and other numeric columns carry no width.

## Building it: `lacerte-mcp map-diff`

Run this on the Lacerte PC against a **test client**, never a real taxpayer.

1. Take a "before" snapshot:

   ```
   lacerte-mcp map-diff snapshot --data-path C:\Lacerte\24tax\CData --year 2024 --module C --client TEST1 --out before.json
   ```

2. In Lacerte, open the test client and enter **ONE known, distinctive value on ONE input screen**, such as `123457` in gross receipts. Avoid round numbers and zero. Then close the client so Lacerte saves it.
3. Take an "after" snapshot with the same command and `--out after.json`.
4. Check what changed:

   ```
   lacerte-mcp map-diff compare --before before.json --after after.json
   ```

5. Record the mapping:

   ```
   lacerte-mcp map-diff record --before before.json --after after.json --id 1120.gross_receipts --concept "Gross receipts or sales" --form 1120 --line 1a --expect 123457 --screen "<the Lacerte screen>" --label "<the field's label on it>"
   ```

   `--screen` and `--label` are required: write them as Lacerte shows them, so the operator can find the field again. `record` prints them back with the field's width.

`record` refuses unless the diff contains exactly one of these:

- one changed field cell with a non-blank new value; or
- one added or changed detail row.

One entry in Lacerte changes more than the field. These are left out by themselves (`compare` lists them under "Left out" with the reason):

- **Lacerte's bookkeeping**, which changes on every save: detail rows Series 95 Code 799, the save counter Series 95 Code 798, its copy Series 1 Code 1000110084 and the same count in the Individual DATA1 column `C1_G84` (since v0.2.19), and the checksum Series 1 Code 1000110082.
- **Lacerte's copy of the field as a detail row:** Series 1 with the cell's code (DATA1 `C1_n` is Code `1000100000 + n`, e.g. `C1_2` → `1000100002`), or an added or changed detail row in Series 1 or 2 with a Code of 1000000000 or more whose description is exactly the cell's new text (not a number). It belongs to that cell's change, and is left out with the cell when the cell is `--ignore`d. A row anywhere else is never a copy, whatever it holds: before v0.2.30 the same text alone was enough, so on Estate, Exempt and Fiduciary returns a changed DATA2 `C2_5` = "OH" claimed every typed state field holding "OH" (5100:817, 4600:90) and `record --code` refused them. When a cell and a typed row hold the same value, `record` names both: `--code` records the row, and `--ignore <series>:<code>` leaves the row out when the cell's field is where the value was typed.
- **Columns Lacerte sets itself** (Individual `C1_22` full name and `C1_37` sort name, built from the first and last name, and the flag `C1_42`, set 0 → 1 when the first name was entered).

Observed on TY2025 Individual (typing a first name on "1 - Client Information" changed `C1_2`, `C1_22`, `C1_37`, a flag `C1_42`, detail rows Series 1 Code 1000100002 and 1000100042, and Series 95 Code 799).

**One entry, several detail rows.** Typing one W-2's wages (123457) on Lacerte's W-2 screen put the amount in Series 11 Prefix 1 Suffix 1000 codes 3, 5 and 7 (wages, Social Security wages, Medicare wages), set code 6 to 7654 and code 8 to 1790 (the taxes Lacerte works out), and added description rows 800, 810 and 850. Pick the row you typed in with `--code <series>:<code>` (`--code 11:3`; a bare `--code 3` works when only one changed row has that code; `--prefix` / `--suffix` narrow it further). Lacerte's Help (F1) on the field names it: "Screen 10; Code 3". The screen number is not the series. The picked row must hold `--expect`; the other changes are listed as "Also changed by this entry" and not recorded. When `record` refuses, it names the `--code` values of the rows holding the value.

When it still refuses, it lists what is left and the `--ignore` values that would leave the others out. `--ignore` takes a column (`--ignore C1_42`, its detail-row copy goes with it) or a detail row as `series:code` (`--ignore 95:799`, or `95:*` for a whole series); repeat it as needed. Only leave out what Lacerte changes by itself when you enter that one value; otherwise re-take the snapshots with only one value entered. Snapshots from v0.2.16 work as they are.

**A value that looks like an option.** `--expect --` works since v0.2.30 (before, `--` ended the options and the ones after it were refused). For a value spelled like one of `record`'s options, join it with `=`: `--expect=--label`. `--expect-file` takes any value.

**Many rows at once: `record-batch` (since v0.2.30).** When a pair holds many typed values, put one object per mapping in a JSON file and record them in one call:

```
lacerte-mcp map-diff record-batch --rows rows.json --before before.json --after after.json
```

```json
[
  { "id": "1040.int.amount", "concept": "1099-INT box 1 interest income", "form": "1099-INT", "line": "1", "code": "12:1",
    "expect": "100101", "screen": "11 - Interest Income", "label": "Interest income", "dataType": "amount" }
]
```

- The keys are `record`'s options: `id`, `concept`, `form`, `line`, `dataType`, `notes`, `screen`, `label`, `maxLength`, `expect`, `expectFile`, `code`, `prefix`, `suffix`, `ignore`, `before`, `after`. A row's own `before` / `after` replace the ones on the command line, so one batch can cover several pairs (keep a pair's rows together: each pair is loaded once). `--ignore`, `--all-years`, `--replace`, `--allow-read-errors` and `--schema-dir` apply to every row.
- Every row passes the checks `record` makes, and the file comes out as if `record` had run once per row, in order. A refused row is listed with its number, id and reason, and the others are written. Fix the refused rows and run the same file again: the recorded ones are only updated.
- The dictionary is read and written once. If that write fails, nothing is recorded.
- A mistake in the rows file itself (an unknown or repeated key, a `suffix` that isn't a whole number, not UTF-8) stops the batch before anything is recorded.
- One batch writes one module's dictionary. Don't run two `record` or `record-batch` calls on one module at the same time: the one that finishes last replaces the other's file.
- From a tab-separated table with the keys as column names, in PowerShell:

  ```powershell
  Import-Csv table.tsv -Delimiter "`t" -Encoding UTF8 | ConvertTo-Json | Set-Content rows.json -Encoding utf8
  ```

Other rules:

- **Unreadable tables.** `record` also refuses when a table could not be read in either snapshot. A change there would be invisible, so a coincidental change elsewhere could be recorded instead. If that table really doesn't exist for the client, override with `--allow-read-errors`, which requires `--expect`.
- **`--expect` (required).** Proves the recorded cell or detail row holds the value you typed.
- **Width.** Snapshots taken with v0.2.16 or later record each text column's width; `record` stores the recorded field's width as `maxLength` (override with `--max-length`) and refuses when the stored value is already longer than it. Snapshots from older versions carry no widths: pass `--max-length`, or the field is written without a length check.
- **Tax years.** By default an entry covers only the snapshots' tax year. Recording the same mapping for another year widens `taxYears`. If the id is already mapped to a different target, `record` refuses: Lacerte may have moved the field that year, so use a year-specific id. `--all-years` records the mapping for every year, and `--replace` overwrites a wrong mapping.
- **Detail rows.** The observed `suffix` is recorded as seen; per the SDK, Suffix starts at 1000 for standard fields. The `prefix` is not recorded (since v0.2.19): it is the form's instance number (the v0.2.18 run's second W-2 was refused because the entry kept Prefix 1), so the entry applies to every instance. `record` prints the instance it saw. `lacerte-mcp update` drops the `prefix` from detail entries `record` wrote before v0.2.19 ("Now for every instance of the form: …"); a hand-written (`manual`) entry keeps its `prefix`. `update` runs the CLI already installed, so on the first update to v0.2.19 the old merge kept the `prefix`; since v0.2.20 the server reads it as unset on load, and `record` writes the file without it ("Written for every instance of the form: …").
- **Where it writes.** Like `field-access set`, it writes to the tree the MCP server reads: `..\server\Schema\FieldDictionary` in the release layout, or the server's build output in a dev checkout. `--schema-dir` overrides this. Call `lacerte_reload_schema` in a running server to pick up the change; it reloads the dictionary too.
- **Keep a copy.** Installed files can be read only by this Windows account on this PC (since v0.2.32): after recording, run `lacerte-mcp dictionary export --out <file>`.
- **Making it permanent.** On an install, `lacerte-mcp update` and installer re-runs carry recorded entries into the new release, by id, whatever the release ships. On the same id with different values the copy recorded last is used, by the date in `verifiedOn`, and this PC's on the same day (since v0.2.32; before, always the release's). So keep that date when copying entries into the source tree, and give an entry corrected there a later one, or PCs that recorded it keep their own. Entries not used are kept aside in `<module>.this-pc-conflicts.json.txt`, and a file with a mistake in it in `<module>.this-pc-unreadable.json.txt`; the server loads neither. In a dev checkout a server rebuild replaces the build-output copy. To ship an entry to every install, copy it into this folder in the source tree and commit it.

**Table form.** `--table-form auto` on `snapshot` uses the TY21+ per-client tables from TY2021 on, and the global pre-TY21 tables before that. The server asks the SDK's `CanUseNewApis` instead, so pass `ty21` or `pre-ty21` if the two disagree.

Snapshot files contain the client's return data. Delete them when you're done.
