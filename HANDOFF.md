# Handoff State

## Last Session Summary (2026-12-29, round 26) — v0.2.32 released; a dictionary file read while it is being encrypted (this is v0.2.33)

- **v0.2.32 was released** (tag `v0.2.32` on 4e8e411, rounds 24 and 25). The Release workflow and CI passed; `LacertMCP-v0.2.32.zip` is the latest release (SHA-256 `7a876525…78ff70` checked as GitHub shows it; the same files as a local build; four public entries, all in Individual).
- **Found while checking the published zip:** while Windows swaps a file for its encrypted version, the name is gone or can't be opened, usually for an instant, once for over 2 s. A server that loaded the dictionary just then took the module as empty **and kept that until `lacerte_reload_schema` or a restart.** It fails closed: lookups say nothing is mapped and writes are refused; no file is harmed. It can happen at the first start after the update to v0.2.32, when the server encrypts and `update` polls `/healthz`. None of the update rehearsals hit it; a test that swaps and loads at the same time did.
- **Fixed** (`Schema/FieldDictionary/`): a read that fails waits for the writer and tries again (`FieldDictionaryStore.Read` / `Exists`); a failed read isn't kept (`FieldDictionaryLoader.Load`); a file another program holds is encrypted on a later try, every 10 minutes (`FieldDictionaryGuard.RunPasses`); a swap that fails half-way never deletes the only copy.
- **Tests:** four more in `Cli/Round25Tests.cs`. Both update rehearsals were repeated with a build of the fix; a rollback was rehearsed too (the old version and its entries came back).
- **Next:**
  1. Tag `v0.2.33` (the operator gave the go-ahead), **before** the PC updates. Check that the Release workflow and CI passed, then tick it in `Todo.md`.
  2. The operator pastes `docs/plans/lacerte-pc-resume-prompt.md` (round 26) on the PC, which goes from v0.2.28 straight to v0.2.33.
  3. The operator decides about the nine dictionaries (round 25, item 2) and the B4 entry properties.

### Verify Before Continuing (round 26)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64 --no-incremental` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2965 passed, 11 skipped, 0 failed.
- [ ] `git status` shows the two report/brief files untracked and nothing else unexpected.

## Last Session Summary (2026-12-29, round 25) — the field dictionary encrypted at rest (this is v0.2.32, with round 24)

- **The operator's request:** (1) encrypt the dictionary files at rest with DPAPI and decrypt them only in memory; (2) a dictionary folder of the operator's choosing; (3) an optional fingerprint; (4) never print the full dictionary in logs or tool output.
- **Server** (`Schema/FieldDictionary/`): `FieldDictionaryStore` (reading, writing, encryption, locks), `FieldDictionaryLocation` (`LACERTE_DICTIONARY_DIR`, `dictionaryDir` in install.json), `FieldDictionaryGuard` (encrypts an install's plain files and its backups at server start), `FieldDictionarySearch` (at most 200 matches), `FieldDictionaryHealth` (`/healthz` and `doctor` row "Field dictionary"). `lacerte_field_dictionary` returns entries for a search only; `lacerte_field_access_map` has `labelsFor`.
- **CLI:** `Commands/DictionaryCommand.cs` (`lacerte-mcp dictionary …`), `Storage/DictionaryFingerprint.cs`, `Storage/DictionaryBackup.cs` (password-protected copy). `record`, the update merge and the installer keep the encryption and follow the folder. `field-access list --field`; `line-usage` prints yes / no instead of ids (format `line-usage/2`).
- **Installer:** `-DictionaryDir <folder>|default`; install.json keeps `dictionaryDir`.
- **Docs:** README "Field dictionary files", dictionary README, manual, SKILL, DECISIONS round 25, REGRESSION_CHECKLIST "Round-25 live items", Todo, PC prompt steps 6 and 7 (the files are no longer sent).
- **Tests:** `Cli/Round25Tests.cs` (33). The built server and CLI were also run on 58,665 made-up entries: nine files encrypted within 2 s of the first start, 35 MB plain became 1.4 MB, load times as with plain files.
- **The update was rehearsed** with the old updaters (v0.2.28 and v0.2.31 built from their tags) and a zip made by `scripts/release.ps1`: same entry counts (5,404 and 58,668), no conflicts, all files encrypted within 2 s of the new server's start. It showed that an update's own backup stayed plain until the next server start; the running server now encrypts it an hour after the update (`FieldDictionaryGuard.RunPasses`).
- **Not verified:** the PC's real files, a live server, `install-http.ps1` from start to end.
- **Next:**
  1. Done: v0.2.32 is released.
  2. **The operator decides whether the nine dictionaries go into this public repository.** That would publish them; the recommendation is not to.
  3. The operator pastes `docs/plans/lacerte-pc-resume-prompt.md` (round 25) on the PC, which goes from v0.2.28 straight to v0.2.32.
  4. Decide the B4 entry properties.

### Verify Before Continuing (round 25)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64 --no-incremental` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2961 passed, 11 skipped, 0 failed.
- [ ] `git status` shows the two report/brief files untracked and nothing else unexpected.

## Last Session Summary (2026-12-24, round 24) — v0.2.31 released; the PC's dictionary survives updates and installs (not released; next is v0.2.32)

- **v0.2.31 was released** (tag `v0.2.31` on 4ff51d8, round 23). The Release workflow and CI passed; `LacertMCP-v0.2.31.zip` is the latest release.
- **The operator's request:** Phase B's nine dictionaries are finished (58,665 rows, TY2025) and will be sent to commit in `Schema/FieldDictionary`. Before the next release: confirm an install never overwrites or shrinks a local dictionary with more rows than the shipped one. **The files are not here yet.**
- **Confirmed:** v0.2.31's `update` and installer merge by id; tried at 58,665 made-up rows, no id was lost, whatever the release shipped.
- **Fixed** (DECISIONS round 24):
  - `Cli/Update/FieldDictionaryMerge.cs`: on the same id with different values the copy recorded last is used (`verifiedOn` date; same day: this PC's); before, always the release's. A local file that doesn't load is kept as `<module>.this-pc-unreadable.json.txt`. Side files are carried along. The output gives the entries before and after, and lists at most 10 conflicts.
  - `scripts/install-http.ps1`: `Save-FieldDictionary` / `Merge-SavedFieldDictionaries` (the copy waits in `backups\fielddictionary-unmerged-*`, not %TEMP%; an interrupted run is merged by the next) and `Backup-FieldDictionary` for `-Uninstall`.
  - `Cli/Update/ReleaseInstaller.cs`: pruning counts only `v…` backups.
- **Docs:** README (`update`: field dictionary), dictionary README, DECISIONS, REGRESSION_CHECKLIST "Round-24 live items", Todo, PC prompt step 6 (copy after the last recording).
- **Tests:** `Cli/Round24Tests.cs` (runs the installer's functions in Windows PowerShell with the built CLI) and `UpdateCommandTests.ReleaseUpdate_ShipsFewerDictionaryEntriesThanThisPcHas_NoneIsLost`.
- **Not verified:** the PC's real files; `install-http.ps1` from start to end (it needs an administrator and would install here).
- **Next:**
  1. Commit round 24 on the operator's go-ahead.
  2. When the nine files arrive: the checks in Todo ("Ship the PC's nine dictionaries"). The count should be 58,703 if the 38 refused rows are in; 58,665 means they are not. **The repository is public.**
  3. Release v0.2.32. The update to it is merged by the PC's installed CLI (old rule), so either the files were copied after the PC's last recording, or round 24 is released first.
  4. Decide the B4 entry properties.

### Verify Before Continuing (round 24)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64 --no-incremental` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2928 passed, 11 skipped, 0 failed.
- [ ] `git status` shows the two report/brief files untracked and nothing else unexpected.

## Last Session Summary (2026-12-23, round 23) — v0.2.30 released; System.Text.Json 10.0.16 (released in v0.2.31)

- **v0.2.30 was released** (tag `v0.2.30` on 5c53ba8, rounds 20-22). The Release workflow and CI passed; `LacertMCP-v0.2.30.zip` is the latest release.
- **`System.Text.Json` 10.0.7 → 10.0.16** (`LacertMCP.Server.csproj`, `LacertMCP.FieldAccessDumper.csproj`). 10.0.7 has two high-severity denial-of-service advisories (GHSA-jhxf-6qff-p2jg / CVE-2026-128145, GHSA-mr7c-36pq-2g89 / CVE-2026-136570), published 2026-12-10 and 12-11; v0.2.29 and v0.2.30 ship it. It brings `System.Text.Encodings.Web`, `System.IO.Pipelines` and `Microsoft.Bcl.AsyncInterfaces` to 10.0.16. No code changed.
- **The update was rehearsed,** because the binding redirects in the `.exe.config` files change and `update` runs the old CLI. The old CLI's updater (v0.2.28 and v0.2.30, each from its own install folder) installed a zip made by `scripts/release.ps1`: all four changed DLLs were loaded before the swap and nothing was loaded after it, the recorded dictionary entries were kept, and the simulated `--http` server came back up. GitHub and the Startup launcher were stand-ins.
- **Old against new over stdio (simulation):** same 54 tool definitions, same answers for reads, a create and refusals except call ids, times and the version; same `/healthz` rows; same `tools --json` and `map-diff compare` output.
- **Docs:** DECISIONS round 23, REGRESSION_CHECKLIST (Build: forced restore for advisories; "Round-23 live items"), Todo, README status v0.2.31, PC prompt round 23 (round 22's, with v0.2.31 as the target and a `doctor` check and one live read after the update).
- **Not verified (no Lacerte here):** the new DLLs in live mode, next to the Lacerte SDK.
- **Next:**
  1. Tag `v0.2.31` on the round-23 commit (the operator gave the go-ahead). Check that the Release workflow and CI passed, then tick it in `Todo.md`.
  2. The operator pastes `docs/plans/lacerte-pc-resume-prompt.md` (round 23) on the PC, which goes from v0.2.28 straight to v0.2.31.
  3. Ship the PC's nine dictionaries, then decide the B4 entry properties.

### Verify Before Continuing (round 23)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64 --no-incremental` → 0 warnings, 0 errors.
- [ ] `"$USERPROFILE/.dotnet/dotnet.exe" list LacertMCP.sln package --vulnerable --include-transitive` → no vulnerable packages in any of the four projects.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2911 passed, 11 skipped, 0 failed.
- [ ] `git status` shows the two report/brief files untracked and nothing else unexpected.

## Last Session Summary (2026-12-23, round 22) — the PC's B2 report: `map-diff record-batch`, a linear compare (released in v0.2.30)

- **The PC's report** (the operator pasted it): Stage B2 is complete, 58,665 entries over nine modules, recorded on **v0.2.28**. Three issues: (1) 38 typed rows refused as "Lacerte's copy"; (2) `--expect --`; (3) 45-170 rows an hour with one `record` call per row. **Issues 1 and 2 were already fixed in round 21** (c127b79), which is not released, and the PC never installed v0.2.29.
- **`map-diff record-batch`** (new `Cli/Commands/MapDiffRecordBatch.cs`): `--rows <json>`, `--before` / `--after` (a row may name its own), `--ignore`, `--all-years`, `--replace`, `--allow-read-errors`, `--schema-dir`. Exit 0 / 2 (some refused) / 1 (nothing written).
- **`RunRecord` split** (`MapDiffCommand.cs`, now partial): `SnapshotPair` (loads and checks a pair once, keeps its compare per ignore set), `BuildEntry` (every check), `DictionaryEdit` (open, upsert by index, save once), `WriteRecorded` (the printout). `record`'s behavior and texts are unchanged.
- **Linear compare** (`MapDiff.CompareDetails` / `Unmatched`): 13,000 rows with 500 added took 1.8 s, now 0.06 s.
- **Docs:** dictionary README (batch format), README (status v0.2.30, CLI row), manual, Phase B brief, findings (B2 finished, the 38 rows), DECISIONS round 22, REGRESSION_CHECKLIST "Round-22 live items", Todo, PC prompt round 22 (replaces round 19's, whose open items it carries).
- **Tests:** `Cli/Round22Tests.cs` (a batch writes the same file as one `record` per row, in one write; refusals; own pairs; module mix; rows-file mistakes; PowerShell's output; 500 rows into 13,000 entries) and `Cli/MapDiffLargePairTests.cs`. The built exe was also run on made-up snapshots with a rows file from Windows PowerShell.
- **Not verified (no Lacerte here):** the time with the PC's own snapshots, and whether all 38 rows now record.
- **Next:**
  1. Commit, then release v0.2.30 (rounds 20-22) on the operator's go-ahead. The two root report/brief files stay untracked.
  2. The operator pastes `docs/plans/lacerte-pc-resume-prompt.md` (round 22) on the PC.
  3. Ship the PC's nine dictionaries, then decide the B4 entry properties.

### Verify Before Continuing (round 22)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64 --no-incremental` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2911 passed, 11 skipped, 0 failed (two runs).
- [ ] `git status` shows the two report/brief files untracked and nothing else unexpected.

## Last Session Summary (2026-12-18, round 21) — `map-diff record`: a typed row is no longer taken for Lacerte's copy of a table cell; `--expect --` (not released; rides with v0.2.30)

- **The PC's note** (Estate, Exempt, Fiduciary; the operator pasted it): `record --code` refused typed rows as "a row Lacerte changes by itself (Lacerte's copy of …)" whenever a changed table cell held the same text (DATA2 `C2_5` = "OH" against 5100:817 Prefix 1 and 4600:90 Suffix 1000). 12 fields were refused. Minor: an `--expect` value of `--` was parsed as a flag.
- **Copy rule** (`Cli/Commands/MapDiffCommand.cs`): `MapDiff.CopyOwner` returns nothing unless `MapDiff.IsCopyRow(row)`: Series 1 or 2 with a Code of `CopyCodeFloor` (1000000000) or more. Inside that range the round-7 matches are unchanged (Series 1 with the cell's code; or the same text as exactly one changed cell). No `--not-a-copy` flag (DECISIONS round 21).
- **Refusal text:** when rows and a table cell both hold `--expect`, `record` adds "A table cell holds it too (DATA2 C2_5) … leave the detail row(s) out instead: --ignore …". Before, a single-entry pair like that recorded the cell without asking; now it asks.
- **`--expect --`** (`Cli/Program.cs`): `KeepDoubleDashValues` joins a bare `--` to the free-text option before it (`TextValueOptions`: `--expect`, `--label`, `--screen`, `--concept`, `--notes`, `--line`) as `--expect=--`. Run with the built exe: the options after it parse.
- **Docs:** dictionary README (copy range, the `=` form), README map-diff row ("Since v0.2.30"), findings doc (round-21 section with the 12 fields to record again), DECISIONS round 21, REGRESSION_CHECKLIST "Round-21 live items", Todo.
- **Tests:** new `Cli/Round21Tests.cs` (18: the "OH" pair computes with no copy, `--code 5100:817` and `4600:90` record and list the cell, the refusal names both ways out, `--ignore` of the rows records the cell, a copy-range row is still a copy and still refused, `IsCopyRow`, the `--` join, the parse through `MapDiffCommand.Build()`, a description of `--`). `MapDiffRound7Tests`: the two same-text tests now use a copy-range row (Series 1 Code 1000110013; they used Series 3 Code 41).
- **Not verified (no Lacerte here):** that every copy Lacerte makes is in Series 1 or 2 with such a Code (it is the PC's observation). The 12 fields were not recorded here; the PC has the pairs.
- **Next:**
  1. Release v0.2.30 on the operator's go-ahead (rounds 20 and 21; the two root report/brief files stay untracked).
  2. The PC updates and records the 12 refused fields again (REGRESSION_CHECKLIST "Round-21 live items").
  3. Ship the PC's dictionaries (round 20's item 2 still stands), then decide the B4 entry properties.

### Verify Before Continuing (round 21)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64 --no-incremental` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2889 passed, 11 skipped, 0 failed (two runs).
- [ ] `git status` shows the two report/brief files untracked and nothing else unexpected.

## Last Session Summary (2026-12-17, round 20) — v0.2.29 released; the PC's second B2 note: Individual-only rules named in other modules, the CLI sign-in message (not released)

- **v0.2.29 was released** (tag `v0.2.29` on 347fef5). The round-19 commit was rebased onto the operator's "Update LICENSE" commit on GitHub first (LICENSE only goes into the zip). The Release workflow passed; `LacertMCP-v0.2.29.zip` is the latest release.
- **The PC's second note** (input-sheet misprints, a Series meaning another form in another module, KY S corp screen 100, the CLI sign-in). The operator pasted it; nothing from it is in this repo except as written up below.
- **Module-scoped rules** (`Cli/Commands/MapDiffCommand.cs`, `LineUsageCommand.cs`): Series 71 is Schedule K-2 in 1120-S but 1040-NR in Individual. `MapDiff.BookkeepingReasonOf(row, module)` still leaves out 95:799/798 and the Series 1 counter / checksum in every module, but outside Individual the reason adds `NotSeenInModuleNote` ("seen on Individual returns; not checked for module S: ... report it"). `line-usage` skips all of Series 95 only in Individual. Labels were already per module (`FieldLabels.Find(module, ...)`, one dictionary file per module).
- **CLI sign-in message** (`OdbcReadGuard.SignInFirst`, `DoctorCommand`, README): signing in inside Lacerte doesn't count either; `map-diff record` and `compare` read only snapshot files and need no sign-in.
- **Findings doc** (`docs/plans/phase-b-b2-findings.md`): the misprinted and missing sheet codes, a section on Series per module, KY S corp screen 100, the sign-in note.
- **Tests:** `Cli/Round20Tests.cs` (bookkeeping reason in Individual and in 1120-S, `line-usage` Series 95 by module, the sign-in message).
- **Not verified (no Lacerte here):** none of it live. Not checked: whether `snapshot` then refused with the two leftover Sign In windows open (the round-13 pre-check refuses while any is open; `login` waits on them instead).
- **Next:**
  1. The operator pastes `docs/plans/lacerte-pc-resume-prompt.md` (round 19) on the PC, between chains. Round 20's changes ride with the next release; nothing in them is needed on the PC first.
  2. Ship the PC's `individual.json` (none using `decimal` in v0.2.29 itself), then decide the B4 entry properties.

### Verify Before Continuing (round 20)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64 --no-incremental` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2871 passed, 11 skipped, 0 failed (two runs).
- [ ] `git status` shows the two report/brief files untracked and nothing else unexpected.

## Last Session Summary (2026-12-16, round 19) — the PC's B2 update: the dictionary at 13,000 entries, `decimal`, `snapshot` refuses an open client, `--expect-file`, the dictionary tool pages (not released yet; next is v0.2.29)

- **v0.2.28 was released** (tag `v0.2.28` on f70fc3e). The PC went far past run 1's "screens 1–2": every hand-entry field on the 2025 personal screens is typed into ZZTEST3; the PC's `individual.json` holds 6,630 entries with about 6,300 more queued (about 12 s per row). 8 rows failed (6 Sch A rates: no `decimal`; 2 W-2 rows: refusal text not sent). The operator pasted the update; nothing from it is in this repo except as written up below.
- **Dictionary speed** (`Schema/FieldDictionary/FieldDictionaryLoader.cs`, `Cli/Update/FieldDictionaryMerge.cs`): `TargetKey` is computed once; the duplicate-target check, `UnpinRecordedInstances` (`RowKeyWithoutPrefix`) and the update merge use indexes. Measured: 13,000 entries parsed in 44 s before, 0.14–0.19 s after; `record` into them 0.6 s; merge 1.1 s. `record` parses twice, so the old parse was most likely the PC's 12 s per row.
- **`decimal` data type** (`FieldDictionaryLoader.DataTypes`, `IsNumeric`, used by `FieldLabels.AssertFits`); `percent` defined as points. A release that adds a type must not ship an entry using it (the installed CLI's merge would reject the file).
- **`map-diff snapshot`** (`MapDiffCommand.RunSnapshot`, new optional `allowOpen`, `fileExists`): refuses while `LacerteLock.Find` sees the client's lock file (`--allow-open` warns and goes on); `--out` without an extension gets `.json`.
- **`map-diff record --expect-file`** (`RecordOptions.ExpectFile`); `MapDiff.ValueMatches` treats CR / LF / CRLF alike.
- **`lacerte_field_dictionary`** (`Tools/FieldDictionaryTools.cs`): `limit` (default 100, max 1000, 0 = counts) and `offset`, `hasMore` / `nextOffset` / `returnedCount`, `byForm` when there is more; `search` needs every word to match id, concept, form, line, screen, label or notes. The two return-entry prompts say to search per document and page.
- **Findings for the write path:** `docs/plans/phase-b-b2-findings.md` (state per field, value column, grid rows refused by 9012 at row 2, owner codes, dropdown / country codes, range checks, fields not on the 2025 screens, unreliable input sheets). Proposals only; decide with the operator before B4.
- **Docs:** DECISIONS round 19, REGRESSION_CHECKLIST "Round-19 live items", Todo, README (status v0.2.29, tool row, CLI row), SKILL (tool signature), manual (mapping step), dictionary README (types, size), Phase B brief (snapshot, `decimal`, `--expect-file`, findings link), PC prompt round 19.
- **Tests:** new `Schema/FieldDictionaryScaleTests.cs` (parse, merge and `record` at 13,000 entries; a duplicate target still refused) and `Cli/Round19Tests.cs` (open-client refusal / `--allow-open` / closed, `.json`, `decimal` record and re-record, unknown type, `--expect-file` with a lone CR, wrong text, both options, missing / empty file, line-break matching, loader and field-write `decimal`, tool paging, `byForm`, word search, negative paging).
- **Not verified (no Lacerte here):** all of it live, in particular that the PC's 12 s per row drops, and the lock-file name for other clients.
- **Still the operator's:** copying the PC's `individual.json` here when the chains finish (to ship it); the entry-property decisions for B4 (findings file); the §7216 review.
- **Next:**
  1. Release v0.2.29 (the two root report/brief files stay untracked).
  2. The operator pastes `docs/plans/lacerte-pc-resume-prompt.md` (round 19) on the PC, between chains.
  3. Ship the PC's `individual.json` (none using `decimal` in v0.2.29 itself), then decide the B4 entry properties.

### Verify Before Continuing (round 19)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64 --no-incremental` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2867 passed, 11 skipped, 0 failed (two runs).
- [ ] `git status` shows the two report/brief files untracked and nothing else unexpected.

## Last Session Summary (2026-12-15, Phase B begins) — Individual (1040) first; `line-usage`; the Phase B brief (not released yet; next is v0.2.28)

- **Decision:** the operator chose **Individual (1040)** as Phase B's first return type (roadmap decision 2, DECISIONS 2026-12-15).
- **New command `lacerte-mcp line-usage`** (`Cli/Commands/LineUsageCommand.cs`, registered in `Cli/Program.cs`). Read-only, counts only.
  - For one data folder (default: Lacerte's for the module and sign-in year) it lists DATA1 (`Data1Top(100000)`) and reads each client's `DetailAll`.
  - It counts clients per Series:Code with an amount or a description, split typed / calculated (`DetailRowWriter.EntryOf`), and DATA1 columns with a value.
  - It leaves out `MapDiff.BookkeepingRows`, Series 95, `MapDiff.SetByLacerte` columns and `ZZTEST` clients (`--include-test`).
  - It marks mapped lines from the field dictionary (`FieldAccessMapLoader.ReadFrom(schema.Root)`) and prints the coverage of typed lines and of columns. `--limit`, `--top`, `--out` JSON (`lacerte-mcp/line-usage/1`).
  - Runs under `OdbcReadGuard.Wrap`. Never prints an amount, a description, a name or a client number. A client whose detail read throws counts as unreadable.
  - Tests: `Cli/LineUsageCommandTests.cs` (counting, columns, test clients and limit, nothing secret in the output or JSON, `IsBlank`, bad input).
- **Phase B brief** `docs/plans/lacerte-pc-phase-b-brief.md`:
  - B0 ready; B1 `line-usage` on last season (20 clients first, then all or an agreed limit; TY2025 check);
  - B2 map one screen at a time on `ZZTEST3`: distinct values per field, one snapshot pair per screen, one `record` per field with `--code` from F1, ids `1040.<form>.<field>`, a starting order of 11 screens;
  - B3 coverage after each release; B4 one test return end to end through a proposal (its own prompt, later); B5 the exports question left from Phase A 6.2. Test clients and made-up documents only until the §7216 review.
- **PC prompt round 18** (Phase B run 1): closes or moves Run 22's six items, then B0, B1, B5, and B2 screens 1–2 (rest of the W-2, 1099-INT). Writes stay off.
- **Docs:** README (status, CLI row), manual (`line-usage` section), roadmap (decision 2 recorded), DECISIONS, REGRESSION_CHECKLIST ("Phase B run 1 live items"), Todo.
- **Not verified (no Lacerte here):** `line-usage` against real data. In particular: time per client on the share, whether DATA1's detail-file names match `[<client>-Detail]` for every client, and how noisy the DATA1 column list is.
- **Still the operator's to decide:** who maps fields on the PC and how much time per week; the §7216 / data-handling review.
- **Next:**
  1. Release v0.2.28 (the two root report/brief files stay untracked).
  2. The operator pastes `docs/plans/lacerte-pc-resume-prompt.md` (round 18).
  3. Ship the entries the PC reports in `Schema/FieldDictionary/individual.json` (as in round 14), and re-measure coverage.

### Verify Before Continuing (Phase B begins)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64 --no-incremental` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2841 passed, 11 skipped, 0 failed (two runs).
- [ ] `git status` shows the two report/brief files untracked and nothing else unexpected.

## Last Session Summary (2026-12-15, after Run 22) — v0.2.27 released; Phase A stages done on the office PC; Phase B waits on decisions

- **v0.2.27 released** (tag `v0.2.27` on 3d25a3e, Release workflow green).
- **Run 22 (v0.2.27):** `update` from v0.2.26 exited 0, and both sign-ins held through the restart. Integer `series` / `prefix` / `code` / `suffix` bind (writes off → `9202`). `amount: "abc"` → `9017` with `wrongTypes`. The server read worked with no Sign In window. **9208 not triggered** (no sign-in was needed); it stays on the checklist.
- **Stage status:** 0–5 PASS, 6.1 PASS, 6.2 DIFFERENT, 6.3 PASS, 6.4 PASS, 6.5 PASS.
- **The report's open items, checked against the code:**
  1. 6.2 exports (no PDF from Print > File (PDF)): **open.** Never investigated after round 8; it is the rest of Phase A's "can calculated results be read" exit.
  2. Non-Individual types under `C:\LACERTE`: **decision.** Run `data-root --from-lacerte` on the PC before any non-Individual work; not needed for Individual.
  3. `field-access list` C1_2: **closed**, fixed in v0.2.18 (`FieldAccessMapLoader.ReadFrom`).
  4. `map-diff record` C1_42: **closed**, auto-ignored since v0.2.18 (`MapDiffCommand.SetByLacerte`).
  5. "Session not found": **closed**, idle sessions kept 24 h since v0.2.18 (`McpHttpSessions`, `LACERTE_HTTP_SESSION_IDLE_HOURS`), and the 404 says why. Reopen only if it shows within 24 h of the last call, with the 404's text.
  6. "Reads hang while Lacerte runs" (Run 10): **closed.** Reads take about 7 s with Lacerte open; Run 10's hang was most likely the driver's sign-in wait, which is now reported (exit 4 in the CLI, 9208 in the server). 9207 stays as the guard.
- **No Phase B brief exists.** The roadmap (`docs/plans/ai-preparation-roadmap.md`) needs the operator's decisions first: the first return type, who maps fields on the PC and how much time per week, and the §7216 / data-handling review.
- **Next:**
  1. Operator decides the first return type (and the rest of the roadmap's "Decisions for you").
  2. Optionally, a short read-only PC run for 6.2 exports (where Print to PDF writes; Export from the client list).
  3. Then write the Phase B brief: map the first return type's most-used lines, end to end with a proposal on a test client.

### Verify Before Continuing (after Run 22)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64 --no-incremental` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2829 passed, 11 skipped, 0 failed.
- [ ] `git status` shows the two report/brief files untracked and nothing else unexpected.

## Last Session Summary (2026-12-15, round 17) — the server's reads watch for Intuit's Sign In window (9208); wrong argument types converted or named (not released yet; next is v0.2.27)

- **v0.2.26 was released** (tag `v0.2.26` on b41ad18, Release workflow green).
- **Run 21 on the office PC (v0.2.26): Stage 6.5 PASS.** Confirmed: `login`'s read check and wait ("answered in 16.4 s, after the sign-in window was finished"); the server kept its sign-in through `update` and both installer restarts; `Entry`; 9029 / 9030 with full context; `alreadyAtPlace` / `warning`; the compare's `isDeleted` note. Three follow-ups:
  1. A server read after a restart made the driver open a Sign In window behind Lacerte and answered `9207` after 15 s (the wrong cause).
  2. `series` / `code` / `prefix` / `suffix` as JSON numbers gave only "An error occurred invoking 'lacerte_detail_write'".
  3. Brief: Administrator windows are blacked out in screenshots and can't be minimized by the agent.
- **Item 1** (`Session/LacerteSessionManager.Live.cs`):
  - `WaitForRead` replaces the plain waits in `QueryWithTimeout` and the held check. It records the Intuit windows at the start and polls every `SignInPoll` (250 ms). A new window, or one open when the wait runs out, gives `ReadWait.SignInWindow`.
  - `SignInError` builds the new **`9208 DataSignInRequired`** (`Errors/SyntheticStatusCodes.cs`, with catalog entry): `signInWindows`, `waitedSeconds`, `broughtToFront`, `reason`. It brings each window to the front (`BringSignInToFront`, default `SignInWindows.BringToFront`) and leaves it open.
  - `EnsureNotHeld`'s "earlier read still waiting" path answers 9208 when a window is open. The pooled-reader catch also drops the reader on 9208.
  - Seams: `SignInWindowsNow`, `BringSignInToFront`, `SignInPoll`. `LiveDetailWriteHarness.NewLive` sets no windows.
- **Item 2** (`Tools/ToolArgumentCheck.cs`): the call-tool filter now also runs `CheckTypes` for every tool, against the published schema:
  - a whole number for a text argument is replaced with its digits, and numeric text for an integer or number argument with that number (`ctx.Params.Arguments` is rewritten before the SDK binds);
  - other mismatches → `TypeRefusal`, a 9017 with `context.wrongTypes` (argument, expected, got); nothing runs. Booleans are never converted.
- **Item 3:** brief "Hands-off runs": OPERATOR minimizes every Administrator window before screen control starts.
- **Docs:** README (status v0.2.27, 9208 paragraph, the 9207 troubleshooting note, a new 9017 wrong-type troubleshooting section), SKILL (9208 row, argument-type rule), manual (9208 row), DECISIONS round 17, REGRESSION_CHECKLIST round-17 items (round-15 items and two round-16 items ticked from Run 21), Todo, PC prompt round 17 (update, the read that opened the window, the argument checks, then stop).
- **Tests:** new `Session/Round17Tests.cs`:
  - a window during the held check → 9208 at once, named and raised, then the next call 9208 without a new read, then the read works once released;
  - a window during the read with Lacerte closed (not raised → taskbar text); a window already open when the check runs out; a window open but the read answers; no window → still 9207; the 9208 catalog;
  - `CheckTypes` conversions, matches and named mismatches; the 9017 type refusal;
  - over the wire: numbers for series / code / prefix / suffix dry-run fine, and `dryRun: "true"` → 9017.
  - `ToolArgumentCheckTests.StartAsync` is now `internal` (shared).
- **Not verified (no Lacerte here):** all of it live. In particular, whether `BringToFront` from the hidden server process beats Windows' foreground rules (it may only flash on the taskbar).
- **Next:**
  1. Release v0.2.27 (the two root report/brief files stay untracked).
  2. The operator pastes `docs/plans/lacerte-pc-resume-prompt.md` (round 17) on the Lacerte PC.
  3. Work the report (REGRESSION_CHECKLIST "Round-17 live items"), then choose the next Phase A stage with the operator.

### Verify Before Continuing (round 17)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64 --no-incremental` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2829 passed, 11 skipped, 0 failed (two runs).
- [ ] `git status` shows the two report/brief files untracked and nothing else unexpected.

## Last Session Summary (2026-12-15, round 16) — a CLI sign-in is shown by a read; `login` finishes the driver's sign-in; the server's 0-second sign-in timeout (not released yet; next is v0.2.26)

- **v0.2.25 was released** (tag `v0.2.25` on d285588, Release workflow green).
- **Run 20 on the office PC (v0.2.25): Stage 6.5 was blocked by the CLI's sign-in.** The operator pasted four items:
  1. After `update` the server wasn't signed in ("did not answer the sign-in within 0 seconds"). AccountServer had opened two "Sign In" windows behind the others.
  2. The "CLI sign-in" row said "Signed in by `lacerte-mcp login`" when nobody had run it.
  3. `login` / `setup` said "AccessGranted … ticket is live" with no window, yet `map-diff snapshot` stopped with exit 4. `setup` said "Ready" anyway.
  4. Deadlock: the driver wants an interactive sign-in, `login` only refreshes the SDK, and the CLI closes the driver's window. Asked for a way to finish it, and which command the brief should use.
- **Item 1, the "0 seconds":** a static-initializer order bug since v0.2.13 (`StartupRegistration.RegisterTimeout` read `DefaultRegisterTimeout` before it was set). Now 60 s; `ReadTimeout` reads a constant (`DefaultRegisterTimeoutSeconds`).
- **The server's "Lacerte sign-in" row:** `HttpServer.SignInCheck` takes the open AccountServer windows and names them in the fix, saying to run `lacerte-mcp login` (`SignInWindowFix`). `update` prints "Note, Lacerte sign-in: …" when the restarted server's row isn't green (`UpdateCommand.SignInNoteFrom`, `Deps.SignInNote`).
- **Item 2:** the phantom rows came from the server's own `login --no-server-reconnect` (auto sign-in and Reconnect / Sign in). `login` no longer records anything itself. Only reads are recorded, and an old `login-ok` shows "Not confirmed" (warn) in `CliSignInState.Describe`. The server's login now runs `login --no-server-reconnect --no-read-check` (`HttpServer.LoginArguments`), because it reconnects only on exit 0.
- **Items 3–4:** new `Cli/Commands/LoginReadCheck.cs`, run by `login` after a successful refresh (unless `--no-read-check`; `--wait` 10..1800, default 180) and by `setup` (`Deps.ReadCheck`):
  - a one-row read of the Individual folder for the year (as `doctor` finds it);
  - a window the read causes is not closed: it is brought to the front (`SignInWindows.BringToFront`, new) and waited on;
  - a window already open is brought to the front and waited on before the read;
  - exit 0 read answered, 4 still not signed in (the window it caused is closed at the timeout), 5 no answer and no window, 1 failed read; skipped (0) with no data folder.
  - `login` ends the process on a non-zero read result (a read given up on is still inside the driver).
- **`setup`** says "Ready" only when the server is ready and the read answered; otherwise "Not ready: … lacerte-mcp commands can't read Lacerte yet", with the read's exit code. The server steps still run.
- **Texts:** the SDK success no longer says "ticket is live" (`RegisterCommand.ReportCeremonyStatus`); `OdbcReadGuard.SignInFirst` and doctor's CLI-row fix say what `login` does now.
- **Docs:**
  - brief: a sign-in rule ("the command is always `lacerte-mcp login`, until it ends with 'lacerte-mcp commands can read Lacerte'");
  - PC prompt rewritten for round 16 (update, rows, `login` until exit 0, doctor, detail read, Stage 6.5);
  - README (status v0.2.26, `login` section and exit codes, CLI-reference row, the exit-4 troubleshooting fix), manual (`login`), SKILL (203 row);
  - DECISIONS round 16, REGRESSION_CHECKLIST round-16 items, Todo.
- **Tests:** new `Cli/Round16Tests.cs`:
  - the timeout in a fresh AppDomain, `ReadTimeout`;
  - the server row with windows; an old login record "Not confirmed"; `login` records nothing;
  - the read check (answers; a window raised and not closed, then finished; never finished → exit 4 and closed; already open → raised and waited on; stays open → exit 4, nothing read; no answer → 5; failed read → 1; no folder → skipped);
  - `--wait` range, `BringToFront` on a gone window, the server's login arguments parse, update's note.
  - `SetupAndLauncherTests`: the read in the call order, two new "not Ready" tests. `Round13Tests`: `login-ok` is now warn.
- **Not verified (no Lacerte here):** all of it live. In particular, whether `BringToFront` beats Windows' foreground rules for AccountServer's window (it may only flash on the taskbar; the text says to look there), and whether finishing it lets the read answer.
- **Next:**
  1. Release v0.2.26 (the two root report/brief files stay untracked).
  2. The operator pastes `docs/plans/lacerte-pc-resume-prompt.md` (round 16) on the Lacerte PC.
  3. Work the report: REGRESSION_CHECKLIST "Round-16 live items", then "Round-15 live items".

### Verify Before Continuing (round 16)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64 --no-incremental` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2818 passed, 11 skipped, 0 failed (two runs).
- [ ] `git status` shows the two report/brief files untracked and nothing else unexpected.

## Last Session Summary (2026-12-15, round 15) — the place check: ImportSrc's third state (isDeleted); typing over a calculated amount is permanent (not released yet; next is v0.2.25)

- **Runs 18b and 19 (v0.2.23 / v0.2.24) on the office PC.** Confirmed: `update` to v0.2.24 (four entries now shipped), compare names columns, `doctor`'s CLI sign-in row. The operator pasted three findings and two small items:
  1. ImportSrc has a third state, `isDeleted,,,` (a typed amount deleted on screen: Amount 0, never calculated again). Decide how 9029 and the write treat it; show ImportSrc in the read and the dry run; document the three states.
  2. Typing over a calculated amount is permanent (delete, reopen, retyping box 1: none bring `isCalculated` back). Keep 9029 strict and say so; `detail-restore plan` should flag an ImportSrc it can't put back.
  3. 9029 never fired on a real install (W-2 #1's 5 / 7 are typed now): add brief Stage 6.5. Also: does 9029 or the writes-off refusal come first?
  4. Should Phase A run `data-root --from-lacerte`? F1 Help opens behind elevated windows.
- **Code** (`Odbc/DetailRowWriter.cs`):
  - `DeletedFlag` / `IsDeleted`, `EntryOf` (`typed` / `calculated` / `deleted` / `other`), `DescribeEntry`, `RowsAt` (every row at a place), `CalculatedIsPermanentNote`.
  - `RefuseMarkedPlace` replaces `RefuseOverCalculated`. It throws 9029 for a calculated row and the new **`9030 FieldDeletedInLacerte`** for an `isDeleted` or unknown ImportSrc; it returns the typed rows at the place. `AlreadyAtPlaceWarning` builds the warning text.
  - Callers: live dry run, live commit (before the backup), sim append.
- **Typed rows at the place are reported, not refused.** `DetailWriteOutcome.AlreadyAtPlace` (new optional member). `lacerte_detail_write` and the bulk tool's rows return `alreadyAtPlace` and `warning`. A passing dry run's note says whether the place was empty (`DryRunEmptyPlaceNote` / `DryRunPlaceNote`, sim and live). A first attempt refused typed rows too; it broke about 70 tests built on identical copies on purpose (see DECISIONS round 15).
- **Read:** `lacerte_detail_read` rows carry `Entry` (`DetailsTools.WithEntry`); descriptions updated.
- **9029** message and remediation: typing over can't be undone from Lacerte's screen.
- **Writes off:** the 9202 refusal comes first (unchanged; pinned by a test). Stage 6.5 turns writes on for its dry runs.
- **CLI:** `detail-restore plan` marks a row NOT REMOVABLE when its copies carry an ImportSrc (`UnsafeReason`), and warns "CAN'T PUT BACK" when the backup's mark at that place is gone (`LostMarkWarning`). `map-diff compare` names the deleted state and "typed again".
- **Docs:**
  - brief: Stage 6.5; hands-off notes (Add button, Delete leaves no rows, F1 is an OPERATOR step); Stage 1 says don't run `data-root --from-lacerte` in Phase A; Stage 6 item 4 marked done with the findings; report heading;
  - PC prompt rewritten for round 15 (update, detail read, Stage 6.5);
  - README (status v0.2.25, tool rows, new "ImportSrc: three states"), SKILL and manual (9030 row, 9029 remediation), return-entry prompt;
  - DECISIONS round 15, REGRESSION_CHECKLIST round-15 items (round-14 items updated), Todo.
- **Tests:** new `Session/Round15Tests.cs`:
  - the three states; `RowsAt`;
  - live: 9030 dry and real with nothing run or backed up, an unknown ImportSrc, 9029 winning over 9030, a typed row reported (dry and real), an empty place, writes off → 9202;
  - sim parity; the tools (`Entry`, `alreadyAtPlace`, `warning`, a 9030 envelope);
  - the catalog; the restore's unsafe reason and lost-mark warning; the compare text as Run 19 printed it.
  - `Round14Tests` catalog assertion updated to the new 9029 remediation.
- **Not verified (no Lacerte here):** all of it live. In particular, whether deleting a *calculated* amount on screen also gives `isDeleted` (Stage 6.5 item 4).
- **Next:**
  1. Release v0.2.25 (the two root report/brief files stay untracked).
  2. The operator pastes `docs/plans/lacerte-pc-resume-prompt.md` (round 15) on the Lacerte PC.
  3. Then work the report: REGRESSION_CHECKLIST "Round-15 live items".

### Verify Before Continuing (round 15)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64 --no-incremental` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2794 passed, 11 skipped, 0 failed (two runs).
- [ ] `git status` shows the two report/brief files untracked and nothing else unexpected.

## Last Session Summary (2026-12-11, round 14) — amounts Lacerte calculates; compare names the changed column; the W-2 entries ship (released as v0.2.24 on 2026-12-11)

- **The v0.2.23 run mapped W-2 codes 5 and 7.** The operator pasted four items:
  1. ship `1040.w2.ss_wages` (11:5) and `1040.w2.medicare_wages` (11:7) from the PC's `individual.json`;
  2. derived 5 / 7 carry `ImportSrc "isCalculated,,,"`, which a typed value clears and the MCP can't set: warn or skip?
  3. `map-diff compare` printed "Amount 123457 -> 123457" without naming the column;
  4. brief: Ctrl+A adds a form instance.
- **Item 1:** the operator pasted the PC's `individual.json`. `1040.w2.wages` (11:3), `1040.w2.ss_wages` (11:5) and `1040.w2.medicare_wages` (11:7) were added to `src/LacertMCP.Server/Schema/FieldDictionary/individual.json` as pasted, except `verifiedOn`: "TY2025 on the Lacerte PC, 2026-12-11", with no machine name. On `update` the release's copy wins for the same id (`FieldDictionaryMerge`). The dictionary README, README, manual and brief Stage 5 intro are updated; `FieldDictionaryLoaderTests` pins all four entries.
- **Item 2:** a new status, `9029 FieldCalculatedByLacerte`.
  - Code: `DetailRowWriter.IsCalculated` / `CalculatedRowAt` / `RefuseOverCalculated`.
  - Live: checked in the dry run (`LivePreviewDetailRow` now reads the series' rows) and in the commit (after the baseline read, before the backup).
  - Sim: checked on append, in `ApplySimDetailWriteWithUndo`.
  - Catalog, README tool row, SKILL and manual tables, and the return-entry prompt (W-2 boxes 3 / 5) are updated.
- **Item 3:** `MapDiffCommand.DescribeColumnChanges` writes a "changed:" line under each changed detail row and in "Also changed" / "Left out". `DescribeDetail` shows ImportSrc when it is set.
- **Item 4:** brief "Hands-off runs" has the Ctrl+A note. Stage 6 item 4 now covers the ImportSrc flag, restoring Lacerte's calculation, and 9029.
- **Tests:**
  - new `Session/Round14Tests.cs`: the flag, the place, live dry and real refused with nothing run, a new instance allowed, sim parity, the catalog, the compare text;
  - `LiveDetailWriteTests.DryRun_…` now expects one SELECT, still no worker or backup.
- **Docs:** DECISIONS round 14, REGRESSION_CHECKLIST round-14 items (round-13 codes 5/7 checked), Todo, README status v0.2.24.
- **Next:**
  1. Released as v0.2.24 (the two root report/brief files stay untracked).
  2. Then write a round-14 PC prompt: update; a 9029 dry run on W-2 #1; a bulk write of codes 3 / 5 / 7 on a new W-2 and its undo (writes on, then off).

### Verify Before Continuing (round 14)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64 --no-incremental` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2774 passed, 11 skipped, 0 failed (two runs).

## Last Session Summary (2026-12-11, round 13) — Intuit's sign-in window, the CLI's own sign-in, the installer's data root (released as v0.2.23 on 2026-12-11)

- **Run 17b (v0.2.22) passed Stage 5 end to end:** COUNT 1, DELETE 1 row in 1.3 s, verified; writes off again. The operator pasted what was left:
  1. `plan` stopped at 120 s (exit 5), not at once: the "Sign In" window was Intuit's `AccountServer`, and every run left one more open;
  2. `/healthz` said signed in while the CLI needed `lacerte-mcp login`;
  3. the installer asked about the data root;
  4. five older items to check;
  5. brief notes (TeamViewer, "already gone").
- **Windows** (`Odbc/SignInWindows.cs`): `IntuitSignInProcesses` (`AccountServer`), `IntuitSignInWindows()`, `WindowInfo`, `Describe` ("x4"), `Close` (`WM_CLOSE`, 2 s), `ClosedNote`; new `SignInWatch` (baseline, then new windows or our own) and `SignInSighting`. `Watch()` now takes a `SignInWatch`.
- **Guard** (`Cli/Commands/OdbcReadGuard.cs`):
  - before its first read, it refuses while an Intuit window is open (exit 4, nothing read, the windows named and left);
  - during a read, a new window stops it (exit 4) and the new window is closed;
  - outcomes are recorded via `Record` (null in tests).
- **Worker** (`DetailWriteWorker.RunMain`): the same watch; closes what it caused; `NotSignedInError(window, lastStep, closedNote)`.
- **lock-check / doctor:**
  - `LockCheckCommand.OneRowRead` has a watch overload, and `ReadProbe.NotSignedIn`; the verdict no longer says "held" for a sign-in.
  - `doctor`'s `ProbeLacerteOpenAndCliSignIn` makes one shared read: a new row "CLI sign-in (lacerte-mcp)" (`CliSignInRow`), and `LacerteOpenRow` handles `NotSignedIn`. `doctor` now reads even with Lacerte closed (when a data folder is known).
- **CLI sign-in record** (`Odbc/CliSignInState.cs`, `%APPDATA%\lacerte-mcp\cli-signin.json`): written by the guard, `lock-check` / `doctor` reads, and `lacerte-mcp login` (`LoginCommand` handler). `HttpServer.CliSignInCheck` shows the row on the control page and `/healthz` (live, Windows); it is never `bad`.
- **Installer:** a saved data root is kept without asking (a NOTE when Lacerte's settings differ); the help text was updated.
- **Older items:**
  - fixed earlier: `update --schedule off` (v0.2.19), `field-access list` C1_2 (v0.2.18), `map-diff record` C1_42 (v0.2.18);
  - open: W-2 codes 5 and 7, now brief Stage 6 item 4 to map them;
  - "reads hang while Lacerte runs": a `lock-check` step in four states in the PC prompt. Run 10's hang may have been this sign-in wait: `lock-check` couldn't tell the two apart then.
- **Docs:**
  - brief (hands-off TeamViewer notes, "server's sign-in is not the CLI's", step 10 "already gone" and the AccountServer behavior, the data-root note, Stage 6 item 4);
  - PC prompt round 13;
  - README (status v0.2.23, control page row, troubleshooting rewritten, env row, restore row, installer data root);
  - INSTRUCTION_MANUAL env row;
  - DECISIONS (round-12 outcome, round 13), REGRESSION_CHECKLIST (round-12 outcomes, round-13 items), Todo.
- **Tests:**
  - new `Cli/Round13Tests.cs`:
    - the guard: already open, a new window closed (only it), cannot close, ReadOk recorded once;
    - the watch; `Describe`;
    - the worker text;
    - the state file round trip, `Describe`, the health row never `bad`;
    - the `doctor` rows; `lock-check` already-open and the verdict;
    - the installer pin.
  - `Round12Tests` updated to the new messages and fakes.
- **Not verified (no Lacerte here):** closing the `AccountServer` window ending the driver's wait; `lacerte-mcp login` being what signs the CLI in.
- **Next:**
  1. The operator pastes `docs/plans/lacerte-pc-resume-prompt.md` (round 13) on the Lacerte PC.
  2. Then work the report: REGRESSION_CHECKLIST "Round-13 live items (v0.2.23…)".

### Verify Before Continuing (round 13)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64 --no-incremental` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2757 passed, 11 skipped, 0 failed (two runs).
- [ ] `git status` shows the two report/brief files untracked and nothing else unexpected.

## Last Session Summary (2026-12-11, round 12) — the DELETE matches as the driver stores; CLI reads never wait on a sign-in window; the installer won't downgrade (released as v0.2.22 on 2026-12-11)

- v0.2.21 (round 11, c1c920e) was released and run on the office PC. The operator pasted four items:
  1. the undo DELETE matched no row (exact `Amount = 2345.67`, `= ''` on blank text);
  2. `detail-restore plan` / `list` / `map-diff snapshot` waited forever on an Intuit Sign In window;
  3. explain why the server lost its sign-in when Lacerte was exited at 12:48;
  4. brief 5.11: run the installed version's installer by full path with `&`.
- **DELETE** (`Odbc/DetailRowWriter.cs`):
  - `MatchConditions` is shared by `BuildDeleteSql` and the new `BuildCountSql`: blank text → `(Col = '' OR Col IS NULL)`; Amount → `Amount >= a-0.005 AND Amount <= a+0.005` (`AmountTolerance`).
  - `TryParseDeleteSql` parses the new form; the canonical rebuild still decides.
  - `MaskForLog` masks `>=` / `<=` amounts.
- **Restore** (`Cli/Commands/DetailRestoreCommand.cs`):
  - `RemoveOne` prints and runs `COUNT` (`TryCount`, via the read source) before recording "started". It deletes only when the count equals the copies found; otherwise it refuses with nothing changed, plus `ByHand`.
  - `CloseLacerteNote` now says to close the client; closing Lacerte can end the sign-in.
  - A timeout whose last step is "connecting" says it never connected.
- **No waiting on a sign-in window:**
  - `Odbc/SignInWindows.cs` (P/Invoke): `OwnVisibleWindow` (excludes the console), `SignInLikeWindows` (diagnostics), `Watch`, `TerminateThisProcess`.
  - `Cli/Commands/OdbcReadGuard.cs`: `Run` / `Wrap`, used by `DetailRestoreCommand.Deps.SourceFactory` and `map-diff snapshot`. A window → exit 4 "not signed in"; `LACERTE_CLI_READ_SECONDS` (default 120, 0 = none) → exit 5.
  - The worker's `RunMain` watches too: `ErrorType` "NotSignedIn", `NotSignedInError`, last step.
- **Server sign-in (item 3):** explained (DECISIONS round 12), not changed. `HttpServer.LacerteChange` / `NoteLacerte`: the maintenance pass records "Lacerte is open / opened / closed / restarted on this PC" in the activity log.
- **Installer** (`scripts/install-http.ps1`): a downgrade guard before anything is stopped (`Get-LacertMcpVersion`, `-AllowDowngrade`), and a note on running the installed version's installer by full path.
- **Also fixed:** the round-11 real-exe worker test blocked on `.Result` (xUnit1031, 2 warnings shown only by a full rebuild): now async.
- **Docs:**
  - brief steps 5, 10 and 11 (download the installed version's zip, `&` its installer; the sign-in and COUNT notes);
  - PC prompt rewritten for round 12 (activity entries around 12:48; update; undo with Lacerte open; a close-Lacerte experiment; installer by full path);
  - README (status v0.2.22, installer, restore row, `LACERTE_CLI_READ_SECONDS`, "not signed in" troubleshooting);
  - INSTRUCTION_MANUAL (env row, installer line);
  - DECISIONS, REGRESSION_CHECKLIST "Round-12 live items", Todo.
- **Tests:**
  - new `Cli/Round12Tests.cs`: the PC's W-2 DELETE text, parser round-trips, new-form attack cases refused, the worker's not-signed-in text, `OdbcReadGuard` (rows/errors pass through, window → exit 4, deadline → exit 5, env parsing), `SignInWindows`, `LacerteChange`, the installer guard's placement;
  - `DetailRestoreCommandTests` round-12 section: COUNT printed before the DELETE, count 0 / 2 / failure refused with nothing recorded, production reads guarded;
  - old DELETE-shape tests updated; the harness's `FakeDetailDb` answers `COUNT(*)` (`CountOverride`).
- **Not verified (no Lacerte here):** the driver accepting `IS NULL`, the parentheses and `COUNT(*)`; whether the driver's sign-in window belongs to the CLI's own process; whether closing Lacerte ends the sign-in.
- **Next:**
  1. The operator pastes `docs/plans/lacerte-pc-resume-prompt.md` (round 12) on the Lacerte PC.
  2. Then work the report: REGRESSION_CHECKLIST "Round-12 live items (v0.2.22…)".

### Verify Before Continuing (round 12)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64 --no-incremental` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2737 passed, 11 skipped, 0 failed (two runs).
- [ ] `git status` shows the two report/brief files untracked and nothing else unexpected.

## Last Session Summary (2026-12-11, round 11) — the restore worker reads a request with a BOM; the DELETE's timing is visible; write tools refuse unknown arguments (released as v0.2.21 on 2026-12-11)

- v0.2.20 (round 10, 5d3dd60) was released and run on the office PC. Stage 5.7–5.9 passed: W-2 #2 (Series 11, Prefix 2, Code 3, Suffix 1000, 2,345.67, "MCP TEST") written and verified, shown in Lacerte, total wages 125,802.67; the same-key replay added nothing. Stage 5.10's `detail-restore apply` stopped twice, safely: "Unreadable request … unexpected character 'ï'" on code page 65001, then "the DELETE timed out (the worker was stopped)" on 437. A `"trueRun": true` call ran as a real write.
- **BOM** (`Odbc/DetailWriteWorker.cs`): net48 `Process.Start` writes `Console.InputEncoding`'s preamble into the child's stdin (AutoFlush). `WithoutByteOrderMark` skips leading EF BB BF before the request is parsed.
- **The DELETE hang** (cause unknown; see DECISIONS round 11):
  - The worker writes "[worker] connecting / connected in N ms; running the DELETE|INSERT / … finished in N ms" to stderr (`Run(input, output, factory, progress)`); `LastProgress(stderr)`.
  - `DetailWriteRunResult.Elapsed` / `Progress`, also on a timeout.
  - `ProcessDetailWriteRunner.RunRequest` writes `DetailWorker.Insert` / `DetailWorker.Delete` to the wire log: `DetailRowWriter.MaskForLog(sql)` (client key, text and amount masked), the timeout, status, rows, SQLSTATE, elapsed ms and the last step.
  - `Cli/Commands/DetailRestoreCommand.cs`:
    - `apply --timeout <s>` (10–600, default 60);
    - the header prints the timeout and `CloseLacerteNote`;
    - each DELETE prints its SQL and timeout;
    - `Deps.ReleaseReadConnections` (`OdbcConnection.ReleaseObjectPool`) runs before each worker;
    - results say how long they took (`Took`); `Outcome` gives a timeout's length and the worker's last step;
    - a stop with nothing changed adds `ByHand` (delete the entry in Lacerte; Prefix = W-2 #; then `plan`).
  - The DELETE's WHERE is unchanged (Amount 2345.6700000000001 is 2345.67 at 17 digits; a miss returns 0 rows at once, it doesn't hang).
- **Unknown arguments** (`Tools/ToolArgumentCheck.cs`, registered in `Program.cs` after the activity filter, both transports): write tools (`WriteTools` list, or a schema taking `dryRun` / `idempotencyKey`) refuse an argument their input schema doesn't list: 9017 envelope with `tool`, `unknownArguments`, `allowedArguments` and a closest-name hint. Nothing runs. Read tools unchanged.
- **9102** (`Errors/SyntheticStatusCodes.cs`, `TryReplayIdempotent` reasons) says nothing was written and a new key is safe.
- **The "small items" from the paste** were already fixed: `/healthz` detail count and `update --schedule off` (v0.2.19), `record` lock retry (v0.2.20). The PC prompt re-checks the first two.
- **Not done (later):** W-2 codes 5 and 7 (Social Security and Medicare wages): Todo.
- **Docs:** brief 5.10 (close Lacerte; code page 65001 note for ≤ v0.2.20; "if it stops"); PC prompt rewritten for round 11; README (status v0.2.21, detail-restore row, 9017 troubleshooting); INSTRUCTION_MANUAL 9017 row; SKILL.md dry-run note (re-upload wherever installed); DECISIONS; REGRESSION_CHECKLIST "Round-11 live items"; Todo.
- **Tests:** `Odbc/DetailWriteWorkerTests` (BOM in-process and through the built worker exe, progress lines, `MaskForLog`); `Cli/DetailRestoreCommandTests` (pool released before each worker, timeout/SQL/time printed, timed-out DELETE with last step and by-hand text, `--timeout` range); new `Tools/ToolArgumentCheckTests` (refusal and hint, pass-through, over the wire through an in-process MCP server, every tool taking dryRun/idempotencyKey/readOnly/previewToken is checked, 9102 text).
- **Not verified (no Lacerte here):** whether the DELETE completes with Lacerte closed and the pool released; whether the LacerteDSII driver supports DELETE.
- **Next:**
  1. The operator pastes `docs/plans/lacerte-pc-resume-prompt.md` (round 11) on the Lacerte PC.
  2. Then work the report: REGRESSION_CHECKLIST "Round-11 live items (v0.2.21…)".

### Verify Before Continuing (round 11)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2696 passed, 11 skipped, 0 failed (two runs).
- [ ] `git status` shows the two report/brief files untracked and nothing else unexpected.

## Last Session Summary (2026-12-11, round 10) — a dry run doesn't use up the idempotency key; the loader reads a recorded Prefix as unset; `record` retries a locked file (released as v0.2.20 on 2026-12-11)

- v0.2.19 (round 9, 2d1ca19) was released and run on the office PC. Stage 5.7 stopped: the real call under the dry run's key got 9102, nothing was written. The operator pasted a 3-item fix list; item 1 was the blocker. Built on master and released as v0.2.20 on the operator's go-ahead.
- **Dry runs stay out of the idempotency cache** (`Session/LacerteSessionManager.cs`):
  - `CacheKeyFor(key, dryRun)` is null for a dry run, at WriteField, WriteDetail and CreateClient. A dry run neither replays, stores nor conflicts; the key still serializes same-key calls.
  - The fingerprint is built with `dryRun: false`. `TryReplayIdempotent` takes the same call's dry-run fingerprint and drops an entry an older version cached for it (wire log "Idempotency.dryRunEntryDropped"), so the real call runs.
  - Test hooks: `BuildPayloadForTest`, `SeedIdempotencyEntryForTest(key, fingerprint, result)`.
  - The bulk tools' key notes and `recoveryHint`s, WorkflowPrompts, INSTRUCTION_MANUAL, SKILL.md (re-upload wherever installed) and README troubleshooting ("A write after a dry run returns 9102") say one key may serve both passes.
- **Recorded Prefix read as unset** (`Schema/FieldDictionary/FieldDictionaryLoader.cs`):
  - `Parse` → `UnpinRecordedInstances` drops the Prefix of `source: map-diff` detail entries unless another detail entry maps the same Series/Code/Suffix for overlapping years. `manual` entries keep theirs.
  - `FieldDictionaryFile.UnpinnedOnLoad` ("id (was Prefix N)") and `AsWritten`.
  - `Cli/Update/FieldDictionaryMerge.cs`: round 9's `Unpin` is gone. `Unpinned` comes from the loader. An entry whose unset form clashes with a release entry is kept as written (pinned) from `AsWritten`.
  - `MapDiffCommand.RunRecord` prints "Written for every instance of the form: …" for entries the loader unpinned; the file is written without them.
  - The detail 9012 near miss says the entry "was written by hand or shares its row with another entry".
- **`record` and a locked file** (`Cli/Commands/MapDiffCommand.cs`): `WriteAtomically` (now internal) retries `File.Replace` 5 times (200–800 ms; `WriteAttempts`), then RunRecord prints "Could not write …: … Nothing was changed: run the same command again." and exits 1. Seams `ReplaceFileForTests` / `PauseForTests` are AsyncLocal.
- **Docs:** brief 5.7 (one key for both calls; a 9102 allows one retry with a new key once the rows are unchanged); PC prompt rewritten for round 10; FieldDictionary README; README status v0.2.20 and the map-diff row; DECISIONS "Round 10"; REGRESSION_CHECKLIST "Round-10 live items"; Todo.
- **Tests:** new `Cli/Round10Tests.cs` (dry run then real under one key: sim detail, sim create, live Prefix-2 W-2, bulk detail with one prefix; an older version's cached dry run dropped; loader unpinning, manual and shared rows kept; the PC's Prefix-1 dictionary accepts Prefix 2; merge reports the unpinning; lock retried and given up). Round-9 tests updated (record's new line; the 9012 refusal now uses a `manual` entry); `WorkflowPromptsTests` expects the new wording; `MapDiffRound9Tests` has the record-locked end-to-end check.
- **Not verified (no Lacerte here):** the same-key dry run → real write on the PC; the second W-2 in Lacerte.
- **Next:**
  1. The operator pastes `docs/plans/lacerte-pc-resume-prompt.md` (round 10) on the Lacerte PC.
  2. Then work the report: REGRESSION_CHECKLIST "Round-10 live items (v0.2.20…)".

### Verify Before Continuing (round 10)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2683 passed, 11 skipped, 0 failed (two runs).
- [ ] `git status` shows the two report/brief files untracked and nothing else unexpected.

## Last Session Summary (2026-12-11, round 9) — a detail entry covers every instance of the form; one story in the detail-row 9012; startup settings kept (released as v0.2.19 on 2026-12-11)

- v0.2.18 (round 8, d67a528) was released and run on the office PC. `map-diff record --code 11:3` added `1040.w2.wages` with `"prefix": 1`, and Stage 5.7's second W-2 (Prefix 2, dry run) was refused with 9012; nothing was written. The operator pasted a 6-item fix list; item 1 was the blocker. Built on master and released as v0.2.19 on the operator's go-ahead.
- **Prefix = the form's instance number:**
  - `Cli/Commands/MapDiffCommand.cs`: `record` stores no Prefix for detail rows and prints the instance it saw. Re-recording over an entry that differs only by a pinned Prefix is an update (`FieldDictionaryEntry.IsUnpinnedFormOf`).
  - `Cli/Update/FieldDictionaryMerge.cs`: `update` drops the Prefix from this PC's `map-diff` detail entries (`Unpin`; result `Unpinned`; "Now for every instance of the form: …"), unless another entry already covers every instance.
  - `FieldDictionaryEntry.WithoutPrefix()`. The server's `RequireDictionaryDetail` is unchanged: a Prefix that is present still limits the entry.
  - The detail write tools' `prefix` descriptions say it is the instance.
- **Detail-row 9012** (`Session/LacerteSessionManager.Live.cs` `DetailNotInDictionary`, new `LacerteSDKError(code, context, userMessage, remediation)`): one text for `userMessage` / `remediation` / `context.reason`, with the near miss ("limited to Prefix 1") and `map-diff record`. It says `field-access set` does not apply. The context has `prefix`, `suffix` and `dictionaryEntry`.
- **Startup settings:** `EnvValidator.StartupSettings` holds the banner line. It goes into the "Lacerte MCP started" activity entry's detail and into `settings` in `server-run.json` (`Web/ServerRunRecord.cs`, `Web/HttpServer.cs`).
- **`/healthz` "Writable fields"** (`HttpServer.WritableFieldCheck(dir, labelled, detailCodes, liveDetailWrites)`) counts the dictionary's detail codes and says whether live detail writes are on.
- **`update --schedule off`:** when `/Delete` fails and `/Query` finds no task, it says nothing is there to remove and exits 0.
- **`C1_G84`** (Individual DATA1) is left out by `map-diff` as the save counter (`MapDiff.SaveCounterReason`).
- **Docs:**
  - README: status v0.2.19, the map-diff row, `server-run.json` settings, `--schedule off`.
  - README troubleshooting: the 9012 section's body was separated from its heading by the round-7/8 sections (Session not found, 9207, server restarted). Those sections are moved after it, and a detail-row bullet is added.
  - INSTRUCTION_MANUAL (prefix, Workflow H), SKILL.md (`lacerte_detail_write` prefix and 9012; re-upload wherever installed), FieldDictionary README.
  - Brief Stage 5: step 4 expected output, step 5 reads `server-run.json`, step 7 is a second W-2 with **Prefix 2**.
  - The PC prompt is rewritten for round 9.
  - DECISIONS "Round 9", REGRESSION_CHECKLIST "Round-9 live items", Todo.
- **Tests:**
  - New `Cli/Round9Tests.cs`: record without Prefix; C1_G84 left out; re-record over a pinned entry; merge unpin, keep and clash; live dry run with Prefix 2 accepted and refused with the new texts; healthz detail counts; startup settings in `server-run.json`.
  - `UpdateCommandTests`: schedule off with no task, and with a task that can't be removed.
  - The round-8 and MapDiffCommand tests now expect no stored Prefix.
- **Not verified (no Lacerte here):**
  - that the Prefix is the instance on every repeating screen;
  - that a Prefix 2 row shows as a second W-2;
  - that `update` keeps `LACERTE_LIVE_DETAIL_WRITES=1`.
- **Next:**
  1. The operator pastes `docs/plans/lacerte-pc-resume-prompt.md` (round 9) on the Lacerte PC.
  2. Then work the report: REGRESSION_CHECKLIST "Round-9 live items (v0.2.19…)".

### Verify Before Continuing (round 9)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2671 passed, 11 skipped, 0 failed (two runs).
- [ ] `git status` shows the two report/brief files untracked and nothing else unexpected.

## Last Session Summary (2026-12-11, round 8) — record one row of a multi-row entry; counter/checksum rows; CLI reads what the server reads; sessions kept a day (released as v0.2.18 on 2026-12-11)

- v0.2.17 (round 7, 9fe8b12) was released and run on the office PC on 2026-12-11. The operator pasted "Fix brief … after v0.2.17" (11 items). Built on master and released as v0.2.18 on the operator's go-ahead.
- **map-diff** (`Cli/Commands/MapDiffCommand.cs`):
  - `record --code <series>:<code>` (or a bare code; `--prefix` / `--suffix` narrow it), via `DetailPick`. It picks one added/changed detail row, which must hold `--expect` in a changed column. Other changes print as "Also changed by this entry … not recorded".
  - Refusals name `--code` for every row holding the value (`MapDiff.PickHints`) and suggest `--ignore` only when one change holds it.
  - Bookkeeping rows are now a list with per-row reasons (`BookkeepingRows`, `BookkeepingReasonOf`): 95:799, 95:798 (save counter), 1:1000110084 (its mirror), 1:1000110082 (checksum).
  - `C1_42` (Individual DATA1) is left out by itself (`SetByLacerte`, `FlagReason`).
- **field-access list** (`Cli/Commands/FieldAccessCommand.cs`) runs inside the new `FieldAccessMapLoader.ReadFrom(root)` scope. That is an `AsyncLocal` snapshot for the call; it also points `FieldDictionaryLoader` at the sibling `FieldDictionary`. It prints the server's `ResolveFieldAccess` / `FieldLabels.Find` result per cataloged field (base, overlay, dictionary), marks `writable`, and counts them. The old hand-copied `BuildEffectiveResolver` is gone.
- **Sessions** (`Web/McpHttpSessions.cs`, `Web/HttpServer.cs`):
  - The idle timeout is 24 h (`LACERTE_HTTP_SESSION_IDLE_HOURS`, 1–720; EnvValidator).
  - Closed sessions are remembered (256, per device) so the 404 says when and why, or that the server doesn't know the id since it started. It also says to send `initialize` again without `Mcp-Session-Id`.
  - The control page text is updated.
- **update** (`Cli/Commands/UpdateCommand.cs`) prints doctor's "Lacerte data path" verdict as "Note, data root: …" when not green (`Deps.DataPathNote`, `DoctorCommand.ProbeLacerteDataPath(int?)` now internal). It never changes the root.
- **Docs:**
  - README (status v0.2.18, map-diff row, field-access row and section, env row, Connections bullet, troubleshooting "Calls fail with \"Session not found\"", data-root note), INSTRUCTION_MANUAL (field-access list, Workflow H `--code`, env row), SKILL.md ("Session not found" recipe; re-upload wherever installed), guide (env row, FAQ), `.env.example`, FieldDictionary README (bookkeeping rows, `C1_42`, `--code`);
  - the Phase A brief (v0.2.18, "Hands-off runs", Stage 5.4 command with `--code 11:3 --screen --label --expect` and F1);
  - REGRESSION_CHECKLIST "Round-8 live items (v0.2.18…)", DECISIONS 2026-12-11 "Round 8", Todo;
  - `docs/plans/lacerte-pc-resume-prompt.md` rewritten for round 8.
- **Item 4, shipped:** `src/LacertMCP.Server/Schema/FieldDictionary/individual.json` holds `1040.taxpayer_first_name` exactly as the PC recorded it (the operator pasted the entry): `C1_2`, TY2025, screen "1 - Client Information", label "Taxpayer first name", text, `maxLength` 20, source map-diff. `verifiedOn` is "TY2025 on the Lacerte PC, 2026-12-10" (machine name left out). The 20 is the ODBC driver's `ColumnSize` for the column, from the after snapshot, not checked against Lacerte's screen. The update merge reports it as "now shipped by the release" (same id, target and years). Tests that assumed every dictionary ships empty now expect this one entry: `FieldDictionaryLoaderTests`, `FieldDictionaryToolsTests`, `FieldAccessRangeRuleFallbackTests` (C1_2 ReadWrite in TY2025 only, every other field as before), `WritableFieldHealthTests` (`/healthz` "1 field(s) can be written" on a fresh install).
- Tests: new `Cli/MapDiffRound8Tests.cs` and `Cli/Round8CliTests.cs` (field-access list with a dictionary entry, the session 404 text, idle parsing, the update note). `Cli/MapDiffRound7Tests.cs` was updated for `C1_42`. Full suite: 2658 passed, 11 skipped, 0 failed (two runs); build 0 warnings, 0 errors.
- **Not verified (no Lacerte here): everything live above.** Riskiest:
  - whether the counter/checksum codes are the same for other modules and years;
  - whether the MCP client re-initializes after the clearer 404.
- Privacy: the docs use made-up names; no real server/share name or client count. The Lacerte PC's machine name and tailnet addresses, committed in earlier rounds (an old HANDOFF note, a `SessionScope` comment, the `HttpModeTests` / `HttpHardeningTests` fixtures), are replaced with made-up ones (`desktop-test01`, `100.101.1.x`); they remain in git history. The two untracked files `lacerte-pc-phase-a-report.md` and `fix-brief-for-coding-agent.md` stay out of every commit.
- **Next:**
  1. The operator pastes `docs/plans/lacerte-pc-resume-prompt.md` on the Lacerte PC (round 8).
  2. Then work the report: REGRESSION_CHECKLIST "Round-8 live items (v0.2.18…)".

### Verify Before Continuing (round 8)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2658 passed, 11 skipped, 0 failed.
- [ ] `src/LacertMCP.Server/Schema/FieldDictionary/individual.json` holds `1040.taxpayer_first_name` (`maxLength` 20, no machine name).
- [ ] `git status` shows the two report/brief files untracked and nothing else unexpected.

## Last Session Summary (2026-12-10, round 7) — map-diff records one Lacerte entry; "Lacerte is holding the data file"; why the server stopped (released as v0.2.17 on 2026-12-10)

- v0.2.16 (round 6, 60e03a4) was released and run on the office PC. The operator pasted "Fix brief, round 7". It is built, committed on master after 60e03a4 and released as v0.2.17 on the operator's go-ahead (2026-12-10).
- **map-diff** (`Cli/Commands/MapDiffCommand.cs`). `MapDiff.Compute` moves what Lacerte changes by itself to `SnapshotDiff.Dropped`, each with a reason:
  - Series 95 Code 799 (bookkeeping);
  - Lacerte's detail-row copy of a changed cell, kept on `CellChange.DetailCopies`. A copy is Series 1 with Code `1000100000 + n` for DATA1 `C1_n`, or an added/changed row whose description is exactly one changed cell's new text (not a number);
  - Individual `C1_22` / `C1_37`.

  `--ignore` takes `series:code` / `series:*` as well as a column; an ignored column's copy goes with it, and a malformed value is refused. A `record` refusal names the `--ignore` values for everything not holding `--expect`. `compare` prints "Left out (n)". The snapshot format is unchanged, so the PC's kept v0.2.16 snapshots work. `C1_42` is **not** left out by itself (meaning unknown); the refusal names `--ignore C1_42`.
- **Lacerte holding the data file.**
  - New `9207 DataHeldByLacerte` and `Session/LacerteProcesses.cs` (`W{YY}TAX` processes, cached 5 s).
  - In `LacerteSessionManager.Live.cs`, `EnsureNotHeld` runs before every live query and table list. While Lacerte runs, it does a one-row check read (`LACERTE_HELD_CHECK_SECONDS`, default 15, `0` = off; a check that answered counts for 60 s).
  - Reads that gave up while the driver still runs them are tracked per connection (`MarkStuck` / `TryStuckSince`, 1 s grace). A new read of that folder fails at once: 9207 with Lacerte open, else 9206 "still waiting".
  - A read timeout with Lacerte open is 9207.
  - Test seams: `LacerteRunning`, `HeldCheckTimeout`.
- **`lacerte-mcp lock-check`** (new `Cli/Commands/LockCheckCommand.cs`, read-only) reports:
  - Lacerte programs on the PC;
  - `PTDATA*` and `-journal` / `-wal` / `-shm` files in the folder Lacerte uses (or `--data-path`);
  - whether the data file opens for reading with full sharing, plus its SQLite header (journal mode, change counter);
  - a timed one-row ODBC read.

  Exit 0 when the read answered, 1 when not, 2 on bad input. Doctor has a new row, "Lacerte open on this PC" (`DoctorCommand.LacerteOpenRow`): yellow when a read gets no answer while Lacerte is open.
- **Why the server stopped** (new `Web/ServerRunRecord.cs`, `HttpServer.RunRecord` set by Program in HTTP mode only).
  - The server keeps `server-run.json` (pid, version, started, last seen, end), and records "Server stopping: …" on host stop, `SystemEvents.SessionEnding`, Ctrl+C, an unhandled exception and process exit.
  - `LauncherService.StopReason` (update, data-root) and `install-http.ps1` (`Write-StopNote`) write `stop-request.json` before killing it.
  - The next start reports a run that has no recorded end, with the stop note when there is one.
  - A fatal host error is recorded as an end and reported at the next start.
- **Docs** updated:
  - README (status v0.2.17, the Lacerte-open bullet, env row, 9207, doctor row, lock-check row, map-diff row, troubleshooting sections "Reads hang or fail with 9207 while Lacerte is open" and "The server restarted on its own"), INSTRUCTION_MANUAL (env row, 9207), SKILL.md (9207; re-upload wherever installed), the HTML guide (env row, 9207 FAQ), `.env.example`, FieldDictionary README (left-out changes, `--ignore series:code`);
  - REGRESSION_CHECKLIST "Round-7 live items (v0.2.17…)", DECISIONS 2026-12-10 "Round 7", Todo;
  - `docs/plans/lacerte-pc-resume-prompt.md` rewritten for round 7 (lock-check in six Lacerte states, record on the kept snapshots, writes to `C1_2`, restart check).
- Tests: 2635 passed, 11 skipped, 0 failed (two full runs after the last change); build 0 warnings, 0 errors; `install-http.ps1` parses. New: `Cli/MapDiffRound7Tests.cs`, `Cli/LockCheckCommandTests.cs`, `Session/HeldByLacerteTests.cs`, `Web/ServerRunRecordTests.cs`.
- **Not verified (no Lacerte here): everything live above.** Riskiest:
  - Lacerte's process name (`W25TAX.EXE` is inferred from `w25tax.ini`). If it is wrong, the check never runs and reads just time out as before.
  - Whether a one-row read is quick on the share when nothing holds the file. If not, the 15 s check gives a false 9207.
  - Whether `SessionEnding` reaches the hidden server.
- The PC's kept v0.2.16 snapshots hold a test client's typed first name only; the docs and prompt use made-up names. The office's real server and share names, and the firm's client count, stay out of the repo. Two untracked files at the repo root stay out of every commit: `lacerte-pc-phase-a-report.md`, `fix-brief-for-coding-agent.md`.
- **Next:**
  1. Confirm the v0.2.17 release asset is published (release workflow).
  2. The operator pastes `docs/plans/lacerte-pc-resume-prompt.md` on the Lacerte PC.
  3. Read the run against REGRESSION_CHECKLIST "Round-7 live items". With the `lock-check` results, decide what to do about Lacerte holding the file.

### Verify Before Continuing (round 7)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2635 passed, 11 skipped, 0 failed.
- [ ] `scripts/install-http.ps1` parses (`[System.Management.Automation.Language.Parser]::ParseFile`).
- [ ] `git status` shows the two report/brief files untracked and nothing else unexpected.

## Last Session Summary (2026-12-10, round 6) — writes only to fields with a known Lacerte screen; per-type data folders; open-client lock (released as v0.2.16 on 2026-12-10)

- v0.2.15 (round 5, 1c2db41) was released and run on the office PC. The operator then pasted "Fix brief, round 6". It is built, committed on master after 1c2db41 and released as v0.2.16 on the operator's go-ahead (2026-12-10).
- **Writes need the field's Lacerte screen and label** (new `Schema/FieldLabels.cs`).
  - Labels come from a field-dictionary entry (`screen`, `label`, `maxLength`: new optional properties in `FieldDictionaryLoader`) or an access-map entry (`FieldEntry` gains `Screen`, `Label`).
  - `LacerteSessionManager.WriteField` calls `FieldLabels.AssertIdentified` (`9026 FieldNotIdentified`) and `AssertFits` (`9027 ValueTooLong`) right after `AssertWritable`. Both run before the wire, in both modes, dry run included.
  - `C1_G4`, `C1_G12` and `C1_G13` keep `ReadWrite` in the shard, so they are now refused.
  - `lacerte_field_access_map` adds `writable`, `lacerteFields` (a list, because the response redactor masks values keyed by sensitive field codes such as `C1_15`) and `readWriteWithoutLabel`. `lacerte_field_write` results add `lacerteField`; `UpdateReturnToolsTests` locks the key set.
  - The control page's "Writable fields" check counts labelled fields (`HttpServer.WritableFieldCheck(dir, dictionaryLabelled)`). `field-access set` keeps a recorded screen and label.
- **map-diff.** `record` requires `--screen` and `--label` and takes an optional `--max-length`. The width defaults to the after snapshot's new `columnWidths` (`ISnapshotColumnWidths`, `LacerteDsnReader.TextColumnWidths`: the ODBC schema table's `ColumnSize` for string columns). `record` refuses a stored value longer than the width.
- **Open client** (new `Session/LacerteLock.cs`): `{client}.{module}L{year digit}` in the data folder gives `9028 ClientOpenInLacerte`, for field and detail writes, dry run included. Test seam: `LacerteSessionManager.LockFileExists`. The remediation never says to delete the file.
- **Per-type data folders** (`LacerteDataPaths`).
  - Ranked settings: a user's option file named by NetDir (1), another user file (2), OPMaster named by NetDir (3), another OPMaster (4), any other value (5). History (9) never decides.
  - Values are split at commas. `LacerteDataPathScan.InUse(year[, module])` gives each type's folder with its conflicts and overridden folders.
  - `Judge`: ok when every type's folder is under a root; warn when some are outside or two equal settings disagree; bad when none is.
  - `RootsFromLacerte` returns a list; `NotInUseReason` backs the new `set_context` refusal (9013 with reason; live on Windows only; `CachedScanThisPc` 60 s, 15 s limit; test seam `LacerteFolderCheck`).
- **Several data roots** (new `Session/DataRoots.cs`, `;`). They are handled in:
  - path validation, `DataRootWatch`, `/healthz`, `lacerte_list_datapaths` (`roots`, rows `lacerteUses`, configured `inUse` / `setting`), the firm dashboard (skips folders not in use), the sign-in year and `EnvValidator`;
  - `LauncherPatch` (ALLOW_UNC when any root is UNC);
  - `data-root` (per-type display, `--from-lacerte` explains the split and sets every root, `--set` takes a list, `--to-unc` converts a list);
  - the installer (`Test-Path` per root, ALLOW_UNC per root, `-DataRoot "a;b"` documented).
- **Doctor**: the LACERTE_DATA_ROOT rows read the launcher, else install.json, when the console doesn't set the variable (`ConfiguredDataRoot`, `ProbeDataRootSetting`). "Lacerte data path" checks every root opens and that ALLOW_UNC is set when any root is a network path.
- **`lacerte_client_check`**: each gap's `kind` is `not entered yet` (Individual name and address columns plus `C5_G7`, from the blank `ZZTEST3`) or `setup`. New `finding: "not entered yet"` (`ClientRecordCheck.FoundSetupGaps` / `OnlyNotEnteredYet`). **`lacerte_client_find`** matches the client number first (`ClientsTools.FilterByClientNumber`).
- **Docs** updated:
  - README, INSTRUCTION_MANUAL (codes 9026–9028, 9013, list_datapaths, field_access_map, field_write, client_check, client_find, env row, Workflow H), SKILL.md (re-upload wherever installed), the HTML guide (the out-of-the-box writable count is now 0; a new FAQ), `.env.example`, FieldDictionary README;
  - REGRESSION_CHECKLIST "Round-6 live items (v0.2.16…)", DECISIONS 2026-12-10 "Round 6", Todo;
  - `docs/plans/lacerte-pc-resume-prompt.md` rewritten for round 6;
  - `lacerte_help` overview trimmed to stay under 8 KB.
- Tests: 2591 passed, 11 skipped, 0 failed (two runs after the last change, about 50 s each); build 0 warnings, 0 errors; `install-http.ps1` parses. New: `Session/WriteGatesRound6Tests.cs`, `Session/DataPathsRound6Tests.cs`; round-6 cases in `MapDiffCommandTests`, `ClientCheckAndCreateGateTests`, `HttpHardeningTests`, `NetworkDataRootTests`.
- **Not verified (no Lacerte here): everything live above.** Riskiest:
  - whether the ODBC driver reports `ColumnSize` for Lacerte text columns (3 for `C1_G13`?);
  - whether the OPT001 / OPMASTER ranking matches Lacerte for every user (an equal-rank local OPT file would make the verdict yellow);
  - the lock-file name for other modules, and whether another workstation's lock shows on the share;
  - whether the `set_context` refusal ever blocks a folder Lacerte really uses.
- The office's real server and share names, and the firm's client count, are kept out of the repo (made-up `\\FileSrv\Office Files`). Two untracked files at the repo root stay out of every commit: `lacerte-pc-phase-a-report.md`, `fix-brief-for-coding-agent.md`.
- **Next:**
  1. Confirm the v0.2.16 release asset is published (release workflow).
  2. The operator pastes `docs/plans/lacerte-pc-resume-prompt.md` on the Lacerte PC.
  3. Read the run against REGRESSION_CHECKLIST "Round-6 live items (v0.2.16…)".

### Verify Before Continuing (round 6)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2591 passed, 11 skipped, 0 failed.
- [ ] `scripts/install-http.ps1` parses (`[System.Management.Automation.Language.Parser]::ParseFile`).
- [ ] `git status` shows the two report/brief files untracked and nothing else unexpected.

## Last Session Summary (2026-12-09, round 5) — Lacerte's data on a network share (released as v0.2.15 on 2026-12-10)

- v0.2.14 was released (4a29031, tag pushed). The PC run that followed found Lacerte 2025 keeps its data under a mapped drive to a file-server share, while the MCP's data root was `C:\Lacerte`, an old local copy: every read so far, and `ZZTEST1` / `ZZTEST2`, went to that copy. The operator pasted the round-5 fix brief; it is built, committed on master after 4a29031 and released as v0.2.15 on the operator's go-ahead (2026-12-10).
- **Lacerte's own setting:** new `Session/LacerteDataPaths.cs` (read-only scan of `C:\Lacerte\{YY}tax\OPTION{YY}\OPT*.w{Y}` / `OPMaster.w{Y}` sections `[IND]`… key `1`, `NetDir.w{Y}`, the data root's option folders, `%APPDATA%\Lacerte\w{YY}tax.ini`; `Judge` → ok / warn / bad / unknown with which copy is older; `RootFromLacerte`). The file layout is from third-party sources: **unverified**.
- **Network paths:** new `Session/NetworkPaths.cs` (mapped drive → UNC via `WNetGetConnection`, then `HKCU\Network`). `PathValidation` converts a drive path to UNC first; `LACERTE_ALLOW_UNC=1` now needs `LACERTE_DATA_ROOT` and only allows paths under it. `LauncherPatch` adds `LACERTE_ALLOW_UNC=1` for a UNC root; `WithDataRoot` rewrites the root.
- **CLI:** new `lacerte-mcp data-root` (`Commands/DataRootCommand.cs`: show / `--from-lacerte` / `--set` / `--lacerte-root` / `--to-unc` / `--tax-year` / `--no-restart` / `--verbose`); it rewrites `install.json` (UTF-8 BOM) and the launcher, then restarts the launcher loop. Doctor rows "Lacerte data path" (red on mismatch or unreachable) and "Endpoint access" (no key or token; grants). `TaxYearDefault.InstalledYearsFor` falls back to `C:\Lacerte` when the root is a share.
- **Installer:** detects the root from Lacerte (`data-root --lacerte-root`), asks when it differs from the saved one or can't tell, stores UNC; new `-AllowSdkCreate` (remembered; `:$false` turns it off).
- **Server:** `DataRootWatch` (background reachability every maintenance pass, Lacerte verdict every 10 min) feeds `/healthz` rows "Data root", "Data folders", "Lacerte data path" (live on Windows only). `lacerte_list_datapaths` adds `configured` (empty in simulation). Live ODBC reads run under a watchdog: `LACERTE_READ_TIMEOUT_SECONDS` (default 120) → `9206 DataReadTimeout`, stuck reader dropped.
- Docs: README (network bullets, "Tailscale ACL", "Lacerte data on a file server", env rows, tool/CLI rows, 9206, doctor rows, round-5 caveat, troubleshooting "The data root is not where Lacerte keeps its data"), INSTRUCTION_MANUAL (env rows, list_datapaths, 9013 / 9206), SKILL.md (9013 row; re-upload wherever installed), HTML guide, `.env.example`, 9013 remediation text, REGRESSION_CHECKLIST "Round-5 live items", DECISIONS "Round 5", Todo. The Intuit question is **on hold** (its premise may be the wrong folder). `docs/plans/lacerte-pc-resume-prompt.md` rewritten for round 5 (data-root check, switch, reads with staff in Lacerte, restart check, an operator-decided `ZZTEST4` create with `-AllowSdkCreate` then off again).
- Tests: 2563 passed, 11 skipped, 0 failed (two runs after the last change, about 55 s each); build 0 warnings, 0 errors; `install-http.ps1` parses. New: `Session/NetworkDataRootTests.cs`.
- **Not verified (no Lacerte here): everything live above.** Riskiest: the option-file layout and key `1`; ODBC driver and SDK with a UNC `DataDir`; the reparse-point walk on a share or DFS folder; read speed and locking over SMB with staff in Lacerte; the share being reachable when the server starts at logon.
- Open decision for the operator: a bearer token on `/mcp` (today per-device Tailscale grants only).
- Two untracked files at the repo root stay out of every commit (the repo is public): `lacerte-pc-phase-a-report.md`, `fix-brief-for-coding-agent.md`.
- **Next:** confirm the v0.2.15 release asset is published (release workflow); the operator pastes `docs/plans/lacerte-pc-resume-prompt.md` on the Lacerte PC; read the run against REGRESSION_CHECKLIST "Round-5 live items"; decide on the Intuit question after the `ZZTEST4` result.

### Verify Before Continuing (round 5)

- [ ] Build `"$USERPROFILE/.dotnet/dotnet.exe" build LacertMCP.sln -c Debug -p:Platform=x64` → 0 warnings, 0 errors.
- [ ] Tests `"$USERPROFILE/.dotnet/dotnet.exe" test src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → 2563 passed, 11 skipped, 0 failed.
- [ ] `scripts/install-http.ps1` parses (`[System.Management.Automation.Language.Parser]::ParseFile`).

## Last Session Summary (2026-12-09, round 4) — SDK creates off by default; `lacerte_client_check`; launcher, health-year and TableNotFound fixes (released as v0.2.14)

- Round 3 was committed as 8451f57 and released as v0.2.13 (tag `v0.2.13`, pushed). The PC run that followed created `ZZTEST2`: all three ODBC checks passed and Lacerte 2025 still did not show it. The operator's round-4 plan (pasted, approved behaviour change: live creates off) is built, committed on master after 8451f57 and released as v0.2.14 on the operator's go-ahead.
- **Creates.** A real live `lacerte_client_create` / `lacerte_client_create_bulk` is refused with `9025 ClientCreateDisabled` (bulk: before any row) unless `LACERTE_ALLOW_SDK_CREATE=1` (exactly `1`; `LacerteSessionManager.SdkCreateAllowed`, `RequireSdkCreateAllowed` in `LacerteSessionManager.CreateCheck.cs`). Dry runs and simulation unchanged. A real create (when allowed, and always in simulation) returns `confirmedInLacerte: false`, a `warning` starting "Created; not confirmed visible in Lacerte. The operator must check…", and `checks`; `verified` / `verification` are gone; bulk has `createdCount` + an envelope `warning`.
- **`lacerte_client_check`** (read-only, `ClientsTools`; logic in new `LacerteSessionManager.ClientCheck.cs`): DATA1 row and DATA5 rows against up to 20 (max 50) other clients spread over the roster; reports columns filled in ≥ 90% of them but empty here, and "no status rows". Names and counts only. `finding`: gaps / nothing found / not compared (< 3 clients). In simulation a created client shows gaps (FilingStatus etc., no DATA5 rows), like a live skeleton.
- **`/healthz` year.** `HttpServer` probes `DataAccessProbe` for `LacerteSessionManager.SignInTaxYear(now)` (last sign-in's year, else `TaxYearDefault.Resolve`); cached per year, a failure re-checked after 30 s (`DataAccessFor`).
- **Launcher.** `LauncherPatch` moved from the CLI to `src/LacertMCP.Server/Startup/` (git mv). The HTTP server calls `PatchOwnLauncherInBackground` at start: only a launcher that starts this exe; adds the year and working folder; when it can't write, records why in `%APPDATA%\lacerte-mcp\launcher-patch.txt` (removed once fine). Doctor: new "Startup launcher" row (`DoctorCommand.ProbeStartupLauncher`).
- **`TableNotFound (9205)`** replaces `DBNotSupported` for every `LiveTables.Missing` case, same context; the whole-firm walk skips both.
- `lacerte_help` overview was over its 8 KB budget again; two env purposes shortened (`LACERTE_HEARTBEAT_SECONDS`, `LACERTE_DATA_ROOT`).
- Prompts `lacerte_client_intake` and the CSV roster intake: on 9025 the operator creates the client by hand and the agent finds it; after a real create the agent waits for the operator to confirm the client in Lacerte before any write. SKILL.md: create rows, `lacerte_client_check`, 54 tools (re-upload it wherever it is installed). Docs say 54 tools.
- Docs: Intuit question (ZZTEST2 + new questions 2 to 5; **check its ZZTEST2 paragraph against the PC run report before sending**: it was written from the plan's summary, the report was not available here); `lacerte-pc-resume-prompt.md` rewritten (v0.2.14, `ZZTEST3` made by hand, a gate check that cannot create anything: client ID `ZZGATE1` with a 60-character first name, which the name check rejects right after the refusal); brief Stage 4 rewritten, Stages 5–6 and the report on `ZZTEST3`; README (status, env row, tool rows, doctor rows, Troubleshooting "A created client does not appear in Lacerte" with the cleanup paragraph), INSTRUCTION_MANUAL (create section, `lacerte_client_check`, env row, doctor row, codes 9025 / 9205), REGRESSION_CHECKLIST "Round-4 live items", DECISIONS "Round 4", Todo.
- Tests: 2537 passed, 11 skipped, 0 failed (two runs after the last change, about 70 s each); build 0 warnings, 0 errors. New: `Session/ClientCheckAndCreateGateTests.cs`, `Cli/LauncherSelfPatchTests.cs`, live create/check tests in `LiveReadPathTests.cs`.
- **Not verified (no Lacerte here): everything live above.** Riskiest: whether the columns that differ between a skeleton and a real client are visible over ODBC at all (if not, `lacerte_client_check` says "nothing found" for `ZZTEST1`/`ZZTEST2`); that the server may write the launcher on the PC; the 2025 component's name form.
- Not in this round (operator's plan): reading `PTDATAI25.db`; an experimental `ZZTEST4` create.
- Two untracked files at the repo root stay out of every commit (the repo is public): `lacerte-pc-phase-a-report.md`, `fix-brief-for-coding-agent.md`. Both are from the ZZTEST1 run (Dec 8).
- **Next:** confirm the v0.2.14 release asset is published (release workflow); operator pastes `docs/plans/lacerte-pc-resume-prompt.md`; read the run against REGRESSION_CHECKLIST "Round-4 live items"; operator sends the Intuit question.

## Last Session Summary (2026-12-09, later) — round 3: fixes from the first real-data run (committed as 8451f57, released as v0.2.13)

- v0.2.12 was released and ran against real TY2025 data on the Lacerte PC (the brief calls the sign-in findings "Run 5"; that run's report section has not been brought back here). The operator pasted "Fix brief (round 3)" with five items; all five are built. Committed afterwards as 8451f57 and released as v0.2.13 (the earlier "nothing is committed" note is out of date).
- **1. Created clients.** The SDK's create returned Success, the client was in DATA1, and Lacerte 2025 neither listed nor opened it (its return record was almost empty). `LacerteSessionManager.CheckCreatedClient` (new partial `LacerteSessionManager.CreateCheck.cs`) reads the roster, the status row and the driver's table list after a create. `lacerte_client_create` returns `verified`, `verification`, `warning` / `note`; the bulk tool adds `verified` / `warning` per row plus `unverifiedCount`. The simulator's create counts as complete. The MCP never writes Lacerte's data files. Question for Intuit: `docs/plans/intuit-question-create-client.md` (not sent).
- **2. Table names.** `Odbc/LiveTables`: TY21+ tables 2 to 4 come from `<ClientNumber>-Detail-SubClientInfo` / `-ClientStateInfo` / `-SubClientStateInfo`; table 6 from `DATA6-Tax Info` (then `DATA6-Display Info`). `LiveQueryTable` picks the scheme from the driver's table list and remembers it; a missing table is `DBNotSupported` with `tablesTried`, never 0 rows.
- **3. Names.** `Schema/ClientColumns`: Individual first `C1_2`, last `C1_4`, full `C1_22`, sort `C1_37`, email `C1_57`; entity name `C1_1`. The simulator's Individual seed uses the same columns (filing status is now the `FilingStatus` key), so 18 tests moved to the new layout.
- **4. Sign-in.** `StartupRegistration`: one attempt is waited for 60 s (`LACERTE_SIGNIN_TIMEOUT_SECONDS`), then "No live Intuit sign-in: run `lacerte-mcp login`" (health row, control page, activity log). `fresh: true` (Reconnect, post-login) starts a new attempt; at most 3 unanswered calls. `HttpServer.KeepSignedIn` starts `lacerte-mcp login` itself (`LACERTE_AUTO_SIGNIN`, real server only). `login` tells the server to reconnect. New `lacerte-mcp setup`.
- **5. Setup and doctor.** `DataDriverNotLoaded (9204)` for the driver's `8007007e` failure; `Bridge/DataAccessProbe` + a "Lacerte data access" row in `/healthz` and doctor ("Restart Windows after installing the Lacerte SDK"). Doctor shows "running, not ready: <check>" for a 503. `Startup/WorkingDirectory` moves the server out of `System32`. `LauncherPatch` adds the tax year and a working directory to an older launcher (`update` and `setup`); the installer writes `sh.CurrentDirectory`. `lacerte_field_access_map` names missing arguments.
- Tests: 2505 passed, 11 skipped (two runs, about 46 s); build 0 errors.
- **Not verified (no Lacerte here): everything live above.** See DECISIONS 2026-12-09 "Round 3", "Unverified". The riskiest guesses: the driver's table list in-process; a second `Register` while one hangs; the ClientDataAccess component's name form (the probe looks for `.2025` and `.25`; if neither exists there is simply no row); the entity email column.
- The v0.2.12 updater on the PC cannot run the new launcher patch (it is the old CLI). That is fine: the server fixes its own working directory and finds the tax year by itself; `lacerte-mcp setup` (new CLI) patches the launcher.
- Not changed: field writes to tables 2 to 4 still send `DATA{n}{module}{YY}.DBF` to the SDK.
- Two untracked files at the repo root stay out of every commit (the repo is public): `lacerte-pc-phase-a-report.md`, `fix-brief-for-coding-agent.md`.
- **Next:** commit and release v0.2.13 on the operator's go-ahead; operator pastes `docs/plans/lacerte-pc-resume-prompt.md` (test client `ZZTEST2`); read the next run's report against REGRESSION_CHECKLIST "Round-3 live items"; operator sends the Intuit question.

## Last Session Summary (2026-12-09) — one sign-in tax year for server and CLI

- Operator's three asks: the server's default year should match the CLI's (better: both use the newest installed Lacerte year); the installer should write `LACERTE_DEFAULT_TAX_YEAR`; the "Install Lacerte TY18+" message should say which year it tried.
- Was: `register` / `login` defaulted to last calendar year, the server's `Register` to the current one.
- Now: `Session/TaxYearDefault` picks the year for both (named year, else `LACERTE_DEFAULT_TAX_YEAR`, else newest `{YY}Tax` folder holding `OPTION{YY}` or `Setup{YY}`, else last calendar year then this one). For a year nobody chose, `LacerteTaxSetupRequired` moves to the next candidate; a configured year is asked once. `LacerteSessionManager.LastSignIn` records what was tried; the startup / Reconnect result and the CLI print "Tried tax year(s) ...". Status 204 text rewritten (DECISIONS 2026-12-09).
- CLI: `--tax-year` has no fixed default; `CliTaxYear` also reads the always-on server's year and data root from `install.json`. New `lacerte-mcp default-year [--data-root] [--installed]`. Doctor has a "Sign-in tax year" row (warns when the configured year isn't installed).
- Installer: `-DefaultTaxYear <yyyy>` (0 = back to automatic); writes `env("LACERTE_DEFAULT_TAX_YEAR")` into the launcher and `defaultTaxYear` / `defaultTaxYearPinned` into `install.json`. Not written in simulation unless given. A PC updated with `lacerte-mcp update` (launcher untouched) still agrees, because server and CLI detect the same year.
- Tests 2429 passed, 11 skipped (two runs); build 0 errors. `default-year` and the doctor row were run with the built CLI against a sample folder tree.
- **Not verified:** `install-http.ps1` itself was not run (needs Administrator; parse-checked, and its text is pinned by a test). Nothing ran against a real Lacerte: whether the SDK answers `LacerteTaxSetupRequired` for a year that isn't installed is an assumption. REGRESSION_CHECKLIST has the live items.
- Released as v0.2.12 (1b09d11).

## Last Session Summary (2026-12-08) — listener cause found and fixed: listen on the reserved address

- Office PC Run 3 (report + `fix-brief-for-coding-agent.md`, both untracked at the repo root; the repo is public): v0.2.10's `startup-error.txt` showed `HttpListenerException code 5` on `localhost:8767` and `127.0.0.1:8767`. The office agent's plain-HttpListener check as the same user: `http://+:8767/` OK, `localhost:8767` code 5, `localhost:8799` (no reservation) OK. So once the installer reserves `http://+:8767/`, Windows refuses localhost on that port even to the reservation's own user. The server has never listened on an installed PC.
- Fixed: `HttpServer.TryListen` tries `http://+:port/` first, then localhost + 127.0.0.1, then localhost. On the wildcard no tailnet-IP prefix is added. What is served did not widen: every request is checked for the address it ARRIVED on (`LocalEndpointAllowed`: loopback or this PC's tailnet address, else 403), plus the existing Host allowlist, remote-address identification and proxy-header refusal (DECISIONS 2026-12-08).
- Crash loops: `FatalStartup.RunGuardedAsync` in Program.cs records an error that stops the HTTP host in `startup-error.txt` and holds 10 minutes before a clean exit; the installer's launcher backs off to 10 minutes after 5 exits inside a minute.
- Code 5 hint rewritten to the real cause. README has the recovery path for a PC whose updates roll back (zip + `install-http.ps1` as Administrator; settings and AppID kept). Brief tells the operator to turn nightly auto-update off during Phase A.
- Updater bootstrap (re-exec the new CLI) NOT built: the office PC's v0.2.8 updater can't be changed, and with the listener fixed its `/healthz` check should pass. v0.2.10 already keeps a new version when the server wasn't answering beforehand.
- Tests 2384 passed, 11 skipped (two runs); build 0 warnings.
- **Not verified here:** this PC is not elevated and has no reservation, so the wildcard branch runs only on CI (elevated) and on the office PC. Nothing past the listener (doctor, SDK lookup, sdk-inspect, register) has ever run there on a build newer than v0.2.8.
- **Next:** release v0.2.11; operator pastes `docs/plans/lacerte-pc-resume-prompt.md`; read Run 4, starting with the `sdk-inspect` output against the bridge's call names.

## Last Session Summary (2026-12-07, evening) — always-on server crashed on start; now stays up and records why

- v0.2.9 (SDK name fix) was released, but the office PC could not test it: `LacertMCP.Server.exe --http` dies in `HttpListener.Start()` on every launch (also on v0.2.8; about 925 crashes, one per 20 seconds from the launcher loop). Office agent ruled out the URL reservation (right user), a port conflict and VBScript.
- Cause in our code: `HttpServer.StartAsync`'s second `Start()` (localhost only) was not guarded, so any listen failure crashed the hidden process with nothing recorded but the exception type.
- Changed: `HttpServer.TryListen()` never throws. When neither address set works the server stays up, retries every 30s (`MaintenancePassAsync`), and writes the Windows error code, message, addresses tried and the running user to `%APPDATA%\lacerte-mcp\startup-error.txt` (`Web/StartupFailure.cs`; on only when Program.cs sets `HttpServer.RecordStartupFailures`). Doctor's "Always-on server" row turns red and shows that text. Installer points at doctor when the server doesn't answer.
- Updater: `lacerte-mcp update` rolled every update back when the new server didn't answer `/healthz`, so a PC whose server never answered could not be fixed by updating (the office PC is probably still on v0.2.8). It now asks first (`IServiceControl.IsAnsweringAsync`); if the server wasn't answering before either, the new version is kept and it exits 2. The office PC has the old updater, so v0.2.10 must go on with `install-http.ps1` from the zip (the resume prompt says so).
- Tests 2367 passed, 11 skipped (two runs); build 0 warnings. Not committed. Needs a v0.2.10 release for the office PC.
- **Not verified:** the real server exe against a blocked port (the in-session run was not permitted; covered in-process by `ListenFailureTests` with a real HttpListener). REGRESSION_CHECKLIST has the manual item.
- **Still unknown:** WHY Windows refuses the address on the office PC. Candidates: port 8767 inside a Windows excluded port range (Hyper-V / WSL), an HTTP.sys IP listen list, a leftover registration from a second server process (one had no readable command line at 18:04). The resume prompt collects `netsh` output for each. A `http://+:8767/` fallback was NOT added: it would widen what the server listens on, so it waits for the error code.
- **Next:** release v0.2.10; operator pastes `docs/plans/lacerte-pc-resume-prompt.md`. Read `startup-error.txt` from the second report first.

## Last Session Summary (2026-12-07, later) — first live run: SDK name fix, reflection invoker, sdk-inspect

- The office PC ran the brief and stopped at Stage 1 (report: `lacerte-pc-phase-a-report.md`, untracked at the repo root; not committed, the repo is public). Nothing was written to Lacerte; ZZTEST1 was never created.
- Cause: Lacerte SDK 64-bit 1.0.505.0 registers its COM class as `LacerteSDK.Access.LacerteAccess`. The code looked up the documented `LacerteSDK_Access.LacerteAccess`, which is not registered, so every live path failed.
- Fixed: `Bridge/SdkProgIds.cs` (registered name first, documented spelling as fallback) used by the bridge, the health panel and doctor. `Bridge/SdkInvoke.cs` replaces `dynamic` in Registration, Reader, Writer, CanUseNewApisProbe and LacerteAccessClient, so calls work whether the SDK hands back COM objects or managed objects of non-public classes (DECISIONS 2026-12-07).
- New `lacerte-mcp sdk-inspect [--factories] [--out f]`: the SDK's registered names, assemblies, public types, methods, properties and enum values. Type information only.
- Doctor: ProgID remediation now depends on whether the SDK folder exists; new "Always-on server" row for `install-http.ps1` installs (answering on `/healthz`? mode from `install.json`); "Operating mode" says it is the console's mode.
- Tests 2357 passed, 11 skipped (two runs); build 0 errors. Not pushed, not tagged: the office PC needs a v0.2.9 release to pick this up with `lacerte-mcp update`.
- **Not verified (no SDK on this PC):** the SDK's method names, argument types and enum values; whether its objects are COM or managed; that `register` reaches the Intuit sign-in. `SdkInvoke` is tested only against fakes shaped like the SDK.
- **Open, cause unknown:** after install on the office PC nothing listened on 8767 and no LacertMCP process ran (Windows 11 build 26300; the `LacertMCP.vbs` Startup launcher is the suspect). The new doctor row reports it and says how to start it; the installer is unchanged.
- **Next:** release v0.2.9 (operator's go-ahead), then the operator pastes `docs/plans/lacerte-pc-resume-prompt.md` to the office agent. Its second report should include the `sdk-inspect` output; check every bridge call name against it before anything else.

## Last Session Summary (2026-12-07) — kickoff prompt for the Lacerte PC

- New `docs/plans/lacerte-pc-kickoff-prompt.md`: the opening message for the agent on the work PC. It sets how to work with the operator (stop at OPERATOR steps, record failures instead of fixing them, write the report as it goes) and is followed by `lacerte-pc-phase-a-brief.md`.
- Clarification it adds to the brief: `map-diff snapshot --client` takes the client number, so the agent uses whatever `lacerte_client_find` returns for ZZTEST1.
- Neither file is committed or pushed yet. No code changed.
- **Next:** unchanged. The operator runs the brief on the work PC and pastes back `lacerte-pc-phase-a-report.md`.

## Last Session Summary (2026-12-04) — production gap review + brief for the Lacerte PC

- State check: master matches origin and is tagged and released as v0.2.8 (the "not pushed, not tagged" notes below are out of date). Build 0 warnings; tests 2322 passed, 11 skipped. No code changed.
- This dev PC has no Lacerte SDK (`doctor` red on SDK, COM ProgID, AppID). Lacerte is only on the operator's work PC, which has its own agents.
- New `docs/plans/lacerte-pc-phase-a-brief.md`: a self-contained brief for the agent on that PC (install, register, reads, test client, one field write, one map-diff mapping, one detail write and restore, three investigations) with a fixed report format. Not committed yet.
- Ordering fact the brief relies on: a live detail write is refused unless its Series/Code is in the field dictionary, so one `map-diff` mapping has to be recorded before the FP-2 write test.
- **Next:** the operator runs the brief on the work PC and pastes back `lacerte-pc-phase-a-report.md`. Fix what it shows, then the Proposal + approval PIN live items, then the mapping program for the first return type (operator has no preference; 1120-S suggested as the smaller surface).

## Last Session Summary (2026-11-18, later still) — v0.2.6, v0.2.7, 1040 workflow

- Released v0.2.6 (proposals + approval PIN) and v0.2.7 (SKILL.md brought up to date; docs only). SKILL.md is not in the release zip: re-upload it wherever it is installed.
- New prompt `lacerte_individual_return_entry` (6 prompts): 1040 preparation as a proposal. Document inventory the operator confirms, one cited line per box per document, tsj / state, judgement calls as questions, coverage check, then the same submit / commit steps as the entity prompt (now one shared copy: `ProposalLineRules`, `SubmitStep`, `CommitStep` in WorkflowPrompts.cs).
- `lacerte_help` overview is at its 8KB budget; several strings were shortened to fit the new prompt. Adding more needs trimming or a topic split.
- Tests 2322 passed, 11 skipped (two runs). Committed on master; not pushed, not tagged.
- Not verified: the 1040 prompt against real module I mappings (the dictionary is empty), so how Lacerte stores W-2s, 1099s, dependents and TSJ is unconfirmed.

## Last Session Summary (2026-11-18, late night) — approval PIN + target-return check

- Approving a proposal (and resolving an Uncertain line) now needs the approval PIN, set only by typing `lacerte-mcp approval-pin set` in a console on the Lacerte PC (PBKDF2-SHA256, 5 wrong = 15-minute lock). The reviewer also types the client number.
- A proposal captures its target return (client number + name, module, year, data folder) at creation; it's in the content hash and the approval record. The commit re-reads the client and refuses (9024, nothing written) if it's gone or renamed.
- Exercised end to end in the browser against a simulated server: wrong PIN refused (message now shown inside the approve box), right PIN approved, commit written and verified.
- Tests 2312 passed, 11 skipped (two runs); build 0 warnings. Not pushed. Live check: REGRESSION_CHECKLIST "Proposal + approval PIN live items" (entity-module name column C1_1 is unverified on real data).

## Last Session Summary (2026-11-18, night) — proposal-then-approve

- Decision: Claude prepares returns into a proposal; only a person approves (DECISIONS 2026-11-18). Built in two worktree agents + coordinator:
  - Core: `src/LacertMCP.Server/Proposals/` (store, service, commit), 10 `lacerte_proposal_*` tools (53 tools), synthetic 9023 ApprovalRequired / 9024 ProposalConflict, `LACERTE_REQUIRE_APPROVAL=1` blocks real direct writes, `lacerte-mcp proposal list|show|approve|reject|return|resolve`, `lacerte_entity_return_entry` prompt rewritten to prepare into a proposal.
  - Control page: Proposals tab + `/api/proposals*` (HttpServer.Proposals.cs), allowed only from this computer or the owner's device and only from the control page itself (X-Lacerte-Admin + same-origin).
  - Installer `-RequireApproval` (remembered in install.json).
- Approval binds to version + content hash; commit idempotency keys `proposal-{id}-v{version}-{lineId}`; Uncertain detail lines stop the commit until a person resolves them.
- Open decision: an agent with shell access on the Lacerte PC or the owner's device could still approve (endpoint or CLI). Needs a human-only secret or OS user separation.
- Tests 2263 passed, 11 skipped, 0 failed (two runs); build 0 warnings. Not pushed.

## Last Session Summary (2026-11-18, late) — v0.2.5 + AI-preparation roadmap

- Released v0.2.5 (bulk preview token, detail-restore). The v0.2.4 tag points at a commit whose CI build failed (C# 14 bound array.Reverse() to the span overload; fixed in e6ddf37); it has no release and can be deleted.
- Wrote docs/plans/ai-preparation-roadmap.md: what's missing for "AI prepares, preparer reviews and approves" (live verification, field coverage, calculated-results visibility, a proposal/approval queue, document intake with citations, outside-DBF inputs, 1040 workflow, staff coexistence, security/§7216, accuracy measurement), phased plan and the decisions needed.

## Last Session Summary (2026-11-18, evening) — bulk preview token + detail-row restore

- `lacerte_detail_write_bulk`: a real call needs the `previewToken` from a passing dry run of the same entries/context (30 min, reusable; per-connection in HTTP mode); both modes. Prompts updated.
- Every live detail row the MCP adds is journaled (`<backup>.journal.jsonl`); `lacerte-mcp detail-restore list|plan|apply` removes exactly those rows (one copy each, DELETE + re-insert n-1, verified, refuses over-broad matches). The DELETE is a separate strictly validated worker request.
- DECISIONS 2026-11-18 entry; REGRESSION_CHECKLIST "FP-2 restore live items" (ODBC DELETE unverified).
- Tests 2189 passed, 11 skipped, 0 failed. Not pushed yet.

## Last Session Summary (2026-11-18, review) — independent review of the filing-prep code

- Three independent reviewers (detail writes; dictionary + map-diff; prompt/fixtures/docs). All confirmed findings fixed; tests 2095 passed, 11 skipped, 0 failed (two runs); build 0 warnings.
- Most important: a live detail row that may have landed (9022, or a worker failure with rowWritten yes/unknown) now PINS its idempotency key, so a retry can't append a duplicate; live detail writes are server-gated to dictionary-mapped Series/Code (9012 otherwise) and need a Suffix; map-diff record requires --expect and can't record a coincidental change; the range-rule fallback skips fields any year's overlay withdraws; the dictionary merge no longer aborts on a case-only id difference.
- Installer: -LiveDetailWrites (remembered). Release zip ships REGRESSION_CHECKLIST.md. Guide republished.
- Still to verify on the Lacerte PC: REGRESSION_CHECKLIST "FP-2 live items" and "Round-8 live items"; then record mappings and run FP-6.

## Last Session Summary (2026-11-18, later) — filing-prep build (everything that doesn't need the Lacerte PC)

- Built FP-1a, FP-2, FP-3 tooling, FP-4 and FP-5 (three worktree agents + coordinator; details in docs/plans/filing-preparation.md "Status" and Todo "Filing preparation").
- New: `lacerte_field_dictionary` tool (43 tools), `lacerte_entity_return_entry` prompt (5 prompts), `lacerte-mcp map-diff`, hidden `field-access merge-dictionary`, env `LACERTE_LIVE_DETAIL_WRITES` (default off) and `LACERTE_DETAIL_SNAPSHOT_DIR`, sim datapaths SData/FData (12 seeded clients).
- Safety: field dictionaries ship EMPTY (no invented Lacerte codes); range rules apply only to dictionary-listed fields; live detail writes are out-of-process, snapshot first, read back, and OFF until verified; recorded dictionary entries survive updates.
- Tests 2067 passed, 11 skipped, 0 failed; build 0 warnings. Nothing pushed.
- Next, on the Lacerte PC: FP-2 live items -> enable detail writes; record mappings with map-diff for the most-filed return type; FP-6 acceptance.

## Last Session Summary (2026-11-18) — return-preparation capability check

- Asked whether the MCP can prepare 1120 / 1120-S / 1065 / 1041 filings: **no, not today.** It reads every module and creates clients, but live mode writes only 3 DATA1 fields (I/P; none for C/S/F), live detail-row writes are unwired (9202), there is no field dictionary, and there is no 1041 pre-filing check.
- Found that `LacertMCP.FieldAccessDumper.exe --live` is a stub that always fails, while the README, manual, SKILL, installer, control-page health hint, 9012 remediation and operator guide all told people to run it. All corrected to the working path (`lacerte-mcp field-access set`, one field at a time). `lacerte_help(topic:"limits")` and the README "does NOT do" list now state the preparation limit. Guide republished with a by-return-type table.
- Plan: `docs/plans/filing-preparation.md`; Todo "Filing preparation" FP-0..FP-6. FP-0 needs operator decisions.
- Tests 1831 passed, 0 failed. Nothing pushed (local master is ahead of origin).

## Last Session Summary (2026-11-17) — Round-8 deep review (HTTP mode, live path, updater) + operator guide

- Reviewed everything that landed after the R7 review (4c36372..5f615ed, ~6.3k lines never reviewed) in four independent lanes, then fixed every confirmed finding (Todo "Round-8 review"; DECISIONS 2026-11-17). HTTP and updater fixes were made in isolated worktrees and merged; an independent confirmation review of the combined fixes followed.
- Notable bugs fixed: 202 replies carried `Content-Length: -1` (Node/Claude Code HTTP clients reject it); tagged Tailscale nodes counted as "owner"; GET /mcp pinned sessions forever; chunked bodies bypassed size caps; a 9022 stayed stuck behind its idempotency key; JSON booleans falsely failed verification; startup blocked on the Lacerte sign-in call; the field-map keep rule froze curated shards on every install; re-running the installer copy in the install root deleted server\.
- New: `docs/lacerte-mcp-guide.html`, an operator guide (published as a private claude.ai artifact).
- Tests: 1831 passed, 11 skipped, 0 failed (two consecutive runs); build 0 warnings. A confirmation review of the combined fixes found 11 follow-ups, all fixed (commit "R8 confirmation review fixes").
- Not verifiable here: REGRESSION_CHECKLIST "Round-8 live items" and the installer/updater live checks in Todo.

## Last Session Summary (2026-11-16, later) — `lacerte-mcp update` (self-update from GitHub releases)

- Branch `feat/self-update`, cut from `feat/live-reads-verified-writes`. New `Commands/UpdateCommand.cs` + `Update/` (ReleaseVersion, GitHubReleaseSource, ReleaseInstaller, LauncherService). README "Network mode" + CLI sections, INSTRUCTION_MANUAL section 9, `install-http.ps1` closing hints, DECISIONS and Todo updated.
- Verified on this Windows box:
  - 34 new tests pass. They include a really-running locked exe (a ping.exe copy) renamed aside, and a two-clone git fast-forward.
  - Real GitHub runs against a scratch install:
    - v0.2.0 → v0.2.1, SHA-256 verified.
    - The CLI replaced itself from inside the install.
    - An install-http-style launcher (sim mode, port 8799) was stopped, the files swapped, the launcher restarted, and `/healthz` answered.
  - `--schedule daily` / `off` registered and removed a real per-user task without admin.
- **Releases v0.2.0/v0.2.1 were built from `feat/live-reads-verified-writes`, not master.** An install only gets `update` after a release containing this branch is tagged. Until then, bootstrap it once by hand: unzip that release and re-run `install-http.ps1`.

## Last Session Summary (2026-11-16) — merged master (R7) into the HTTP branch; workstation one-line setup

- Merged `origin/master` (PR #4, R7 deep review) into `feat/live-reads-verified-writes`. Conflicts: `LacerteSessionManager.cs` (kept R7's canonical dataPath + `ThrowIfWriteFailed`, re-applied the per-device read-only `SessionScope` check in `SetContext` and `RejectIfReadOnly`), one R6 test, and these docs (both sides kept). Two branch tests updated to R7's PDF-aligned ODBC: `TaxYear=2024`, `[<client>-Detail-ClientStateInfo]`.
- New `Web/WorkstationSetup.cs`: `GET /setup.ps1` (one-liner for a workstation), `GET /bridge.ps1` (stdio-to-HTTP bridge for Claude Desktop / Codex), `GET /access-check` ({device, level}). Any identified tailnet device may fetch them; `/mcp` still enforces access. A setup run is logged (Activity → Access) and the device gets a **Ran setup** badge on the Access tab. Agents tab has an "easy way" panel with Copy buttons (execCommand fallback, since http over the tailnet isn't a secure context).
- Verified on the tower: build 0 warnings; tests **1716 passed, 11 skipped, 10 failed**: the same 10 Linux-only failures master has on its own under Mono (5 Windows-path tests listed below + R718, R720 x3, R702). HTTP sim server under Mono + bridge under pwsh 7: initialize, tools/list (42), tools/call, **reconnect after a server restart**, unreachable-server error. setup.ps1 under pwsh with fake Windows dirs: install, re-run (no duplicates, other servers / single-item arrays / Codex tables preserved), uninstall.
- **Not yet verified on Windows PowerShell 5.1 / a real workstation**: run the one-liner on a workstation, grant access, restart Claude Desktop, and call `lacerte_session_status`.

## Last Session Summary (2026-11-11) — live path wired, HTTP mode + control page

Branch `feat/live-reads-verified-writes` (not merged). Built and tested on the Linux tower: `mcr.microsoft.com/dotnet/sdk:8.0` builds the net48 solution; tests run under Mono in a local image `lacerte-test-mono` (dotnet sdk 8 + mono-complete). **1545 passed, 11 skipped, 5 failed.** The 5 failures are Linux-only Windows-path tests (`SessionToolsTests.ValidateDataPath_*`/`ValidateLogDir_*`, `ObservabilityToolsTests.ResourceUsage_EmitsCanonicalShape`); they fail identically on the untouched baseline and pass on Windows.

## Last Session Summary (2026-11-15) — Phase 21: round-7 deep code review

Goal: a deep review of the whole project, checked against source and `Lacerte_MCP_Structure_Spec.md`, with every confirmed bug or gap fixed and no regressions. The review ran in five independent lanes:

- bridge / ODBC / errors, checked against the spec
- session layer
- core tools
- bulk and aggregate tools, plus logging
- CLI, startup and build

Each finding was re-verified against source before it was fixed. Net: **1506 → 1678 tests passing, 11 skipped, 0 failed (3 consecutive full-suite runs), build 0 warnings / 0 errors.** All work is on branch `review/r7-deep-review`. The full per-finding list is in `Todo.md` Phase 21, and the policy choices are in `DECISIONS.md` (the 10 2026-11-15 entries).

### What was wrong before this session (found by running the real binary)

1. **The server never called `Register()`.** Every data tool returned 203 NotSignedIn — in simulation too — when driven by a real MCP client. Only the tests registered. Fixed: `Startup/StartupRegistration.cs`.
2. **Live reads were never wired.** Every read threw 9201 BridgeUnavailable; `_odbc` was never assigned. Fixed: `Session/LacerteSessionManager.Live.cs`.
3. **Live write failures were returned as values.** The bulk tools counted e.g. DBFNotAccessable as success. Now they throw (sim parity).
4. **Writes were never verified.** Now every field write is read back over a fresh ODBC connection; mismatch → new **9022 WriteNotVerified** (`Session/LacerteSessionManager.Verify.cs`).
5. The writable-field access map ships **empty**, so every live field write is refused (9012) until FieldAccessDumper is run on the Lacerte PC. Fail-closed is correct; the control page now says so.

### Added

- `--http` / `LACERTE_HTTP=1`: Streamable HTTP MCP at `/mcp` + control page at `/` (`Web/`). Loopback + Tailscale IP only, `tailscale whois` identity, per-device None/Read/Write (`%APPDATA%\lacerte-mcp\device-access.json`), per-connection context (`Session/SessionScope.cs`), idle reaping, activity timeline (`activity.jsonl`), `/healthz`.
- `scripts/install-http.ps1` (in the release zip): copies to `%LOCALAPPDATA%\LacertMCP`, urlacl `http://+:8767/`, firewall 8767 from 100.64/10, Startup-folder VBS restart loop running live `--http`. `-Uninstall` reverses.
- Command Center: Lacerte tile → "Open control page" (`/mcp/lacerte/control`), host from `LACERTE_MCP_HOST` in `~/command-center/.env` (not set yet).

## Verify Before Continuing

- [ ] Build: `docker run --rm -v $PWD:/src -v lacerte-nuget:/root/.nuget/packages -w /src mcr.microsoft.com/dotnet/sdk:8.0 dotnet build LacertMCP.sln -c Debug -p:Platform=x64` → 0 warnings, 0 errors. (Windows: `scripts/build.ps1`.)
- [ ] Tests: same with image `lacerte-test-mono` and `dotnet test src/LacertMCP.Tests/LacertMCP.Tests.csproj -c Debug -p:Platform=x64` → only the 5 Linux-only failures above.
- [ ] HTTP smoke under Mono: start `mono .../LacertMCP.Server.exe --http` with `LACERTE_SIMULATION=1`, use `http://127.0.0.1:8767` (Mono's HttpListener rejects `Host: localhost` when both prefixes are bound — Windows http.sys does not).

1. **Live/sim parity on writes.**
   - A live write the SDK rejects now raises a structured error. Previously it came back as `success:true, statusCode:2`.
   - Bridge content rules (length caps, control characters, NaN, non-scalar) now run in both modes, with corrected codes: 9015 for field writes, 24 for create-client text.
   - A live dry-run now fails wherever the commit would.
2. **PII.**
   - The diff and year-over-year tools no longer leak SSN/DOB/email/bank values through `a`/`b`/`fromValue`/`toValue`.
   - `lacerte_field_access_map` no longer masks the access labels of PII field codes.
3. **Idempotency.**
   - The backend mode is part of the fingerprint, and simulation uses its own cache file (`idempotency-cache.sim.json`).
   - The persist loop can no longer drop an entry; the cache is capped at load and at persist.
   - Eviction no longer disposes a semaphore that is in use.
4. **Concurrency.** Detail reads take a locked snapshot. Simulated client creates are serialized. The client list is ordered and never shows a dry-run client. Bulk rows are pinned to the batch's context (9016).
5. **Validation.**
   - `dataPath` is canonicalized; drive-relative and drive-less paths are rejected.
   - A blank `clientNumber` on single-client reads returns 9017; it used to return every client.
   - `clientNumber` is trimmed and `stateAbbrev` upper-cased on writes.
   - Regexes now use `\z` and `[0-9]`.
   - Bulk create rejects a batch containing the same clientId twice.
6. **Tool contracts.**
   - `ArgumentException` maps to 9017, and cancellation propagates.
   - `sinceUtc` uses the exact timestamp.
   - `client_find("John Smith")` works.
   - `set_context` falls back to `LACERTE_DEFAULT_TAX_YEAR`. Its `taxYear` parameter is now optional and comes after `module`.
   - An invalid default tax year is ignored instead of crashing startup.
   - `can_use_new_apis` validates year and module, and `field_access_map` enumerates the real catalog.
7. **Resilience.** `AutoReconnect` now looks inside the bridge's 9201 wrapper, so the retry policy actually runs in live mode. A failed `ClientNumber` read after a successful create is now best-effort.
8. **CLI / build.**
   - The CLI and dumper have the legacy-runtime `App.config` shim; doctor checks both config files.
   - The shard writers target the server's schema tree.
   - The doctor shard probe now warns when every shard is empty.
   - The Windows version is read correctly.
   - `unregister` can remove a corrupt AppID.
   - `--app-name` honors `LACERTE_APP_NAME`.
   - `release.ps1` stamps the tag version into the binaries.
   - The `build.ps1` / `test.ps1` `--` argument forwarding works.
9. **Logging.** Invariant-culture timestamps and file names; the in-memory ring stays bounded when full results are on.
10. **Guard test.** New `ToolsR7Tests.R734`: every `lacerte_*` reference in server source must resolve to a real tool or prompt. It caught two stale references the reviewers missed.

## Verify Before Continuing

- [ ] **Build:** `& "$env:USERPROFILE\.dotnet\dotnet.exe" build C:/Users/VR/Projects/LacertMCP/LacertMCP.sln -c Debug -p:Platform=x64` → **0 warnings, 0 errors**.
- [ ] **Tests:** `& "$env:USERPROFILE\.dotnet\dotnet.exe" test C:/Users/VR/Projects/LacertMCP/src/LacertMCP.Tests/LacertMCP.Tests.csproj --no-build -c Debug -p:Platform=x64` → **1678 passed, 11 skipped, 0 failed**.
- [ ] **CLI smoke:** `src/LacertMCP.Cli/bin/x64/Debug/lacerte-mcp.exe status` → exit 0; `tools --names-only` → **42 names**; `doctor` → exit 1 on this box (no Lacerte installed). Note: since `0776766` there is **no `net48` subfolder** under `bin/x64/<Config>/`.
- [ ] **MCP server smoke:** `src/LacertMCP.Server/bin/x64/Debug/LacertMCP.Server.exe` boots (`[startup] LacertMCP 0.1.0 mode=simulation ...`) and exits 0 on stdin EOF, including with `LACERTE_DEFAULT_TAX_YEAR=abc` (banner shows `defaultTaxYear=<ignored>`).

## Next Task — live verification on the Lacerte PC (nothing above is proven against real Lacerte yet)

1. Install: release zip → `install-http.ps1`. `doctor` should be green for SDK/ODBC/AppID.
2. `lacerte-mcp register` (first time) — record the real AccessGranted/NotSignedIn integers (F1/F7).
3. `dumper\LacertMCP.FieldAccessDumper.exe --live --year <yyyy> --out %LOCALAPPDATA%\LacertMCP\server\Schema\FieldAccessMap\base` for each year in use (without `--out` it writes next to itself and the server never sees it); restart; control page "Writable fields" goes green. Re-running install-http.ps1 keeps a built map.
4. Control page → Data folders → **Test read** on each folder. Confirms connection string, ReturnType, DATA1 columns, client-number format.
5. Read a known client with `lacerte_client_read`, `lacerte_table_read` 2/3/5/7, `lacerte_detail_read`, `lacerte_ef_status`; compare against the Lacerte UI. **Check:** DATA2/DATA4 subclient id column name (code looks for `SubClientID`/`SubClientNumber`), TY21+ per-client table names (`[CLIENT-SubClientInfo]` etc.).
6. On a TEST client only: `lacerte_field_write` a harmless field with Lacerte closed → expect `verified:true`; with the return open in Lacerte → expect a DBFNotAccessable error, not success. Confirm the fresh-connection read-back sees the COM write.
7. Capture `Tests/Parity/fixtures/live-ty24-individual.json`; merge the branch; tag.

## Context Notes

- Lacerte PC candidates on the tailnet: three machines (names and addresses kept out of the repo; `tailscale status` on the tower lists them). Tower key for Windows: `~/.ssh/id_ed25519_lacerte`.
- Per-connection context: every read of `LacerteSessionManager.Context` resolves through `SessionScope.Current`; under stdio it is null and the old global applies. Don't cache `Context` across awaits in new code.
- `ToolActivity` records tool name, device, outcome and for writes only clientNumber/field/table — never values.
- MCP SDK 1.4.0's `StreamableHttpServerTransport` is in ModelContextProtocol.Core (netstandard2.0); the AspNetCore package is net8+ only, hence the HttpListener host.

Everything sim-verifiable is done. Remaining work needs the operator's Windows + Lacerte box:

1. Walk `REGRESSION_CHECKLIST.md` "Manual Live-Mode Verification", including the new "Round-7 live items".
2. R7-L1/L2/L3 are all resolved from the primary source: the Intuit SDK Developer Instructions PDF, which is now pinned by `SdkSourceAlignmentR7Tests`; see `Todo.md` "Source verification". On the live box, walk the updated "Round-7 live items" in `REGRESSION_CHECKLIST.md` as a smoke test of the source-aligned bridge.
3. Run `lacerte-mcp register` and capture the real `AccessGranted` / `NotSignedIn` integers (F1 + F7).
4. Run the FieldAccessDumper `--live --year <yyyy>`, then `lacerte_reload_schema`.
5. Capture the parity fixture `Tests/Parity/fixtures/live-ty24-individual.json`.
6. Tag `v0.1.0` after the first all-green pass.

Deferred (Windows-gated, unchanged): **R6-D1** (live replaceIndex / detail delete), F2/F4.

## Context Notes

### Wire-surface conventions (canonical — unchanged except where noted)

These are unchanged:

- camelCase `taxYear`/`stateAbbrev`/`clientId`; write tools use `field`; the collection key is `rows`.
- Mode strings are lowercase; `cid` is the correlation id.
- `module` is a single-char string plus a friendly `moduleName`.
- Paginated envelopes carry `total`/`limit`/`returnedCount`/`hasMore`/`nextOffset`.
- Bulk envelopes carry `requestedCount`/`processedCount`/`succeededCount`/`failedCount`/`skippedCount`/`stoppedEarly`.

New this round:

- Idempotency fingerprints are SHA-256 over `{op, mode, args}`.
- `ArgumentException` surfaces as 9017 with `{argument, reason[, value]}`.
- ODBC errors may carry `context.hint`.

### Gotchas (carry-forward, updated)

- Use `$env:USERPROFILE\.dotnet\dotnet.exe`; the system-wide `dotnet` is runtime-only.
- Binaries live under `bin/x64/<Config>/` (flattened; there is no `net48` folder). Stale pre-flatten copies may still sit in `bin/x64/Debug/net48/`, so don't run those.
- **MCP SDK 1.4.0**; STJ is pinned at 10.0.16 (round 23). Hosting.Abstractions 10.x runs `BackgroundService.ExecuteAsync` asynchronously.
- **Lock order in `LacerteSessionManager`:** `_simGate` (ReaderWriterLockSlim: exclusive for sim creates + dry-runs, shared for sim reads) → per-client write lock → `lock(list)`. Never take them in the reverse order, and never hold one across an `await` (the gate is thread-affine).
- The session normalizes `clientNumber` (trim) and `stateAbbrev` (trim + upper-case) **before** the idempotency fingerprint and the dispatch. Tests and tools should not rely on raw spellings.
- Live write paths now **throw** on non-Success. Callers still check `status == Success` defensively, but that branch is effectively sim/legacy-only.
- `*At` overloads are reads-only by design; writes stay on the active context, now optionally pinned via `expectedContext`.
- `LACERTE_IDEMPOTENCY_PERSIST` defaults ON (`=0` disables). The TTL is a hardcoded 24h, and the cap of 10k applies on disk too.
- **NEVER mutate `LACERTE_DATA_ROOT`/`LACERTE_DATA_PATH` process env in tests.** Use the `DoctorCommand.RunAllProbes(envOverrides)` seam or join `DataRootEnvCollection`.
- Test collections are serialized (`xunit.runner.json` → `parallelizeTestCollections:false`) because static state is shared (WireLogRing, StatsRegistry, the FieldAccessMapLoader snapshot).
- Concurrency tests must handshake their start order (see P20-005 and the R7 tests that use `ManualResetEventSlim`).

### How to /pickup this session

1. Read this HANDOFF.md, then `Todo.md` Phase 21, then the `DECISIONS.md` 2026-11-15 entries.
2. Run the Verify Before Continuing checks.
3. The only open work is Windows+Lacerte-gated (see Next Task).
