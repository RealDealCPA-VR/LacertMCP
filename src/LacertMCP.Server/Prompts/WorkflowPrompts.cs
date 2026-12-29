using System.Collections.Generic;
using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace LacertMCP.Server.Prompts
{
    /// <summary>
    /// Pre-canned MCP workflow prompts per Todo.md task #79. Each prompt is a
    /// multi-step instruction template the agent invokes via the standard MCP
    /// <c>prompts/get</c> handshake; the prompt body references real
    /// <c>lacerte_*</c> tool names so the agent's tool-use loop is deterministic.
    /// Mirrors QB MCP <c>prompts/workflows.ts</c> (agent 07 §13).
    ///
    /// <para>
    /// Registration: <c>WithPromptsFromAssembly()</c> in <c>Program.cs</c>
    /// picks up this class via the <see cref="McpServerPromptTypeAttribute"/>
    /// and exposes each <see cref="McpServerPromptAttribute"/>-decorated method
    /// as a discoverable prompt.
    /// </para>
    ///
    /// <para>
    /// Each method returns a single-message <see cref="GetPromptResult"/> with
    /// <see cref="Role.User"/> content — the agent treats it as a "follow these
    /// steps" instruction. Keep the text concrete + reference real tool names
    /// so the agent doesn't fabricate.
    /// </para>
    /// </summary>
    [McpServerPromptType]
    public static class WorkflowPrompts
    {
        // -----------------------------------------------------------------
        // /lacerte_client_intake
        // -----------------------------------------------------------------

        [McpServerPrompt(Name = "lacerte_client_intake")]
        [Description(
            "Walk an operator through creating a brand-new Lacerte client: pick datapath + module + year, " +
            "validate identifiers, create the client, then seed Schedule C / W-2 detail rows. " +
            "Steps reference lacerte_session_status, lacerte_set_context, lacerte_list_datapaths, " +
            "lacerte_client_create, lacerte_field_write, and lacerte_detail_write.")]
        public static GetPromptResult ClientIntake(
            [Description("Optional friendly client name to seed the intake script. Default: ask the user.")]
            string? clientName = null)
        {
            var name = string.IsNullOrEmpty(clientName) ? "the new client" : clientName!;
            var text =
$@"You are about to onboard {name} into Lacerte. Run the steps below in order; STOP and report any tool failure verbatim — do not improvise around an error.

Step 1 — Verify the session is alive
  • Call `lacerte_session_status`.
  • If `isRegistered` is false, STOP and tell the operator to run `lacerte-mcp register` from the shell.

Step 2 — Confirm or set the active context
  • If `context` is null, call `lacerte_list_datapaths` to discover available installs.
  • Pick the right `(dataPath, taxYear, module)` for the new client. Modules: I (individual), C (corporate), P (partnership), S (s-corp), F (fiduciary), R (exempt), T (estate), N (gift), B (benefit).
  • Call `lacerte_set_context` with the picked triple. Leave `readOnly` false (we will write).

Step 3 — Create the client record
  • Validate the operator's chosen `clientId`: <= 8 alphanumeric characters, no special chars.
  • Pick a `taxType` that matches the module (e.g. ""1040"" for I, ""1120"" for C, ""1065"" for P).
  • Call `lacerte_client_create` with `{{ clientId, taxType, firstName, lastName, emailId }}`.
  • If status is `DuplicateClient`, ask the operator for a different clientId and retry.
  • If it returns `ClientCreateDisabled` (9025), the server does not create clients through the SDK: ask the operator to create the client in Lacerte by hand, then find it with `lacerte_client_find` and use its `clientNumber`.
  • A created client is never confirmed (`confirmedInLacerte: false`): show the operator the `warning` and wait until they confirm Lacerte lists and opens the client before any write.
  • Note the returned `clientNumber` — every subsequent write needs it.

Step 4 — Seed core address / phone fields (if collected during intake)
  • For each field, call `lacerte_field_write` with `{{ table: 1, clientNumber, field, value }}`.
  • Pass `idempotencyKey` (e.g. ""intake-<clientId>-<field>"") so a retry of the SAME field replays the cached result — each different field MUST get a DISTINCT key.
  • Do NOT reuse one key across multiple field writes. Same key + different payload throws `IdempotencyConflict` (statusCode 9102) and the field is not written.

  Canonical Tax-Organizer column → Lacerte DATA1 field mapping (module I).
  Only the three name/email fields are confirmed off-spec today; every other
  code below is marked TBD pending the live FieldAccessDumper introspection
  pass (Todo.md item F5). Do NOT invent codes — if the operator hands you a
  column not in this table, call `lacerte_field_access_map` with the active
  module, table, and taxYear (the `taxYear` parameter is REQUIRED — it returns
  the per-field access enum) and STOP if the field is missing from the map.

    | CSV column           | Lacerte field | Confirmed?           |
    | -------------------- | ------------- | -------------------- |
    | firstName            | C1_1          | yes (spec §4)        |
    | lastName             | C1_2          | yes (spec §4)        |
    | emailId / email      | C1_3          | yes (spec §4)        |
    | addressLine1         | TBD-F5        | no — gated on F5     |
    | addressLine2         | TBD-F5        | no — gated on F5     |
    | city                 | TBD-F5        | no — gated on F5     |
    | state                | TBD-F5        | no — gated on F5     |
    | zip                  | TBD-F5        | no — gated on F5     |
    | homePhone            | TBD-F5        | no — gated on F5     |
    | workPhone            | TBD-F5        | no — gated on F5     |
    | dateOfBirth (DOB)    | TBD-F5        | no — gated on F5     |
    | ssn / taxpayerID     | TBD-F5        | no — gated on F5     |

  IMPORTANT — degenerate-shard handling: the 8 TBD-F5 rows above CANNOT be
  written on the v1 codebase (the individual.json shard ships empty until
  Phase-F5 dumper output lands). If the operator pasted address/phone/DOB/SSN
  values for the intake row:
    • Do NOT call `lacerte_field_access_map` per TBD column — it will return
      only the universal C1_0 entry regardless of which TBD field you ask
      about. One upfront call per session is enough to confirm.
    • Emit one summary line to the operator BEFORE the writes: ""Note:
      address/phone/DOB/SSN cannot be seeded into Lacerte today (v1 shard
      pending Phase-F5). I will record only firstName/lastName/emailId.
      Echo the pasted address values so the operator can paste them into
      the Lacerte UI manually after `lacerte_client_create` returns.""
    • Skip the per-TBD-field `lacerte_field_write` calls entirely.
    • Continue with the 3 confirmed writes (C1_1/C1_2/C1_3).
  For an UNKNOWN column the operator hands you that is NEITHER in the
  confirmed-3 list NOR in the TBD-8 list, call `lacerte_field_access_map`
  once for that column; if `ReadOnly` / `Hidden` / `NotExposed` / `NotSupported`
  / `Unknown` / absent from the response, STOP and report the column.

Step 5 — Seed starter detail rows (W-2 / 1099 / Schedule C totals collected at intake)
  • Simulation mode only for now: live `lacerte_detail_write` returns 9202 SimulationOnly (the SDK writes detail files only via its ODBC driver, not wired yet). In live mode skip this step and ask the operator to enter the rows in Lacerte.
  • `lacerte_detail_write` takes 5 REQUIRED flat params (clientNumber, series, code, amount, description) plus 7 optional row-key segments that default to empty string (prefix, suffix, stateAbbrev, cityAbbr, source, tsj, importSrc) and 3 optional control params (replaceIndex, dryRun, idempotencyKey). There is NO nested `row:` wrapper — every field is a top-level kwarg.
  • A W-2 row looks like:
      `lacerte_detail_write({{ clientNumber, series: ""11"", code: ""1"", amount: 50000.00, description: ""Employer A"", tsj: ""T"" }})`
    `source` is the SDK detail Source flag (blank, ""Nonsource"" or ""Source"") — NOT a form tag; `importSrc` is read-only (leave blank); `cityAbbr` is at most 3 chars; `prefix`/`suffix` are blank or whole numbers; `amount` is within ±999,999,999 with at most 12 decimals.
    Series cheat-sheet: 11=W-2, 12=Interest, 13=Dividends, 14=Dependents, 20=Income, 30=State, 40=Partners. `tsj` is Taxpayer/Spouse/Joint (aliases T/S/J) or """" (blank = Joint per the SDK); it is stored as the SDK word. `stateAbbrev` is """" or a 2-letter postal code (validated ^[A-Z]{{2}}$).
  • For idempotent retries pass `idempotencyKey: ""intake-<clientId>-detail-<seriesCode>""`. For a dry-run preview pass `dryRun: true`; a dry run is not stored under the key, so the real write may use the same key.
  • Several rows at once: use `lacerte_detail_write_bulk` (same per-row fields inside `entries`). It ENFORCES a preview: call it with `dryRun: true` first — only if every row passes does it return a `previewToken`; show the operator the previewed rows and get approval; then call it again with the SAME `entries` (same order and values), same context and `continueOnError`, `dryRun: false`, `idempotencyKey: ""intake-<clientId>-detail""` and `previewToken` set to the dry run's token. Without a valid token (missing, expired after 30 minutes, or the batch changed) the commit is refused with 9017 and nothing is written — dry-run again.
  • The SDK does NOT validate detail-row shape; this tool's client-side validation is the only safeguard. Read the error message verbatim — series/code/stateAbbrev/tsj each surface a per-field `reason` in the error context if rejected.

Step 6 — Verify the new client appears in the roster
  • Call `lacerte_client_list` (no filter) and confirm the new `clientNumber` is present.
  • Optionally `lacerte_client_read` it back and surface ONLY the fields you actually wrote in Step 4: firstName/lastName/emailId are always populated (C1_1/C1_2/C1_3); address/phone/DOB/SSN appear only if Phase-F5 has landed AND the operator gave you those values AND the per-field access-map check passed. For a v1 install the read-back will show only C1_0/C1_1/C1_2/C1_3 + ClientID — the address section being empty is EXPECTED, not a bug; do not fabricate values to fill it. Report the read-back as `{{firstName, lastName, emailId, address: ""(gated on Todo.md F5 — not yet writable)""}}` so the operator sees the gate explicitly.

If any step fails, surface the structured `statusCode` + `userMessage` + `remediation` from the tool response — those are the operator's recovery hints.";

            return new GetPromptResult
            {
                Description = "Onboard a new Lacerte client end-to-end (context → create → field seed → detail seed → verify).",
                Messages = new List<PromptMessage>
                {
                    new PromptMessage
                    {
                        Role = Role.User,
                        Content = new TextContentBlock { Text = text },
                    },
                },
            };
        }

        // -----------------------------------------------------------------
        // /lacerte_review_ef_status
        // -----------------------------------------------------------------

        [McpServerPrompt(Name = "lacerte_review_ef_status")]
        [Description(
            "Triage e-file status across the active module's client roster: pull EFiling + EFStatus rows, " +
            "group by status, surface rejected returns first, list the next operator action per bucket. " +
            "Steps reference lacerte_session_status, lacerte_set_context, and lacerte_ef_status.")]
        public static GetPromptResult ReviewEfStatus(
            [Description("Optional tax year filter — only review this year's e-files. Default: use the active context's year.")]
            int? taxYear = null)
        {
            var yearNote = taxYear.HasValue
                ? $"Target tax year {taxYear.Value}: EF rows carry NO year field, so you cannot filter rows after the fact — set the context to that year FIRST (call `lacerte_set_context` with taxYear {taxYear.Value}) before pulling any EF data."
                : "Use whatever year the active context already has.";

            var text =
$@"You are doing an e-file status sweep. {yearNote} Run the steps below.

Step 1 — Confirm the session + context
  • Call `lacerte_session_status`. If `isRegistered` is false, STOP.
  • If `context` is null, ask the operator for `(dataPath, taxYear, module)` then call `lacerte_set_context`.

Step 2 — Pull the join
  • Call `lacerte_ef_status` (no arguments — it uses the active context).
  • EF status is available TY19+. If the active year is older, surface that to the operator and STOP.
  • FOLLOW PAGINATION: if the response says `hasMore: true`, call `lacerte_ef_status` again with `offset: <nextOffset>` and repeat until `hasMore` is false. Collect ALL pages before moving on — bucket counts computed from a single page are wrong for any roster larger than one page.

Step 3 — Group the rows by `Status`
  • Only group once pagination is complete (every page collected in Step 2).
  • Buckets are typically: ""Transmitted"", ""Accepted"", ""Rejected"", ""Pending"" (plus any other Status strings the SDK returns).
  • Count the rows in each bucket. Report the counts first so the operator gets the shape at a glance.

Step 4 — Triage in this order
  • ""Rejected"" first — call `lacerte_detail_read` passing each row's `ClientId` AS the `clientNumber` parameter (the SQL join is `ef.ClientId = ci.C1_0`, so they are the same SDK-minted identifier; see P16 ClientNumber-vs-ClientID hint) and surface the rejection reason fields if present. The operator needs to fix + retransmit these.
  • ""Pending"" / ""Transmitted"" next — note `StatusDate`; flag anything older than 72 hours as ""stale, escalate"".
  • ""Accepted"" last — confirm count matches the operator's expectation; no action needed.

Step 5 — Report
  • Render a short table: `clientNumber | EFId | Status | StatusDate | NextAction` (the join column `ef.ClientId` IS the SDK ClientNumber — surface it under the canonical wire name `clientNumber` to match every other tool's terminology).
  • For each Rejected row, the NextAction should name the specific field to correct (from the detail-row dump if available).

Surface every tool error verbatim — do not summarize away a 9xxx status code.";

            return new GetPromptResult
            {
                Description = "Triage e-file status across the active module's client roster, surface rejected returns first.",
                Messages = new List<PromptMessage>
                {
                    new PromptMessage
                    {
                        Role = Role.User,
                        Content = new TextContentBlock { Text = text },
                    },
                },
            };
        }

        // -----------------------------------------------------------------
        // /lacerte_bulk_field_update
        // -----------------------------------------------------------------

        // P16-052 — prompt name aligned with the actual tool name
        // (lacerte_field_write_bulk). The noun-first family (lacerte_field_write
        // + lacerte_field_write_bulk) is the canonical pattern; verb-first
        // names are legacy.
        [McpServerPrompt(Name = "lacerte_field_write_bulk")]
        [Description(
            "Apply the same field write across a list of clients in a single MCP round-trip with dry-run preview, " +
            "per-row idempotency keys, and a stop-on-first-error rule. Steps reference lacerte_session_status, " +
            "lacerte_set_context, lacerte_field_access_map, lacerte_field_write_bulk, and lacerte_client_read.")]
        public static GetPromptResult BulkFieldUpdate(
            [Description("DATA table number to update (1 = client, 2 = subclient, 3 = state, 4 = state-subclient, 5 = status). Default 1.")]
            int table = 1,
            [Description("Field key (e.g. C1_1 for first name on DATA1). Required.")]
            string? field = null,
            [Description("Number of clients to preview as dry-run BEFORE the real write. Default 3.")]
            int previewCount = 3)
        {
            var fieldLabel = string.IsNullOrEmpty(field) ? "<ask the operator for the field>" : field!;

            var text =
$@"You are about to bulk-update field `{fieldLabel}` on DATA{table} across multiple clients. Bulk writes are HIGH RISK — the steps below ENFORCE a dry-run preview AND per-row idempotency keys to keep retries safe. Use `lacerte_field_write_bulk` (single MCP call that fans out to N rows) — do NOT loop `lacerte_field_write` per client; the bulk tool runs the same chokepoint with one round-trip and aggregates `{{totalCount, successCount, errorCount, perItem[]}}`.

Step 1 — Confirm session + context
  • `lacerte_session_status` — must be `isRegistered: true`.
  • Confirm `context` matches the module + year the operator intended. If wrong, `lacerte_set_context`.

Step 2 — Sanity-check the field is writable
  • Call `lacerte_field_access_map` with the active module, table, AND taxYear (the `taxYear` parameter is REQUIRED — pass the active context's year). The response's `fields` dict only contains entries for fields whose access is NOT `Unknown` (the loader filters Unknown to reduce noise).
  • Confirm `{fieldLabel}` appears in `fields` AND its access is exactly `ReadWrite`. STOP if any of: field is ABSENT from `fields` / access is `Unknown` / `ReadOnly` / `Hidden` / `NotExposed` / `NotSupported`. (NOTE: until Todo.md F5 lands full shard introspection, only `C{table}_0` is cataloged ReadWrite for every module — every other field on a v1 module returns Unknown and will be absent from the response. If you don't see `{fieldLabel}` listed, that IS the STOP signal — do NOT proceed and bulk-write entries that the chokepoint will reject with `UnknownFieldAccess` 9012.)

Step 3 — Build the target client list
  • Either: the operator gave you an explicit `[clientNumber...]` list — use it.
  • Or: call `lacerte_client_list` with the relevant filter and extract each row's `clientNumber` field.
  • Tell the operator the count. If > 50, ask for explicit confirmation before proceeding.

Step 4 — Dry-run preview (first {previewCount})
  • Build an `entries` array with the first {previewCount} clients: `[{{ clientNumber, field: ""{fieldLabel}"", value }}, ...]`. For DATA2/4 add `subClientId`; for DATA3/4 add `stateAbbrev`.
  • Call `lacerte_field_write_bulk` ONCE: `{{ table: {table}, entries, dryRun: true, continueOnError: false, idempotencyKey: ""bulk-<batchId>-preview"" }}`. The tool synthesizes per-row keys as `""<prefix>-<index>-<clientNumber>-<field>""` automatically (positional — keys never alias, even for repeated client+field pairs in one batch).
  • Inspect `perItem[]`. If ANY row's `success` is false (or `statusCode` is non-Success), STOP and report the failed clientNumber + the structured error. Do not proceed to the real write.

Step 5 — Real write (only if preview was 100% clean)
  • Build the full `entries` array for every target client (same per-row shape as Step 4). Previewed rows are NOT skipped — every row in this commit array is written for real.
  • Call `lacerte_field_write_bulk` ONCE: `{{ table: {table}, entries, dryRun: false, continueOnError: false, idempotencyKey: ""bulk-<batchId>"" }}`. This is the commit prefix (`bulk-<batchId>`, not `bulk-<batchId>-preview`); a dry run is not stored under its key, so reusing the preview prefix would also work.
  • If `errorCount > 0` in the response envelope, STOP. The first failing row's `index` + `statusCode` + `userMessage` tell the operator exactly where the batch stopped. Remaining rows after the failure are marked `skipped: true` (stop-on-first-error posture).

Step 6 — Verify a sample
  • Pick 3 random clients from the batch's successful `perItem[]` rows. Call `lacerte_client_read` for each and confirm `{fieldLabel}` now holds the new value.
  • Report `totalCount` / `successCount` / `errorCount` from the bulk response plus the sample-verified count.

Idempotency note: per-row keys are `""<prefix>-<index>-<clientNumber>-<field>""` (the index is the row's position in the batch, so identical client+field pairs in one batch get distinct keys). If a retry of a real write replays the same prefix with the same per-row payload, the session manager returns the cached result without re-writing. If the per-row payload differs, that row throws `IdempotencyConflict (9102)` before anything is written and the batch stops (or continues, depending on `continueOnError`). Dry runs are not stored under the key, so the preview pass never blocks the commit. To RETRY a failed commit, reuse the SAME `bulk-<batchId>` prefix (succeeded rows replay from cache; failed/skipped rows re-execute). Pick a fresh `batchId` for a genuinely new run.";

            return new GetPromptResult
            {
                Description = "Apply a field write across many clients via lacerte_field_write_bulk (single MCP call) with dry-run preview, per-row idempotency keys, stop-on-first-error.",
                Messages = new List<PromptMessage>
                {
                    new PromptMessage
                    {
                        Role = Role.User,
                        Content = new TextContentBlock { Text = text },
                    },
                },
            };
        }

        // -----------------------------------------------------------------
        // /lacerte_csv_intake
        // -----------------------------------------------------------------

        [McpServerPrompt(Name = "lacerte_csv_intake")]
        [Description(
            "Bulk-onboard clients from a CSV / Tax-Organizer export. Operator declares a column→field mapping ONCE up " +
            "front; the prompt walks per-row create + seed + per-row outcome report. Mirrors REQUIREMENTS §1.3 " +
            "(\"Bootstrapping new clients from a CSV or Tax Organizer responses\"). " +
            "Steps reference lacerte_session_status, lacerte_set_context, lacerte_field_access_map, " +
            "lacerte_client_create, and lacerte_field_write.")]
        public static GetPromptResult CsvIntake(
            [Description("Optional human label for the source spreadsheet (e.g. \"2024-organizer-batch-A.csv\"). Used only in operator-facing report rows. Default: \"intake.csv\".")]
            string? sourceLabel = null,
            [Description("Optional row-count hint so the LLM can warn the operator when the batch crosses the >50 confirmation gate. Default: 0 (ask the operator).")]
            int rowCount = 0)
        {
            var label = string.IsNullOrEmpty(sourceLabel) ? "intake.csv" : sourceLabel!;
            var countNote = rowCount > 0
                ? $"You will process {rowCount} row(s) from `{label}`."
                : $"Ask the operator how many rows are in `{label}` before you begin.";

            var text =
$@"You are bulk-onboarding clients from `{label}`. {countNote} Bulk creates are HIGH RISK — the steps below ENFORCE a one-shot column→field mapping declaration AND per-row idempotency keys so a retry never double-creates.

Step 1 — Confirm session + context
  • `lacerte_session_status` — must be `isRegistered: true`.
  • If `context` is null, ask the operator for `(dataPath, taxYear, module)` and call `lacerte_set_context` with `readOnly: false`.

Step 2 — Declare the column → field mapping ONCE
  • Ask the operator (or read the CSV header row) for the column names present in `{label}`.
  • Build a mapping dictionary `{{ csvColumn: lacerteField }}` per the canonical table in the `lacerte_client_intake` prompt's Step 4 (firstName=C1_1, lastName=C1_2, emailId=C1_3 are confirmed; address/phone/DOB/SSN are TBD pending Todo.md F5).
  • For each TBD field the operator wants to seed, call `lacerte_field_access_map` (with the active module, table, and taxYear — the `taxYear` parameter is REQUIRED) to confirm the field exists and is `ReadWrite` on the active module. STOP if any of: field is ABSENT from `fields` / `Unknown` / `ReadOnly` / `Hidden` / `NotExposed` / `NotSupported`, and tell the operator that field cannot be bulk-seeded yet.

Step 3 — Validate the row payloads BEFORE any write
  • For each CSV row, build `{{ clientId, taxType, firstName, lastName, emailId }}` plus a `seedFields` dict from the column mapping.
  • Reject any row missing the 5 required fields up front; report which row + which field is missing in your operator summary BEFORE any side-effect.
  • If row count > 50, ask the operator for explicit confirmation before proceeding.

Step 4 — Per-row create (stop-on-first-error by default)
  • For each row, generate `idempotencyKey = \""csv-intake-<batchId>-<clientId>\""` so a retry of the same row replays the cached result instead of double-creating.
  • Call `lacerte_client_create` with the row's 5 required fields. If `lacerte_client_create` supports a `seedFields` param (P15-038 part 1), pass the seed dict in the SAME call so create + seed share one idempotency unit. Otherwise:
      - call `lacerte_client_create` first;
      - capture the returned `clientNumber`;
      - then loop the seedFields dict, calling `lacerte_field_write` for each `{{ table: 1, clientNumber, field, value, idempotencyKey: \""csv-intake-<batchId>-<clientId>-<field>\"" }}`.
  • On `DuplicateClient` (statusName from the error envelope, statusCode 12) STOP unless the operator explicitly said \""skip duplicates\""; on any other non-Success statusCode, STOP and surface the structured `userMessage` + `remediation`.
  • On `ClientCreateDisabled` (9025) STOP before any row: the server does not create clients through the SDK. The operator creates them in Lacerte by hand; then resolve each with `lacerte_client_find`.
  • Created clients are never confirmed (`confirmedInLacerte: false`): do not seed fields until the operator confirms Lacerte lists and opens them.

Step 5 — Verify a 3-row sample
  • Pick 3 random successful `clientNumber`s from the batch.
  • Call `lacerte_client_read` on each and confirm at least one seed field matches the CSV value the operator gave you.

Step 6 — Report
  • Render a short table: `csvRow | clientId | clientNumber | status | seedFieldsWritten | error?`
  • Totals at the bottom: requested / created / duplicateSkipped / failed / verifiedSample.

Surface every tool error verbatim — do not summarize away a 9xxx status code. If you stopped mid-batch, name the exact row index so the operator can fix + resume.";

            return new GetPromptResult
            {
                Description = "Bulk-onboard clients from a CSV / Tax-Organizer export with a one-shot column→field mapping, per-row idempotency, stop-on-first-error.",
                Messages = new List<PromptMessage>
                {
                    new PromptMessage
                    {
                        Role = Role.User,
                        Content = new TextContentBlock { Text = text },
                    },
                },
            };
        }

        // -----------------------------------------------------------------
        // /lacerte_entity_return_entry
        // -----------------------------------------------------------------

        /// <summary>Return type → (module char, display name, main form) for the entity prompt.</summary>
        internal static (char Module, string Name, string Form)? EntityReturnFor(string? returnType)
        {
            switch ((returnType ?? string.Empty).Trim().ToUpperInvariant().Replace("-", string.Empty))
            {
                case "1120": case "C": case "CORPORATE": return ('C', "corporate", "1120");
                case "1120S": case "S": case "SCORP": case "SCORPORATE": return ('S', "S-corporation", "1120-S");
                case "1065": case "P": case "PARTNERSHIP": return ('P', "partnership", "1065");
                case "1041": case "F": case "FIDUCIARY": case "TRUST": return ('F', "trust / fiduciary", "1041");
                default: return null;
            }
        }

        [McpServerPrompt(Name = "lacerte_entity_return_entry")]
        [Description(
            "Enter a corporate (1120), S-corporation (1120-S), partnership (1065) or trust (1041) return's data into Lacerte " +
            "from source documents as a PROPOSAL: ONLY verified field-dictionary mappings, every line cited and dry-run validated, " +
            "manual items and questions for the preparer; the operator approves it (control page / CLI), then it is committed with " +
            "read-back verification, followed by a pre-filing check. Stops instead of guessing when a mapping is missing.")]
        public static GetPromptResult EntityReturnEntry(
            [Description("Return type: 1120, 1120S, 1065 or 1041 (module letters C, S, P, F also accepted).")]
            string returnType = "1120",
            [Description("Optional label for the source material (e.g. \"2024 trial balance.xlsx\"). Default: ask the operator.")]
            string? sourceLabel = null)
        {
            var target = EntityReturnFor(returnType);
            string text;
            if (target == null)
            {
                text = $"The requested return type '{returnType}' is not one this workflow covers. Ask the operator which of these they mean: 1120 (corporate), 1120S (S-corporation), 1065 (partnership) or 1041 (trust / fiduciary), then restart this prompt with that value. Individual (1040) returns have their own workflow: `lacerte_individual_return_entry` (fetch it with `lacerte_prompts`).";
            }
            else
            {
                var (module, name, form) = target.Value;
                var source = string.IsNullOrWhiteSpace(sourceLabel) ? "the operator's source documents (ask for them)" : $"\"{sourceLabel}\"";
                text =
$@"You are entering a {name} return (Form {form}, Lacerte module '{module}') into Lacerte from {source}. Lacerte computes the forms; your job is data entry only, done safely. Follow every step; never skip a gate.

Step 1 — Session and context
  • Call `lacerte_session_status`. If it isn't registered/signed in, STOP and tell the operator to sign in (control page ""Sign in to Lacerte"" or `lacerte-mcp login`).
  • Set the context with `lacerte_set_context` to the {form} data folder for the tax year (module '{module}'). Use `lacerte_list_datapaths` if unsure. Confirm the year with the operator.

Step 2 — The client
  • Find the client with `lacerte_client_find`. If it doesn't exist, ask before creating it with `lacerte_client_create` (dry run first), then resolve its client number with `lacerte_client_find`.
  • Read what is already there: `lacerte_client_summary`, `lacerte_subclient_read` (partners / shareholders / beneficiaries), `lacerte_detail_read`. Never overwrite existing data without the operator's explicit OK for that item.

Step 3 — Load the verified mappings (HARD GATE)
  • Call `lacerte_field_dictionary` with module '{module}' and the tax year, without a search: it returns the number of entries and the forms they cover (`byForm`), not the entries. Then search it for each document or screen you enter (`search`: ""W-2"", ""1099-INT"", ""Schedule E rents""; every word must match). When a search matches too much it returns counts and a `note`: add a word. Page a search's matches with `offset` = `nextOffset` while `hasMore` is true.
  • If it returns no entries (its `note` says no verified mappings yet), STOP data entry. Tell the operator that {form} fields haven't been mapped on their Lacerte PC yet (they are recorded with `lacerte-mcp map-diff`), and offer to read and summarize the return instead.
  • You may ONLY write to a field or detail Series/Code that a dictionary entry names. Never guess a field (C1_n…) or a detail code from memory, from the simulation seeds, or from another module.

Step 4 — Owners
  • {OwnersNote(module)}
  • Only change partner / shareholder / beneficiary rows through dictionary-mapped field lines in the proposal (table 2, with the subClientId).

Step 5 — Build a proposal (nothing is written to the return yet)
  • Create it with `lacerte_proposal_create` (client number; it uses the active context; title e.g. ""{form} <year> from <source>"").
  • Go through {source} line by line and match each amount or answer to a dictionary entry (by concept, form and line).
{ProposalLineRules}

{SubmitStep(6)}

{CommitStep(7)}

Step 8 — Review
  • Run `lacerte_pre_filing_check` for the client and report blockers and warnings.
  • Report: what was written (verified), what needs a manual check, the manual items that must be entered by hand, and that the operator should close and reopen the client in Lacerte to see the changes and let Lacerte recalculate. Filing and e-filing stay in Lacerte.

Surface every tool error verbatim with its statusCode; do not summarize away a 9xxx code.";
            }

            return new GetPromptResult
            {
                Description = "Prepare an 1120 / 1120-S / 1065 / 1041 return from source documents as a proposal (verified mappings only, dry-run validated, cited); the operator approves it; then commit with read-back.",
                Messages = new List<PromptMessage>
                {
                    new PromptMessage
                    {
                        Role = Role.User,
                        Content = new TextContentBlock { Text = text },
                    },
                },
            };
        }

        // -----------------------------------------------------------------
        // Shared proposal steps (entity + individual return entry). One copy,
        // so the approval and commit rules can't drift between workflows.
        // -----------------------------------------------------------------

        private const string ProposalLineRules = @"  • Add every mapped value with `lacerte_proposal_add_lines`. Field targets: {kind: ""field"", table, field, value, subClientId?, stateAbbrev?}. Detail targets: {kind: ""detail"", detail: {series, code, amount, description, suffix, prefix?, ...}}, always with the entry's `suffix` (and `prefix` if it has one). Every line carries `dictionaryId`, `source` {document, page, location (box / line), excerpt}, `reasoning` wherever you used judgement, and `confidence` (high / medium / low). Several W-2s, 1099s or K-1 lines can share one dictionary id: add one line per SOURCE line.
  • Each line is dry-run validated on the spot. A line with `ok: false` can't be approved: fix it with `lacerte_proposal_update_line` or drop it with `lacerte_proposal_remove_line`. If a target is refused (9012 / 9001 / 9202) it isn't writable — move it to the manual list; never work around a refusal.
  • Never overwrite existing data silently: when a target already has a value, say so in the line's `reasoning` and ask about it as a question.
  • Every UNMAPPED source line goes to `lacerte_proposal_add_manual_items` (description, amount, source, reason): the preparer enters those by hand.
  • Anything the preparer must decide goes to `lacerte_proposal_add_questions`.";

        private static string SubmitStep(int step) => "Step " + step + @" — Submit for review (HARD GATE: a person approves)
  • Call `lacerte_proposal_submit`, then tell the operator the proposal id, the return it goes into (`state.entriesGoInto`), the number of lines, manual items and questions, and that they review and approve it on the control page (Proposals) or on the Lacerte PC with `lacerte-mcp proposal show <id>` and `lacerte-mcp proposal approve <id> --confirm`, confirming the client number and entering their approval PIN.
  • You cannot approve a proposal (never ask for, guess or enter the approval PIN), and nothing is written until a person approves it. Do not enter this return with `lacerte_field_write` / `lacerte_detail_write` or their bulk forms: the proposal is the record of what was approved (a server running with LACERTE_REQUIRE_APPROVAL=1 refuses direct writes with 9023).
  • If the operator returns it for changes (status ReturnedForChanges; their note is in `lastReview`), make the changes and submit again. Changing an approved proposal revokes its approval.";

        private static string CommitStep(int step) => "Step " + step + @" — Commit after approval
  • Only when `lacerte_proposal_get` shows status Approved (state.readyToCommit true), call `lacerte_proposal_commit`. It writes only the lines the operator approved, with read-back and duplicate protection.
  • Check every line result: Succeeded (verified) is done; SucceededUnverified was accepted but not confirmed — list it for the operator to check in Lacerte.
  • Failed field lines (for example 9022 WriteNotVerified because the return was open in Lacerte): report them; once the cause is fixed, `lacerte_proposal_commit` again runs only the unfinished lines.
  • An Uncertain detail line (an error whose context says `rowWritten: yes / unknown`, or 9022): the row may already be in the return. NEVER retry it and never add it again — the commit stops there. Tell the operator to check the client's detail rows in Lacerte and resolve the line (control page or `lacerte-mcp proposal resolve`); then commit again for the rest.";

        // -----------------------------------------------------------------
        // /lacerte_individual_return_entry
        // -----------------------------------------------------------------

        [McpServerPrompt(Name = "lacerte_individual_return_entry")]
        [Description(
            "Enter an individual (1040) return's data into Lacerte from the client's documents (W-2s, 1099s, 1098s, K-1s, organizer, " +
            "prior-year return) as a PROPOSAL: a document inventory first, ONLY verified field-dictionary mappings, every line cited and " +
            "dry-run validated, judgement calls put to the preparer as questions, and a coverage check so no document goes unentered; " +
            "the operator approves it (control page / CLI), then it is committed with read-back verification, followed by a pre-filing " +
            "check and a year-over-year comparison. Stops instead of guessing when a mapping is missing.")]
        public static GetPromptResult IndividualReturnEntry(
            [Description("Optional tax year of the return (e.g. 2024). Default: confirm it with the operator.")]
            int? taxYear = null,
            [Description("Optional label for the source material (e.g. \"Smith 2024 documents\"). Default: ask the operator.")]
            string? sourceLabel = null)
        {
            var source = string.IsNullOrWhiteSpace(sourceLabel) ? "the client's source documents (ask the operator for them)" : $"\"{sourceLabel}\"";
            var yearNote = taxYear.HasValue
                ? $"The operator asked for tax year {taxYear.Value}: set the context to that year, and check that the documents are for {taxYear.Value}."
                : "Confirm the tax year with the operator.";
            var titleYear = taxYear.HasValue ? taxYear.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "<year>";
            var text =
$@"You are entering an individual return (Form 1040, Lacerte module 'I') into Lacerte from {source}. Lacerte computes the forms; your job is data entry only, done safely. You do not decide tax positions: anything that needs judgement goes to the preparer as a question. Follow every step; never skip a gate.

Step 1 — Session and context
  • Call `lacerte_session_status`. If it isn't registered/signed in, STOP and tell the operator to sign in (control page ""Sign in to Lacerte"" or `lacerte-mcp login`).
  • Set the context with `lacerte_set_context` to the Individual data folder for the tax year (module 'I'). Use `lacerte_list_datapaths` if unsure. {yearNote}

Step 2 — The client
  • Find the client with `lacerte_client_find`. If it doesn't exist, ask before creating it with `lacerte_client_create` (dry run first), then resolve its client number with `lacerte_client_find`.
  • Read what is already there: `lacerte_client_summary`, `lacerte_subclient_read`, `lacerte_state_read`, `lacerte_detail_read`. A return carried forward from last year already holds names, addresses, employers and payers, and sometimes amounts. Never overwrite existing data without the operator's explicit OK for that item.

Step 3 — Load the verified mappings (HARD GATE)
  • Call `lacerte_field_dictionary` with module 'I' and the tax year, without a search: it returns the number of entries and the forms they cover (`byForm`), not the entries. Then search it for each document or screen you enter (`search`: ""W-2"", ""1099-INT"", ""Schedule E rents""; every word must match). When a search matches too much it returns counts and a `note`: add a word. Page a search's matches with `offset` = `nextOffset` while `hasMore` is true.
  • If it returns no entries (its `note` says no verified mappings yet), STOP data entry. Tell the operator that 1040 fields haven't been mapped on their Lacerte PC yet (they are recorded with `lacerte-mcp map-diff`), and offer to read the documents and summarize them, or to read and summarize the return, instead.
  • You may ONLY write to a field or detail Series/Code that a dictionary entry names. Never guess a field (C1_n…) or a detail code from memory, from the simulation seeds, or from another module.

Step 4 — Document inventory (HARD GATE: nothing is entered from a document that isn't on the inventory)
  • List every source document: its type (W-2, 1099-INT, 1099-DIV, 1099-B, 1099-R, 1099-NEC, 1099-MISC, 1099-G, 1099-K, SSA-1099, 1098, 1098-T, 1098-E, 1095-A, Schedule K-1, organizer pages, property-tax and charity records, estimated-tax payment records, prior-year return), the payer or issuer, who it belongs to (taxpayer, spouse or joint), the tax year printed on it, and whether you can read it clearly.
  • A document for a different tax year or a different person is NOT entered: list it and ask the operator.
  • A corrected form replaces the original; if both are present, ask which to use.
  • If last year's data folder exists, call `lacerte_year_over_year` (fromYear = last year, toYear = this year) to see what kinds of income the client had last year (skip this when `foundInFromYear` is false). Anything last year had that has no document this year (an employer, a bank, a brokerage, a K-1) becomes a question, never an assumption.
  • Show the inventory to the operator and ask whether it is complete BEFORE entering anything.

Step 5 — People and filing status
  • Compare the taxpayer, spouse, address and dependents on the documents with what is in the return. A difference (new address, new dependent, name change) is a proposal line only where the dictionary maps that field; otherwise it is a manual item.
  • Never choose or change the filing status, whether someone qualifies as a dependent, or who claims a child: put it to the preparer as a question.
  • Privacy: an identifier (SSN, ITIN, EIN, bank or account number) goes only in a line's `value` when that is the thing being entered. Never repeat a full SSN, ITIN, bank or account number in `reasoning`, `excerpt`, a description, a question or in chat: show the last 4 digits only.

Step 6 — Build a proposal (nothing is written to the return yet)
  • Create it with `lacerte_proposal_create` (client number; it uses the active context; title e.g. ""1040 {titleYear} from <source>"").
  • Work through the inventory one document at a time. For every box or line that has a value, find the dictionary entry by concept, form and box / line.
  • One line per box per document: three W-2s are three sets of lines, never one total. Do not add, net, annualize or round: enter the figure as printed and let Lacerte do the math.
  • A W-2 added by these lines (a new form instance) gets only the boxes you give it: Lacerte does not fill boxes 3 and 5 (Social Security and Medicare wages) from box 1 then, so give them as printed when the dictionary maps them. On a W-2 already entered in Lacerte, an amount Lacerte calculates is refused (`9029 FieldCalculatedByLacerte`; typing over it in Lacerte is permanent), and so is one someone deleted on Lacerte's screen (`9030 FieldDeletedInLacerte`): if the document differs, make it a manual item for the preparer. A dry run's `warning` means a typed amount is already there: don't add a second row; if it differs, make it a manual item.
  • On a joint return set the detail row's `tsj` (Taxpayer / Spouse / Joint) from who the document belongs to on the inventory; if you can't tell whose it is, ask. State amounts (W-2 boxes 15–17, state withholding on a 1099) carry the `stateAbbrev`.
  • Use the employer's or payer's name as the detail `description`, so the preparer can match the row to the document.
{ProposalLineRules}
  • Always a manual item, never a guess: anything without a dictionary entry; long transaction lists (1099-B sales: Lacerte has its own import for those) unless the dictionary maps them and the operator wants them entered here; depreciation and assets; carryovers from earlier years; anything you can't read with confidence.
  • Always a question, never your decision: filing status and dependents; whether income belongs to a business (Schedule C), a rental (Schedule E) or other income; home office, vehicle and mileage method; estimated-tax payments that no document supports (ask for dates and amounts); an organizer answer that conflicts with a form; the digital-asset and foreign-account answers; an identity-protection PIN.
  • Mark a figure you had trouble reading `confidence: low` and say why in `reasoning`.

Step 7 — Coverage check (before you submit)
  • Go back over the inventory. Every document must be one of: fully entered (every box with a value has a line), partly entered (the rest are manual items), or not entered (a manual item or a question says why).
  • A document on the inventory with nothing recorded against it is a mistake: fix it before submitting.
  • Give the operator the coverage table in chat: document, owner, lines added, manual items, questions.

{SubmitStep(8)}

{CommitStep(9)}

Step 10 — Review
  • Run `lacerte_pre_filing_check` for the client and report blockers and warnings.
  • If last year's data folder exists, run `lacerte_year_over_year` again and point out large changes (income types that appeared or disappeared, amounts that moved a lot) as things for the preparer to look at, not as errors.
  • Report: what was written (verified), what needs a manual check, the manual items that must be entered by hand, the open questions, and the coverage table.
  • You cannot see what Lacerte calculates (refund, balance due, diagnostics). Never state or estimate the refund or the tax due. Tell the operator to close and reopen the client in Lacerte so it recalculates, and to review the diagnostics there. Filing and e-filing stay in Lacerte.

Surface every tool error verbatim with its statusCode; do not summarize away a 9xxx code.";

            return new GetPromptResult
            {
                Description = "Prepare a 1040 return from the client's documents as a proposal (document inventory, verified mappings only, dry-run validated, cited, coverage check); the operator approves it; then commit with read-back.",
                Messages = new List<PromptMessage>
                {
                    new PromptMessage
                    {
                        Role = Role.User,
                        Content = new TextContentBlock { Text = text },
                    },
                },
            };
        }

        private static string OwnersNote(char module) => module switch
        {
            'P' => "1065: read the partners with `lacerte_subclient_read`; a partnership needs at least two. Confirm each partner's identity and ownership against the source before entering K-1 related data.",
            'S' => "1120-S: read the shareholders with `lacerte_subclient_read`; at least one is required. Confirm ownership against the source (the pre-filing check can't verify ownership totals yet).",
            'F' => "1041: read the beneficiaries with `lacerte_subclient_read`. A trust that distributes income should have them; ask the operator if none are present.",
            _ => "1120: a C corporation has no owner rows in this workflow; officers and shareholders information is entered only through dictionary-mapped fields.",
        };
    }
}
