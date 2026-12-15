using System.Collections.Generic;

namespace LacertMCP.Server.Errors
{
    /// <summary>
    /// MCP-injected status codes — emitted <b>before</b> any SDK call lands. These cover
    /// pre-flight validation, auth-lifecycle gates, and bridge runtime failures.
    ///
    /// <para>
    /// Range layout per <c>DECISIONS.md</c> 2026-05-30 "Synthetic statusCode range":
    /// <list type="bullet">
    ///   <item><description><b>9001–9099</b> — validation / preflight gates (port from agent 05 §6 9001–9009).</description></item>
    ///   <item><description><b>9100–9199</b> — auth lifecycle (registration / 24h expiry / GUID missing).</description></item>
    ///   <item><description><b>9200–9299</b> — COM bridge / runtime failures.</description></item>
    /// </list>
    /// </para>
    ///
    /// <para>
    /// Codes 9001-9009 are ported verbatim from agent 05 §6. Bridge codes 9201-9203
    /// live in the 9200 range per DECISIONS.md 2026-05-30; higher codes are reserved
    /// per the range plan above and added as auth + bridge paths land in later phases.
    /// </para>
    /// </summary>
    public static class SyntheticStatusCodes
    {
        // ---- 9001–9099: validation / preflight gates ----
        public const int FieldIsReadOnly = 9001;
        public const int ClientIDTooLong = 9002;
        public const int TaxYearTooOld = 9003;
        public const int StateAbbrevRequired = 9004;
        public const int SubClientIDRequired = 9005;
        public const int AppNotRegistered = 9006;
        public const int LoginExpired = 9007;
        public const int DetailWriteInvalid = 9008;
        public const int ContextNotSet = 9009;

        // 9012 — field not in access map (follow-up F3). Distinct from 9001:
        // 9001 means "ReadOnly/Hidden/NotExposed/ReadOnly-session" — the field
        // is known and is intentionally non-writable. 9012 means "we have no
        // entry for this field" — the operator can add it with
        // `lacerte-mcp field-access set` then call the `lacerte_reload_schema`
        // MCP tool, or call `lacerte_field_access_map` to see what IS writable.
        // (The dumper's live probe is a stub — Todo "Filing preparation" FP-1.)
        // P16-001/P16-016: previous remediation pointed at the deprecated
        // `lacerte-mcp field-access discover` CLI verb (now exits 3) and at a
        // `force:true` parameter that is not exposed on any MCP tool — both
        // dead-ends. The new text routes to working surfaces only.
        public const int UnknownFieldAccess = 9012;

        // 9013 — dataPath failed PathValidation in SetContext. Distinct from
        // 9009 (ContextNotSet — missing entirely): the operator supplied a
        // dataPath that is relative, UNC (without the env escape hatch),
        // contains '..' traversal, contains control characters, or escapes the
        // LACERTE_DATA_ROOT allowlist when that env var is set. Carried
        // context includes {dataPath, reason} so the tool layer can render the
        // specific rejection.
        public const int InvalidDataPath = 9013;

        // 9014 — taxYear exceeds the installed Lacerte coverage ceiling
        // (DateTime.Today.Year + 1). Symmetric with 9003 TaxYearTooOld (the
        // floor side). Coordination slot for P15-077 (B_session): SetContext +
        // SimulateCreateClient + MetadataTools all (R7-31: ConnectionStringBuilder
        // throws ArgumentException → 9017 InvalidArgument for its own 2018..2099
        // sanity bounds; the context ceiling is enforced upstream by SetContext)
        // throw this so the wire shape stays consistent across enforcement
        // points. Context includes {taxYear, ceiling}.
        public const int TaxYearTooNew = 9014;

        // 9015 — FieldWriteTools.value passed through a non-scalar CLR or
        // JSON shape (Array / Object JsonElement, arbitrary CLR object, …).
        // Distinct from 9008 DetailWriteInvalid (which gates the row-level
        // Series/Code/Amount shape on detail writes). P15-051 closes the
        // step-2 half of P14-050: BridgeInputValidation only branches on
        // string-typed values, so a JsonElement(Array) or arbitrary object
        // bypasses both bridge and session validation. The session-level
        // NormalizeFieldWriteValue helper runs BEFORE BuildPayload so the
        // normalized form is what gets fingerprinted for idempotency
        // (otherwise int 42 vs JsonElement(42) would hash differently and
        // silently break replay). Context includes {field, clrType, reason}.
        public const int FieldWriteInvalid = 9015;

        // 9016 — caller-supplied assertion (year or readOnly) does NOT
        // match the active session context. Distinct from 9009 ContextNotSet
        // (which means context is missing entirely): context IS set, just
        // for a different year/readOnly value than the caller expected.
        // P16-063: lacerte_field_write_bulk's preflight previously reused
        // 9009 for the mismatch case, but 9009's canonical remediation
        // ("Call lacerte_set_context first") actively misleads the operator
        // when context is already set — they call session_status, see a
        // non-null context, and get stuck. 9016 has a remediation that
        // names the mismatch and tells the operator to either fix the
        // context OR drop the mismatching assertion from the tool call.
        // Context includes {reason, expectedTaxYear/actualTaxYear} or
        // {reason, expectedReadOnly/actualReadOnly}.
        public const int ContextMismatch = 9016;

        // 9017 — a tool-layer argument failed validation. Distinct from 9013
        // InvalidDataPath (strictly about the SetContext dataPath surface),
        // 9008 DetailWriteInvalid (Series/Code/Amount shape on detail rows),
        // and 9015 FieldWriteInvalid (non-scalar `value` on lacerte_field_write).
        // 9017 covers any other per-argument parse/range/format failure
        // (e.g. sinceUtc ISO-8601 parse, statusFilter enum set). The context
        // dict carries {argument, value, reason} so the tool layer can render
        // the specific rejection without the LLM mis-rerouting to a different
        // tool. P16-044/P16-048: previously EFileTools borrowed 9013 for a
        // sinceUtc parse failure, which made the wire envelope suggest a path
        // problem (and the LLM would rerun lacerte_set_context instead of
        // fixing the date string). New tools doing per-argument validation
        // should reuse 9017 with the {argument, value, reason} shape rather
        // than reaching for whatever code is handy.
        public const int InvalidArgument = 9017;

        // 9019 — lacerte_detail_write replaceIndex is supplied in LIVE mode.
        // P17-001 / R7-SRC: the SDK documents no COM detail-write method (detail
        // files are written only via its ODBC driver) and no update-by-index path
        // (spec §2); there is no documented update-by-index path. Prior
        // behavior silently dropped replaceIndex on the floor (two
        // `_ = replaceIndex;` discards in LacerteSessionManager.WriteDetail's
        // live branch), so an operator-requested row REPLACE became a live
        // APPEND while the tool returned statusCode=Success — the worst
        // possible two-mode-discipline violation: data divergence with a
        // green light. Fail-CLOSED at the session chokepoint before the
        // wire call so sim (which honors replaceIndex via
        // ApplySimDetailWriteWithUndo) and live throw the same structured
        // error rather than diverging silently. Remediation: read the
        // existing rows via lacerte_detail_read, append the corrected row,
        // and delete the stale row via the (future, not yet available) detail-delete tool
        // tool. Context carries {op, clientNumber, replaceIndex}.
        public const int LiveReplaceIndexUnsupported = 9019;

        // 9020 — a bulk tool's entries.Length exceeds its per-call cap
        // (field/detail bulk: default 500 via LACERTE_BULK_WRITE_MAX;
        // create bulk: default 100 via LACERTE_BULK_CREATE_MAX). Bulk
        // tools fan out N writes through the live SDK from a single MCP
        // call; without an upper bound a fuzzy LLM-constructed payload can
        // mutate thousands of rows with no per-row inspection. The project's
        // own pagination layer (Pagination.MaxLimit=1000) bounds every read
        // tool — writes have strictly higher blast radius and deserve at
        // least the same ceiling. P17-008. Context carries {entryCount,
        // maxAllowed, table}.
        public const int BulkBatchTooLarge = 9020;

        // 9021 — lacerte_field_write_bulk caller-supplied expectedCount does
        // NOT equal entries.Length. Symmetric with 9016 ContextMismatch (a
        // pre-flight cross-check that catches LLM-vs-operator intent drift
        // before any row runs). The operator's prompt says "write to exactly
        // 47 NY clients" — passing expectedCount=47 lets the system enforce
        // the count instead of the operator scanning a 200-row perItem
        // afterwards. P17-008. Context carries {expected, actual, table}.
        public const int BulkBatchCountMismatch = 9021;

        // 9022 — the write reported Success but reading the field straight
        // back from Lacerte (fresh ODBC connection in live mode) returned a
        // different value, or the row could not be found. The write may have
        // landed partially, been transformed by Lacerte, or gone to the wrong
        // row. Context carries {op, table, clientNumber, field, written,
        // readBack, reason}.
        public const int WriteNotVerified = 9022;

        // 9023 — LACERTE_REQUIRE_APPROVAL=1 is set and a direct write tool
        // (lacerte_field_write / lacerte_update_return / the two bulk write
        // tools / lacerte_detail_write) tried a real (non-dry-run) write. With
        // the switch on, the return is written only by committing an approved
        // proposal (lacerte_proposal_commit). Dry runs are still allowed.
        // Context carries {op, reason}.
        public const int ApprovalRequired = 9023;

        // 9024 — a proposal operation doesn't fit the proposal's state: wrong
        // status for the step (e.g. editing a Submitted proposal, approving a
        // Draft), a stale expectedVersion, a missing / outdated approval at
        // commit, or a line that can't be approved. Context carries
        // {proposalId, status, version, reason}.
        public const int ProposalConflict = 9024;

        // 9025 — a real (non-dry-run) client create in LIVE mode while
        // LACERTE_ALLOW_SDK_CREATE is not "1". On TY2025 every SDK create seen so
        // far left a record Lacerte neither lists nor opens and that nothing can
        // remove (ZZTEST1, ZZTEST2), so live creates are off by default. Dry runs
        // and simulation still work. Context carries {op, reason, enableWith}.
        public const int ClientCreateDisabled = 9025;

        // 9026 — round 6: a field write to a field whose Lacerte screen and label
        // are not recorded. The access map's ReadWrite fields from the SDK PDF
        // (C1_G4, C1_G12, C1_G13 for Individual) are described only as "Global
        // field"; on the office PC one held the create date and none showed on a
        // return screen. A field becomes writable once `lacerte-mcp map-diff
        // record --screen --label` has recorded where it shows in Lacerte.
        // Context carries {module, table, field, taxYear, access}.
        public const int FieldNotIdentified = 9026;

        // 9027 — round 6: the value is longer than the field holds (its width,
        // recorded by map-diff from the data driver) or is not the field's type.
        // Checked before anything is sent to Lacerte, dry run included: on the
        // office PC "MCPTEST1" in a 3-character field was stored as "MCP".
        // Context carries {field, maxLength, length, dataType, reason}.
        public const int ValueTooLong = 9027;

        // 9028 — round 6: the client is open in Lacerte (Lacerte keeps a lock
        // file `{client}.{module}L{year digit}`, e.g. ZZTEST3.IL5, next to the
        // data while it is open). Writing then would race Lacerte's own save.
        // Context carries {clientNumber, lockFile}.
        public const int ClientOpenInLacerte = 9028;

        // 9029 — round 13: Lacerte calculates the amount at that place on the form
        // (the row's ImportSrc says "isCalculated", e.g. a W-2's Social Security and
        // Medicare wages, which follow its wages). Detail writes only add rows, so
        // a write would put a second row next to Lacerte's, and ImportSrc is read-only,
        // so the calculation could not be turned back on. Checked before anything is
        // sent to Lacerte, dry run included. Context carries {clientNumber, series,
        // prefix, code, suffix, calculatedAmount, importSrc, reason}.
        public const int FieldCalculatedByLacerte = 9029;

        // 9030 — round 15: someone deleted the amount at that place on Lacerte's
        // screen: the row stays with Amount 0 and ImportSrc "isDeleted", and Lacerte
        // does not calculate it again (office PC, Run 19). An ImportSrc this version
        // doesn't know is treated the same. Detail writes only add rows, so a write
        // would put a second row for the same field next to it. Checked with 9029,
        // before anything is sent to Lacerte, dry run included. Context carries
        // {clientNumber, series, prefix, code, suffix, existingAmount, importSrc,
        // entry, reason}.
        public const int FieldDeletedInLacerte = 9030;

        // ---- 9100–9199: auth lifecycle ----
        // 9101 reserved for the architecture-doc cross-reference (re-auth surfacing path).
        // 9102 idempotency-conflict per session manager design in Todo.md task #31.
        public const int ReAuthRequired = 9101;
        public const int IdempotencyConflict = 9102;

        // 9103 — appId failed bridge-boundary shape check (length cap, COM-unsafe
        // chars, or control codes) BEFORE the dynamic dispatch. Distinct from
        // 9006 AppNotRegistered (which means "Register() never ran"). P15-007:
        // bridge ValidateAppId previously raised 9006 for malformed appIds,
        // sending LLM clients into "rerun register" loops that don't fix
        // anything — a fresh code lets the remediation point at unregister/
        // re-register OR at the LACERTE_APPID env override.
        public const int InvalidAppId = 9103;

        // ---- 9200–9299: COM bridge / runtime ----
        // 9201/9202 are the canonical bridge-range codes (DECISIONS.md 2026-05-30 "Synthetic statusCode range").
        //
        // P15-035 — 9203 InternalServerError covers in-server faults (NullRef,
        // InvalidOperationException, JsonException, FileNotFoundException, ...)
        // that bubble out of a tool handler. Distinct from 9201 (the bridge
        // process itself failed to start) and from StatusCodes.Error=0 (which
        // means the SDK explicitly returned code 0). The split prevents the
        // wrapper from misattributing a server-side bug as an SDK trace and
        // pointing the operator at Windows Event Viewer for a stack that
        // doesn't exist there.
        public const int BridgeUnavailable = 9201;
        public const int SimulationOnly = 9202;
        public const int InternalServerError = 9203;
        // The Lacerte ODBC driver could not load Lacerte's client-data component
        // in this process ([CLIDSI] (90) … COM class factory … 8007007e). Seen on
        // the first real-data run: the SDK had just been installed and Windows had
        // not been restarted, so the server's PATH lacked the SDK folder. It used
        // to surface as DBNotSupported ("no such table") after minutes.
        public const int DataDriverNotLoaded = 9204;
        // A DATA2–DATA7 read found none of the tables this year's data could hold
        // the rows in (TY21+: one table per client, e.g. [ZZTEST1-Detail-SubClientInfo]).
        // Until 2026-12 this was DBNotSupported, which reads as "this kind of
        // table isn't supported" rather than "this client has no such table".
        // Context carries {table, tablesTried, reason, clientNumber?}.
        public const int TableNotFound = 9205;
        // Round 5 — a live ODBC read did not finish within the read timeout
        // (default 120 s, LACERTE_READ_TIMEOUT_SECONDS). Seen as a risk once the
        // data root is a network share: a share that stops answering, or a file
        // Lacerte holds open, used to hang the call. Context carries
        // {dataPath, timeoutSeconds}.
        public const int DataReadTimeout = 9206;
        // Round 7 — Lacerte is holding the data file: with Lacerte open on this PC,
        // a short check read of the data folder got no answer (or an earlier read
        // of it is still waiting). Seen on the v0.2.16 run: with Lacerte 2025 open,
        // reads of the file-server folder waited until Lacerte closed. Reported
        // after LACERTE_HELD_CHECK_SECONDS (default 15) instead of a 120 s timeout.
        // Context carries {dataPath, lacerteRunning, waitedSeconds, reason}.
        public const int DataHeldByLacerte = 9207;
        // Round 17 — Lacerte's ODBC driver asked Intuit for a sign-in: an AccountServer
        // "Sign In" window opened during the read (or was open when it ran out of time).
        // Run 21: the server reported this as 9207 after 15 s; finishing the window made
        // the same read work. The window is left open and brought to the front.
        // Context carries {dataPath, signInWindows, waitedSeconds, broughtToFront, reason}.
        public const int DataSignInRequired = 9208;

        /// <summary>
        /// Synthetic code → <see cref="StatusInfo"/> table. Mirrors agent 05 §6 columns
        /// (Emitted When + Remediation), with severity defaulting to <see cref="Severity.Error"/>
        /// (these are always failure terminals at the tool layer).
        /// </summary>
        public static readonly IReadOnlyDictionary<int, StatusInfo> StatusTable = new Dictionary<int, StatusInfo>
        {
            [FieldIsReadOnly] = new StatusInfo(
                "FieldIsReadOnly",
                Severity.Error,
                "Caller tried to write a field marked ReadOnly/Hidden/NotExposed in the access map.",
                "Remove the field from the write payload, or use the corresponding read tool."),

            [ClientIDTooLong] = new StatusInfo(
                "ClientIDTooLong",
                Severity.Error,
                "clientId exceeds 8 characters, or contains a disallowed character.",
                "Trim to <= 8 alphanumeric chars; no special chars."),

            [TaxYearTooOld] = new StatusInfo(
                "TaxYearTooOld",
                Severity.Error,
                "Tax year is below the SDK floor (2018).",
                "Pass a TaxYear >= 2018."),

            [StateAbbrevRequired] = new StatusInfo(
                "StateAbbrevRequired",
                Severity.Error,
                "DATA3 or DATA4 write attempted without stateAbbrev.",
                "Pass a 2-letter stateAbbrev (e.g. CA)."),

            [SubClientIDRequired] = new StatusInfo(
                "SubClientIDRequired",
                Severity.Error,
                "DATA2 or DATA4 write attempted without subClientId.",
                "Pass a positive integer subClientId."),

            [AppNotRegistered] = new StatusInfo(
                "AppNotRegistered",
                Severity.Error,
                "A read/write tool was called before the operator ran the `lacerte-mcp register` CLI command. Registration cannot be performed through MCP — it requires interactive consent against the local Lacerte install.",
                "Ask the operator to run the shell command `lacerte-mcp register` once on the Lacerte box (this is a CLI command, not an MCP tool) to open the Intuit consent dialog, then restart the MCP server in your host (Claude Desktop / Cursor / Windsurf)."),

            [LoginExpired] = new StatusInfo(
                "LoginExpired",
                Severity.Error,
                "The 24h Intuit auth ticket lapsed; the one-time consent is still valid — only the sign-in needs to refresh.",
                "Ask the operator to run the shell command `lacerte-mcp login` on the Lacerte box (this is a CLI command, not an MCP tool) to refresh the auth ticket, then restart the MCP server. Use `lacerte-mcp register` only if `login` reports the AppID was never registered."),

            [DetailWriteInvalid] = new StatusInfo(
                "DetailWriteInvalid",
                Severity.Error,
                "lacerte_detail_write failed client-side validation (Series/Code/Amount shape).",
                "Fix the failed field per the validation message; the SDK would silently corrupt the return otherwise."),

            [ContextNotSet] = new StatusInfo(
                "ContextNotSet",
                Severity.Error,
                "A read/write tool was called before lacerte_set_context provided Datapath + TaxYear + ReturnType.",
                "First call `lacerte_list_datapaths` to discover available (path, year, module) triples, then `lacerte_list_modules` for the module catalog (I/C/P/S/F/R/T/N/B), then `lacerte_set_context(dataPath, taxYear, module)` with the chosen triple. In simulation mode the canonical seeded paths are `C:\\Lacerte\\20Tax\\IData` (TY20 individual), `C:\\Lacerte\\24Tax\\IData` (TY24 individual), `C:\\Lacerte\\24Tax\\CData` (TY24 corp), `C:\\Lacerte\\24Tax\\PData` (TY24 partnership), `C:\\Lacerte\\24Tax\\SData` (TY24 S-corp), and `C:\\Lacerte\\24Tax\\FData` (TY24 fiduciary)."),

            [UnknownFieldAccess] = new StatusInfo(
                "UnknownFieldAccess",
                Severity.Error,
                "Field not in access map — the per-module shard has no entry for this (module, table, field). Only a few built-in fields are writable today (none for Corporate, S-Corp or Fiduciary); every other field is refused until it is added.",
                "To recover in-session: call `lacerte_field_access_map(module, table, taxYear)` to see what IS writable for this slot. To enable this field: the operator confirms on the Lacerte PC that it is an input field Lacerte accepts, runs `lacerte-mcp field-access set --module <I|C|P|S|F|R|T|N|B> --table <1..7> --field <field> --access ReadWrite`, then calls the `lacerte_reload_schema` MCP tool so it takes effect without a restart. (The automatic map builder, `LacertMCP.FieldAccessDumper.exe --live`, is not implemented yet.)"),

            [InvalidDataPath] = new StatusInfo(
                "InvalidDataPath",
                Severity.Error,
                "lacerte_set_context rejected the dataPath — relative path, '..' traversal, control characters, a network path without the server's network setup, outside LACERTE_DATA_ROOT, or not the folder Lacerte uses for that return type and year (an old copy; see context.reason).",
                "Call lacerte_list_datapaths and pass one of its `rows` paths that has lacerteUses=true (e.g. C:\\Lacerte\\24Tax\\IData). Don't use a lacerteUses=false row: Lacerte keeps that return type elsewhere, so it is an old copy. If Lacerte's own folders (`configured` with inUse=true) are outside the data root, ask the operator to run `lacerte-mcp data-root --from-lacerte` on the Lacerte PC: network (\\\\server\\share) paths are allowed only under the data root, with LACERTE_ALLOW_UNC=1."),

            [TaxYearTooNew] = new StatusInfo(
                "TaxYearTooNew",
                Severity.Error,
                "Tax year exceeds installed Lacerte coverage (above DateTime.Today.Year + 1 — the Lacerte SDK has no data for unreleased years).",
                "Pass a TaxYear at or before the current calendar year (DateTime.Today.Year). The +1 buffer tolerates early-year planning for the next TY."),

            [FieldWriteInvalid] = new StatusInfo(
                "FieldWriteInvalid",
                Severity.Error,
                "lacerte_field_write 'value' was not a JSON-serializable scalar (string, number, bool, or null). Arrays, objects, and arbitrary CLR types are rejected at the session chokepoint before any wire call.",
                "Pass a scalar value — a string, number, bool, or null. Use lacerte_detail_write for multi-field row payloads."),

            [ContextMismatch] = new StatusInfo(
                "ContextMismatch",
                Severity.Error,
                "The active session context does not match a caller-supplied assertion (taxYear or readOnly).",
                "Re-call lacerte_set_context with the correct taxYear/readOnly, OR remove the mismatching assertion from your tool call. Do NOT just re-call set_context with the same values — that's the value you asserted against. Inspect context.expectedTaxYear/actualTaxYear (or expectedReadOnly/actualReadOnly) to see exactly what diverged."),

            [InvalidArgument] = new StatusInfo(
                "InvalidArgument",
                Severity.Error,
                "A tool argument failed validation. See context.reason for the specific failure.",
                "Re-call the tool with the argument value corrected per the reason field; do NOT change unrelated state (context, registration, etc.). This is a caller-input bug — not a Lacerte / data-path / context problem."),

            [LiveReplaceIndexUnsupported] = new StatusInfo(
                "LiveReplaceIndexUnsupported",
                Severity.Error,
                "lacerte_detail_write received a replaceIndex while running in LIVE mode. Live detail-row writes can only APPEND: per the Lacerte SDK Developer Instructions detail files are written through the SDK's ODBC driver (the COM library has no detail-write method), and there is no documented update-by-index path. Simulation mode honors replaceIndex for parity testing.",
                "Correct or remove the existing row directly in Lacerte. To add a NEW row, call lacerte_detail_write without replaceIndex (live detail writes must be enabled on the server with LACERTE_LIVE_DETAIL_WRITES=1; otherwise they return 9202)."),

            [BulkBatchTooLarge] = new StatusInfo(
                "BulkBatchTooLarge",
                Severity.Error,
                "The bulk tool received more entries than the per-call cap allows. See context.op for the originating tool, and context.entryCount / context.maxAllowed for the specific numbers.",
                "Split the batch into chunks of <= maxAllowed entries and submit sequentially with a shared idempotencyKey prefix — succeeded rows replay from cache on resubmit, so chunked submission stays safe under retry. Override the cap via the env var in context.envOverride (LACERTE_BULK_WRITE_MAX for field/detail bulk, default 500; LACERTE_BULK_CREATE_MAX for client create bulk, default 100) if your operator workflow genuinely needs larger batches; do NOT loop the call client-side without an idempotencyKey."),

            [BulkBatchCountMismatch] = new StatusInfo(
                "BulkBatchCountMismatch",
                Severity.Error,
                "lacerte_field_write_bulk caller-supplied expectedCount does not match entries.Length. The expectedCount cross-check exists to catch LLM-vs-operator intent drift BEFORE any row runs.",
                "Inspect context.expected and context.actual to see which side drifted. If the operator's intended target count is correct, fix the entries[] payload to match; if the entries[] payload is correct, drop or update the expectedCount assertion. Do NOT just re-call with expectedCount = entries.Length — that defeats the cross-check."),

            [WriteNotVerified] = new StatusInfo(
                "WriteNotVerified",
                Severity.Error,
                "Lacerte accepted the write, but reading the field back returned a different value (or no row). The value on the return is NOT what was requested. See context.written, context.readBack and context.reason.",
                "Do NOT retry blindly and do NOT report the write as done. Read the client with lacerte_client_read / lacerte_table_read to see the current value, then tell the operator exactly what is on the return. Common causes: the return is open in the Lacerte UI, the field expects a different format (date / number / code), or the subClientId / stateAbbrev targets a different row."),

            [ApprovalRequired] = new StatusInfo(
                "ApprovalRequired",
                Severity.Error,
                "This server requires approval before anything is written to a return (LACERTE_REQUIRE_APPROVAL=1). Direct writes are refused; dry runs still work.",
                "Put the entries in a proposal instead: lacerte_proposal_create, lacerte_proposal_add_lines, lacerte_proposal_submit, then ask the operator to review and approve it (control page or `lacerte-mcp proposal approve`). After approval call lacerte_proposal_commit."),

            [ProposalConflict] = new StatusInfo(
                "ProposalConflict",
                Severity.Error,
                "The proposal is not in a state that allows this step, the version you passed is out of date, or its approval no longer matches its content. See context.status, context.version and context.reason.",
                "Read the proposal with lacerte_proposal_get to see its current status and version. Agents edit only Draft / ReturnedForChanges proposals; only a person approves (control page or `lacerte-mcp proposal approve`); commit only an Approved proposal whose content hasn't changed since approval."),

            [ClientCreateDisabled] = new StatusInfo(
                "ClientCreateDisabled",
                Severity.Error,
                "Creating clients through the Lacerte SDK is turned off on this server. On Lacerte 2025 every SDK create seen so far left a record that Lacerte does not list or open, and the SDK cannot remove it. Nothing was created; dry runs still work.",
                "Ask the operator to create the client in Lacerte by hand, then find it with lacerte_client_find. Do not retry the create. The operator can turn SDK creates back on with LACERTE_ALLOW_SDK_CREATE=1 (and a server restart), but only once Intuit has said how a created client becomes usable."),

            [FieldNotIdentified] = new StatusInfo(
                "FieldNotIdentified",
                Severity.Error,
                "This field's Lacerte screen and label are not known, so a write to it could not be checked in Lacerte. Writes go only to fields whose screen and label have been recorded. Nothing was written.",
                "Don't write this field. Ask the operator to record it on the Lacerte PC with `lacerte-mcp map-diff` (enter one value on one Lacerte screen of a test client, snapshot before and after, then `map-diff record ... --screen \"<screen>\" --label \"<label>\"`). lacerte_field_access_map shows which fields have a label."),

            [ValueTooLong] = new StatusInfo(
                "ValueTooLong",
                Severity.Error,
                "The value does not fit the field: it is longer than the field holds, or not the field's type (see context.maxLength, context.length, context.dataType). Lacerte would cut it short. Nothing was sent to Lacerte.",
                "Shorten the value to context.maxLength characters (or give a value of context.dataType) and try again, or put it in a field that holds it. Don't send it in pieces."),

            [ClientOpenInLacerte] = new StatusInfo(
                "ClientOpenInLacerte",
                Severity.Error,
                "The client is open in Lacerte (its lock file is next to the data), so nothing was written: a write now would race Lacerte's own save of the return.",
                "Ask the operator to close the client in Lacerte (on every PC that has it open), then try again. If no one has it open, the operator opens and closes the client in Lacerte once; never delete Lacerte's files."),

            [FieldCalculatedByLacerte] = new StatusInfo(
                "FieldCalculatedByLacerte",
                Severity.Error,
                "Lacerte calculates this amount on this form (its row's ImportSrc says isCalculated): it follows another entry, as a W-2's Social Security and Medicare wages follow its wages. A detail write only adds rows, so it would put a second row next to Lacerte's, and the MCP can't turn the calculation back on. Typing over it can't be undone from Lacerte's screen either: deleting the typed value leaves 0 marked isDeleted, and Lacerte doesn't calculate it again. Nothing was written.",
                "If the source document's amount equals what Lacerte shows (context.calculatedAmount), leave it: there is nothing to write. If it differs, it is the preparer's call: typing the amount on that form in Lacerte stops Lacerte calculating it for good, so it no longer follows the amount it came from (e.g. a W-2's wages) if that changes later. A new form instance (a Prefix with no rows yet) is not affected."),

            [FieldDeletedInLacerte] = new StatusInfo(
                "FieldDeletedInLacerte",
                Severity.Error,
                "Someone deleted this amount on Lacerte's screen: its row is still there with amount 0 and ImportSrc isDeleted, and Lacerte does not calculate it again (an ImportSrc this version doesn't know is treated the same). A detail write only adds rows, so it would put a second row for the same field next to it, and which one Lacerte uses is not known. Nothing was written.",
                "Leave it unless the preparer says otherwise: the deletion was made on purpose on Lacerte's screen. If the amount should be entered, ask the operator to type it on that form in Lacerte. A new form instance (a Prefix with no rows yet) is not affected."),

            [ReAuthRequired] = new StatusInfo(
                "ReAuthRequired",
                Severity.Error,
                "The 24h Intuit auth ticket expired and was reactively detected (NotSignedIn).",
                "Ask the operator to run the shell command `lacerte-mcp login` on the Lacerte box (this is a CLI command, not an MCP tool) to refresh the auth ticket, then restart the MCP server. Fall back to `lacerte-mcp register` only if `login` reports the AppID is unknown."),

            [IdempotencyConflict] = new StatusInfo(
                "IdempotencyConflict",
                Severity.Error,
                "The same idempotency key was reused with a different payload fingerprint. Nothing was written: the call was refused before anything was sent to Lacerte.",
                "Pick a fresh idempotency key, or replay the original payload byte-for-byte. A new key is safe here, because this call wrote nothing (check context.existingEntryAgeMs for when the key was first used)."),

            [InvalidAppId] = new StatusInfo(
                "InvalidAppId",
                Severity.Error,
                "The supplied AppID is malformed or oversized (failed bridge-boundary shape check before COM dispatch).",
                "Ask the operator to mint a fresh AppID: if the AppID came from registration storage, run the shell commands `lacerte-mcp unregister` then `lacerte-mcp register` (CLI, not MCP tools); if it came from a LACERTE_APPID env var, fix or unset that env var."),

            [BridgeUnavailable] = new StatusInfo(
                "BridgeUnavailable",
                Severity.Error,
                "Live mode requested but the .NET/COM bridge process didn't start or crashed.",
                "Confirm running on Windows with the SDK installed. If LACERTE_DEBUG_WIRE=1 is already enabled, grep for the `cid` value on this error envelope inside the wire log (default `./logs/lacerte-YYYYMMDD.log` relative to the MCP server's working directory; override via LACERTE_DEBUG_LOG_PATH) — call `lacerte_session_status` to see the resolved log path. If LACERTE_DEBUG_WIRE is not enabled, set it in your MCP host config (Claude Desktop / Cursor / Windsurf), restart the host, and reproduce — the flag must be on BEFORE the failure to capture the bridge stderr."),

            [SimulationOnly] = new StatusInfo(
                "SimulationOnly",
                Severity.Error,
                // R7-SRC — every 9202 throw site is a LIVE path that is not
                // available: pre-TY21 row-number writes (not wired), and
                // detail-row writes while LACERTE_LIVE_DETAIL_WRITES is off
                // (FP-2: built, off until verified on the Lacerte PC).
                "This operation isn't available in live mode right now (see context.reason for which one and why).",
                "For pre-TY21 field writes use a TY21+ context. For detail rows: the operator can enable live detail writes with LACERTE_LIVE_DETAIL_WRITES=1 once they've been verified on the Lacerte PC (REGRESSION_CHECKLIST 'FP-2 live items'); until then enter the rows in Lacerte, or run the workflow in simulation mode."),

            [DataDriverNotLoaded] = new StatusInfo(
                "DataDriverNotLoaded",
                Severity.Error,
                "The Lacerte ODBC driver could not load Lacerte's client-data component in the server, so nothing can be read. This is not a missing table or client.",
                "Ask the operator to restart Windows on the Lacerte PC (needed once after installing the Lacerte SDK: the installer adds its folder to PATH and running programs don't see it until a restart), then run `lacerte-mcp doctor`. Do not retry before that; the answer will be the same."),

            [TableNotFound] = new StatusInfo(
                "TableNotFound",
                Severity.Error,
                "The table this read needs does not exist in this year's data (see context.tablesTried). It is an error, not an empty result: a client Lacerte has fully set up has these tables.",
                "Check the client number with lacerte_client_find. If it is right, the client may be one Lacerte has not set up (for example a client created through the SDK): ask the operator whether Lacerte lists and opens it. lacerte_client_check compares its records with other clients'."),

            [DataReadTimeout] = new StatusInfo(
                "DataReadTimeout",
                Severity.Error,
                "A read from Lacerte's data did not finish in time (context.timeoutSeconds). The data folder may be on a network share that is slow or not answering, or Lacerte may be holding the file.",
                "Try once more in a minute. If it keeps happening, ask the operator to run `lacerte-mcp doctor` on the Lacerte PC (its \"Lacerte data path\" row checks the share) and, for a slow share, to raise LACERTE_READ_TIMEOUT_SECONDS."),

            [DataHeldByLacerte] = new StatusInfo(
                "DataHeldByLacerte",
                Severity.Error,
                "Lacerte is holding the data file: while Lacerte is open on this PC (context.lacerteRunning), a read of its data folder got no answer (context.waitedSeconds). Reads of that folder wait until Lacerte lets go of the file, often only when Lacerte closes.",
                "Nothing was read; nothing is wrong with the data. Ask the operator whether Lacerte can be closed on the Lacerte PC (or left at a state where reads work), then try again. To find what holds the file, the operator runs `lacerte-mcp lock-check` there. Never delete, copy or edit Lacerte's files."),

            [DataSignInRequired] = new StatusInfo(
                "DataSignInRequired",
                Severity.Error,
                "Lacerte's data driver needs an Intuit sign-in: an Intuit \"Sign In\" window is open on the Lacerte PC (context.signInWindows) and the read waits on it. Nothing was read. This is not Lacerte holding the file, and nothing is wrong with the data.",
                "Ask the operator to finish the Intuit Sign In window on the Lacerte PC (the server brought it to the front when context.broughtToFront is true; otherwise it may be behind other windows, so look on the taskbar for \"Sign In\"). In a normal PowerShell window there, `lacerte-mcp login` also brings it forward and waits while they finish it. Then call again. Don't retry in a loop: each retry waits on the same window."),

            [InternalServerError] = new StatusInfo(
                "InternalServerError",
                Severity.Error,
                "The MCP server itself raised an unexpected exception — this is not a Lacerte SDK error.",
                "Capture `exceptionType` from context. If LACERTE_DEBUG_WIRE=1 is enabled, grep for the `cid` value on this error envelope inside the wire log (default `./logs/lacerte-YYYYMMDD.log` relative to the MCP server's working directory; override via LACERTE_DEBUG_LOG_PATH) — call `lacerte_session_status` to see the resolved log path. Otherwise set LACERTE_DEBUG_WIRE=1 in your MCP host config, restart, reproduce, and file an issue with the resulting log block. The flag must be on BEFORE the failure to capture the exception with its arg payload."),
        };
    }
}
