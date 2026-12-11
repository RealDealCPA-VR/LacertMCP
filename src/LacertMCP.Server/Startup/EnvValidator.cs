using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using LacertMCP.Server.Session;

namespace LacertMCP.Server.Startup
{
    /// <summary>
    /// P15-033 — startup-time validator for <c>LACERTE_*</c> environment
    /// variables. Walks each known variable, emits one warning line per
    /// invalid value (boolean-shaped vars accept only <c>"1"</c>/<c>"0"</c>/empty
    /// per project convention; year vars require a parseable int in
    /// [2018, current+1]; path vars run through
    /// <see cref="PathValidation"/>), then prints a single startup banner
    /// summarising the resolved configuration. Never throws and never
    /// fail-exits — Boundary Invariant #4 (simulation works off-Windows) means
    /// startup must not block on missing platform features. All output goes
    /// to the caller-supplied <see cref="TextWriter"/> (stderr in production),
    /// not stdout — stdout is the MCP JSON-RPC transport.
    /// </summary>
    /// <remarks>
    /// Existence of this validator is a UX safety net: today an operator who
    /// typo'd <c>LACERTE_LIVE=true</c> instead of <c>LACERTE_LIVE=1</c> sees
    /// no signal until the first tool call returns sim-mode data. After
    /// running through <see cref="Validate"/> the operator sees a stderr
    /// warning identifying the typo and the resolved mode banner.
    /// </remarks>
    public static class EnvValidator
    {
        // Strict-on/off env flags — project convention is exact-string "1"
        // means on; everything else means off. We warn when the operator
        // wrote a non-empty value that doesn't match "1" or "0" so common
        // typos like "true"/"yes"/"on" / " 1" / "1 " surface at startup.
        private static readonly string[] BooleanFlags = new[]
        {
            "LACERTE_LIVE",
            "LACERTE_SIMULATION",
            "LACERTE_DEBUG_WIRE",
            "LACERTE_ALLOW_UNC",
            "LACERTE_MCP_FORCE_FILE_STORE",
            "LACERTE_SIM_EXPIRED",
            // R6-30(b): LACERTE_DEBUG_LOG_FULL_RESULTS is a strict-"1" flag
            // (WireLog.cs reads it with == "1"). LACERTE_PARITY_RECORDING was
            // REMOVED from this list — it's a file path, not a boolean
            // (validated separately in CheckParityRecording below).
            "LACERTE_DEBUG_LOG_FULL_RESULTS",
            // FP-2 — live detail-row writes over ODBC; off unless exactly "1".
            "LACERTE_LIVE_DETAIL_WRITES",
            // Live client creates through the SDK; off unless exactly "1"
            // (LacerteSessionManager.SdkCreateEnvVar).
            "LACERTE_ALLOW_SDK_CREATE",
            // Proposal approval model — on only when exactly "1": the direct
            // write tools then refuse real writes and only an approved
            // proposal's commit writes (LacerteSessionManager.RequireApproval).
            "LACERTE_REQUIRE_APPROVAL",
        };

        // R6-30(b): default-ON flags — the feature is enabled unless the value
        // is the exact string "0". Distinct from BooleanFlags because the
        // "treated as disabled" warning text would be wrong here (a garbage
        // value leaves the feature ENABLED). LACERTE_IDEMPOTENCY_PERSIST
        // adopted default-ON/disable-with-0 semantics (see
        // LacerteSessionManager idempotency persistence doc block).
        private static readonly string[] DefaultOnFlags = new[]
        {
            "LACERTE_IDEMPOTENCY_PERSIST",
        };

        // R6-30(c): numeric env vars — when set, the value must be a parseable
        // non-negative integer or the code falls back to its built-in default
        // silently; warn so the typo surfaces at startup. long-ranged because
        // the *_BYTES vars can legitimately exceed Int32.
        private static readonly string[] NonNegativeIntVars = new[]
        {
            "LACERTE_HEARTBEAT_SECONDS",
            "LACERTE_RECENT_LOG_CAPACITY",
            "LACERTE_DEBUG_LOG_MAX_BYTES",
            "LACERTE_DEBUG_LOG_MAX_DIR_BYTES",
            "LACERTE_DEBUG_LOG_RETENTION_DAYS",
            "LACERTE_DEBUG_LOG_RESULT_SAMPLE",
            // Round 7 — seconds the check read may take while Lacerte is open (0 = no check).
            "LACERTE_HELD_CHECK_SECONDS",
        };

        // Bulk-batch caps. The consumers (FieldWriteBulkTools.ResolveMaxBulkEntries /
        // ClientCreateBulkTools.ResolveMaxBulkCreateEntries) honor only an
        // Int32-parseable value > 0 (invariant culture) and silently fall back to
        // the built-in default otherwise — so 0 and > Int32.MaxValue are
        // "ignored", not "unlimited"/"honored". Name → default cap.
        private static readonly KeyValuePair<string, int>[] PositiveInt32Vars = new[]
        {
            new KeyValuePair<string, int>("LACERTE_BULK_WRITE_MAX", 500),
            new KeyValuePair<string, int>("LACERTE_BULK_CREATE_MAX", 100),
            // Round 5 — seconds one live ODBC read may take (LacerteSessionManager.LiveReadTimeout).
            new KeyValuePair<string, int>("LACERTE_READ_TIMEOUT_SECONDS", 120),
            // Round 8 — hours an idle MCP HTTP connection is kept (McpHttpSessions.IdleTimeout).
            new KeyValuePair<string, int>("LACERTE_HTTP_SESSION_IDLE_HOURS", 24),
        };

        /// <summary>
        /// Validate the process env (or the supplied dictionary) and write a
        /// startup banner. Returns the resolved <see cref="SessionMode"/> so
        /// the caller can correlate with the host build.
        /// </summary>
        /// <param name="stderr">Where to write warnings and the banner. Pass
        /// <see cref="Console.Error"/> in production.</param>
        /// <param name="env">Env-var lookup. Null reads the process env.</param>
        public static SessionMode Validate(TextWriter stderr, IDictionary<string, string?>? env = null)
        {
            if (stderr == null) throw new ArgumentNullException(nameof(stderr));
            var resolved = env ?? ReadProcessEnv();

            foreach (var flag in BooleanFlags)
            {
                CheckBooleanFlag(stderr, resolved, flag);
            }
            foreach (var flag in DefaultOnFlags)
            {
                CheckDefaultOnFlag(stderr, resolved, flag);
            }
            foreach (var name in NonNegativeIntVars)
            {
                CheckNonNegativeInt(stderr, resolved, name);
            }
            foreach (var kv in PositiveInt32Vars)
            {
                CheckPositiveInt32(stderr, resolved, kv.Key, kv.Value);
            }

            CheckDefaultTaxYear(stderr, resolved);
            CheckLogLevel(stderr, resolved);
            CheckDataRoot(stderr, resolved);
            CheckDebugLogPath(stderr, resolved);
            CheckParityRecording(stderr, resolved);
            CheckDetailSnapshotDir(stderr, resolved);

            return WriteBanner(stderr, resolved);
        }

        private static void CheckBooleanFlag(TextWriter stderr, IDictionary<string, string?> env, string name)
        {
            var raw = Get(env, name);
            if (raw == null) return;            // unset is fine
            if (raw.Length == 0) return;        // explicit empty is fine
            if (raw == "1" || raw == "0") return; // canonical
            // Anything else (incl. whitespace-padded "1 " / lower-cased "true")
            // is "treated as disabled" per the project's strict-equality
            // ReadEnvFlag in LacerteSessionManager.
            stderr.WriteLine(
                $"[startup] {name}='{raw}' is not '1' — treated as disabled (this server uses strict '1'-means-on semantics; common alternatives like 'true'/'yes'/'on' do NOT enable it).");
        }

        /// <summary>
        /// R6-30(b): default-ON flag check. The feature is enabled unless the
        /// value is the exact string <c>"0"</c>; unset/empty/<c>"1"</c> are all
        /// fine. Anything else (e.g. <c>"false"</c>/<c>"off"</c>) does NOT
        /// disable the feature, which is the opposite of what the operator
        /// likely intended — warn loudly.
        /// </summary>
        private static void CheckDefaultOnFlag(TextWriter stderr, IDictionary<string, string?> env, string name)
        {
            var raw = Get(env, name);
            if (raw == null) return;            // unset = default ON
            if (raw.Length == 0) return;        // explicit empty = default ON
            if (raw == "1" || raw == "0") return; // canonical
            stderr.WriteLine(
                $"[startup] {name}='{raw}' is not '0' or '1' — this flag defaults to ON and is disabled only by the exact string '0'; the value '{raw}' leaves it ENABLED (common alternatives like 'false'/'off'/'no' do NOT disable it).");
        }

        /// <summary>
        /// R6-30(c): numeric env var check — when set but not a parseable
        /// non-negative integer, the reading code silently falls back to its
        /// built-in default; warn so the typo is visible at startup.
        /// </summary>
        private static void CheckNonNegativeInt(TextWriter stderr, IDictionary<string, string?> env, string name)
        {
            var raw = Get(env, name);
            if (string.IsNullOrEmpty(raw)) return;
            if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value < 0)
            {
                stderr.WriteLine(
                    $"[startup] {name}='{raw}' is not a non-negative integer — the value will not be honored as written (the reading code falls back to its built-in default or disables the feature).");
            }
        }

        /// <summary>
        /// Bulk-cap check mirroring the consumers exactly: honored only when
        /// <c>int.TryParse(raw, Integer, Invariant)</c> succeeds AND the value is
        /// &gt; 0. Anything else (non-numeric, 0, negative, &gt; Int32.MaxValue)
        /// is ignored and the default cap applies.
        /// </summary>
        private static void CheckPositiveInt32(TextWriter stderr, IDictionary<string, string?> env, string name, int defaultCap)
        {
            var raw = Get(env, name);
            if (string.IsNullOrEmpty(raw)) return;
            if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0)
            {
                return;
            }
            stderr.WriteLine(
                $"[startup] {name}='{raw}' is not a positive integer in [1, {int.MaxValue}] — ignored; the default cap of {defaultCap} applies.");
        }

        /// <summary>
        /// <c>LACERTE_LOG_LEVEL</c> — <see cref="LogLevelEnv.Parse"/> silently falls
        /// back to <see cref="LogLevelEnv.Default"/> for anything it doesn't
        /// recognize, and the value is NOT echoed in the startup banner, so warn
        /// here. Accepted: Trace | Debug | Information | Warning | Error |
        /// Critical | None (case-insensitive; numeric values rejected).
        /// </summary>
        private static void CheckLogLevel(TextWriter stderr, IDictionary<string, string?> env)
        {
            var raw = Get(env, LogLevelEnv.EnvName);
            if (string.IsNullOrWhiteSpace(raw)) return;
            var parsed = LogLevelEnv.Parse(raw);
            // Parse returns Default for unrecognized input; distinguish that from
            // an explicit "Information".
            if (parsed != LogLevelEnv.Default) return;
            if (string.Equals(raw!.Trim(), LogLevelEnv.Default.ToString(), StringComparison.OrdinalIgnoreCase)) return;
            stderr.WriteLine(
                $"[startup] {LogLevelEnv.EnvName}='{raw}' is not a recognized log level — ignored; using {LogLevelEnv.Default}. Accepted: Trace, Debug, Information, Warning, Error, Critical, None.");
        }

        /// <summary>
        /// R6-30(a): <c>LACERTE_PARITY_RECORDING</c> is a PATH to a parity
        /// recording file (see Tests/Parity/BothModes.cs), not a boolean —
        /// the old boolean check warned "'&lt;path&gt;' is not '1'" on every
        /// documented usage. Validate instead that the file exists when set.
        /// </summary>
        private static void CheckParityRecording(TextWriter stderr, IDictionary<string, string?> env)
        {
            var raw = Get(env, "LACERTE_PARITY_RECORDING");
            if (string.IsNullOrEmpty(raw)) return;
            try
            {
                if (!File.Exists(raw))
                {
                    stderr.WriteLine(
                        $"[startup] LACERTE_PARITY_RECORDING='{raw}' does not exist on disk — parity replay tests will not find the recording (this variable is a file path, not a 0/1 flag).");
                }
            }
            catch (Exception ex)
            {
                stderr.WriteLine(
                    $"[startup] LACERTE_PARITY_RECORDING='{raw}' is malformed ({ex.GetType().Name}) — ignored.");
            }
        }

        private static void CheckDefaultTaxYear(TextWriter stderr, IDictionary<string, string?> env)
        {
            var raw = Get(env, "LACERTE_DEFAULT_TAX_YEAR");
            if (string.IsNullOrEmpty(raw)) return;
            if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var year))
            {
                stderr.WriteLine($"[startup] LACERTE_DEFAULT_TAX_YEAR='{raw}' is not an integer — ignored.");
                return;
            }
            var maxYear = DateTime.UtcNow.Year + 1;
            if (year < 2018 || year > maxYear)
            {
                stderr.WriteLine($"[startup] LACERTE_DEFAULT_TAX_YEAR={year} is outside [2018, {maxYear}] — ignored.");
            }
        }

        private static void CheckDataRoot(TextWriter stderr, IDictionary<string, string?> env)
        {
            var all = Get(env, "LACERTE_DATA_ROOT");
            if (string.IsNullOrEmpty(all)) return;
            // Round 6: one or more folders, `;`-separated. A share that isn't
            // connected yet at logon is reported here and by /healthz.
            foreach (var raw in Session.DataRoots.Split(all))
            {
                try
                {
                    var canonical = Path.GetFullPath(raw);
                    if (!Directory.Exists(canonical))
                    {
                        stderr.WriteLine(
                            $"[startup] LACERTE_DATA_ROOT folder '{raw}' resolves to '{canonical}' which does not exist on disk (or can't be opened yet) — set-context calls under it will fail until it can be opened.");
                    }
                }
                catch (Exception ex)
                {
                    stderr.WriteLine($"[startup] LACERTE_DATA_ROOT folder '{raw}' is malformed ({ex.GetType().Name}) — ignored.");
                }
            }
        }

        private static void CheckDebugLogPath(TextWriter stderr, IDictionary<string, string?> env)
        {
            var raw = Get(env, "LACERTE_DEBUG_LOG_PATH");
            if (string.IsNullOrEmpty(raw)) return;
            // Only warn when debug-wire is actually enabled — otherwise the
            // path is moot and surfacing a warning would be noise.
            var wireEnabled = Get(env, "LACERTE_DEBUG_WIRE") == "1";
            if (!wireEnabled) return;
            var canonical = PathValidation.ValidateLogDir(raw, env);
            if (canonical == null)
            {
                stderr.WriteLine(
                    $"[startup] LACERTE_DEBUG_LOG_PATH='{raw}' rejected (not under USERPROFILE/TEMP/LACERTE_DATA_ROOT, malformed, or UNC without LACERTE_ALLOW_UNC=1) — wire log will write to the default location.");
            }
        }

        /// <summary>
        /// FP-2 — <c>LACERTE_DETAIL_SNAPSHOT_DIR</c> (where the pre-write backups
        /// of a client's detail rows go) must be an absolute path; anything
        /// else is ignored by the session in favor of
        /// <c>%APPDATA%\lacerte-mcp\detail-snapshots</c>.
        /// </summary>
        private static void CheckDetailSnapshotDir(TextWriter stderr, IDictionary<string, string?> env)
        {
            var raw = Get(env, "LACERTE_DETAIL_SNAPSHOT_DIR");
            if (string.IsNullOrEmpty(raw)) return;
            bool rooted;
            try { rooted = LacertMCP.Server.Session.LacerteSessionManager.IsFullyQualifiedPath(raw!.Trim()); }
            catch (ArgumentException) { rooted = false; }
            if (!rooted)
            {
                stderr.WriteLine(
                    $"[startup] LACERTE_DETAIL_SNAPSHOT_DIR='{raw}' is not an absolute path — ignored (detail-row backups go to %APPDATA%\\lacerte-mcp\\detail-snapshots).");
            }
        }

        private static SessionMode WriteBanner(TextWriter stderr, IDictionary<string, string?> env)
        {
            var sim = Get(env, "LACERTE_SIMULATION") == "1";
            var live = Get(env, "LACERTE_LIVE") == "1";
            var onWindows = Environment.OSVersion.Platform == PlatformID.Win32NT;
            var mode = (!sim && live && onWindows) ? SessionMode.Live : SessionMode.Simulation;

            var dataRoot = Get(env, "LACERTE_DATA_ROOT");
            // R7-21 — show the EFFECTIVE value. An invalid value is ignored by
            // the session manager (and warned about above), so echoing the raw
            // string ("defaultTaxYear=abc") contradicted the "ignored" line.
            var rawTaxYear = Get(env, "LACERTE_DEFAULT_TAX_YEAR");
            string? defaultTaxYear = rawTaxYear;
            if (!string.IsNullOrEmpty(rawTaxYear))
            {
                bool valid = int.TryParse(rawTaxYear, NumberStyles.Integer, CultureInfo.InvariantCulture, out var y)
                    && y >= 2018 && y <= DateTime.UtcNow.Year + 1;
                defaultTaxYear = valid ? y.ToString(CultureInfo.InvariantCulture) : "<ignored>";
            }
            var debugWire = Get(env, "LACERTE_DEBUG_WIRE") == "1";
            var logPath = Get(env, "LACERTE_DEBUG_LOG_PATH");
            var asmVersion = SafeAssemblyVersion();

            var liveDetailWrites = Get(env, "LACERTE_LIVE_DETAIL_WRITES") == "1";
            var requireApproval = Get(env, "LACERTE_REQUIRE_APPROVAL") == "1";
            var sdkCreate = Get(env, "LACERTE_ALLOW_SDK_CREATE") == "1";

            var settings = $"LacertMCP {asmVersion} mode={mode.ToString().ToLowerInvariant()} dataRoot={Nz(dataRoot)} defaultTaxYear={Nz(defaultTaxYear)} debugWire={(debugWire ? "on" : "off")} debugLogPath={Nz(logPath)} liveDetailWrites={(liveDetailWrites ? "on" : "off")} requireApproval={(requireApproval ? "on" : "off")} sdkCreate={(sdkCreate ? "on" : "off")}";
            StartupSettings = settings;
            stderr.WriteLine("[startup] " + settings);
            return mode;
        }

        /// <summary>
        /// Round 9 — the startup banner's settings ("LacertMCP v… mode=live …
        /// liveDetailWrites=on requireApproval=off sdkCreate=off"), from the last
        /// <see cref="Validate"/>. The always-on server runs hidden, so stderr goes
        /// nowhere: it also writes this to the activity log ("Lacerte MCP started")
        /// and to server-run.json ("settings").
        /// </summary>
        public static string? StartupSettings { get; private set; }

        private static string Nz(string? s) => string.IsNullOrEmpty(s) ? "<unset>" : s!;

        private static string SafeAssemblyVersion()
        {
            try
            {
                var asm = typeof(EnvValidator).Assembly;
                // InformationalVersion captures the SemVer + commit suffix set
                // by Directory.Build.props (P14-040). Fall back to FileVersion
                // then "unknown" if attributes aren't populated (test builds).
                var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                if (!string.IsNullOrEmpty(info)) return info!;
                var file = asm.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
                if (!string.IsNullOrEmpty(file)) return file!;
                return "unknown";
            }
            catch
            {
                return "unknown";
            }
        }

        private static string? Get(IDictionary<string, string?> env, string name)
            => env.TryGetValue(name, out var v) ? v : null;

        private static IDictionary<string, string?> ReadProcessEnv()
        {
            var dict = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            var raw = Environment.GetEnvironmentVariables();
            foreach (DictionaryEntry kv in raw)
            {
                if (kv.Key is string k)
                {
                    dict[k] = kv.Value?.ToString();
                }
            }
            return dict;
        }
    }
}
