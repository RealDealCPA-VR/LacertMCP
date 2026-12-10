# Resume prompt for the agent on the Lacerte PC (round 6: v0.2.16, writable fields, per-type data folders)

Paste everything below the line to the agent on the PC that has Lacerte installed. The round-5 prompt is in git history.

---

Your round-6 fix brief is built into v0.2.16. I'm the operator and I'm at the keyboard.

**What changed in v0.2.16.** None of it has run against a real Lacerte; this run is the first check.

- **Writable fields.** A field write now needs the field's Lacerte **screen and label** to be recorded. A field without them is refused with `9026 FieldNotIdentified`, dry run included. That covers `C1_G4`, `C1_G12` and `C1_G13`: they stay `ReadWrite` in the access map, but nothing is known about where they show in Lacerte, so they are not writable. A field becomes writable through `lacerte-mcp map-diff record ... --screen "<screen>" --label "<label>"`, both required. The entry keeps the screen, the label and the field's width. Snapshots now record each text column's width.
- **`lacerte_field_access_map`** has these new fields:
  - `writable`: the fields a write accepts.
  - `lacerteFields`: for each field, its screen, label, `maxLength` and type.
  - `readWriteWithoutLabel`: fields with `ReadWrite` access but no recorded screen and label.
- **`lacerte_field_write`** results have `lacerteField`, which holds the screen, label and width.
- **Width and type are checked before anything is sent to Lacerte, dry run included.** A value longer than the field's width, or one that isn't a plain number for an amount field, is refused with `9027 ValueTooLong`.
- **Open clients.** A write to a client that is open in Lacerte is refused with `9028 ClientOpenInLacerte`. The check looks for the lock file next to the data, e.g. `ZZTEST3.IL5`. It covers field and detail writes, dry run included.
- **Data folders per return type.**
  - For each return type and year, the strongest setting decides. A user's option file (`OPT*.w5`) beats `OPMASTER.w5`, and history lists never decide.
  - Values are split at commas.
  - The data root may name several folders, separated by `;`. `data-root --from-lacerte` sets them all and explains the split.
  - Health is green when every type's folder is under a data root, yellow when some are outside, and red when none is.
  - `lacerte_list_datapaths` rows have `lacerteUses`. `lacerte_set_context` refuses a folder Lacerte does not use for that type and year (`9013` with the reason).
- **Doctor** reads the data root from the Startup launcher or install.json, so it no longer warns "LACERTE_DATA_ROOT not set". It also checks that every root opens.
- **`lacerte_client_check`** labels each gap `setup` or `not entered yet` (name and address data). It gives `finding: "not entered yet"` for a blank client made in Lacerte.
- **`lacerte_client_find`** also matches a client number.

**Rules.** The brief: <https://raw.githubusercontent.com/RealDealCPA-VR/LacertMCP/master/docs/plans/lacerte-pc-phase-a-brief.md>. In short, plus what is new:

- **Test client only.**
  - Write only to `ZZTEST3`. Never write to `ZZTEST1` or `ZZTEST2`.
  - Never write to, rename or delete a real client's return.
- **Client data stays on this PC.**
  - No real client's name, SSN, EIN, address, amount or client number goes into the report, or into anything that leaves this PC. Folder paths and counts are fine.
  - Leave the file server's name out of the report: write `<share>` for it.
  - Don't commit, push or open an issue.
- **Approval PIN and installer switches.**
  - Never set, reset, ask for or type the approval PIN.
  - Don't run the installer with `-RequireApproval`.
  - Leave `-LiveDetailWrites` off until the brief's Stage 5 says otherwise.
- **Client creates.**
  - Never set `LACERTE_ALLOW_SDK_CREATE` and never pass `-AllowSdkCreate`.
  - Never call `lacerte_client_create` or `lacerte_client_create_bulk` without `dryRun: true`.
- **Lacerte's files.**
  - Never write, copy, move, rename or delete any of Lacerte's files. That covers its data files; its option files (`OPT*.w5`, `OPMASTER.w5`, `OPINDEX`, `NetDir.w5`, `w25tax.ini`); and its lock files (`*.IL5`, even a stale one). It covers anything on the share or in `C:\Lacerte`. Reading them is fine.
  - If a lock file seems stale, tell me. I open and close the client in Lacerte; you never touch the file.
- **Failures.**
  - Don't change code or work around a failure.
  - Stop at every OPERATOR step and wait for me.

**Steps.**

1. Update, with nightly auto-update still off:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" update
   ```

   Record the whole output and the exit code. If it says there is nothing newer than v0.2.15, stop and tell me: the release isn't out yet.

2. Run `data-root --verbose` and record the whole output and the exit code (replace the server name with `<share>`):

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" data-root --verbose
   ```

   Expected:
   - Under "The folder Lacerte uses for each return type", 2025 Individual is `<share>\…\25TAX\IDATA` ("a user's option file", `OPT001.W5`). Every other type is `C:\LACERTE\25TAX\<M>DATA` ("OPMaster").
   - "not used:" lines for the overridden folders, e.g. `C:\LACERTE\25TAX\IDATA`.
   - No path anywhere with a comma in it.
   - A yellow verdict that the other types are outside the data root. Exit 0.

   OPERATOR checks one non-Individual type in Lacerte (Settings > Options > Setup, Data Path) and says whether it matches.

3. Set both roots:

   ```powershell
   & "$env:LOCALAPPDATA\LacertMCP\cli\lacerte-mcp.exe" data-root --from-lacerte
   ```

   Record the whole output and the exit code. Expected:
   - "Lacerte 2025 keeps its return types in more than one place", with each place and its types.
   - "Setting the data roots to all of them".
   - install.json and Startup launcher lines with `<share>…;C:\LACERTE`, and `LACERTE_ALLOW_UNC=1` kept.
   - The server restarts. Exit 0.

   Then run `data-root` again (no options). Expected: the green "keeps each return type's data under the data roots" line, exit 0.

4. Run `setup` and `doctor` and record both outputs and exit codes. Also record `Invoke-WebRequest -UseBasicParsing http://localhost:8767/healthz` (status and JSON, names removed). Expected:
   - `setup` ends with `Ready`.
   - Doctor shows no red row. The "LACERTE_DATA_ROOT env" row shows the launcher's value "(from the Startup launcher…)", not "not set". Each "LACERTE_DATA_ROOT directory" row says it opens. "Lacerte data path" is green.
   - `/healthz` is 200, with "Lacerte data path" `ok`.

5. Data folders. Record paths and counts only:

   - `lacerte_list_datapaths`. Record `roots`, `count`, and each row's `path` and `lacerteUses`; also `configured` (`path`, `inUse`, `setting`, `underRoot`) and `hint`. Expected: `true` for the share's 2025 IDATA and for `C:\LACERTE\25TAX\CDATA` (and the other C: types); `false` for the share's other 2025 type folders and for `C:\LACERTE\25TAX\IDATA`.
   - `lacerte_set_context` with the share's 2025 IDATA path: accepted. Then with the share's 2025 CDATA folder (if it is in `rows`): expected `9013` with a reason naming `C:\LACERTE\25TAX\CDATA`. Then with `C:\LACERTE\25TAX\CDATA`, module C: accepted. Set the context back to the share's 2025 IDATA path, module I.

6. Clients, module I, tax year 2025:

   - `lacerte_client_find` with `ZZTEST3`. Expected: found by its number.
   - `lacerte_client_check` for `ZZTEST3` (nothing entered yet). Record the response in full (column names and counts only). Expected: `finding: "not entered yet"`, with every gap's `kind` being `not entered yet`. If a `setup` gap remains, record its column names.

7. The write gates. OPERATOR keeps `ZZTEST3` closed in Lacerte unless a step says otherwise.

   1. `lacerte_field_access_map` (module I, table 1, 2025). Record `writable`, `readWriteWithoutLabel` and `hint`. Expected: `writable` empty, and `C1_G4`, `C1_G12`, `C1_G13` in `readWriteWithoutLabel`.
   2. `lacerte_field_write` to `ZZTEST3`, `C1_G13`, value `MCP`, `dryRun: true`. Expected `9026 FieldNotIdentified`.
   3. Record one text field with map-diff, on `ZZTEST3`. Use Brief Stage 5's commands with module I, the share's 2025 IDATA path and client `ZZTEST3`. OPERATOR picks a plain text field on one Lacerte input screen (not a name, SSN or address field; a short code or note field is ideal). OPERATOR tells you the screen name and the field's label as Lacerte shows them, then enters a short value (e.g. `ZQ7`) and closes the client.
      - Snapshot before, enter the value, snapshot after, then `compare`.
      - Then `map-diff record ... --expect ZQ7 --screen "<screen>" --label "<label>"`.
      - Record the full output of each command. `record` should print the screen, the label and "holds N characters", or "width unknown".
      - Then call `lacerte_reload_schema`, and `lacerte_field_access_map` again. Expected: the field is in `writable`, with its screen and label in `lacerteFields`.
   4. A dry-run write to that field with a value one character longer than its width (if a width was recorded). Expected `9027 ValueTooLong` with `maxLength` and `length`.
   5. A real write to that field, value `ZQ8`, with `idempotencyKey`. Expected `verified: true` and `lacerteField` naming the screen and label. OPERATOR opens `ZZTEST3` in Lacerte, goes to that screen and says whether `ZQ8` shows. **Leave it open.**
   6. With `ZZTEST3` open in Lacerte: the same write with value `ZQ9`, first as a dry run, then for real. Expected: both are `9028 ClientOpenInLacerte` naming `ZZTEST3.IL5`. If another workstation can open Lacerte, OPERATOR closes `ZZTEST3` here and opens it there; repeat the dry run and record whether it is refused too.
   7. OPERATOR closes `ZZTEST3` everywhere. Run the real write with value `ZQ9` again. Expected `verified: true`. OPERATOR reopens the client and confirms `ZQ9` on the screen, then closes it.

8. Continue with the brief at Stage 5, the detail write on `ZZTEST3` (live detail writes stay off unless the brief's checks have passed), and then Stage 6, in order.

**Report.** Add a new run section at the top of `lacerte-pc-phase-a-report.md`. Number it after your last one and use the same shape as the earlier runs; keep the earlier runs as they are. For each step give the result, and say plainly where something did not match the "Expected" line. Say in particular:
- whether the per-type folders in step 2 match what Lacerte shows;
- whether `/healthz` was 200 with no red doctor row (step 4);
- the width map-diff recorded for the field (step 7.3);
- whether the open-client refusal worked, on this PC and on another workstation (step 7.6).
