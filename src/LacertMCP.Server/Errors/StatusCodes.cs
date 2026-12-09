using System.Collections.Generic;

namespace LacertMCP.Server.Errors
{
    /// <summary>
    /// Lacerte SDK status-code catalog. Ported verbatim from
    /// <c>docs/research/agents/05-error-mapping.md</c> §1 (numeric table) and §3 (severity + user
    /// messages + remediation).
    ///
    /// <para>
    /// Two SDK enums are folded into one flat namespace here:
    /// <list type="bullet">
    ///   <item><description><c>TAPIStatus</c> (general SDK calls) → codes 0–28.</description></item>
    ///   <item><description><c>TPSDKStatus</c> (registration) → codes 200–204, prefixed with
    ///     <c>Reg</c> on the collision (<c>RegVersionBlocked = 202</c>) per agent 05 §1
    ///     VersionBlocked note. See follow-up F2 in <c>Todo.md</c>.</description></item>
    /// </list>
    /// </para>
    ///
    /// <para>
    /// F1 (R7): values 0..9 are explicit in the Intuit SDK Developer Instructions
    /// return-code table; 10..28 follow the table's listed order (enum position).
    /// TPSDKStatus is documented as <c>ConsentDenied = 0</c> followed by
    /// AccessGranted / VersionBlocked / NotSignedIn / LacerteTaxSetupRequired, and the
    /// bridge maps raw 0..4 onto 200..204 (<c>Bridge.SdkAccess.MapTpsdkStatus</c>).
    /// An integer the table does not list (e.g. the samples' <c>NotRegistered</c>)
    /// surfaces through <see cref="GetStatusInfo"/> as <c>Unknown(n)</c>.
    /// </para>
    /// </summary>
    public static class StatusCodes
    {
        // ---- TAPIStatus (general SDK calls) — spec-literal integer values for 0..9 ----
        public const int Error = 0;
        public const int Success = 1;
        public const int DBFNotAccessable = 2; // sic: "Accessable" per spec
        public const int CodeBaseError = 3;
        public const int OutOfIndex = 4;
        public const int DBNotSupported = 5;
        public const int NotImplemented = 6;
        public const int NotExposed = 7;
        public const int ExposedForRead = 8;
        public const int ExposedForWrite = 9;

        // ---- TAPIStatus — inferred integer values; verify against SDK headers ----
        public const int ExposedForReadWrite = 10;   // order per SDK Developer Instructions return-code table; value = enum position (F1)
        public const int VersionBlocked = 11;        // order per SDK Developer Instructions return-code table; value = enum position (F1)
        public const int DuplicateClient = 12;       // order per SDK Developer Instructions return-code table; value = enum position (F1)
        public const int LengthExceeded = 13;        // order per SDK Developer Instructions return-code table; value = enum position (F1)
        public const int TaxModuleMismatch = 14;     // order per SDK Developer Instructions return-code table; value = enum position (F1)
        public const int DetailCreationError = 15;   // order per SDK Developer Instructions return-code table; value = enum position (F1)
        public const int DB1Error = 16;              // order per SDK Developer Instructions return-code table; value = enum position (F1)
        public const int DB2Error = 17;              // order per SDK Developer Instructions return-code table; value = enum position (F1)
        public const int DB3Error = 18;              // order per SDK Developer Instructions return-code table; value = enum position (F1)
        public const int DB4Error = 19;              // order per SDK Developer Instructions return-code table; value = enum position (F1)
        public const int DB5Error = 20;              // order per SDK Developer Instructions return-code table; value = enum position (F1)
        public const int DB6Error = 21;              // order per SDK Developer Instructions return-code table; value = enum position (F1)
        public const int DB7Error = 22;              // order per SDK Developer Instructions return-code table; value = enum position (F1)
        public const int DB8Error = 23;              // order per SDK Developer Instructions return-code table; value = enum position (F1)
        public const int InValidClientName = 24;     // order per SDK Developer Instructions return-code table; value = enum position (F1) (sic: "InValid")
        public const int InValidTaxYear = 25;        // order per SDK Developer Instructions return-code table; value = enum position (F1)
        public const int FieldNotSupported = 26;     // order per SDK Developer Instructions return-code table; value = enum position (F1)
        public const int InValidSubClientID = 27;    // order per SDK Developer Instructions return-code table; value = enum position (F1)
        public const int InValidStateAbbrev = 28;    // order per SDK Developer Instructions return-code table; value = enum position (F1)

        // ---- TPSDKStatus (registration) — namespaced 200+ to avoid TAPIStatus collision ----
        // Per agent 05 §1 follow-up F2: VersionBlocked may collide with TAPIStatus 11; registered
        // as RegVersionBlocked here. Revisit during Phase 9 when both paths first hit live.
        public const int ConsentDenied = 200;            // TPSDKStatus raw 0 (documented "ConsentDenied = 0") + 200
        public const int AccessGranted = 201;            // TPSDKStatus raw 1 + 200 (enum order per SDK Developer Instructions)
        public const int RegVersionBlocked = 202;        // TPSDKStatus raw 2 (VersionBlocked) → 202 via SdkAccess.MapTpsdkStatus (F1/F2)
        public const int NotSignedIn = 203;              // TPSDKStatus raw 3 + 200
        public const int LacerteTaxSetupRequired = 204;  // TPSDKStatus raw 4 + 200

        /// <summary>
        /// Canonical status code → <see cref="StatusInfo"/> table.
        /// Ported from agent 05 §3 (severity + userMessage + remediation columns).
        /// </summary>
        public static readonly IReadOnlyDictionary<int, StatusInfo> StatusTable = new Dictionary<int, StatusInfo>
        {
            [Error] = new StatusInfo(
                "Error",
                Severity.Error,
                "Lacerte returned a generic error with no further detail.",
                "Re-run with LACERTE_DEBUG_WIRE=1 to capture the bridge call args; check Windows Event Viewer for SDK traces."),

            [Success] = new StatusInfo(
                "Success",
                Severity.Success,
                "OK.",
                null),

            [DBFNotAccessable] = new StatusInfo(
                "DBFNotAccessable",
                Severity.Error,
                "The Lacerte data file is missing, locked, or on a path this MCP can't reach.",
                "Confirm LACERTE_DATA_PATH exists and the user account has read/write on it; close the file in Lacerte if open exclusively."),

            [CodeBaseError] = new StatusInfo(
                "CodeBaseError",
                Severity.Error,
                "The Lacerte DBF index is corrupt or unreadable.",
                "Open Lacerte and run File -> Repair Indexes for the affected module/year, then retry."),

            [OutOfIndex] = new StatusInfo(
                "OutOfIndex",
                Severity.Error,
                "The row number passed to a pre-TY21 write doesn't exist in this table.",
                "Re-query the table to refresh row numbers, or switch to the TY21+ UpdateTaxReturn path (keyed by ClientNumber)."),

            [DBNotSupported] = new StatusInfo(
                "DBNotSupported",
                Severity.Error,
                "This DBF table isn't supported for the requested module/year combo.",
                "Check lacerte_list_modules for which tables/modules are actually installed."),

            [NotImplemented] = new StatusInfo(
                "NotImplemented",
                Severity.Error,
                "The SDK doesn't implement this operation yet.",
                "No workaround — file with Intuit; the MCP cannot fix this."),

            [NotExposed] = new StatusInfo(
                "NotExposed",
                Severity.Error,
                "This field exists in the DBF but the SDK refuses to expose it.",
                "Don't reference this field — remove it from the request payload."),

            // Per agent 05 §3: ExposedForRead is "warning" at the table level so the access-map
            // tool doesn't surface isError on a normal access-query answer. Callers escalate
            // to error context-locally when the answer arrives from a data call.
            [ExposedForRead] = new StatusInfo(
                "ExposedForRead",
                Severity.Warning,
                "This field is read-only.",
                "Use lacerte_table_read instead of a write tool for this field."),

            [ExposedForWrite] = new StatusInfo(
                "ExposedForWrite",
                Severity.Warning,
                "This field is write-only.",
                "Don't try to read this field; it's input-only."),

            [ExposedForReadWrite] = new StatusInfo(
                "ExposedForReadWrite",
                Severity.Warning,
                "This field supports both read and write.",
                null),

            [VersionBlocked] = new StatusInfo(
                "VersionBlocked",
                Severity.Error,
                "Your installed Lacerte/SDK build is too old for this operation.",
                "Upgrade Lacerte, or set LACERTE_DEFAULT_TAX_YEAR to a year your build supports."),

            [DuplicateClient] = new StatusInfo(
                "DuplicateClient",
                Severity.Error,
                "A client with that clientId already exists for this tax year/module.",
                "Pick a different clientId, or call lacerte_client_read to load the existing record."),

            [LengthExceeded] = new StatusInfo(
                "LengthExceeded",
                Severity.Error,
                "A field value is longer than Lacerte allows (clientId > 8 chars is the most common cause).",
                "Trim the value; clientId values must be <= 8 alphanumeric characters with no special chars."),

            [TaxModuleMismatch] = new StatusInfo(
                "TaxModuleMismatch",
                Severity.Error,
                "The connection's ReturnType doesn't match the module character of the DBF being addressed.",
                "Call lacerte_set_context again with the correct ReturnType for the module char in the DBF filename."),

            [DetailCreationError] = new StatusInfo(
                "DetailCreationError",
                Severity.Error,
                "Failed to create the per-client detail file (.IDx) for a new client.",
                "Verify disk space and write permission on the datapath; retry lacerte_client_create."),

            // P15-036: DBxError remediations name the offending file via context keys
            // {expectedDbf, dataPath} when the live bridge populates them. The expected
            // filename is DATA<N><ModuleChar><YY>.DBF (e.g. DATA1I24.DBF for Individual TY24).
            // If context.expectedDbf is absent, the throw originated from a path that didn't
            // enrich it (e.g. the sim's old "row not found" path) and the operator should
            // file an issue — DBxError is reserved for real DBF I/O failures from the SDK.
            [DB1Error] = new StatusInfo(
                "DB1Error",
                Severity.Error,
                "A table-specific DBF error occurred (DATA1).",
                "If context.expectedDbf is set, check that file under context.dataPath, then run Lacerte File -> Repair Indexes for the affected module/year. Expected filename is DATA1<moduleChar><YY>.DBF (e.g. DATA1I24.DBF for Individual TY24). If expectedDbf is empty, this is likely a misrouted 'row not found' — file an issue with the wire log timestamp."),

            [DB2Error] = new StatusInfo(
                "DB2Error",
                Severity.Error,
                "A table-specific DBF error occurred (DATA2 — dependents/partners/shareholders).",
                "If context.expectedDbf is set, check that file under context.dataPath, then run Lacerte File -> Repair Indexes for the affected module/year. Expected filename is DATA2<moduleChar><YY>.DBF (e.g. DATA2I24.DBF). If expectedDbf is empty, this is likely a misrouted 'row not found' — file an issue with the wire log timestamp."),

            [DB3Error] = new StatusInfo(
                "DB3Error",
                Severity.Error,
                "A table-specific DBF error occurred (DATA3 — state info).",
                "If context.expectedDbf is set, check that file under context.dataPath, then run Lacerte File -> Repair Indexes for the affected module/year. Expected filename is DATA3<moduleChar><YY>.DBF (e.g. DATA3I24.DBF). If expectedDbf is empty, this is likely a misrouted 'row not found' — file an issue with the wire log timestamp."),

            [DB4Error] = new StatusInfo(
                "DB4Error",
                Severity.Error,
                "A table-specific DBF error occurred (DATA4 — state sub-client info).",
                "If context.expectedDbf is set, check that file under context.dataPath, then run Lacerte File -> Repair Indexes for the affected module/year. Expected filename is DATA4<moduleChar><YY>.DBF (e.g. DATA4I24.DBF). If expectedDbf is empty, this is likely a misrouted 'row not found' — file an issue with the wire log timestamp."),

            [DB5Error] = new StatusInfo(
                "DB5Error",
                Severity.Error,
                "A table-specific DBF error occurred (DATA5 — F4 return status).",
                "If context.expectedDbf is set, check that file under context.dataPath, then run Lacerte File -> Repair Indexes for the affected module/year. Expected filename is DATA5<moduleChar><YY>.DBF (e.g. DATA5I24.DBF). If expectedDbf is empty, this is likely a misrouted 'row not found' — file an issue with the wire log timestamp."),

            [DB6Error] = new StatusInfo(
                "DB6Error",
                Severity.Error,
                "A table-specific DBF error occurred (DATA6).",
                "If context.expectedDbf is set, check that file under context.dataPath, then run Lacerte File -> Repair Indexes for the affected module/year. Expected filename is DATA6<moduleChar><YY>.DBF (e.g. DATA6I24.DBF). If expectedDbf is empty, this is likely a misrouted 'row not found' — file an issue with the wire log timestamp."),

            [DB7Error] = new StatusInfo(
                "DB7Error",
                Severity.Error,
                "A table-specific DBF error occurred (DATA7 — form list).",
                "If context.expectedDbf is set, check that file under context.dataPath, then run Lacerte File -> Repair Indexes for the affected module/year. Expected filename is DATA7<moduleChar><YY>.DBF (e.g. DATA7I24.DBF). If expectedDbf is empty, this is likely a misrouted 'row not found' — file an issue with the wire log timestamp."),

            [DB8Error] = new StatusInfo(
                "DB8Error",
                Severity.Error,
                "A table-specific DBF error occurred (DATA8 — reserved; if this fires, treat as SDK bug).",
                "If context.expectedDbf is set, check that file under context.dataPath, then file an issue with Intuit — DATA8 is reserved and not exposed by current SDK paths. If expectedDbf is empty, this is likely a misrouted error from the MCP layer — file an issue with the wire log timestamp."),

            [InValidClientName] = new StatusInfo(
                "InValidClientName",
                Severity.Error,
                "A token failed validation (clientId character whitelist, single-character module code, or a required name field). Code 24 is reused for three distinct gates — see context.reason and context.field/module for the specific rule that fired.",
                "Read context.reason in the envelope for the gate-specific rule (it is correct everywhere). Common cases: (a) clientId must match ^[A-Z0-9]+$ (uppercase letters and digits only, 1-8 chars — no spaces, no hyphen, no apostrophe; for example `OREILLY`, not `O'Reilly` or `O-Reilly`); (b) module must be a single character in I/C/P/S/F/R/T/N/B; (c) firstName/lastName/emailId required and non-whitespace for lacerte_client_create."),

            [InValidTaxYear] = new StatusInfo(
                "InValidTaxYear",
                Severity.Error,
                "The requested tax year is < 2018 or not installed on this machine.",
                "Set LACERTE_DEFAULT_TAX_YEAR >= 2018, or install the Lacerte module for that year."),

            [FieldNotSupported] = new StatusInfo(
                "FieldNotSupported",
                Severity.Error,
                "The field name doesn't exist in this module/year's schema.",
                "Cross-check lacerte_field_access_map for the valid field list at this year/module."),

            [InValidSubClientID] = new StatusInfo(
                "InValidSubClientID",
                Severity.Error,
                "subClientId must be > 0 for DATA2/DATA4 writes.",
                "Pass a positive integer subClientId identifying the dependent/partner/shareholder row."),

            [InValidStateAbbrev] = new StatusInfo(
                "InValidStateAbbrev",
                Severity.Error,
                "StateAbbrev is required and must be a recognized 2-letter code for DATA3/DATA4 writes.",
                "Pass the 2-letter postal code (e.g. CA, NY); see lacerte_list_modules for supported states."),

            // ---- TPSDKStatus (registration) 200–204 ----
            [ConsentDenied] = new StatusInfo(
                "ConsentDenied",
                Severity.Error,
                "The operator declined consent in the Lacerte registration dialog.",
                "Ask the operator to re-run the shell command `lacerte-mcp register` on the Lacerte box (this is a CLI command, not an MCP tool) and click Accept on the Intuit consent dialog, then restart the MCP server."),

            [AccessGranted] = new StatusInfo(
                "AccessGranted",
                Severity.Success,
                "Lacerte registration succeeded.",
                null),

            [RegVersionBlocked] = new StatusInfo(
                "RegVersionBlocked",
                Severity.Error,
                "Registration is blocked because Lacerte/SDK is below the minimum version.",
                "Ask the operator to upgrade Lacerte to the minimum supported build, then run the shell command `lacerte-mcp register` (CLI, not an MCP tool) and restart the MCP server."),

            [NotSignedIn] = new StatusInfo(
                "NotSignedIn",
                Severity.Error,
                "No active Intuit login, or the 24-hour login window has expired. The one-time consent is still valid so a full re-register is not needed.",
                "Ask the operator to run the shell command `lacerte-mcp login` on the Lacerte box (CLI, not an MCP tool) or open Lacerte and sign in, then restart the MCP server. Fall back to `lacerte-mcp register` only if `login` reports the AppID is unknown."),

            [LacerteTaxSetupRequired] = new StatusInfo(
                "LacerteTaxSetupRequired",
                Severity.Error,
                "Lacerte for the tax year that was asked for isn't installed, or hasn't finished its first-run setup, on this machine.",
                "Install Lacerte for that tax year (2018 or later) and open it once to finish its setup, or sign in for a year that is installed: `lacerte-mcp register --tax-year <yyyy>`, and LACERTE_DEFAULT_TAX_YEAR for the server."),
        };

        /// <summary>
        /// Returns the <see cref="StatusInfo"/> for a numeric status code. Unknown codes return
        /// an <c>Unknown(N)</c> fallback with <see cref="Severity.Error"/>, matching the TS
        /// behavior in agent 05 §2.
        /// </summary>
        public static StatusInfo GetStatusInfo(int code)
        {
            if (StatusTable.TryGetValue(code, out var info))
            {
                return info;
            }

            return new StatusInfo(
                $"Unknown({code})",
                Severity.Error,
                $"Lacerte SDK returned an unrecognized status code ({code}).",
                "Capture the SDK call + arguments and file an issue; verify against the SDK enum headers.");
        }
    }
}
