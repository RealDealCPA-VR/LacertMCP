using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LacertMCP.Server.Bridge;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Logging;
using LacertMCP.Server.Odbc;
using LacertMCP.Server.Resilience;
using LacertMCP.Server.Schema;

namespace LacertMCP.Server.Session
{
    /// <summary>
    /// The chokepoint between tools and the wire. One per process (singleton in
    /// DI). Owns:
    /// <list type="bullet">
    ///   <item><description>Registration + 24h auth lifecycle (sim path: instant; live path: COM/bridge — Phase 9).</description></item>
    ///   <item><description><see cref="SessionContext"/> — datapath/year/module/readOnly.</description></item>
    ///   <item><description>TY21+ branching via <see cref="CanUseNewApis"/> (cached per <c>(year, module)</c>).</description></item>
    ///   <item><description>Read-only gate (synthetic 9001) — fires SYNCHRONOUSLY before any await on every write.</description></item>
    ///   <item><description>Idempotency cache (synthetic 9102 on conflict) — SHA-256 payload fingerprint per agent 07 §9.</description></item>
    ///   <item><description>Dry-run primitives — snapshot/execute/restore in <c>finally</c>.</description></item>
    /// </list>
    ///
    /// <para>
    /// Mode is resolved once in the constructor and immutable for process
    /// lifetime: <c>(LACERTE_SIMULATION != "1") AND (LACERTE_LIVE == "1") AND
    /// Win32NT → Live; else Simulation</c>. See <c>ARCHITECTURE.md</c>
    /// "Operating Modes" and agent 02 §5 "Session caching".
    /// </para>
    ///
    /// <para>
    /// In simulation mode the manager owns a <see cref="SimulationStore"/>; in
    /// live mode it would hold a bridge + ODBC client (Phase 9 — currently
    /// throws <see cref="SyntheticStatusCodes.BridgeUnavailable"/> from any
    /// wire call).
    /// </para>
    /// </summary>
    public sealed partial class LacerteSessionManager : IDisposable
    {
        // ----- Mode + dependencies -----------------------------------------

        public SessionMode Mode { get; }

        // Sim backend. Null in live mode (Phase 9 wires live bridge + odbc).
        private readonly SimulationStore? _sim;

        // Live-mode wiring. Constructed only in Live; null in Sim. Phase 9
        // task #67: every chokepoint that has a `_bridge != null` branch
        // routes through it; `_bridge == null` falls back to the legacy
        // BridgeUnavailable throw so non-Windows hosts still get a clean
        // structured error instead of a NullReferenceException.
        private readonly ILacerteBridge? _bridge;

        // Phase 4 task #39 — constructed lazily on first ODBC read with the
        // active DSN connection string; null until then. Typed (not object?)
        // so a future contributor can't accidentally route around the proper
        // reader. See ARCHITECTURE.md "Module Boundaries" for the read path.
#pragma warning disable CS0649 // assigned in Phase 4 wire-up; null sentinel for now
        private LacerteDsnReader? _odbc;
#pragma warning restore CS0649

        // ----- Auth lifecycle ----------------------------------------------

        public bool IsRegistered { get; private set; }
        public DateTimeOffset? RegisteredAt { get; private set; }
        public DateTimeOffset? ExpiresAt { get; private set; }

        // P16-013 — single source-of-truth for the default AppName so the
        // server fallback can't drift from the CLI default (which is
        // hard-coded to the same literal in Cli/Commands/RegisterCommand.cs
        // and Cli/Commands/LoginCommand.cs). Three-way drift between the
        // server fallback ("Lacerte MCP"), CLI default ("Operator Lacerte
        // MCP"), and the README env-table default ("LacerteMCP") used to
        // leave operators with opaque NotSignedIn failures when the env var
        // was unset; the persisted Intuit consent record is tied to the
        // AppName, so the SDK identity tuple must agree across all three.
        internal const string DefaultAppName = "Operator Lacerte MCP";

        // P16-039 — read-path stateAbbrev filter shape gate. Mirrors the
        // write-side regex in DetailsTools._rxStateAbbrev so the same
        // operator-friendly rejection fires whether the input came in via
        // lacerte_detail_write or via the read tools (lacerte_table_read,
        // lacerte_state_read, lacerte_state_subclient_read). Without this
        // the read path used to silently match nothing on lowercase /
        // trailing-whitespace / full-state-name input and return
        // {count: 0} which is indistinguishable from "no rows match" —
        // a real footgun the LLM cannot self-correct from.
        private static readonly Regex _rxStateAbbr = new Regex(
            @"^[A-Z]{2}\z",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly string? _appName;

        // P15-004 — LACERTE_DEFAULT_TAX_YEAR parsed once at construction.
        // Preferred over DateTimeOffset.UtcNow.Year at every fallback site so
        // a Lacerte install pinned to TY24 doesn't silently file 2026 returns
        // once the calendar rolls. Validated >= 2018 + <= year ceiling in
        // the ctor; R7-21 — out-of-range / non-integer values are ignored
        // (null), matching EnvValidator's "ignored" warning.
        private readonly int? _defaultTaxYear;

        /// <summary>
        /// P15-004 — exposed for SessionStatus + the SessionTools layer so
        /// `lacerte_set_context` can use it as the fallback when `taxYear`
        /// is omitted. Null when LACERTE_DEFAULT_TAX_YEAR is unset.
        /// </summary>
        public int? DefaultTaxYear => _defaultTaxYear;

        // LACERTE_DATA_ROOT as configured (null = C:\Lacerte): where the
        // sign-in looks for the newest installed Lacerte year when no year is
        // configured (TaxYearDefault).
        private string? _dataRoot;

        /// <summary>
        /// The most recent sign-in attempt: which tax year(s) the SDK was asked
        /// for, where that choice came from, and the status. Null before the
        /// first attempt. Lets a "Lacerte setup required" answer say which year
        /// it was about.
        /// </summary>
        public TaxYearSignIn? LastSignIn { get; private set; }

        /// <summary>
        /// The tax year Lacerte is signed in for: the last sign-in's year, or,
        /// before any sign-in has finished, the year the next one will ask for
        /// (the same <see cref="TaxYearDefault"/> rule as <see cref="Register"/>
        /// and the CLI). The health check uses it to pick the year's data
        /// component; with no year it used to pick the newest registered one
        /// (2026 on the PC, where only 2024 and 2025 are installed).
        /// </summary>
        public int SignInTaxYear(DateTime utcNow)
        {
            var last = LastSignIn;
            if (last != null) return last.Year;
            return TaxYearDefault.Resolve(
                Context?.Year, "the active session context",
                _defaultTaxYear?.ToString(CultureInfo.InvariantCulture), _dataRoot, utcNow).Year;
        }

        // P15-030 — populated when mode resolution suppressed an operator's
        // preference (both LACERTE_LIVE=1 + LACERTE_SIMULATION=1, OR
        // LACERTE_LIVE=1 off-Windows). Null when the resolution was
        // unambiguous. Surfaced via SessionStatus + the doctor mode probe.
        private readonly string? _modeResolutionReason;

        /// <summary>P15-030 — see <see cref="_modeResolutionReason"/>.</summary>
        public string? ModeResolutionReason => _modeResolutionReason;

        // P15-077 — testable injection point for the current-calendar-year
        // ceiling so unit tests can pin the upper bound without flapping in
        // future calendar years. Production uses DateTime.Today.Year.
        internal Func<int> TodayYearProvider { get; set; } = () => DateTime.Today.Year;

        // ----- Context + per-(year,module) caches --------------------------

        private SessionContext? _globalContext;

        /// <summary>
        /// The active (dataPath, taxYear, module) tuple. Under the stdio
        /// transport there is one per process. Under the HTTP transport every
        /// MCP connection runs inside its own <see cref="SessionScope"/>, so
        /// agent A's lacerte_set_context can never redirect agent B's writes.
        /// </summary>
        public SessionContext? Context
        {
            get => SessionScope.Current is { } scope ? scope.Context
                : SessionScope.Required ? null : _globalContext;
            private set
            {
                if (SessionScope.Current is { } scope) scope.Context = value;
                else if (SessionScope.Required)
                {
                    // HTTP mode with no connection scope: never fall back to a
                    // context every device would share (see SessionScope.Required).
                    throw new LacerteSDKError(SyntheticStatusCodes.InternalServerError,
                        new Dictionary<string, object?>
                        {
                            ["reason"] = "This request arrived without its connection scope, so no context can be set. Reconnect the agent.",
                        });
                }
                else _globalContext = value;
            }
        }

        // Cached CanUseNewApis answers keyed by (year, module). Mirrors the
        // QB MCP host-info-cache pattern (lazy + per-process).
        private readonly ConcurrentDictionary<(int Year, char Module), bool> _newApisCache =
            new ConcurrentDictionary<(int, char), bool>();

        // F14 — cached EditionInfo. Probed lazily on first SessionStatus() call
        // via EnsureEditionProbed(); never re-probed for the lifetime of the
        // process. In sim mode the probe returns sentinel values; in live mode
        // the probe surfaces the (edition, build, sdkVersion) triple from the
        // bridge. Same one-shot-per-process pattern as _newApisCache.
        private EditionInfo? _edition;
        private readonly object _editionLock = new object();

        // ----- Idempotency cache (per agent 07 §9) -------------------------

        private readonly ConcurrentDictionary<string, IdempotencyCacheEntry> _idempotencyCache =
            new ConcurrentDictionary<string, IdempotencyCacheEntry>();

        // P17-004 — persist the idempotency cache to disk so process restart
        // (MCP host restart, Claude Desktop reload, OS update reboot
        // mid-batch) doesn't silently un-fingerprint prior writes and
        // cause a retry of an already-applied write to re-execute against
        // the live SDK. Detail writes APPEND by default (replaceIndex is
        // sim-only per P17-001), so a post-restart retry of
        // lacerte_detail_write without replaceIndex produces a duplicate
        // row.
        //
        // Persistence sites: written on every successful StoreIdempotent;
        // loaded once at construction. Disable by setting
        // LACERTE_IDEMPOTENCY_PERSIST=0 (e.g., for test isolation or for
        // operators who want strict ephemeral semantics). TTL semantics
        // are preserved on load — entries older than IdempotencyTtl
        // (24h) are dropped, matching what the runtime EvictIdempotencyEntry
        // path would have done.
        //
        // The Result column on IdempotencyCacheEntry is `object?` — in
        // practice it's either `int` (WriteField/WriteDetail TAPIStatus)
        // or `CreateClientResult` (record). Persistence stores a small
        // type discriminator ("int" / "create-client") so the load can
        // rehydrate the right runtime type; entries whose discriminator
        // is unknown (future result-types from new chokepoints) are
        // skipped on load rather than throwing — a cold-start miss for
        // those keys, never a deserialization-poisoning crash.
        private readonly bool _idempotencyPersistEnabled;
        private readonly string? _idempotencyCachePath;

        // Single-flight gate so concurrent StoreIdempotent calls don't each
        // launch a fresh disk write. 0 = idle, 1 = persist in progress.
        // Losers of the CompareExchange race skip the write; the next
        // successful Store after the in-flight one finishes will pick up
        // any missed entries because we always serialize the full cache.
        private int _persistingIdempotency;
        // R7-04 — set by every persist request; cleared by the persisting
        // thread at the top of each pass. See PersistIdempotencyCacheToDisk.
        private int _persistRequested;

        // Per-key semaphores to serialize concurrent same-key writes so the
        // TryReplay → execute → StoreIdempotent triple is atomic per key.
        // Without this, two concurrent identical writes both miss the cache
        // and both execute, defeating the idempotency contract.
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _idempotencyLocks =
            new ConcurrentDictionary<string, SemaphoreSlim>();

        // P18-032 — per-key acquire-timestamp tracker for lacerte_active_locks.
        // Stamped AFTER WaitAsync wins (so the value reflects acquisition
        // time, not enqueue time) and cleared in the finally block before
        // Release. ConcurrentDictionary so the observation snapshot never
        // blocks the write path.
        private readonly ConcurrentDictionary<string, long> _idempotencyLockHeldSince =
            new ConcurrentDictionary<string, long>();

        // P18-026 / P18-030 — monotonic high-water mark on the idempotency
        // cache size. Updated after every successful Store; survives evictions
        // (so the LLM can ask "has this cache ever sat near the cap?" even
        // after pressure eased). Atomic via Interlocked.Exchange.
        private long _idempotencyPeakCount;

        // P14-013/P14-064 — bound the cache so a long-running session can't
        // leak idempotency entries forever. TTL matches the 24h Intuit auth
        // window (entries created before re-auth are semantically stale).
        // Eviction is opportunistic — checked on TryReplay (expired entries
        // treated as miss + removed) and StoreIdempotent (over-cap → prune
        // expired entries + drop oldest by CreatedAt).
        // P15-062 — internal const so tests can pin the cap via the same
        // symbol production uses, no reflection needed.
        internal const int IdempotencyCacheMaxEntries = 10_000;
        internal static readonly TimeSpan IdempotencyTtl = TimeSpan.FromHours(24);

        // P15-041 — batch-evict roughly 10% of the cap once we cross the
        // line, so the O(n log n) OrderBy sort cost is paid once every
        // ~1024 writes instead of on every write at steady-state-at-cap.
        private const int IdempotencyEvictionBatchSize = 1024;

        // P15-041 — single-flight gate so concurrent writers at the cap
        // don't each independently sort + evict. 0 = idle, 1 = an eviction
        // pass is in progress. Losers of the CompareExchange race simply
        // skip the eviction; if still over cap next time they get a turn.
        private int _evictingIdempotency;

        // P18 — per-(clientNumber) write serialization. The idempotency
        // semaphore at ExecuteWithIdempotencyLock only serializes callers
        // sharing the SAME idempotencyKey; two different keys (or two
        // null-key callers) hitting the same client interleave the
        // capture → write → undo triple inside Apply*WithUndo and
        // corrupt the underlying row (replaceIndex restore writes a stale
        // prior over a fresh in-flight write) or the underlying list
        // (append-undo blindly trims Count-1 instead of identifying the
        // appended row). The fix wraps the entire dry-run pipeline in
        // a per-client lock so capture/write/undo runs atomically per
        // client; the inner lock(list) inside Apply*WithUndo stays as
        // defense-in-depth for any future direct-helper caller.
        //
        // The map is bounded opportunistically (entries are cheap monitors
        // and the operator profile is one box) — eviction lives with
        // module disposal in Phase 9 if it ever matters; for now the
        // worst case is a long-lived map keyed by every ClientNumber the
        // operator's tax-pro flow ever touched, which is bounded by the
        // operator's client roster (low thousands).
        //
        // R6-24 — keyed OrdinalIgnoreCase to match every client map in
        // ModuleStore (Clients/Statuses/Displays/Forms/Details are all
        // OrdinalIgnoreCase). With Ordinal, "brow" and "BROW" resolved to
        // DIFFERENT monitors while mutating the SAME underlying rows,
        // silently voiding the P18 per-client write serialization.
        private readonly ConcurrentDictionary<string, object> _clientWriteLocks =
            new ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        private object GetClientWriteLock(string clientNumber)
            => _clientWriteLocks.GetOrAdd(clientNumber, _ => new object());

        // R7-10 / R7-35 — simulation visibility gate. EXCLUSIVE (write) for
        // sim client creation and every sim dry-run (field / detail /
        // create), SHARED (read) for every sim read core (ListClients,
        // ReadClient, ReadTable, ReadDetail, ReadEFStatus). So (a) the
        // duplicate-ClientId check and the mint are atomic, and (b) no read
        // can observe a dry-run's write→undo window (phantom client, in-flight
        // field value, phantom detail row). Real field/detail writes do NOT
        // take it — they only need the per-client lock.
        // Lock order: _simGate → client write lock → lock(list).
        // ReaderWriterLockSlim is thread-affine: enter/exit only around
        // synchronous bodies (never across an await).
        private readonly ReaderWriterLockSlim _simGate =
            new ReaderWriterLockSlim(LockRecursionPolicy.SupportsRecursion);

        private T UnderSimRead<T>(Func<T> body)
        {
            _simGate.EnterReadLock();
            try { return body(); }
            finally { _simGate.ExitReadLock(); }
        }

        private T UnderSimWrite<T>(Func<T> body)
        {
            _simGate.EnterWriteLock();
            try { return body(); }
            finally { _simGate.ExitWriteLock(); }
        }

        // ===================================================================
        // Construction
        // ===================================================================

        /// <summary>
        /// Resolves mode from <paramref name="env"/> (default: process env). In
        /// sim mode constructs a fresh <see cref="SimulationStore"/>. In live
        /// mode leaves bridge/odbc fields null pending Phase 9 wiring; wire
        /// calls will throw <see cref="SyntheticStatusCodes.BridgeUnavailable"/>.
        /// </summary>
        public LacerteSessionManager(IDictionary<string, string?>? env = null)
        {
            var resolved = env ?? ReadProcessEnv();

            var sim = ReadEnvFlag(resolved, "LACERTE_SIMULATION");
            var live = ReadEnvFlag(resolved, "LACERTE_LIVE");
            var onWindows = Environment.OSVersion.Platform == PlatformID.Win32NT;

            Mode = (!sim && live && onWindows) ? SessionMode.Live : SessionMode.Simulation;

            // P15-030 — capture a human-readable reason if the operator's
            // env preferred Live but mode resolution overrode it. Surfaces
            // through SessionStatus and the doctor "Mode resolution" probe
            // so a silent fallback to Sim no longer hides behind canned
            // "ListClients returned seed data".
            if (live && sim)
            {
                _modeResolutionReason =
                    "both LACERTE_LIVE=1 and LACERTE_SIMULATION=1 set — LACERTE_SIMULATION won";
            }
            else if (live && !onWindows)
            {
                _modeResolutionReason =
                    "LACERTE_LIVE=1 requested but not on Windows — fell back to Simulation";
            }
            else
            {
                _modeResolutionReason = null;
            }

            // P15-030 — emit ONE WireLog line at construction for the
            // operator-friendly forensic trail. WireLog.RecordSync is a
            // near-zero-cost passthrough when LACERTE_DEBUG_WIRE is unset.
            if (_modeResolutionReason != null)
            {
                try
                {
                    WireLog.RecordSync<bool>("ModeResolution",
                        new
                        {
                            resolved = Mode.ToString(),
                            liveRequested = live,
                            simRequested = sim,
                            onWindows,
                            reason = _modeResolutionReason,
                        },
                        () => true);
                }
                catch { /* logging is best-effort; never poison construction */ }
            }

            _appName = TryGet(resolved, "LACERTE_APP_NAME");
            // FP-2 — LACERTE_LIVE_DETAIL_WRITES + backup directory.
            InitLiveDetailWriteSettings(resolved);
            // LACERTE_ALLOW_SDK_CREATE — live SDK creates are off unless exactly "1".
            SdkCreateAllowed = string.Equals(TryGet(resolved, SdkCreateEnvVar), "1", StringComparison.Ordinal);
            // Proposal approval model — LACERTE_REQUIRE_APPROVAL=1 makes the
            // direct write tools refuse real writes (only an approved
            // proposal's commit writes). Default off.
            RequireApproval = string.Equals(TryGet(resolved, RequireApprovalEnvVar), "1", StringComparison.Ordinal);

            // P15-004 — parse LACERTE_DEFAULT_TAX_YEAR once at startup.
            // Fail-loud on bad input (per Boundary Invariant: config errors
            // surface at construction, not at first tool call). Floor 2018
            // matches the SDK floor at TaxYearTooOld. Unset → null →
            // calendar-year fallback at every site that needed UtcNow.Year
            // before. The README + .env.example have advertised this env var
            // since Phase-1 docs; before P15-004 the code never read it.
            // R7-21 — an invalid value is IGNORED (treated as unset), matching
            // what EnvValidator tells the operator on stderr ("… — ignored").
            // The old fail-loud throw ran inside the DI singleton that
            // HeartbeatWriter resolves at host start, so a typo killed the
            // server before the MCP handshake (the client just saw a dead
            // process) right after being told the value was ignored. The
            // range now also has the same ceiling as SetContext / the
            // validator ([2018, UtcNow.Year + 1]) — 2099 used to be accepted
            // here while the validator said it was ignored.
            _dataRoot = TryGet(resolved, TaxYearDefault.DataRootEnvVar);
            var rawYear = TryGet(resolved, "LACERTE_DEFAULT_TAX_YEAR");
            if (!string.IsNullOrEmpty(rawYear)
                && int.TryParse(rawYear, NumberStyles.Integer, CultureInfo.InvariantCulture, out var y)
                && y >= 2018
                && y <= DateTime.UtcNow.Year + 1)
            {
                _defaultTaxYear = y;
            }

            if (Mode == SessionMode.Simulation)
            {
                // Sim backend honors LACERTE_SIM_EXPIRED via its own env read.
                _sim = new SimulationStore();
                _bridge = null;
            }
            else
            {
                // Phase 9 task #67 — wire up the COM bridge. The constructor
                // is intentionally cheap: it does NOT call Register() (that's
                // Boundary Invariant #8 — Register happens once, but via the
                // explicit Register() method below, not in the ctor). On
                // non-Windows OR when the SDK ProgID isn't registered, the
                // bridge holds a null COM ref and every wire call throws
                // BridgeUnavailable (9201) with a remediation message.
                //
                // Live verification deferred to Windows + Lacerte box.
                _bridge = new LacerteAccessClient();
            }

            // P17-004 / R6-26 — wire up idempotency cache persistence.
            // Default ON (persistence protects against duplicate tax-return
            // writes across host restarts — the safer posture is the
            // default); disable with LACERTE_IDEMPOTENCY_PERSIST=0. The
            // doc-block at the persistence section below and HANDOFF.md
            // always documented default-on; the code shipped opt-in by
            // mistake (R6-26) — the code now matches the documented intent.
            // LACERTE_IDEMPOTENCY_PERSIST_PATH overrides the storage
            // location (default: %APPDATA%/lacerte-mcp/idempotency-cache.json
            // on Windows, $XDG_CONFIG_HOME/lacerte-mcp/idempotency-cache.json
            // or ~/.config/lacerte-mcp/idempotency-cache.json on POSIX).
            // See ResolveIdempotencyPersistEnabled for the hermetic-env
            // carve-out (an injected env dict that names no storage
            // location stays ephemeral).
            var persistFlag = TryGet(resolved, "LACERTE_IDEMPOTENCY_PERSIST");
            _idempotencyPersistEnabled = ResolveIdempotencyPersistEnabled(persistFlag, resolved);
            if (_idempotencyPersistEnabled)
            {
                _idempotencyCachePath = ResolveIdempotencyCachePath(resolved);
                LoadIdempotencyCacheFromDisk();
            }
        }

        // R6-26 — persistence default resolution, shared by both ctors.
        //   "0"  → OFF (explicit opt-out; test isolation / strict-ephemeral ops).
        //   "1"  → ON  (explicit opt-in; legacy spelling, still honored).
        //   unset → ON, but only when the supplied environment can actually
        //           site the cache file: an explicit
        //           LACERTE_IDEMPOTENCY_PERSIST_PATH, or the per-user base
        //           dir key for this OS (APPDATA on Windows;
        //           XDG_CONFIG_HOME/HOME on POSIX). A real process env
        //           always carries those keys, so production gets the safe
        //           default-on. An injected hermetic env dict (tests,
        //           embedders) that names no storage location stays
        //           ephemeral instead of silently writing into the host
        //           user's real profile.
        private static bool ResolveIdempotencyPersistEnabled(
            string? flag, IDictionary<string, string?> env)
        {
            if (flag == "0") return false;
            if (flag == "1") return true;
            if (!string.IsNullOrEmpty(TryGet(env, "LACERTE_IDEMPOTENCY_PERSIST_PATH"))) return true;
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                return !string.IsNullOrEmpty(TryGet(env, "APPDATA"));
            }
            return !string.IsNullOrEmpty(TryGet(env, "XDG_CONFIG_HOME"))
                || !string.IsNullOrEmpty(TryGet(env, "HOME"));
        }

        /// <summary>
        /// Test-only ctor: injects an arbitrary <see cref="ILacerteBridge"/>
        /// (a fake or a mock) and forces <see cref="SessionMode.Live"/>. Used
        /// by Phase 9 tests that need to assert the chokepoints route through
        /// the bridge interface in live mode without owning a real Lacerte
        /// install. NOT for production use.
        /// </summary>
        internal LacerteSessionManager(ILacerteBridge bridge, IDictionary<string, string?>? env = null)
        {
            if (bridge == null) throw new ArgumentNullException(nameof(bridge));
            var resolved = env ?? new Dictionary<string, string?>();
            Mode = SessionMode.Live;
            _appName = TryGet(resolved, "LACERTE_APP_NAME");
            _dataRoot = TryGet(resolved, TaxYearDefault.DataRootEnvVar);
            _defaultTaxYear = TaxYearDefault.Parse(TryGet(resolved, TaxYearDefault.EnvVar), DateTime.UtcNow);
            InitLiveDetailWriteSettings(resolved);
            // LACERTE_ALLOW_SDK_CREATE — live SDK creates are off unless exactly "1".
            SdkCreateAllowed = string.Equals(TryGet(resolved, SdkCreateEnvVar), "1", StringComparison.Ordinal);
            _bridge = bridge;
            _sim = null;

            // P17-004 / R6-26 — test ctor honors LACERTE_IDEMPOTENCY_PERSIST
            // through the same default-ON resolution as the public ctor.
            // In practice the bare `env ?? new Dictionary<...>()` dict names
            // no storage location, so persistence stays OFF (hermetic)
            // unless the test passes an explicit flag/path via the env dict.
            var persistFlag = TryGet(resolved, "LACERTE_IDEMPOTENCY_PERSIST");
            _idempotencyPersistEnabled = ResolveIdempotencyPersistEnabled(persistFlag, resolved);
            if (_idempotencyPersistEnabled)
            {
                _idempotencyCachePath = ResolveIdempotencyCachePath(resolved);
                LoadIdempotencyCacheFromDisk();
            }
        }

        // ===================================================================
        // Lifecycle
        // ===================================================================

        /// <summary>
        /// Sim: forwards to <see cref="SimulationStore.Register"/>; stamps
        /// <see cref="RegisteredAt"/> / <see cref="ExpiresAt"/> (+24h) on
        /// success. Live: throws <see cref="SyntheticStatusCodes.BridgeUnavailable"/>
        /// until Phase 9 wires <c>ITPRegistration.Register</c>.
        /// </summary>
        /// <remarks>
        /// P15-042 / P15-070 — a successful Register() (AccessGranted)
        /// invalidates the per-process derived caches (<see cref="_edition"/>
        /// and <see cref="_newApisCache"/>) so that re-authenticating after
        /// the 24h ticket expiry — or after the operator's Lacerte service
        /// hiccups mid-session — naturally refreshes the SessionStatus
        /// edition triple and the TY21+ branch decisions. Without this,
        /// re-Register was a no-op for those caches and the operator's only
        /// path to refresh edition state was process restart.
        /// </remarks>
        public async Task<int> Register(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // F11 — wrap whole Register in WireLog so both sim + live paths
            // produce one log line. Args carry the app name + taxYear only
            // (no secrets — appId is the AppIdStore GUID, redacted-by-policy).
            // The tax year the sign-in is asked for: the SAME rule as
            // `lacerte-mcp register` / `login` (TaxYearDefault). Before
            // 2026-12-09 the CLI asked for last calendar year and this method
            // for the current one.
            var yearChoice = TaxYearDefault.Resolve(
                Context?.Year, "the active session context",
                _defaultTaxYear?.ToString(CultureInfo.InvariantCulture), _dataRoot, DateTime.UtcNow);
            int taxYearArg = yearChoice.Year;
            return await WireLog.Record<int>("Register",
                new { appName = _appName ?? DefaultAppName, taxYear = taxYearArg },
                async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Mode == SessionMode.Live)
                {
                    // Phase 9 task #67 — bridge wire-up. Boundary Invariant #8:
                    // Register is called ONCE at process startup, never mid-tool.
                    // Live verification deferred to Windows + Lacerte box.
                    if (_bridge == null)
                    {
                        throw new LacerteSDKError(SyntheticStatusCodes.BridgeUnavailable);
                    }
                    // AppID comes from the Cli's AppIdStore (Credential Manager
                    // on Windows) — the Registration helper reads it directly.
                    var appId = Bridge.Registration.GetStoredAppId();
                    if (appId == null)
                    {
                        throw new LacerteSDKError(SyntheticStatusCodes.AppNotRegistered,
                            new Dictionary<string, object?>
                            {
                                ["reason"] = "No AppID minted. Run `lacerte-mcp register` first.",
                            });
                    }
                    var appName = _appName ?? DefaultAppName;
                    // F12 — wrap in AutoReconnect for transient COM retries.
                    // P18 — opName threads through to AutoReconnect's
                    // WireLog records so a forensic grep can tell read
                    // retries (safe) from append-only write retries
                    // (DECISIONS.md treats those as REQUIRING post-call
                    // verification — see "AutoReconnect transient-retry is
                    // unsafe for append-only wire ops" entry).
                    // A year nobody chose (detected or calendar) is checked by the
                    // SDK itself: on LacerteTaxSetupRequired the next candidate
                    // is asked. A configured or requested year is asked once.
                    var signIn = await TaxYearDefault.SignInAsync(yearChoice, year =>
                        AutoReconnect.WithRetry<int>(() =>
                            Task.FromResult(_bridge.Register(appName, appId.Value.ToString("D"), year)),
                            opName: "Register")).ConfigureAwait(false);
                    LastSignIn = signIn;
                    int liveStatus = signIn.Status;
                    if (liveStatus == StatusCodes.AccessGranted)
                    {
                        IsRegistered = true;
                        RegisteredAt = DateTimeOffset.UtcNow;
                        ExpiresAt = RegisteredAt.Value.AddHours(24);
                        InvalidateDerivedCachesOnRegister();
                    }
                    else
                    {
                        IsRegistered = false;
                        RegisteredAt = null;
                        ExpiresAt = null;
                    }
                    return liveStatus;
                }

                var simStatus = _sim!.Register();
                LastSignIn = new TaxYearSignIn(
                    simStatus == "AccessGranted" ? StatusCodes.AccessGranted : StatusCodes.NotSignedIn,
                    yearChoice.Year, new[] { yearChoice.Year }, yearChoice.Source);
                if (simStatus == "AccessGranted")
                {
                    IsRegistered = true;
                    RegisteredAt = DateTimeOffset.UtcNow;
                    ExpiresAt = RegisteredAt.Value.AddHours(24);
                    InvalidateDerivedCachesOnRegister();
                    return StatusCodes.AccessGranted;
                }

                // "NotSignedIn" — leave IsRegistered false.
                IsRegistered = false;
                RegisteredAt = null;
                ExpiresAt = null;
                return StatusCodes.NotSignedIn;
            }).ConfigureAwait(false);
        }

        // P15-042 / P15-070 — clear the per-process probe caches on a
        // successful Register so re-auth refreshes the EditionInfo triple
        // and the (year, module) → useNewApis table. Without this, a probe
        // that failed on a transient COM hiccup or a Lacerte version-bump
        // mid-session would lie forever in SessionStatus.
        //
        // _edition: REQUIRED. P14-061 caches a failed probe as the
        // "Unavailable" sentinel for process lifetime; clearing here gives
        // re-Register meaning beyond auth-ticket refresh.
        //
        // _newApisCache: defensive — the (year, module) → bool answer is a
        // property of the installed Lacerte build, not the auth ticket.
        // Clearing it costs at most ~9 entries (one per module) and protects
        // against a Lacerte upgrade mid-process changing TY21+ support.
        private void InvalidateDerivedCachesOnRegister()
        {
            lock (_editionLock) { _edition = null; }
            _newApisCache.Clear();
        }

        /// <summary>
        /// Pure in-memory snapshot of auth + context state — NO wire I/O.
        /// Mirrors QB MCP's <c>qb_session_status</c> shape per agent 02 §6.
        /// </summary>
        public SessionStatusSnapshot SessionStatus()
        {
            // R6-25 — compute the EFFECTIVE registration state for the
            // snapshot without side effects. The IsRegistered latch only
            // flips on the next gated call (ThrowIfAuthExpired); until then
            // a post-24h snapshot used to report IsRegistered=true with
            // MinutesUntilExpiry=0, telling the operator they were signed
            // in when every subsequent wire call would reject. The latch
            // itself is intentionally NOT mutated here: SessionStatus is a
            // pure status read (the operator's escape hatch) and must never
            // change session state.
            double? minutesUntilExpiry = null;
            bool effectiveRegistered = IsRegistered;
            if (ExpiresAt.HasValue)
            {
                var remainingMinutes = (ExpiresAt.Value - DateTimeOffset.UtcNow).TotalMinutes;
                minutesUntilExpiry = Math.Max(0, remainingMinutes);
                if (remainingMinutes <= 0)
                {
                    effectiveRegistered = false;
                }
            }

            // F14 — populate the edition triple. Probe is lazy + one-shot so
            // repeat SessionStatus() calls don't re-probe. In live mode a
            // probe failure (e.g. BridgeUnavailable) is swallowed so
            // SessionStatus() itself never throws — it's a pure status read.
            EditionInfo? edition = null;
            try
            {
                edition = EnsureEditionProbed();
            }
            catch (Exception)
            {
                // Defensive: edition probe is best-effort decoration on
                // SessionStatus. If it fails we leave Edition null rather than
                // poisoning the entire snapshot.
                edition = null;
            }

            return new SessionStatusSnapshot(
                Mode: Mode,
                IsRegistered: effectiveRegistered,
                RegisteredAt: RegisteredAt,
                ExpiresAt: ExpiresAt,
                MinutesUntilExpiry: minutesUntilExpiry,
                Context: Context,
                AppName: _appName,
                AppId: "***",
                Edition: edition,
                // P14-040: echo the assembly InformationalVersion so operators get
                // a copy-pasteable build stamp via lacerte_session_status.
                BuildVersion: Diagnostics.BuildInfo.Version,
                // P15-030: surface the mode-resolution reason when an operator
                // env preference was overridden (both flags set OR live-off-Windows).
                // Null when resolution was unambiguous — the snapshot stays compact.
                ModeResolutionReason: _modeResolutionReason,
                // P15-004: surface the parsed LACERTE_DEFAULT_TAX_YEAR so the
                // operator can confirm the env var was actually picked up.
                DefaultTaxYear: _defaultTaxYear,
                // P16-066: surface the LACERTE_DEBUG_WIRE state + resolved log
                // path so the 9201/9203 remediation ("inspect logs/...") is
                // actually executable — the operator can call session_status,
                // see enabled=false + the would-be path, set the env var,
                // restart, reproduce, and grep at the exact path.
                DebugWireEnabled: Logging.WireLog.IsEnabled,
                WireLogPath: Logging.WireLog.ResolvedOrWouldBeLogPath());
        }

        /// <summary>
        /// F14 — one-shot edition probe. Caches the result on the session
        /// manager so repeated SessionStatus() calls don't re-probe the bridge.
        /// Sim mode: returns the sentinel <c>Simulated/0.0.0-sim/0.0-sim</c>
        /// from <see cref="EditionDetection.Probe"/> (called with a null bridge).
        /// Live mode: passes the live bridge so the probe reads the real COM
        /// edition triple — same one-shot caching as <see cref="CanUseNewApis"/>.
        /// </summary>
        private EditionInfo EnsureEditionProbed()
        {
            var cached = _edition;
            if (cached != null) return cached;
            lock (_editionLock)
            {
                if (_edition != null) return _edition;
                // Sim path: pass null bridge → sentinel values. Live: pass
                // the bridge so the late-bound probe reads real values.
                // P14-061 — cache the attempt (success OR failure) so the
                // docstring's "never re-probed for the lifetime of the
                // process" contract holds even when Probe() throws (which is
                // the steady state today — Phase 9 hasn't wired the live
                // probe). A failed probe is recorded as the "Unavailable"
                // sentinel so subsequent SessionStatus calls return cheaply
                // instead of re-entering Probe.
                try
                {
                    _edition = EditionDetection.Probe(Mode == SessionMode.Live ? _bridge : null);
                }
                catch (Exception ex)
                {
                    // Log the first (and only) probe failure via WireLog so
                    // operators see why Edition stays "Unavailable" instead
                    // of silent null. RecordSync swallows any logging
                    // exception internally; wrap in try/catch defensively in
                    // case the underlying writer throws synchronously.
                    try
                    {
                        WireLog.RecordSync<object?>("EditionDetection.Probe",
                            new { mode = Mode.ToString() },
                            () => throw ex);
                    }
                    catch { /* logging is best-effort; never poison the probe */ }
                    _edition = new EditionInfo("Unavailable", "Unavailable", "Unavailable");
                }
                return _edition;
            }
        }

        // ===================================================================
        // Context
        // ===================================================================

        /// <summary>
        /// Sets the active <see cref="SessionContext"/>. Validates
        /// <paramref name="taxYear"/> >= 2018 (synthetic 9003) and
        /// <paramref name="module"/> is one of the 9 known module characters
        /// (synthetic <c>InValidClientName</c> 24 for unknown).
        /// </summary>
        public void SetContext(string dataPath, int taxYear, char module, bool readOnly = false)
        {
            var canonical = ValidateContextTuple(dataPath, taxYear, module);
            // A device granted read-only access on the control page can never
            // open a writable context, whatever the agent asks for.
            if (SessionScope.Current?.ReadOnlyAccess == true) readOnly = true;
            Context = new SessionContext(canonical, taxYear, module, readOnly);
        }

        /// <summary>
        /// R7-20 — the stored dataPath is the canonical form
        /// (Path.GetFullPath, forward slashes → backslashes, trailing
        /// separators trimmed except on a drive root). Previously the raw
        /// operator string was kept, so "C:\Lacerte\24Tax\IData\" or
        /// "C:/Lacerte/24Tax/IData" silently opened an EMPTY sim cell (0
        /// clients, writes → OutOfIndex) while live treats them as the same
        /// folder, and the idempotency fingerprint changed with the spelling.
        /// </summary>
        internal static string CanonicalizeDataPath(string fullPath)
        {
            var trimmed = fullPath.TrimEnd('\\', '/');
            // Keep "C:\" (a drive root) intact — "C:" alone is drive-relative.
            if (trimmed.Length == 2 && trimmed[1] == ':') return trimmed + "\\";
            return trimmed.Length == 0 ? fullPath : trimmed;
        }

        /// <summary>
        /// R6-D2 — shared (dataPath, taxYear, module) tuple validation for
        /// <see cref="SetContext"/> and the explicit-context <c>*At</c> read
        /// overloads, so an invalid tuple surfaces the identical structured
        /// error regardless of whether it arrives via <c>lacerte_set_context</c>
        /// or a per-call context parameter.
        /// </summary>
        private string ValidateContextTuple(string dataPath, int taxYear, char module)
        {
            if (string.IsNullOrWhiteSpace(dataPath))
            {
                var ctx = new Dictionary<string, object?> { ["reason"] = "dataPath is required." };
                throw new LacerteSDKError(SyntheticStatusCodes.ContextNotSet, ctx);
            }

            // P14-049 — defensive path-string validation. Rejects relative
            // paths, '..' traversal, control characters, UNC (without the
            // LACERTE_ALLOW_UNC escape hatch), and paths outside
            // LACERTE_DATA_ROOT when that env var is set. Throws
            // LacerteSDKError(9013 InvalidDataPath) with {dataPath, reason}
            // — preserves the structured-error invariant so the tool layer
            // surfaces a precise rejection.
            var full = PathValidation.ValidateDataPath(dataPath);
            // R7-20b — only adopt the canonical form on Windows. Off-Windows
            // (Mono / CI build hosts) GetFullPath("C:\Lacerte\...") is
            // "<cwd>/C:\Lacerte\..." — storing that would orphan every seeded
            // sim cell. There the operator string is kept (validated above).
            var canonical = Environment.OSVersion.Platform == PlatformID.Win32NT
                ? CanonicalizeDataPath(full)
                : dataPath;
            ValidateYearAndModule(taxYear, module);

            // Round 6 — a folder under the data root(s) can still be the wrong
            // one: an old copy of a return type Lacerte keeps elsewhere (the
            // office PC had Individual on a share and a stale IDATA on C:\).
            // When Lacerte's own settings name the folder for this type and
            // year, only that folder is accepted.
            var notInUse = LacerteFolderNotInUse(canonical, taxYear, module);
            if (notInUse != null)
            {
                throw new LacerteSDKError(SyntheticStatusCodes.InvalidDataPath, new Dictionary<string, object?>
                {
                    ["dataPath"] = dataPath,
                    ["reason"] = notInUse,
                });
            }
            return canonical;
        }

        /// <summary>
        /// Round 6 — test seam for the "is this the folder Lacerte uses" check:
        /// (canonical dataPath, taxYear, module) → refusal reason or null. Null
        /// uses Lacerte's settings on this PC (live mode on Windows only).
        /// </summary>
        internal Func<string, int, char, string?>? LacerteFolderCheck { get; set; }

        /// <summary>
        /// Round 6 — test seam for Lacerte's "client is open" lock file
        /// (<see cref="LacerteLock"/>): does this file exist.
        /// </summary>
        internal Func<string, bool> LockFileExists { get; set; } = File.Exists;

        private string? LacerteFolderNotInUse(string canonical, int taxYear, char module)
        {
            if (LacerteFolderCheck != null) return LacerteFolderCheck(canonical, taxYear, module);
            if (Mode != SessionMode.Live || Environment.OSVersion.Platform != PlatformID.Win32NT) return null;
            var roots = _dataRoot ?? Environment.GetEnvironmentVariable(TaxYearDefault.DataRootEnvVar);
            var scan = LacerteDataPaths.CachedScanThisPc(roots, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(15));
            return LacerteDataPaths.NotInUseReason(scan, taxYear, module, canonical, NetworkPaths.DriveRemote);
        }

        /// <summary>
        /// R7-22 — the (taxYear, module) half of <see cref="ValidateContextTuple"/>,
        /// shared with <c>lacerte_can_use_new_apis</c> so that tool rejects the
        /// same out-of-range years / unknown modules (it used to answer
        /// canUseNewApis=true for (2030, "z")).
        /// </summary>
        internal void ValidateYearAndModule(int taxYear, char module)
        {
            if (taxYear < 2018)
            {
                var ctx = new Dictionary<string, object?>
                {
                    ["taxYear"] = taxYear,
                    ["floor"] = 2018,
                };
                throw new LacerteSDKError(SyntheticStatusCodes.TaxYearTooOld, ctx);
            }

            // P15-077 — symmetric upper-bound. The SDK has no data for a
            // year not yet released; a typo passing year=2098 would
            // otherwise create a phantom in-memory cell in sim or surface
            // as a confusing live error after a wire roundtrip. +1 buffer
            // tolerates early-year planning for next TY (the operator may
            // legitimately set context for TY25 in Dec-2024).
            int ceiling = TodayYearProvider() + 1;
            if (taxYear > ceiling)
            {
                var ctx = new Dictionary<string, object?>
                {
                    ["taxYear"] = taxYear,
                    ["ceiling"] = ceiling,
                };
                throw new LacerteSDKError(SyntheticStatusCodes.TaxYearTooNew, ctx);
            }

            if (Modules.GetByChar(module) == null)
            {
                var ctx = new Dictionary<string, object?>
                {
                    ["module"] = module.ToString(),
                    ["validModules"] = string.Join(",", Modules.All.Select(m => m.Char.ToString())),
                };
                // No dedicated "invalid module" synthetic code yet; reuse the
                // SDK's InValidClientName (24) which carries the right "the
                // SDK rejects this token" semantics. Carry the real module in
                // context so the tool layer can render a precise message.
                throw new LacerteSDKError(StatusCodes.InValidClientName, ctx);
            }
        }

        /// <summary>
        /// R6-D2 — resolve an explicit per-call read context WITHOUT touching
        /// the global <see cref="Context"/>. Validation is identical to
        /// <see cref="SetContext"/> (path / year-bounds / module checks) and
        /// the 24h auth-expiry probe mirrors <see cref="RequireContext"/>.
        /// Always read-only: the <c>*At</c> surface is reads-only by design —
        /// writes must go through the active context so the read-only session
        /// flag and idempotency fingerprints stay anchored to one tuple.
        /// </summary>
        private SessionContext ResolveExplicitContext(string dataPath, int taxYear, char module)
        {
            var canonical = ValidateContextTuple(dataPath, taxYear, module);
            ThrowIfAuthExpired();
            return new SessionContext(canonical, taxYear, module, ReadOnly: true);
        }

        // ===================================================================
        // Year/module branching
        // ===================================================================

        /// <summary>
        /// Returns true iff the (year, module) pair supports the TY21+
        /// <c>UpdateTaxReturn</c> APIs. Cached per pair so we don't probe
        /// twice. Sim: <c>year &gt;= 2021</c>. Live: bridge probe — Phase 9
        /// wires; throws <see cref="SyntheticStatusCodes.BridgeUnavailable"/>
        /// until then.
        /// </summary>
        public bool CanUseNewApis(int taxYear, char module)
        {
            return _newApisCache.GetOrAdd((taxYear, module), key =>
            {
                if (Mode == SessionMode.Live)
                {
                    // Phase 9 task #66 — bridge probe.
                    // Live verification deferred to Windows + Lacerte box.
                    if (_bridge == null)
                    {
                        throw new LacerteSDKError(SyntheticStatusCodes.BridgeUnavailable);
                    }
                    var appId = Bridge.Registration.GetStoredAppId();
                    var appIdStr = appId?.ToString("D") ?? string.Empty;
                    // F11 + F12 — wire log + auto-reconnect (live only; sim is
                    // a deterministic compile-time decision).
                    return WireLog.RecordSync<bool>("CanUseNewApis",
                        new { year = key.Year, module = key.Module.ToString() },
                        () => AutoReconnect.WithRetrySync<bool>(
                            () => _bridge.CanUseNewApis(appIdStr, key.Year, key.Module),
                            opName: "CanUseNewApis"));
                }
                return key.Year >= 2021;
            });
        }

        // ===================================================================
        // Read chokepoints
        // ===================================================================

        /// <summary>
        /// Lists clients in the active module/year. The optional
        /// <paramref name="lastNameFilter"/> is case-insensitive prefix-match
        /// on the conventional C1_2 (last-name) field for individual modules;
        /// for non-I modules it filters on C1_1 (entity name).
        /// </summary>
        public Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ListClients(
            string? lastNameFilter = null, int limit = 100,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // F11 — wrap with WireLog.Record. Args carry the filter + limit
            // (no PII — last-name filter is a search prefix, not a stored secret).
            return WireLog.Record<IReadOnlyList<IReadOnlyDictionary<string, object?>>>(
                "ListClients", new { lastNameFilter, limit }, () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var ctx = RequireContext();
                return ListClientsCore(ctx, lastNameFilter, limit);
            });
        }

        /// <summary>
        /// R6-D2 — explicit-context variant of <see cref="ListClients"/>:
        /// reads from <paramref name="dataPath"/>/<paramref name="taxYear"/>/
        /// <paramref name="module"/> per call and NEVER touches the active
        /// <see cref="Context"/>, so multi-tuple scan tools
        /// (<c>lacerte_firm_dashboard</c>, <c>lacerte_year_over_year</c>) are
        /// pure reads with zero side effects on concurrent tool calls.
        /// Tuple validation matches <see cref="SetContext"/> exactly.
        /// </summary>
        public Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ListClientsAt(
            string dataPath, int taxYear, char module,
            string? lastNameFilter = null, int limit = 100,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // lastNameFilter keeps its canonical arg name so the WireLog disk
            // scope's existing key-based scrub (R6-12) applies unchanged.
            return WireLog.Record<IReadOnlyList<IReadOnlyDictionary<string, object?>>>(
                "ListClientsAt",
                new { dataPath, taxYear, module = module.ToString(), lastNameFilter, limit }, () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var ctx = ResolveExplicitContext(dataPath, taxYear, module);
                return ListClientsCore(ctx, lastNameFilter, limit);
            });
        }

        private Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ListClientsCore(
            SessionContext ctx, string? lastNameFilter, int limit)
        {
            RequireRegistered();
            if (Mode == SessionMode.Live)
                return Task.FromResult(LiveListClients(ctx, lastNameFilter, limit));
            var module = RequireSimModule(ctx);

            // R7-11 — deterministic ClientNumber order (ConcurrentDictionary
            // enumeration order is unspecified and can change when a create
            // resizes the map between two offset pages, skipping/repeating
            // rows). Live sorts the roster the same way in memory.
            // R7-10 / R7-35b — the ENTIRE read happens under the shared
            // _simGate, including the Clients.Values snapshot. On net48
            // ConcurrentDictionary.Values copies eagerly, so taking it before
            // entering the gate captured a dry-run create's phantom client
            // (reproduced ~1-in-80 under contention) and the gate only
            // protected the clone of that stale snapshot.
            var result = UnderSimRead(() =>
            {
                IEnumerable<DbfRow> rows = module.Clients.Values;
                if (!string.IsNullOrEmpty(lastNameFilter))
                {
                    var f = lastNameFilter!;
                    var nameCols = ClientColumns.For(ctx.Module);
                    var nameKey = nameCols.IsIndividual ? nameCols.LastName! : nameCols.EntityName!;
                    rows = rows.Where(r =>
                        r.Fields.TryGetValue(nameKey, out var v) && v is string s &&
                        s.StartsWith(f, StringComparison.OrdinalIgnoreCase));
                }
                return rows
                    .OrderBy(r => r.ClientNumber, StringComparer.OrdinalIgnoreCase)
                    .Take(Math.Max(0, limit))
                    .Select(r => (IReadOnlyDictionary<string, object?>)CloneRow(r))
                    .ToList();
            });
            return Task.FromResult<IReadOnlyList<IReadOnlyDictionary<string, object?>>>(result);
        }

        /// <summary>Reads one client by ClientNumber from DATA1. Returns null if absent.</summary>
        public Task<IReadOnlyDictionary<string, object?>?> ReadClient(
            string clientNumber, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // F11 — wrap with WireLog.Record.
            return WireLog.Record<IReadOnlyDictionary<string, object?>?>(
                "ReadClient", new { clientNumber }, () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var ctx = RequireContext();
                return ReadClientCore(ctx, clientNumber);
            });
        }

        /// <summary>
        /// R6-D2 — explicit-context variant of <see cref="ReadClient"/>; see
        /// <see cref="ListClientsAt"/> for the contract (per-call tuple,
        /// active <see cref="Context"/> never touched, SetContext-identical
        /// validation).
        /// </summary>
        public Task<IReadOnlyDictionary<string, object?>?> ReadClientAt(
            string dataPath, int taxYear, char module,
            string clientNumber, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return WireLog.Record<IReadOnlyDictionary<string, object?>?>(
                "ReadClientAt",
                new { dataPath, taxYear, module = module.ToString(), clientNumber }, () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var ctx = ResolveExplicitContext(dataPath, taxYear, module);
                return ReadClientCore(ctx, clientNumber);
            });
        }

        private Task<IReadOnlyDictionary<string, object?>?> ReadClientCore(
            SessionContext ctx, string clientNumber)
        {
            RequireRegistered();
            if (Mode == SessionMode.Live)
                return Task.FromResult(LiveReadClient(ctx, clientNumber));
            var module = RequireSimModule(ctx);
            // R7-06 — trim like ReadTable (P16-039) so "1001 " finds the row
            // in both read tools, and reject blank with a structured 9017
            // instead of an ArgumentNullException → 9203.
            var key = RequireClientNumber(clientNumber, "ReadClient");
            IReadOnlyDictionary<string, object?>? result = null;
            // R7-07 — take the per-client write lock while cloning so a
            // concurrent dry-run (which holds it across write → undo) is
            // never observed mid-flight.
            UnderSimRead(() =>
            {
                lock (GetClientWriteLock(key))
                {
                    if (module.Clients.TryGetValue(key, out var row))
                    {
                        result = CloneRow(row);
                    }
                }
                return 0;
            });
            return Task.FromResult(result);
        }

        /// <summary>
        /// R7-06 — shared clientNumber guard for single-client reads:
        /// trims surrounding whitespace and rejects null/blank with
        /// <see cref="SyntheticStatusCodes.InvalidArgument"/> (9017).
        /// </summary>
        /// <summary>
        /// R7-08 — trims and upper-cases a state abbreviation; blank → null
        /// (so the existing StateAbbrevRequired gates still fire).
        /// </summary>
        internal static string? NormalizeStateAbbrev(string? stateAbbrev)
        {
            var t = stateAbbrev?.Trim();
            return string.IsNullOrEmpty(t) ? null : t!.ToUpperInvariant();
        }

        internal static string RequireClientNumber(string? clientNumber, string op)
        {
            var trimmed = clientNumber?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                throw new LacerteSDKError(SyntheticStatusCodes.InvalidArgument,
                    new Dictionary<string, object?>
                    {
                        ["op"] = op,
                        ["argument"] = "clientNumber",
                        ["value"] = clientNumber,
                        ["reason"] = "clientNumber is required and must not be blank.",
                    });
            }
            return trimmed!;
        }

        /// <summary>
        /// Generic DBF table reader. Routes to the right per-table map in the
        /// sim store. Live mode: throws <see cref="SyntheticStatusCodes.BridgeUnavailable"/>
        /// pending Phase 4 ODBC wiring.
        /// </summary>
        public Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ReadTable(
            int table, string? clientNumber = null, string? stateAbbrev = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // F11 — wrap with WireLog.Record. Forwarders below call
            // ReadTableCore directly so we don't double-log when ReadSubclients
            // etc. fan out through ReadTable.
            return WireLog.Record<IReadOnlyList<IReadOnlyDictionary<string, object?>>>(
                "ReadTable", new { table, clientNumber, stateAbbrev },
                () => ReadTableCore(table, clientNumber, stateAbbrev, cancellationToken));
        }

        // R7-35 — every sim read materializes under the shared gate.
        private Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ReadTableCore(
            int table, string? clientNumber, string? stateAbbrev,
            CancellationToken cancellationToken = default)
            => UnderSimRead(() => ReadTableCoreUnlocked(table, clientNumber, stateAbbrev, cancellationToken));

        /// <summary>
        /// Read pinned to an explicit context (write read-back): a concurrent
        /// lacerte_set_context can't redirect it to another path/year/module.
        /// </summary>
        internal Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ReadTableInContext(
            SessionContext context, int table, string? clientNumber, string? stateAbbrev,
            CancellationToken cancellationToken = default)
            => UnderSimRead(() => ReadTableCoreUnlocked(table, clientNumber, stateAbbrev, cancellationToken, context));

        private Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ReadTableCoreUnlocked(
            int table, string? clientNumber, string? stateAbbrev,
            CancellationToken cancellationToken, SessionContext? pinnedContext = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ctx = pinnedContext ?? RequireContext();
            RequireRegistered();
            if (Mode == SessionMode.Live)
            {
                if (!string.IsNullOrEmpty(stateAbbrev)) ValidateReadStateFilter(stateAbbrev!);
                return Task.FromResult(LiveReadTable(ctx, table, clientNumber, stateAbbrev));
            }
            var module = RequireSimModule(ctx);

            IEnumerable<DbfRow> rows;
            switch (table)
            {
                case 1: rows = module.Clients.Values; break;
                case 2: rows = module.SubClients.Values; break;
                case 3: rows = module.States.Values; break;
                case 4: rows = module.StateSubs.Values; break;
                case 5: rows = module.Statuses.Values; break;
                case 6: rows = module.Displays.Values; break;
                case 7: rows = module.Forms.Values.SelectMany(r => r); break;
                default:
                    var dctx = new Dictionary<string, object?> { ["table"] = table };
                    throw new LacerteSDKError(StatusCodes.DBNotSupported, dctx);
            }

            // P16-039 — trim clientNumber so a trailing-whitespace typo
            // ('1001 ') doesn't silently match zero rows. Free-form ID
            // (no shape regex enforced at this layer), so trim-only.
            // R7-14 — whitespace-only is "no filter" (same as null/empty)
            // rather than a filter that matches nothing.
            if (!string.IsNullOrWhiteSpace(clientNumber))
            {
                var clientTrimmed = clientNumber!.Trim();
                rows = rows.Where(r => string.Equals(r.ClientNumber, clientTrimmed, StringComparison.OrdinalIgnoreCase));
            }
            // P16-039 — trim + shape-validate stateAbbrev so the read path
            // matches the write path (DetailsTools.cs:214-225). Lowercase
            // and trailing whitespace are forgiven (trim + OrdinalIgnoreCase
            // below); full state names like "California" or "Calif" are
            // rejected with a structured error the LLM can self-correct
            // from in one turn, instead of silently returning {count: 0}.
            // Reuses DetailWriteInvalid (closest existing synthetic code;
            // a dedicated ReadFilterInvalid would be cleaner but lives in
            // the Errors cluster).
            if (!string.IsNullOrEmpty(stateAbbrev))
            {
                var trimmed = ValidateReadStateFilter(stateAbbrev!);
                rows = rows.Where(r => string.Equals(r.StateAbbrev, trimmed, StringComparison.OrdinalIgnoreCase));
            }

            var result = rows
                .Select(r => (IReadOnlyDictionary<string, object?>)CloneRow(r))
                .ToList();
            return Task.FromResult<IReadOnlyList<IReadOnlyDictionary<string, object?>>>(result);
        }

        /// <summary>P16-039 read-filter check shared by the sim and live table reads; returns the trimmed value.</summary>
        private static string ValidateReadStateFilter(string stateAbbrev)
        {
            var trimmed = stateAbbrev!.Trim();
            if (trimmed.Length == 0 || !_rxStateAbbr.IsMatch(trimmed.ToUpperInvariant()))
            {
                throw new LacerteSDKError(
                    SyntheticStatusCodes.DetailWriteInvalid,
                    new Dictionary<string, object?>
                    {
                        ["field"] = "stateAbbrev",
                        ["value"] = stateAbbrev,
                        ["reason"] = "stateAbbrev must be a 2-letter US/territory postal code (e.g. CA, NY). For a full state name use the postal abbreviation: 'California' -> 'CA'.",
                    });
            }
            return trimmed;
        }

        // R7-14 — the four single-client wrappers REQUIRE a non-blank
        // clientNumber. ReadTableCore treats null/empty as "no filter", so
        // lacerte_subclient_read(clientNumber: "") used to return every
        // client's rows while the envelope echoed clientNumber "".
        /// <summary>DATA2 subclient rows for a given client.</summary>
        public Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ReadSubclients(
            string clientNumber, CancellationToken cancellationToken = default)
            => WireLog.Record<IReadOnlyList<IReadOnlyDictionary<string, object?>>>(
                "ReadSubclients", new { clientNumber }, () => ReadTableCore(2, RequireClientNumber(clientNumber, "ReadSubclients"), null, cancellationToken));

        /// <summary>DATA3 state rows for a given client.</summary>
        public Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ReadStates(
            string clientNumber, CancellationToken cancellationToken = default)
            => WireLog.Record<IReadOnlyList<IReadOnlyDictionary<string, object?>>>(
                "ReadStates", new { clientNumber }, () => ReadTableCore(3, RequireClientNumber(clientNumber, "ReadStates"), null, cancellationToken));

        /// <summary>DATA5 F4-status rows for a given client.</summary>
        public Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ReadStatuses(
            string clientNumber, CancellationToken cancellationToken = default)
            => WireLog.Record<IReadOnlyList<IReadOnlyDictionary<string, object?>>>(
                "ReadStatuses", new { clientNumber }, () => ReadTableCore(5, RequireClientNumber(clientNumber, "ReadStatuses"), null, cancellationToken));

        /// <summary>DATA7 forms rows for a given client.</summary>
        public Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ReadForms(
            string clientNumber, CancellationToken cancellationToken = default)
            => WireLog.Record<IReadOnlyList<IReadOnlyDictionary<string, object?>>>(
                "ReadForms", new { clientNumber }, () => ReadTableCore(7, RequireClientNumber(clientNumber, "ReadForms"), null, cancellationToken));

        /// <summary>
        /// Per-client detail rows from the simulated <c>[CLIENT-Detail]</c> file.
        /// </summary>
        /// <remarks>
        /// Legacy single-arg overload — unfiltered, kept for back-compat.
        /// Forwards to <see cref="ReadDetail(string, int?, CancellationToken)"/>.
        /// </remarks>
        public Task<IReadOnlyList<DetailRow>> ReadDetail(
            string clientNumber, CancellationToken cancellationToken = default)
            => ReadDetail(clientNumber, seriesFilter: null, cancellationToken);

        /// <summary>
        /// P15-009 — per-client detail rows with optional Series push-down.
        /// When <paramref name="seriesFilter"/> is non-null, in live mode the
        /// session manager will dispatch <see cref="SqlTemplates.DetailBySeries"/>
        /// (which emits an unquoted integer literal — safe by P14-055 numeric-
        /// string invariant). In sim mode the in-memory <c>List&lt;DetailRow&gt;</c>
        /// is filtered by <c>int.Parse(r.Series) == seriesFilter</c>; int.Parse
        /// is safe because <c>DetailsTools.ValidateDetailWrite</c> enforces
        /// <c>^\\d+$</c> on every detail-row write AND the seed fixture uses
        /// numeric Series strings ("11" = W-2, "12" = Interest, "13" =
        /// Dividends, "14" = Dependents, "20" = Income, "30" = State,
        /// "40" = Partners). Closes the dead-push-down gap the prior code
        /// only exercised in <see cref="LacertMCP.Server.Odbc.SqlTemplates"/>
        /// unit tests.
        /// </summary>
        public Task<IReadOnlyList<DetailRow>> ReadDetail(
            string clientNumber,
            int? seriesFilter,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // F11 — wrap with WireLog.Record. Args carry seriesFilter so the
            // operator can grep the log for "Series=11" pulls.
            return WireLog.Record<IReadOnlyList<DetailRow>>(
                "ReadDetail", new { clientNumber, seriesFilter }, () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var ctx = RequireContext();
                return ReadDetailCore(ctx, clientNumber, seriesFilter);
            });
        }

        /// <summary>
        /// R6-D2 — explicit-context variant of <see cref="ReadDetail(string, int?, CancellationToken)"/>;
        /// see <see cref="ListClientsAt"/> for the contract (per-call tuple,
        /// active <see cref="Context"/> never touched, SetContext-identical
        /// validation).
        /// </summary>
        public Task<IReadOnlyList<DetailRow>> ReadDetailAt(
            string dataPath, int taxYear, char module,
            string clientNumber, int? seriesFilter = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return WireLog.Record<IReadOnlyList<DetailRow>>(
                "ReadDetailAt",
                new { dataPath, taxYear, module = module.ToString(), clientNumber, seriesFilter }, () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var ctx = ResolveExplicitContext(dataPath, taxYear, module);
                return ReadDetailCore(ctx, clientNumber, seriesFilter);
            });
        }

        private Task<IReadOnlyList<DetailRow>> ReadDetailCore(
            SessionContext ctx, string clientNumber, int? seriesFilter)
        {
            RequireRegistered();
            if (Mode == SessionMode.Live)
                return Task.FromResult(LiveReadDetail(ctx, clientNumber, seriesFilter));
            var module = RequireSimModule(ctx);
            var key = RequireClientNumber(clientNumber, "ReadDetail");
            if (!module.Details.TryGetValue(key, out var list))
            {
                return Task.FromResult<IReadOnlyList<DetailRow>>(Array.Empty<DetailRow>());
            }
            // R7-07 — snapshot the shared List<DetailRow> under the same
            // locks the writers hold (client write lock → list lock, the
            // writer's order). The unlocked ToList threw "Destination array
            // was not long enough" / "Collection was modified" under a
            // concurrent append, and could expose an in-flight dry-run row.
            var snapshotRows = UnderSimRead(() =>
            {
                lock (GetClientWriteLock(key))
                {
                    lock (list)
                    {
                        return list.ToArray();
                    }
                }
            });
            IEnumerable<DetailRow> rows = snapshotRows;
            if (seriesFilter.HasValue)
            {
                int wanted = seriesFilter.Value;
                // Safe int.Parse per the numeric-string invariant enforced
                // by DetailsTools.ValidateDetailWrite (P14-055). A row whose
                // Series somehow violates the invariant (e.g. seeded by a
                // test that bypassed the validator) is excluded rather than
                // throwing — the filter is a "rows that match" semantic.
                rows = rows.Where(r => int.TryParse(r.Series, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var s) && s == wanted);
            }
            IReadOnlyList<DetailRow> result = rows.ToList();
            return Task.FromResult(result);
        }

        /// <summary>
        /// DATA1 LEFT OUTER JOIN EFilings LEFT OUTER JOIN EFStatuses for the
        /// active module/year. Returns flat row dicts so the shape matches
        /// what an ODBC LEFT-OUTER-JOIN would yield in live mode.
        ///
        /// <para>
        /// P15-056 — the previous sim implementation used a LINQ INNER join
        /// from EFilings, dropping (a) clients with no eFiling and
        /// (b) eFilings with no status. <see cref="SqlTemplates.EfStatusJoin"/>
        /// has been LEFT OUTER from Clients since P14-053; matching the sim
        /// path here closes the parity divergence the moment Phase 9 wires
        /// live reads (otherwise sim returns N rows, live returns N+K).
        /// </para>
        /// </summary>
        public Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ReadEFStatus(
            CancellationToken cancellationToken = default)
            => ReadEFStatus(sinceUtc: null, cancellationToken);

        /// <summary>
        /// P15-010 — EF status join with optional since-date filter for the
        /// "watch e-file status across the firm" poll workflow
        /// (REQUIREMENTS §1.4). When <paramref name="sinceUtc"/> is non-null
        /// the join excludes rows whose <c>StatusDate</c> is strictly older
        /// than the threshold; client-without-eFiling rows are also dropped
        /// in this branch (they have null StatusDate and the workflow only
        /// wants rows that changed since the threshold). When null the
        /// classic full LEFT OUTER JOIN runs and client-without-eFiling rows
        /// surface with null EFiling/Status columns per P15-056.
        ///
        /// <para>
        /// Live mode dispatches <see cref="SqlTemplates.EfStatusJoinSince"/>
        /// (filtered) or <see cref="SqlTemplates.EfStatusJoin"/> (unfiltered).
        /// </para>
        /// </summary>
        public Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ReadEFStatus(
            DateTime? sinceUtc,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // F11 — wrap with WireLog.Record. sinceUtc carried in args so the
            // operator's poll cadence is visible in the log.
            return WireLog.Record<IReadOnlyList<IReadOnlyDictionary<string, object?>>>(
                "ReadEFStatus",
                new { sinceUtc = sinceUtc?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
                () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var ctx = RequireContext();
                return ReadEFStatusCore(ctx, sinceUtc);
            });
        }

        /// <summary>
        /// R6-D2 — explicit-context variant of <see cref="ReadEFStatus(DateTime?, CancellationToken)"/>;
        /// see <see cref="ListClientsAt"/> for the contract (per-call tuple,
        /// active <see cref="Context"/> never touched, SetContext-identical
        /// validation).
        /// </summary>
        public Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ReadEFStatusAt(
            string dataPath, int taxYear, char module,
            DateTime? sinceUtc = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return WireLog.Record<IReadOnlyList<IReadOnlyDictionary<string, object?>>>(
                "ReadEFStatusAt",
                new
                {
                    dataPath,
                    taxYear,
                    module = module.ToString(),
                    sinceUtc = sinceUtc?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                },
                () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var ctx = ResolveExplicitContext(dataPath, taxYear, module);
                return ReadEFStatusCore(ctx, sinceUtc);
            });
        }

        private Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ReadEFStatusCore(
            SessionContext ctx, DateTime? sinceUtc)
            => UnderSimRead(() => ReadEFStatusCoreUnlocked(ctx, sinceUtc));

        private Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ReadEFStatusCoreUnlocked(
            SessionContext ctx, DateTime? sinceUtc)
        {
            RequireRegistered();
            if (Mode == SessionMode.Live)
                return Task.FromResult(LiveReadEFStatus(ctx, sinceUtc));
            var module = RequireSimModule(ctx);

            // LEFT OUTER from Clients so clients without EFilings still
            // appear (with null EFiling/Status columns); LEFT OUTER from
            // EFilings so an EFiling with no EFStatus row also appears
            // (with null Status/StatusDate). Mirrors SqlTemplates.EfStatusJoin.
            var joined = from c in module.Clients.Values
                         from f in module.EFilings
                             .Where(x => string.Equals(x.ClientId, c.ClientNumber, StringComparison.OrdinalIgnoreCase))
                             .DefaultIfEmpty()
                         from s in module.EFStatuses
                             .Where(x => f != null && x.EFilingId == f.Id)
                             .DefaultIfEmpty()
                         select new
                         {
                             Row = (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
                             {
                                 ["ClientId"] = c.Fields.TryGetValue("C1_0", out var c10) ? c10 : c.ClientNumber,
                                 ["EFilingId"] = f?.Id,
                                 ["EFId"] = f?.EFId,
                                 ["InstanceId"] = f?.InstanceId,
                                 ["Status"] = s?.Status,
                                 ["StatusDate"] = s?.StatusDate,
                             },
                             StatusDate = s?.StatusDate,
                         };
            IEnumerable<IReadOnlyDictionary<string, object?>> result;
            if (sinceUtc.HasValue)
            {
                // R7-15 — honor the full timestamp. The tool contract
                // (EFileTools sinceUtc description) promises each poll
                // "resumes from the exact last-StatusDate watermark instead
                // of rounding to the day"; truncating both sides to .Date
                // re-delivered the whole day on every poll. Date-only input
                // is already normalized to 00:00 UTC by the tool, so it keeps
                // the whole-day semantics. (Live: SqlTemplates.EfStatusJoinSince
                // stays a day-granular push-down — LacerteDSII's {ts} parsing
                // is unverified — and this same exact filter runs on its rows.)
                var since = sinceUtc.Value.Kind == DateTimeKind.Local
                    ? sinceUtc.Value.ToUniversalTime()
                    : sinceUtc.Value;
                result = joined
                    .Where(x => x.StatusDate != null
                                && DateTime.TryParse(x.StatusDate, CultureInfo.InvariantCulture,
                                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                                    out var dt)
                                && dt >= since)
                    .Select(x => x.Row);
            }
            else
            {
                result = joined.Select(x => x.Row);
            }
            return Task.FromResult<IReadOnlyList<IReadOnlyDictionary<string, object?>>>(result.ToList());
        }

        // ===================================================================
        // Write chokepoints
        // ===================================================================

        /// <summary>
        /// Writes <paramref name="value"/> to <paramref name="field"/> on
        /// <paramref name="table"/> for <paramref name="clientNumber"/>.
        ///
        /// <para>
        /// Gate order (SYNCHRONOUS up to the first <c>await</c>):
        /// <list type="number">
        ///   <item><description>Context present (<see cref="SyntheticStatusCodes.ContextNotSet"/>).</description></item>
        ///   <item><description>Read-only flag (<see cref="SyntheticStatusCodes.FieldIsReadOnly"/>).</description></item>
        ///   <item><description>Idempotency cache replay (returns cached result OR throws 9102 on conflict).</description></item>
        ///   <item><description><see cref="FieldAccessMapLoader.AssertWritable"/> — module/table/field/year aware.</description></item>
        ///   <item><description>Dry-run snapshot (if requested).</description></item>
        ///   <item><description>Wire call. Sim path forwards to the in-memory store. TY21+ branches conceptual: in sim both branches share the same writer; live splits in Phase 9.</description></item>
        ///   <item><description>Dry-run restore in <c>finally</c>.</description></item>
        /// </list>
        /// </para>
        /// </summary>
        public async Task<int> WriteField(
            int table, string clientNumber, string field, object? value,
            // P16-054/P16-080 — canonical C# casing (subClientId, not
            // subClientID) — matches the wire form.
            int? subClientId = null, string? stateAbbrev = null,
            bool dryRun = false, string? idempotencyKey = null,
            CancellationToken cancellationToken = default,
            SessionContext? expectedContext = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ctx = RequireContext();
            RequireExpectedContext(ctx, expectedContext, "WriteField");
            RequireRegistered();
            RejectIfReadOnly(ctx, "WriteField", table: table, fieldName: field);
            ThrowIfApprovalRequired("WriteField", dryRun);

            // R7-06 / R7-08 — normalize identifiers at the chokepoint so both
            // modes agree with the read path: clientNumber is trimmed (reads
            // trim per P16-039) and stateAbbrev is trimmed + upper-cased
            // (reads match OrdinalIgnoreCase; the sim's tuple-keyed state maps
            // and the live bridge's ^[A-Z]{2}$ check are case-sensitive, so
            // "ca" used to read fine but fail every write).
            clientNumber = RequireClientNumber(clientNumber, "WriteField");
            stateAbbrev = NormalizeStateAbbrev(stateAbbrev);

            // Spec §2 table-access invariant: DATA6 (Display) and DATA7
            // (Forms) are read-only at the TABLE level. We gate here in the
            // chokepoint so the rule holds independent of access-map state
            // (today the base maps are empty, which means today's fail-closed
            // behaviour already rejects table 6/7 writes; the moment the map
            // gains a writable DATA6/DATA7 entry, this gate keeps the spec
            // invariant load-bearing). See P14-054.
            if (table == 6 || table == 7)
            {
                throw new LacerteSDKError(StatusCodes.ExposedForRead,
                    new Dictionary<string, object?>
                    {
                        ["table"] = table,
                        ["reason"] = "DATA" + table + " is read-only per spec §2 (Display/Forms tables are not writable through the SDK).",
                    });
            }

            // P15-051 — type-whitelist the value BEFORE BuildPayload so the
            // normalized form is what gets fingerprinted (otherwise int 42 vs
            // JsonElement(42) hash differently and silently break replay).
            // Rejects non-scalar shapes (Array / Object JsonElement, arbitrary
            // CLR objects) with FieldWriteInvalid (9015) before any wire
            // marshalling could silently corrupt a numeric DBF cell.
            value = NormalizeFieldWriteValue(value, field);

            // R7-12 — apply the bridge's value/state content rules in BOTH
            // modes (255-char cap, control characters, NaN/Infinity,
            // non-scalar → 9015; state shape → InValidStateAbbrev). These ran
            // only inside Bridge.Writer, so sim accepted what live rejected
            // and a live dry-run previewed Success for a doomed commit.
            BridgeInputValidation.ValidateValue(value, "WriteField");
            BridgeInputValidation.ValidateStateAbbrev(stateAbbrev, "WriteField");

            // P17-002 — hoist the per-table discriminator gates out of
            // ApplySimFieldWriteWithUndo so they fire in BOTH modes before
            // the live bridge is touched. Previously these checks lived only
            // in the sim path, so a live DATA2/DATA4 write missing subClientId
            // or a DATA3/DATA4 write missing stateAbbrev silently forwarded
            // `subClientId ?? 0` / `stateAbbrev ?? string.Empty` to the SDK
            // (Bridge.Writer.UpdateTaxReturn line ~108-110) — best case the
            // SDK rejected with a less-actionable error, worst case the
            // write hit a sentinel state-row alphabetically (data corruption
            // on the wrong return). CLAUDE.md two-mode discipline forbids
            // that asymmetry. The downstream sim checks at
            // ApplySimFieldWriteWithUndo lines ~1550-1563 are now redundant
            // but kept as defense-in-depth for any direct sim-helper caller.
            if ((table == 2 || table == 4) && (!subClientId.HasValue || subClientId.Value <= 0))
            {
                throw new LacerteSDKError(SyntheticStatusCodes.SubClientIDRequired,
                    new Dictionary<string, object?>
                    {
                        ["table"] = table,
                        ["op"] = "WriteField",
                    });
            }
            if ((table == 3 || table == 4) && string.IsNullOrEmpty(stateAbbrev))
            {
                throw new LacerteSDKError(SyntheticStatusCodes.StateAbbrevRequired,
                    new Dictionary<string, object?>
                    {
                        ["table"] = table,
                        ["op"] = "WriteField",
                    });
            }

            // P14-005 — per-key serialization. Concurrent same-key calls wait
            // here so TryReplay → execute → StoreIdempotent runs atomically.
            // Null/empty key: skip locking (no idempotency contract to honor).
            return await ExecuteWithIdempotencyLock<int>(idempotencyKey, async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                // P14-042 — only compute the payload fingerprint when there's
                // an idempotency key. JSON serialize + SHA-256 + base64 is
                // wasted work on the common no-key write path.
                // P18 — include dryRun in the payload fingerprint at all three
                // BuildPayload call sites (WriteField/WriteDetail/CreateClient).
                // Without it a dry-run preview cached at statusCode=Success
                // shares a fingerprint with the real-write commit that follows
                // (same op/args, opposite dryRun) — TryReplayIdempotent then
                // short-circuits the real write to Success while the wire
                // never fires. The hazard amplifies with P17-004 disk
                // persistence: a preview survives process restart and poisons
                // the next session's commit. Within-mode contract (two
                // dry-runs replay, two real writes replay) is preserved; the
                // cross-mode same-key reuse now correctly surfaces as
                // 9102 IdempotencyConflict instead of silent no-op.
                // R6-03 — the session context triple (dataPath, taxYear,
                // module) is part of the fingerprint at all three BuildPayload
                // call sites. Without it, the recommended stable-key pattern
                // plus a lacerte_set_context year/module switch produced a
                // SILENT cached replay: Success returned, the wire never
                // fired, and the new-context write never landed. Same key +
                // same args + different context now surfaces 9102.
                // Round 10 — a dry run never enters the cache (see CacheKeyFor).
                var cacheKey = CacheKeyFor(idempotencyKey, dryRun);
                string payload = string.IsNullOrEmpty(cacheKey)
                    ? string.Empty
                    : BuildPayload("WriteField", ctx.DataPath, ctx.Year, ctx.Module.ToString(),
                        table, clientNumber, field, value, subClientId, stateAbbrev, false);
                string dryRunPayload = string.IsNullOrEmpty(cacheKey)
                    ? string.Empty
                    : BuildPayload("WriteField", ctx.DataPath, ctx.Year, ctx.Module.ToString(),
                        table, clientNumber, field, value, subClientId, stateAbbrev, true);

                if (TryReplayIdempotent(cacheKey, payload, out int cached, dryRunPayload))
                {
                    return cached;
                }

                // Access-map gate.
                FieldAccessMapLoader.AssertWritable(ctx.Module, table, field, ctx.Year);

                // Round 6 — only fields whose Lacerte screen and label are known
                // (9026), only values that fit the field (9027), and never while
                // the client is open in Lacerte (9028). All three run before
                // anything is sent to Lacerte, dry run included, in both modes.
                var fieldLabel = FieldLabels.AssertIdentified(ctx.Module, table, field, ctx.Year);
                FieldLabels.AssertFits(fieldLabel, field, value);
                LacerteLock.AssertNotOpen(ctx.DataPath, clientNumber, ctx.Module, ctx.Year, LockFileExists, "WriteField");

                // F11 — log AFTER the access-map check so a client-side-rejected
                // value (e.g. trying to write a read-only field) never hits the
                // log. Args include the value because once we're past the gate
                // it's authorized for the wire.
                int result = await WireLog.Record<int>("WriteField",
                    new { table, clientNumber, field, value, subClientId, stateAbbrev, dryRun },
                    async () =>
                {
                    // TY21+ branching is the session manager's job (Boundary Invariant 5).
                    // Live verification deferred to Windows + Lacerte box.
                    var useNew = CanUseNewApis(ctx.Year, ctx.Module);

                    int inner;
                    if (Mode == SessionMode.Live)
                    {
                        // Phase 9 task #67 — bridge wire-up. dryRun is sim-only
                        // (the bridge can't snapshot a real DBF cheaply); we honor
                        // dryRun here by short-circuiting BEFORE the wire call and
                        // returning Success without persisting.
                        if (_bridge == null)
                        {
                            throw new LacerteSDKError(SyntheticStatusCodes.BridgeUnavailable);
                        }
                        if (dryRun)
                        {
                            // R7-13 — a live preview must fail exactly where
                            // the commit would: same pre-TY21 refusal and the
                            // same identifier shape checks Bridge.Writer
                            // applies before the COM dispatch. Previously a
                            // pre-TY21 or "1001 "/"ca" write previewed
                            // Success and then failed on commit.
                            if (!useNew)
                            {
                                throw PreTy21LiveWriteRefusal(ctx, clientNumber);
                            }
                            BridgeInputValidation.ValidateClientNumber(clientNumber, "WriteField");
                            BridgeInputValidation.ValidateFieldName(field, "WriteField");
                            inner = StatusCodes.Success;
                        }
                        else
                        {
                            var appId = Bridge.Registration.GetStoredAppId()?.ToString("D") ?? string.Empty;
                            if (useNew)
                            {
                                // TY21+ → UpdateTaxReturn keyed by ClientNumber.
                                // F12 — wrap in AutoReconnect for transient COM retries.
                                // P18 — opName surfaces in retry log records.
                                inner = await AutoReconnect.WithRetry<int>(() =>
                                    Task.FromResult(_bridge.UpdateTaxReturn(appId, ctx.DataPath, ctx.Year, ctx.Module,
                                        table, clientNumber, field, value, subClientId, stateAbbrev)),
                                    opName: "WriteField")
                                    .ConfigureAwait(false);
                            }
                            else
                            {
                                // P14-022/P14-031 — Pre-TY21 → WriteToDBFDatabase keyed
                                // by ROW number, not ClientNumber. The session manager
                                // works in ClientNumber-space; translating
                                // ClientNumber → row index requires an ODBC lookup
                                // (Phase 4 task #39 + follow-up). Until that lookup
                                // lands the only safe behavior is to refuse the
                                // write with a structured error rather than silently
                                // fall through with rowNum=-1 (which the live SDK
                                // will reject with OutOfIndex at best or, worse,
                                // overwrite a sentinel row). Use SimulationOnly
                                // (9202) since the operator's remediation is the
                                // same: stick to TY21+ for now or run in sim.
                                throw PreTy21LiveWriteRefusal(ctx, clientNumber);
                            }
                        }
                    }
                    else if (dryRun)
                    {
                        // P14-043 — per-operation undo: locate the row first
                        // (validation throws happen here), then capture the
                        // single (table, key, field, prior) tuple, then write,
                        // then restore in finally. Cost: O(1) per dry-run
                        // write vs O(active-module) for the old whole-module
                        // snapshot.
                        //
                        // P18 — serialize the entire capture → write → undo
                        // pipeline against other concurrent writes targeting
                        // the same client. The per-key idempotency semaphore
                        // only serializes same-key callers; two different
                        // keys (or a null-key caller) targeting the same row
                        // race on the capture-then-write step and can leave
                        // a stale prior pinned over a real in-flight write
                        // on undo. The inner row.Fields dict mutation stays
                        // as-is; this lock just brackets the dry-run pair.
                        Action? undo = null;
                        // R7-35 — exclusive sim gate (outer) so no sim read
                        // observes the write→undo window. No await inside.
                        _simGate.EnterWriteLock();
                        try
                        {
                            lock (GetClientWriteLock(clientNumber))
                            {
                                try
                                {
                                    inner = ApplySimFieldWriteWithUndo(ctx, table, clientNumber, field, value, subClientId, stateAbbrev, useNew, out undo);
                                }
                                finally
                                {
                                    undo?.Invoke();
                                }
                            }
                        }
                        finally
                        {
                            _simGate.ExitWriteLock();
                        }
                    }
                    else
                    {
                        // P18 — non-dry-run writes also take the per-client
                        // lock so an in-flight dry-run probe (which holds
                        // the lock across capture/write/undo) cannot race
                        // a real write on the same client. Without this the
                        // probe's undo could fire after a real write's
                        // capture but before its mutation, corrupting the
                        // real write's prior-value snapshot.
                        lock (GetClientWriteLock(clientNumber))
                        {
                            inner = ApplySimFieldWrite(ctx, table, clientNumber, field, value, subClientId, stateAbbrev, useNew);
                        }
                    }
                    return inner;
                }).ConfigureAwait(false);

                // R6-04 — only cache Success. The sim throws on failure so
                // only Success ever reached here in sim, but the live bridge
                // RETURNS raw status ints (e.g. DBFNotAccessable 2 when the
                // return is open in the Lacerte UI). Caching a failure made
                // it sticky for 24h: the operator closed the file, retried
                // the same key + same payload, and replayed the cached
                // FAILURE without touching the wire. A non-Success result
                // stays uncached so the retry actually executes.
                if (result == StatusCodes.Success)
                {
                    StoreIdempotent(cacheKey, payload, result);
                }
                // R7-01 — the live bridge RETURNS non-Success TAPIStatus ints
                // instead of throwing (the sim throws). Raise them here so
                // every caller (single + bulk write tools) sees the same
                // structured failure in both modes instead of
                // success:true + statusCode:2.
                ThrowIfWriteFailed(result, "WriteField", new Dictionary<string, object?>
                {
                    ["table"] = table,
                    ["clientNumber"] = clientNumber,
                    ["field"] = field,
                });
                return result;
            }).ConfigureAwait(false);
        }

        /// <summary>
        /// R7-01 — converts a non-Success TAPIStatus returned by the live
        /// bridge into a structured <see cref="LacerteSDKError"/>, matching the
        /// <see cref="ILacerteBridge"/> contract ("failures throw") and the
        /// simulation backend (which throws on failure). Called AFTER the
        /// Success-only idempotency store so failures are never cached.
        /// </summary>
        /// <summary>
        /// R7-25 — bulk-write context pin. The bulk tools capture the active
        /// context once (and assert taxYear/readOnly against it) but each row
        /// re-reads <see cref="Context"/>; a <c>lacerte_set_context</c>
        /// landing mid-batch sent the remaining rows to a different
        /// datapath / year / module. Passing the captured context makes the
        /// row fail with 9016 ContextMismatch instead. Value equality: a
        /// re-set of the identical tuple is not a mismatch.
        /// </summary>
        private static void RequireExpectedContext(SessionContext actual, SessionContext? expected, string op)
        {
            if (expected == null || actual == expected) return;
            throw new LacerteSDKError(SyntheticStatusCodes.ContextMismatch,
                new Dictionary<string, object?>
                {
                    ["op"] = op,
                    ["reason"] = "The active session context changed after this batch started (a concurrent lacerte_set_context). The row was not written; re-run the batch against the intended context.",
                    ["expectedDataPath"] = expected.DataPath,
                    ["expectedTaxYear"] = expected.Year,
                    ["expectedModule"] = expected.Module.ToString(),
                    ["actualDataPath"] = actual.DataPath,
                    ["actualTaxYear"] = actual.Year,
                    ["actualModule"] = actual.Module.ToString(),
                });
        }

        /// <summary>Env switch: <c>LACERTE_REQUIRE_APPROVAL=1</c> — real writes only through an approved proposal's commit.</summary>
        public const string RequireApprovalEnvVar = "LACERTE_REQUIRE_APPROVAL";

        /// <summary>
        /// True when the server runs with <c>LACERTE_REQUIRE_APPROVAL=1</c>: the
        /// direct write tools refuse real field / detail writes (9023) and only
        /// <c>lacerte_proposal_commit</c> (an approved, unchanged proposal) writes.
        /// Dry runs and client creation are not affected.
        /// </summary>
        public bool RequireApproval { get; internal set; }

        /// <summary>
        /// 9023 ApprovalRequired for a real write outside an approved proposal's
        /// commit while <see cref="RequireApproval"/> is on. Dry runs pass.
        /// </summary>
        internal void ThrowIfApprovalRequired(string op, bool dryRun)
        {
            if (dryRun || !RequireApproval || Proposals.ProposalCommitScope.IsActive) return;
            throw new LacerteSDKError(SyntheticStatusCodes.ApprovalRequired,
                new Dictionary<string, object?>
                {
                    ["op"] = op,
                    ["reason"] = "This server runs with " + RequireApprovalEnvVar + "=1: nothing is written to a return except by committing a proposal a person approved. "
                        + "Dry runs still work. Build a proposal (lacerte_proposal_create, lacerte_proposal_add_lines, lacerte_proposal_submit), have the operator approve it, then call lacerte_proposal_commit.",
                });
        }

        private static LacerteSDKError PreTy21LiveWriteRefusal(SessionContext ctx, string clientNumber)
            => new LacerteSDKError(SyntheticStatusCodes.SimulationOnly,
                new Dictionary<string, object?>
                {
                    ["op"] = "WriteField",
                    ["reason"] = "Pre-TY21 live writes require a ClientNumber → row-number lookup that is not yet implemented (Todo task #51 follow-up). Use TY21+ or run in simulation mode.",
                    ["year"] = ctx.Year,
                    ["module"] = ctx.Module.ToString(),
                    ["clientNumber"] = clientNumber,
                });

        private static void ThrowIfWriteFailed(int status, string op, Dictionary<string, object?> context)
        {
            if (status == StatusCodes.Success) return;
            context["op"] = op;
            throw new LacerteSDKError(status, context);
        }

        /// <summary>
        /// Detail-row write; returns the TAPIStatus only. See
        /// <see cref="WriteDetailWithOutcome"/> for the backup path and the
        /// read-back result.
        /// </summary>
        public async Task<int> WriteDetail(
            string clientNumber, DetailRow row, int? replaceIndex = null,
            bool dryRun = false, string? idempotencyKey = null,
            CancellationToken cancellationToken = default,
            SessionContext? expectedContext = null)
        {
            var outcome = await WriteDetailWithOutcome(clientNumber, row, replaceIndex, dryRun,
                idempotencyKey, cancellationToken, expectedContext).ConfigureAwait(false);
            return outcome.Status;
        }

        /// <summary>
        /// Detail-row write. Row content is validated here in both modes
        /// (BridgeInputValidation.ValidateDetailRowContent) on top of the tool
        /// layer's shape checks — the SDK does not validate detail rows.
        /// <para>
        /// FP-2 — live mode writes over ODBC when LACERTE_LIVE_DETAIL_WRITES=1
        /// (9202 otherwise): backup of the client's detail rows before the
        /// first write, INSERT in a separate worker process, fresh read-back
        /// (LacerteSessionManager.Live.cs). The outcome carries the backup path
        /// and whether the read-back confirmed the row.
        /// </para>
        /// </summary>
        public async Task<DetailWriteOutcome> WriteDetailWithOutcome(
            string clientNumber, DetailRow row, int? replaceIndex = null,
            bool dryRun = false, string? idempotencyKey = null,
            CancellationToken cancellationToken = default,
            SessionContext? expectedContext = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ctx = RequireContext();
            RequireExpectedContext(ctx, expectedContext, "WriteDetail");
            RequireRegistered();
            // Detail-row writes target a whole row (Series/Code/Amount) — no
            // single "field" to name, so we surface just the operation +
            // active module/year via RejectIfReadOnly's context payload.
            // P14-002 — no AssertWritable here; see DECISIONS.md "Detail-row +
            // whole-row writes are outside the access-map gate". The map's
            // (module|table|field) key shape can't address detail rows.
            // Safety net: DetailsTools.ValidateDetailWrite handles row-shape
            // validation before this method is invoked.
            RejectIfReadOnly(ctx, "WriteDetail");
            ThrowIfApprovalRequired("WriteDetail", dryRun);
            // R7-06 — trim like the read path.
            clientNumber = RequireClientNumber(clientNumber, "WriteDetail");
            // R7-12 — bridge row-content rules (length caps, control chars,
            // numeric Code, finite Amount) in BOTH modes.
            if (row is null) throw new ArgumentNullException(nameof(row));
            // R7-SRC — normalize to the SDK detail-file vocabulary before the
            // content check, the fingerprint and the dispatch (both modes):
            // TSJ T/S/J → Taxpayer/Spouse/Joint; Source case → Source/Nonsource.
            // Invalid values pass through unchanged so the validator rejects them.
            // Shared with lacerte_detail_write_bulk's preview-token fingerprint.
            row = NormalizeDetailVocabulary(row);
            BridgeInputValidation.ValidateDetailRowContent(row, "WriteDetail");
            // Round 6 — never while the client is open in Lacerte (9028), dry run included.
            LacerteLock.AssertNotOpen(ctx.DataPath, clientNumber, ctx.Module, ctx.Year, LockFileExists, "WriteDetail");

            // FP-2 — set by whichever branch runs (replay / live / sim).
            DetailWriteOutcome? outcome = null;
            // Round 15 — sim: typed rows already at the row's place (live carries them in outcome).
            IReadOnlyList<DetailRow>? simAtPlace = null;
            int status = await ExecuteWithIdempotencyLock<int>(idempotencyKey, async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                // P14-042 — only compute payload when an idempotency key exists.
                // P18 — dryRun in the fingerprint; see WriteField for context.
                // R6-03 — session context triple in the fingerprint; see
                // WriteField for the silent-cross-context-replay rationale.
                // Round 10 — a dry run never enters the cache (see CacheKeyFor).
                var cacheKey = CacheKeyFor(idempotencyKey, dryRun);
                string payload = string.IsNullOrEmpty(cacheKey)
                    ? string.Empty
                    : BuildPayload("WriteDetail", ctx.DataPath, ctx.Year, ctx.Module.ToString(),
                        clientNumber, row, replaceIndex, false);
                string dryRunPayload = string.IsNullOrEmpty(cacheKey)
                    ? string.Empty
                    : BuildPayload("WriteDetail", ctx.DataPath, ctx.Year, ctx.Module.ToString(),
                        clientNumber, row, replaceIndex, true);

                if (TryReplayIdempotent(cacheKey, payload, out int cached, dryRunPayload))
                {
                    if (cached == SyntheticStatusCodes.WriteNotVerified)
                    {
                        // A pinned "may have landed" key (see the catch below):
                        // never append again under this key.
                        throw new LacerteSDKError(SyntheticStatusCodes.WriteNotVerified, new Dictionary<string, object?>
                        {
                            ["op"] = "WriteDetail",
                            ["clientNumber"] = clientNumber,
                            ["series"] = row.Series,
                            ["code"] = row.Code,
                            ["idempotencyReplay"] = true,
                            ["reason"] = "An earlier call with this idempotency key may already have added this row, so it was NOT written again. "
                                + "Check the client's detail rows with lacerte_detail_read; only if the row is missing, write it with a NEW idempotency key.",
                        });
                    }
                    outcome = new DetailWriteOutcome(cached,
                        Mode == SessionMode.Live ? KnownDetailSnapshot(ctx, clientNumber) : null, null,
                        "Replayed from the idempotency cache: no new write was made; this is the original write's result.");
                    return cached;
                }

                // F11 — log AFTER read-only + idempotency gates. row is logged
                // verbatim; WireLog.Redact strips SSN/EIN/BankAccountNumber/
                // RoutingNumber before the line hits disk.
                int result = await WireLog.Record<int>("WriteDetail",
                    new { clientNumber, row, replaceIndex, dryRun }, async () =>
                {
                    int inner;
                    if (Mode == SessionMode.Live)
                    {
                        // Phase 9 task #67 — bridge wire-up. Live verification
                        // deferred to Windows + Lacerte box.
                        if (_bridge == null)
                        {
                            throw new LacerteSDKError(SyntheticStatusCodes.BridgeUnavailable);
                        }
                        // P17-001 — fail-CLOSED at the session chokepoint when
                        // replaceIndex is supplied in live mode. The SDK's
                        // SDK documents no COM detail write / update-by-index (R7-SRC); the prior
                        // behavior silently dropped replaceIndex (two
                        // `_ = replaceIndex;` discards) so an operator-requested
                        // row REPLACE became a live APPEND while the tool
                        // returned statusCode=Success — the textbook two-mode-
                        // discipline violation. Throwing here BEFORE the
                        // dryRun branch keeps the gate identical for both
                        // dryRun and non-dryRun live calls (otherwise a
                        // dryRun=true probe would mask the divergence from
                        // the operator). Bridge.Writer.WriteDetail and
                        // LacerteAccessClient.WriteDetail also throw 9019
                        // defense-in-depth for any direct caller.
                        if (replaceIndex.HasValue)
                        {
                            throw new LacerteSDKError(SyntheticStatusCodes.LiveReplaceIndexUnsupported,
                                new Dictionary<string, object?>
                                {
                                    ["op"] = "WriteDetail",
                                    ["clientNumber"] = clientNumber,
                                    ["replaceIndex"] = replaceIndex.Value,
                                });
                        }
                        // FP-2 — off unless LACERTE_LIVE_DETAIL_WRITES=1. The
                        // dry run refuses exactly where the commit would
                        // (R7-13): same client-number check, same 9202.
                        if (!LiveDetailWritesEnabled)
                        {
                            BridgeInputValidation.ValidateClientNumber(clientNumber, "WriteDetail");
                            throw Bridge.Writer.LiveDetailWriteRefusal(clientNumber);
                        }
                        if (dryRun)
                        {
                            // Validate + build the INSERT; no read, no backup,
                            // no worker process.
                            var preview = LivePreviewDetailRow(ctx, clientNumber, row);
                            outcome = preview;
                            inner = preview.Status;
                        }
                        else
                        {
                            // FP-2 — the SDK's COM library has no detail-write
                            // method; the row goes in over ODBC, out of process.
                            // NOT wrapped in AutoReconnect: the detail file is
                            // append-only, so a retry after a committed INSERT
                            // would duplicate the row.
                            DetailWriteOutcome committed;
                            try
                            {
                                // Off the caller's thread: the commit blocks on
                                // the per-client lock and the worker process
                                // (up to DetailWriteTimeout).
                                committed = await Task.Run(
                                    () => LiveCommitDetailRow(ctx, clientNumber, row, cancellationToken, idempotencyKey))
                                    .ConfigureAwait(false);
                            }
                            catch (LacerteSDKError ex) when (DetailRowMayHaveLanded(ex))
                            {
                                // NOT the field-write rule. Detail rows are
                                // APPEND-only: forgetting the key after a 9022
                                // or a worker failure whose row is (or may be)
                                // in the file let a same-key retry append a
                                // second copy. Pin the key to a terminal
                                // "may have landed" result instead; the replay
                                // above tells the caller to check the rows and
                                // use a NEW key only if the row is missing.
                                StoreIdempotent(cacheKey, payload, SyntheticStatusCodes.WriteNotVerified);
                                throw;
                            }
                            outcome = committed;
                            inner = committed.Status;
                        }
                    }
                    else if (dryRun)
                    {
                        // P14-043 — per-operation undo. Capture (clientNumber,
                        // index, priorRow) inside the lock, mutate, restore on
                        // exit. O(1) vs old whole-module snapshot.
                        //
                        // P18 — serialize capture → write → undo against
                        // other concurrent writes on the same client. The
                        // append-path undo blindly trims Count-1 today; even
                        // with this lock the append path also gets the
                        // reference-equality remove fix below as
                        // defense-in-depth. See WriteField for full reasoning.
                        Action? undo = null;
                        // R7-35 — exclusive sim gate (outer) so no sim read
                        // observes the write→undo window. No await inside.
                        _simGate.EnterWriteLock();
                        try
                        {
                            lock (GetClientWriteLock(clientNumber))
                            {
                                try
                                {
                                    inner = ApplySimDetailWriteWithUndo(ctx, clientNumber, row, replaceIndex, out undo, out simAtPlace);
                                }
                                finally
                                {
                                    undo?.Invoke();
                                }
                            }
                        }
                        finally
                        {
                            _simGate.ExitWriteLock();
                        }
                    }
                    else
                    {
                        // P18 — non-dry-run path takes the same per-client
                        // lock so a concurrent dry-run probe cannot interleave
                        // with the real write's mutation. See WriteField.
                        lock (GetClientWriteLock(clientNumber))
                        {
                            inner = ApplySimDetailWrite(ctx, clientNumber, row, replaceIndex, out simAtPlace);
                        }
                    }
                    return inner;
                }).ConfigureAwait(false);

                // R6-04 — only cache Success; see WriteField for rationale
                // (live bridge returns raw status ints; a cached failure was
                // sticky for 24h and the retry could never succeed).
                if (result == StatusCodes.Success)
                {
                    StoreIdempotent(cacheKey, payload, result);
                }
                // R7-01 — see WriteField.
                ThrowIfWriteFailed(result, "WriteDetail", new Dictionary<string, object?>
                {
                    ["clientNumber"] = clientNumber,
                    ["series"] = row.Series,
                    ["code"] = row.Code,
                });
                return result;
            }).ConfigureAwait(false);

            if (outcome != null)
            {
                return outcome.Status == status ? outcome : outcome with { Status = status };
            }
            return new DetailWriteOutcome(status, null, null,
                dryRun
                    ? (replaceIndex.HasValue
                        ? "Dry run: validated and rolled back; nothing was written."
                        : "Dry run: validated and rolled back; " + DryRunPlaceNote(simAtPlace) + " Nothing was written.")
                    : "Simulation mode: the row was written to the in-memory store; there is no Lacerte read-back or backup.",
                simAtPlace);
        }

        /// <summary>
        /// Creates a new client. Returns <see cref="CreateClientResult"/> with
        /// the assigned ClientNumber on success.
        /// </summary>
        public async Task<CreateClientResult> CreateClient(
            CreateClientArgs args, bool dryRun = false, string? idempotencyKey = null,
            CancellationToken cancellationToken = default,
            SessionContext? expectedContext = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ctx = RequireContext();
            RequireExpectedContext(ctx, expectedContext, "CreateClient");
            // R6-22 — registration gate at the chokepoint, matching
            // WriteField/WriteDetail. Previously only the sim path enforced
            // NotSignedIn (via SimulationStore.SimulateCreateClient), so a
            // live dryRun CreateClient — which short-circuits before the
            // wire — skipped the gate entirely and reported Success to an
            // unregistered operator while sim threw NotSignedIn. Two-mode
            // discipline requires the modes to agree.
            RequireRegistered();
            // CreateClient writes a whole DATA1 row (5-field ctor on the SDK
            // side); there is no single field to surface, so the read-only
            // rejection just carries the operation + active module/year.
            // P14-002 — no AssertWritable here; see DECISIONS.md "Detail-row +
            // whole-row writes are outside the access-map gate". CreateClient
            // writes an entire row whose fields aren't enumerable until after
            // the SDK assigns the row; client-side safety is ClientID length
            // (here) + SimulateCreateClient's full TAPIStatus gate chain.
            RejectIfReadOnly(ctx, "CreateClient");
            if (args == null) throw new ArgumentNullException(nameof(args));
            // Live SDK creates are off by default (9025): on TY2025 every one seen
            // so far left a record Lacerte can't show and nothing can remove.
            // Dry runs and simulation are not affected.
            if (!dryRun) RequireSdkCreateAllowed("CreateClient");
            // R7-12 — bridge free-text rules (50-char name caps, control
            // chars) in BOTH modes; previously live-only.
            BridgeInputValidation.ValidateCreateClientText(
                args.TaxType, args.FirstName, args.LastName, args.EmailId, "CreateClient");

            return await ExecuteWithIdempotencyLock<CreateClientResult>(idempotencyKey, async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                // P14-042 — only compute payload when an idempotency key exists.
                // P18 — dryRun in the fingerprint; see WriteField for context.
                // CreateClient's dry-run cache poison is particularly severe
                // because the cached `(Success, ClientNumber=null)` makes the
                // real-write retry return Success with no ClientNumber — the
                // operator silently never gets a client created.
                // R6-03 — session context triple in the fingerprint; see
                // WriteField. For CreateClient the cross-context replay was
                // the worst of the three: same key across modules replayed
                // the module-I result and no client was ever created in
                // module C.
                // Round 10 — a dry run never enters the cache (see CacheKeyFor).
                var cacheKey = CacheKeyFor(idempotencyKey, dryRun);
                string payload = string.IsNullOrEmpty(cacheKey)
                    ? string.Empty
                    : BuildPayload("CreateClient", ctx.DataPath, ctx.Year, ctx.Module.ToString(),
                        args, false);
                string dryRunPayload = string.IsNullOrEmpty(cacheKey)
                    ? string.Empty
                    : BuildPayload("CreateClient", ctx.DataPath, ctx.Year, ctx.Module.ToString(),
                        args, true);

                if (TryReplayIdempotent(cacheKey, payload, out CreateClientResult cached, dryRunPayload))
                {
                    return cached;
                }

                // Client-side validation per agent 06 §6.
                if (string.IsNullOrEmpty(args.ClientId) || args.ClientId.Length > 8)
                {
                    throw new LacerteSDKError(SyntheticStatusCodes.ClientIDTooLong,
                        new Dictionary<string, object?> { ["clientId"] = args.ClientId });
                }
                if (ctx.Year < 2018)
                {
                    throw new LacerteSDKError(SyntheticStatusCodes.TaxYearTooOld,
                        new Dictionary<string, object?> { ["taxYear"] = ctx.Year });
                }

                // P15-059 — defense-in-depth canonicalization. The tool layer
                // (CreateClientTools) already canonicalizes operator-supplied
                // aliases ("1040" → "Individual", "1120S" → "SCorporate", ...)
                // before constructing CreateClientArgs, but a direct caller of
                // _session.CreateClient that bypassed the tool would otherwise
                // re-introduce sim/live divergence. The live SDK's
                // IClient.TaxType (TaxModule) ctor rejects form-number variants with
                // TaxModuleMismatch (14); sim accepts them via AcceptsTaxType.
                // Canonicalize here so the value that flows into both
                // ApplySimCreateClient and _bridge.CreateClient is always the
                // spec-mandated ReturnType. When CanonicalizeTaxType returns
                // null (unknown module OR alias not in the module's set), we
                // leave args.TaxType unchanged so the downstream sim
                // TaxModuleMismatch gate fires with the same payload it does
                // today (preserves existing test expectations).
                var canonicalTaxType = Modules.CanonicalizeTaxType(ctx.Module, args.TaxType);
                if (canonicalTaxType != null && !string.Equals(canonicalTaxType, args.TaxType, StringComparison.Ordinal))
                {
                    args = args with { TaxType = canonicalTaxType };
                }

                // F11 — log AFTER client-side validation gates (read-only +
                // ClientID length + taxYear floor). args is logged verbatim;
                // WireLog redacts secret fields before disk.
                CreateClientResult result = await WireLog.Record<CreateClientResult>(
                    "CreateClient", new { args, dryRun }, async () =>
                {
                    CreateClientResult inner;
                    if (Mode == SessionMode.Live)
                    {
                        // Phase 9 task #67 — bridge wire-up. Live verification
                        // deferred to Windows + Lacerte box.
                        if (_bridge == null)
                        {
                            throw new LacerteSDKError(SyntheticStatusCodes.BridgeUnavailable);
                        }
                        if (dryRun)
                        {
                            // CreateClient on the SDK has no dry-run primitive;
                            // honor dryRun by short-circuiting before the wire call.
                            // Return a synthetic Success without a ClientNumber so
                            // callers can distinguish dry-run from real allocation.
                            inner = new CreateClientResult(StatusCodes.Success, null);
                        }
                        else
                        {
                            var appId = Bridge.Registration.GetStoredAppId()?.ToString("D") ?? string.Empty;
                            // F12 — wrap in AutoReconnect. P18 — opName surfaces
                            // in retry log records; CreateClient is one of the
                            // append-only ops DECISIONS.md flags as REQUIRING
                            // post-call verification on retry (the SDK's
                            // IClientIDDuplicated=9 rejection on attempts 2+
                            // can MASK a successful commit on attempt 1).
                            var bridgeResult = await AutoReconnect.WithRetry<BridgeCreateClientResult>(() =>
                                Task.FromResult(_bridge.CreateClient(
                                    appId, ctx.DataPath, ctx.Year, ctx.Module,
                                    args.ClientId, args.TaxType,
                                    args.FirstName, args.LastName, args.EmailId)),
                                opName: "CreateClient")
                                .ConfigureAwait(false);
                            inner = new CreateClientResult(bridgeResult.Status, bridgeResult.ClientNumber);
                        }
                    }
                    else if (dryRun)
                    {
                        // P14-043 — per-operation undo. CreateClient mints a
                        // ClientNumber + adds one Clients entry; undo decrements
                        // NextClientNumber + removes the entry.
                        // R7-10 — under the exclusive _simGate so the phantom client
                        // is never visible to ListClients/ReadClient and a
                        // concurrent real create of the same ClientId can't
                        // see it as a duplicate.
                        inner = UnderSimWrite(() =>
                        {
                            Action? undo = null;
                            try
                            {
                                return ApplySimCreateClientWithUndo(ctx, args, out undo);
                            }
                            finally
                            {
                                undo?.Invoke();
                            }
                        });
                        // R6-22 — sim dryRun returns a null ClientNumber to
                        // match live dryRun (which short-circuits before the
                        // wire and cannot mint). The undo above already
                        // rolled the mint back, so the number the sim minted
                        // refers to nothing — returning it would leak an
                        // identifier a follow-up read can never resolve, and
                        // the two modes would be trivially distinguishable.
                        inner = new CreateClientResult(inner.Status, null);
                    }
                    else
                    {
                        // R7-10 — the sim duplicate-ClientId scan and the
                        // mint were separate steps; two concurrent creates of
                        // the same ClientId both succeeded (live rejects the
                        // second with DuplicateClient). Serialize them.
                        inner = UnderSimWrite(() => ApplySimCreateClient(ctx, args));
                    }
                    return inner;
                }).ConfigureAwait(false);

                // R6-04 — only cache Success; see WriteField for rationale.
                // The live bridge can RETURN a non-Success status (e.g.
                // DuplicateClient, DBFNotAccessable) without throwing;
                // caching it made the failure sticky under the key for 24h.
                if (result.Status == StatusCodes.Success)
                {
                    StoreIdempotent(cacheKey, payload, result);
                }
                else
                {
                    // Accuracy: a non-Success status from the live bridge (e.g.
                    // DBFNotAccessable when the return is open in Lacerte) is a
                    // FAILED write. Returning it as a value let callers (notably
                    // the bulk tools) count it as success. Sim throws on failure,
                    // so throwing here also restores two-mode parity.
                    throw new LacerteSDKError(result.Status, new Dictionary<string, object?>
                    {
                        ["op"] = "CreateClient",
                    });
                }
                return result;
            }).ConfigureAwait(false);
        }

        // ===================================================================
        // Internals — guards
        // ===================================================================

        private SessionContext RequireContext()
        {
            var ctx = Context;
            if (ctx == null)
            {
                throw new LacerteSDKError(SyntheticStatusCodes.ContextNotSet);
            }
            // P15-043 — proactive 24h auth expiry probe. Without this gate
            // a tool call after the +24h ticket window hits the SDK and
            // gets back the raw integer 203 NotSignedIn with no remediation
            // hint. LoginExpired (9007) carries the operator-friendly
            // "Run `lacerte-mcp register` to re-authenticate" string. The check
            // is free (one DateTimeOffset comparison) and turns the
            // cliff-edge 24h failure into a clean structured error.
            ThrowIfAuthExpired();
            return ctx;
        }

        // P15-050 — manager-side IsRegistered gate. CLAUDE.md "Simulation
        // and live must be observationally identical for the happy path"
        // requires this: without it, sim accepts WriteField/ReadClient/etc
        // before any Register() call (the SDK would reject with NotSignedIn
        // 203). Sim's IsRegistered latch is set by Register() AccessGranted
        // (lines 244, 228), so a fresh manager that never called Register
        // surfaces the same NotSignedIn the SDK would emit.
        //
        // Call this AFTER RequireContext at every read/write chokepoint
        // (except SessionStatus — which is the operator's escape hatch
        // and must NOT gate on registration).
        private void RequireRegistered()
        {
            if (!IsRegistered)
            {
                throw new LacerteSDKError(StatusCodes.NotSignedIn,
                    new Dictionary<string, object?>
                    {
                        ["reason"] = "Register() must succeed (AccessGranted) before this operation. " +
                                     "In live mode the SDK would reject with NotSignedIn 203; the sim path " +
                                     "matches that behavior so flows are observationally identical (CLAUDE.md " +
                                     "two-mode discipline).",
                    });
            }
        }

        // P15-043 — synchronous probe. Throws LoginExpired (9007) when
        // ExpiresAt has lapsed; never fires before Register() (ExpiresAt
        // is null until AccessGranted, and those pre-register failures
        // surface via RequireContext / RequireRegistered separately).
        // Side-effect: flips IsRegistered to false so SessionStatus is
        // honest about the now-expired state.
        private void ThrowIfAuthExpired()
        {
            if (ExpiresAt.HasValue && DateTimeOffset.UtcNow >= ExpiresAt.Value)
            {
                IsRegistered = false;
                throw new LacerteSDKError(SyntheticStatusCodes.LoginExpired,
                    new Dictionary<string, object?>
                    {
                        ["expiredAt"] = ExpiresAt.Value.ToString("O"),
                        ["minutesPastExpiry"] = (DateTimeOffset.UtcNow - ExpiresAt.Value).TotalMinutes,
                    });
            }
        }

        // Synchronous read-only gate — fires before ANY await on writes.
        // <paramref name="fieldName"/>, when supplied by the caller, lets the
        // 9001 error message name the specific field the write was targeting
        // (follow-up F3). Active context (module/table) is included so the
        // operator sees the full coordinates of the rejected write.
        // R7-09 — takes the context the caller already captured. Re-reading
        // Context here let a concurrent lacerte_set_context flip readOnly
        // between the write's capture and this check, so a write could run
        // against a read-only tuple (or be spuriously rejected).
        private static void RejectIfReadOnly(SessionContext ctx, string operation, int? table = null, string? fieldName = null)
        {
            var scope = SessionScope.Current;
            // HTTP mode: a write with no connection scope can't be tied to a
            // device's access level, so it is refused (fail closed).
            var scopeMissing = scope == null && SessionScope.Required;
            if (!ctx.ReadOnly && scope?.ReadOnlyAccess != true && !scopeMissing) return;

            var reason = fieldName == null
                ? $"Read-only session: {operation} rejected."
                : $"Read-only session: {operation} on field '{fieldName}' rejected.";

            var data = new Dictionary<string, object?>
            {
                ["operation"] = operation,
                ["module"] = ctx.Module.ToString(),
                ["taxYear"] = ctx.Year,
                ["reason"] = reason,
            };
            if (table.HasValue) data["table"] = table.Value;
            if (fieldName != null) data["field"] = fieldName;

            throw new LacerteSDKError(SyntheticStatusCodes.FieldIsReadOnly, data);
        }

        // ===================================================================
        // Internals — sim adapters
        //
        // Sim helpers below operate on ModuleStore directly rather than
        // delegating to SimulationStore.SimulateFieldWrite / WriteDetail.
        // The store methods exist (Phase 2 tasks #19-21) but layer in their
        // own TAPIStatus guards (e.g. NotSignedIn checks) that this manager
        // either runs at a different gate-order point or doesn't need;
        // double-checking would change observable error ordering. Keep the
        // direct path for field/detail writes.
        //
        // CreateClient IS delegated to SimulationStore.SimulateCreateClient
        // (P14-030) because the spec-faithful gate chain there (IsRegistered
        // → year → length → regex → TaxType↔Module → duplicate) was being
        // bypassed when callers reached the session manager directly, making
        // sim and live observationally divergent.
        // ===================================================================

        private ModuleStore RequireSimModule(SessionContext ctx)
        {
            return _sim!.GetOrAddModule(ctx.DataPath, ctx.Year, ctx.Module);
        }

        private int ApplySimFieldWrite(
            SessionContext ctx, int table, string clientNumber, string field, object? value,
            int? subClientID, string? stateAbbrev, bool useNewApis)
        {
            Action? _;
            return ApplySimFieldWriteWithUndo(ctx, table, clientNumber, field, value,
                subClientID, stateAbbrev, useNewApis, out _, registerUndo: false);
        }

        // P14-043 — overload that captures a per-operation undo closure so
        // dry-run can roll back in O(1) instead of cloning the whole module.
        // When registerUndo is false, undo is set to null and the call is
        // a normal (non-dry-run) write.
        private int ApplySimFieldWriteWithUndo(
            SessionContext ctx, int table, string clientNumber, string field, object? value,
            int? subClientID, string? stateAbbrev, bool useNewApis, out Action? undo)
        {
            return ApplySimFieldWriteWithUndo(ctx, table, clientNumber, field, value,
                subClientID, stateAbbrev, useNewApis, out undo, registerUndo: true);
        }

        private int ApplySimFieldWriteWithUndo(
            SessionContext ctx, int table, string clientNumber, string field, object? value,
            int? subClientID, string? stateAbbrev, bool useNewApis,
            out Action? undo, bool registerUndo)
        {
            // useNewApis is observable here — live mode in Phase 9 picks
            // UpdateTaxReturn vs WriteToDBFDatabase based on it. In sim both
            // paths share the same writer because the store is the canonical
            // source either way.
            _ = useNewApis;

            undo = null;
            var module = RequireSimModule(ctx);

            // P18-022 / R6-23 — DBF-lock latch. SimulationStore.SimulateFieldWrite
            // checks IsTableLocked before its row lookup so the sim can
            // rehearse the live "return is open in Lacerte's UI" failure
            // (TAPIStatus 2 DBFNotAccessable). This adapter bypasses the
            // store method, so without the same check the latch was dead on
            // the actual lacerte_field_write tool path. Fires before the row
            // lookup to match the store's ordering (a locked DBF can't even
            // surface row metadata).
            if (_sim!.IsTableLocked(ctx.Year, ctx.Module, table))
            {
                throw new LacerteSDKError(StatusCodes.DBFNotAccessable,
                    new Dictionary<string, object?>
                    {
                        ["table"] = table,
                        ["clientNumber"] = clientNumber,
                        ["module"] = ctx.Module.ToString(),
                        ["taxYear"] = ctx.Year,
                    });
            }

            DbfRow? row = null;
            switch (table)
            {
                case 1:
                    module.Clients.TryGetValue(clientNumber, out row);
                    break;
                case 2:
                    if (!subClientID.HasValue || subClientID.Value <= 0)
                        throw new LacerteSDKError(SyntheticStatusCodes.SubClientIDRequired);
                    module.SubClients.TryGetValue((clientNumber, subClientID.Value), out row);
                    break;
                case 3:
                    if (string.IsNullOrEmpty(stateAbbrev))
                        throw new LacerteSDKError(SyntheticStatusCodes.StateAbbrevRequired);
                    module.States.TryGetValue((clientNumber, stateAbbrev!), out row);
                    break;
                case 4:
                    if (!subClientID.HasValue || subClientID.Value <= 0)
                        throw new LacerteSDKError(SyntheticStatusCodes.SubClientIDRequired);
                    if (string.IsNullOrEmpty(stateAbbrev))
                        throw new LacerteSDKError(SyntheticStatusCodes.StateAbbrevRequired);
                    module.StateSubs.TryGetValue((clientNumber, subClientID.Value, stateAbbrev!), out row);
                    break;
                case 5:
                    module.Statuses.TryGetValue(clientNumber, out row);
                    break;
                case 6:
                    module.Displays.TryGetValue(clientNumber, out row);
                    break;
                default:
                    throw new LacerteSDKError(StatusCodes.DBNotSupported,
                        new Dictionary<string, object?> { ["table"] = table });
            }

            if (row == null)
            {
                throw new LacerteSDKError(StatusCodes.OutOfIndex,
                    new Dictionary<string, object?>
                    {
                        ["table"] = table,
                        ["clientNumber"] = clientNumber,
                    });
            }

            // Capture the prior value (if any) BEFORE mutating so dry-run can
            // restore it exactly. A missing entry undoes by Remove; an existing
            // entry undoes by re-assigning the prior boxed value.
            if (registerUndo)
            {
                var capturedRow = row;
                var capturedField = field;
                var hadPrior = row.Fields.TryGetValue(field, out var priorValue);
                undo = () =>
                {
                    if (hadPrior) capturedRow.Fields[capturedField] = priorValue;
                    // P18-001: ConcurrentDictionary exposes TryRemove (Remove(TKey)
                    // is only available via explicit IDictionary interface).
                    else capturedRow.Fields.TryRemove(capturedField, out _);
                };
            }

            row.Fields[field] = value;
            return StatusCodes.Success;
        }

        private int ApplySimDetailWrite(SessionContext ctx, string clientNumber, DetailRow row, int? replaceIndex,
            out IReadOnlyList<DetailRow>? atPlace)
        {
            Action? _;
            return ApplySimDetailWriteWithUndo(ctx, clientNumber, row, replaceIndex, out _, registerUndo: false, out atPlace);
        }

        // P14-043 — overload that captures an O(1) per-op undo for dry-run.
        private int ApplySimDetailWriteWithUndo(
            SessionContext ctx, string clientNumber, DetailRow row, int? replaceIndex, out Action? undo,
            out IReadOnlyList<DetailRow>? atPlace)
        {
            return ApplySimDetailWriteWithUndo(ctx, clientNumber, row, replaceIndex, out undo, registerUndo: true, out atPlace);
        }

        private int ApplySimDetailWriteWithUndo(
            SessionContext ctx, string clientNumber, DetailRow row, int? replaceIndex,
            out Action? undo, bool registerUndo, out IReadOnlyList<DetailRow>? atPlace)
        {
            undo = null;
            atPlace = null;
            var module = RequireSimModule(ctx);

            // P18-022 / R6-23 — DBF-lock latch for the per-client detail
            // file. Mirrors SimulationStore.WriteDetail (detail files are
            // not numbered DATA1-7; the convention is table=0). Fires
            // before the client-existence check to match the store's
            // ordering.
            if (_sim!.IsTableLocked(ctx.Year, ctx.Module, 0))
            {
                throw new LacerteSDKError(StatusCodes.DBFNotAccessable,
                    new Dictionary<string, object?>
                    {
                        ["clientNumber"] = clientNumber,
                        ["module"] = ctx.Module.ToString(),
                        ["taxYear"] = ctx.Year,
                        ["reason"] = "The per-client detail file is locked (open in Lacerte's UI). Close the return and retry.",
                    });
            }

            // R6-10 — never auto-vivify a detail list for a nonexistent
            // client. SimulationStore.WriteDetail (the tested contract)
            // returns DetailCreationError when the client has no detail
            // file; the prior GetOrAdd here returned Success for a typo'd
            // clientNumber AND seeded a permanent orphan list that
            // subsequent reads surfaced. Live returns DetailCreationError
            // for an unknown client — two-mode discipline requires the sim
            // tool path to agree.
            if (!module.Details.TryGetValue(clientNumber, out var list))
            {
                throw new LacerteSDKError(StatusCodes.DetailCreationError,
                    new Dictionary<string, object?>
                    {
                        ["clientNumber"] = clientNumber,
                        ["reason"] = "Client has no detail file in the active (dataPath, taxYear, module) cell. " +
                                     "Verify clientNumber via lacerte_client_list — detail files are created on the " +
                                     "create-client path, never implicitly by a detail write.",
                    });
            }
            lock (list)
            {
                // Round 13 / 15 — like live: an appended row never goes next to
                // a row already at that place (9029 calculated, 9030 typed or deleted).
                if (!replaceIndex.HasValue) atPlace = Odbc.DetailRowWriter.RefuseMarkedPlace(clientNumber, row, list);
                if (replaceIndex.HasValue)
                {
                    var i = replaceIndex.Value;
                    if (i < 0 || i >= list.Count)
                    {
                        throw new LacerteSDKError(StatusCodes.OutOfIndex,
                            new Dictionary<string, object?> { ["replaceIndex"] = i });
                    }
                    if (registerUndo)
                    {
                        var capturedList = list;
                        var capturedIndex = i;
                        var prior = list[i];
                        undo = () =>
                        {
                            lock (capturedList) { capturedList[capturedIndex] = prior; }
                        };
                    }
                    list[i] = row;
                }
                else
                {
                    if (registerUndo)
                    {
                        // P18 — identify "our" row by reference equality
                        // rather than blindly trimming the tail. With the
                        // per-client lock at WriteDetail above, concurrent
                        // appends from a different client cannot race the
                        // same list — but a future direct caller of this
                        // helper outside the lock would silently corrupt
                        // an unrelated row's removal on undo. Cheap
                        // defense-in-depth.
                        var capturedList = list;
                        var capturedRow = row;
                        undo = () =>
                        {
                            lock (capturedList)
                            {
                                for (int j = capturedList.Count - 1; j >= 0; j--)
                                {
                                    if (ReferenceEquals(capturedList[j], capturedRow))
                                    {
                                        capturedList.RemoveAt(j);
                                        break;
                                    }
                                }
                            }
                        };
                    }
                    list.Add(row);
                }
            }
            return StatusCodes.Success;
        }

        // P14-030 — delegate to SimulationStore.SimulateCreateClient so the
        // spec-faithful gate order (NotSignedIn → year → length → regex →
        // TaxType↔Module → duplicate) runs uniformly in sim. Translates the
        // (status, clientNumber) tuple back to the manager's throw-on-error
        // contract.
        private CreateClientResult ApplySimCreateClient(SessionContext ctx, CreateClientArgs args)
        {
            Action? _;
            return ApplySimCreateClientWithUndo(ctx, args, out _, registerUndo: false);
        }

        private CreateClientResult ApplySimCreateClientWithUndo(
            SessionContext ctx, CreateClientArgs args, out Action? undo)
        {
            return ApplySimCreateClientWithUndo(ctx, args, out undo, registerUndo: true);
        }

        private CreateClientResult ApplySimCreateClientWithUndo(
            SessionContext ctx, CreateClientArgs args, out Action? undo, bool registerUndo)
        {
            undo = null;
            var simArgs = new SimulateCreateClientArgs(
                ctx.DataPath, ctx.Year, ctx.Module,
                args.ClientId, args.TaxType,
                args.FirstName, args.LastName, args.EmailId);

            // Capture pre-state for undo BEFORE calling SimulateCreateClient so
            // a successful create can be rolled back atomically for dry-run.
            var module = registerUndo ? RequireSimModule(ctx) : null;
            var priorNext = module?.NextClientNumber ?? 0;

            var (status, clientNumber) = _sim!.SimulateCreateClient(simArgs);
            if (status != StatusCodes.Success)
            {
                throw new LacerteSDKError(status, new Dictionary<string, object?>
                {
                    ["clientId"] = args.ClientId,
                    ["taxType"] = args.TaxType,
                    ["module"] = ctx.Module.ToString(),
                });
            }

            if (registerUndo && module != null && clientNumber != null)
            {
                var capturedModule = module;
                var capturedClient = clientNumber;
                var capturedPriorNext = priorNext;
                undo = () =>
                {
                    capturedModule.Clients.TryRemove(capturedClient, out _);
                    capturedModule.Details.TryRemove(capturedClient, out _);
                    // P18 — only roll the counter back if no concurrent
                    // CreateClient incremented between our Increment
                    // (SimulationStore.SimulateCreateClient) and this undo.
                    // The previous unconditional Interlocked.Exchange could
                    // silently clobber a counter advanced by a parallel
                    // real CreateClient, allowing a subsequent mint to
                    // collide with the parallel call's ClientNumber and
                    // overwrite its row via `store.Clients[clientNumber] =
                    // row` (Dictionary indexer assignment, no throw, tax
                    // data lost). Failing the CAS "leaks" our reserved
                    // number — the next real mint just skips it. That's
                    // the correct tradeoff vs silent client overwrite.
                    Interlocked.CompareExchange(
                        ref capturedModule.NextClientNumber,
                        capturedPriorNext,
                        capturedPriorNext + 1);
                };
            }

            return new CreateClientResult(status, clientNumber);
        }

        // ===================================================================
        // Internals — row-shape clone for read paths
        //
        // Per-call deep clone of only the active module — cheaper than
        // SimulationStore.Snapshot/Restore (which clones every module) and
        // sufficient because dry-run writes only touch the active context's
        // module. See P14-043/P14-070 for the prior whole-module snapshot
        // removal.
        // ===================================================================

        private static Dictionary<string, object?> CloneRow(DbfRow src)
        {
            // P17-011 — emit canonical camelCase wire keys for the three
            // SDK-meta columns that CloneRow injects (clientNumber,
            // subClientId, stateAbbrev) to match the input-parameter
            // casing P16-054/P16-080 just enforced on every tool. The
            // operator-facing surface used to ship `ClientNumber` /
            // `SubClientID` / `StateAbbrev` (PascalCase) in response
            // payloads while accepting `clientNumber` / `subClientId` /
            // `stateAbbrev` (camelCase) on the way in — an LLM that
            // filtered `row.stateAbbrev === "CA"` would get undefined on
            // every row. Inside Fields the FoxPro DBF column codes
            // (`C1_0`, `C2_3`, …) stay verbatim — those are Lacerte's
            // source-of-truth field codes and must round-trip exactly.
            // Other Fields keys (e.g. `ClientID`, `FilingStatus`) are
            // normalized to camelCase only when they match one of the
            // known SDK-meta aliases the project renamed in P16 + P17;
            // the rest pass through to preserve seed-data shapes any
            // existing test fixture depends on.
            var dict = new Dictionary<string, object?>(src.Fields.Count + 3)
            {
                ["clientNumber"] = src.ClientNumber,
            };
            if (src.SubClientID.HasValue) dict["subClientId"] = src.SubClientID.Value;
            if (!string.IsNullOrEmpty(src.StateAbbrev)) dict["stateAbbrev"] = src.StateAbbrev;
            foreach (var kv in src.Fields)
            {
                dict[NormalizeWireKey(kv.Key)] = kv.Value;
            }
            return dict;
        }

        // P17-011 — narrow PascalCase → camelCase normalizer for the
        // known SDK-meta column aliases. Preserves FoxPro DBF column
        // codes (`C1_0`, `C2_3`, …) verbatim per the source-of-truth
        // contract. Conservative: only renames the small explicit set
        // of pre-P16 PascalCase aliases — never blindly lowercases
        // every PascalCase key, because some Fields entries (seed-data
        // ClientID, future schema columns) need to keep their exact
        // casing for downstream consumers.
        private static string NormalizeWireKey(string key)
        {
            switch (key)
            {
                case "ClientID": return "clientId";
                case "ClientNumber": return "clientNumber";
                case "SubClientID": return "subClientId";
                case "StateAbbrev": return "stateAbbrev";
                case "FirstName": return "firstName";
                case "LastName": return "lastName";
                case "EmailID": return "emailId";
                default: return key;
            }
        }

        // ===================================================================
        // Internals — idempotency cache
        // ===================================================================

        // P14-005 — wraps the (TryReplay → execute body → StoreIdempotent)
        // triple in a per-key SemaphoreSlim so concurrent same-key writes are
        // serialized. Null/empty key bypasses locking entirely (no idempotency
        // contract).
        //
        // P15-012 / P15-055 — lock entries are opportunistically evicted
        // alongside cache entries by EvictIdempotencyEntry, so the lock map
        // is bounded by IdempotencyCacheMaxEntries (10k) — same invariant
        // as the cache. The atomic-pair TryRemove in EvictIdempotencyEntry
        // keeps a NEW GetOrAdd from having its freshly-installed semaphore
        // destroyed (that race is closed).
        //
        // P18 (round-5 correction of P15-055 reasoning) — the prior round
        // assumed the worst case for an eviction-vs-waiter race was "one
        // extra body execution (observationally equivalent to a cache
        // miss)". That was wrong: the semaphore is DISPOSED, not just
        // unlinked, so a thread that captured the reference via GetOrAdd
        // BEFORE the evictor disposed it has its subsequent WaitAsync()
        // throw ObjectDisposedException. The body never runs and the
        // exception escapes WrapToolHandler as a generic 9203
        // InternalServerError — exactly the failure mode the idempotency
        // primitive was meant to prevent. Same hazard applies symmetrically
        // on Release after WaitAsync wins but the evictor wins the next
        // nanosecond. Bounded one-shot retry: catch ODE on attempt 0,
        // re-GetOrAdd a fresh semaphore, try once more; if that also races,
        // fall through to executing the body without serialization —
        // observationally equivalent to a cache miss, which is the
        // documented worst case.
        private async Task<T> ExecuteWithIdempotencyLock<T>(string? key, Func<Task<T>> body)
        {
            if (body == null) throw new ArgumentNullException(nameof(body));
            if (string.IsNullOrEmpty(key))
            {
                return await body().ConfigureAwait(false);
            }
            SemaphoreSlim? sem = null;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                var candidate = _idempotencyLocks.GetOrAdd(key!, _ => new SemaphoreSlim(1, 1));
                try
                {
                    await candidate.WaitAsync().ConfigureAwait(false);
                }
                catch (ObjectDisposedException)
                {
                    // Defensive (R7-03 no longer disposes evicted semaphores).
                    continue;
                }
                // R7-03 — ownership re-check. Between our GetOrAdd and our
                // WaitAsync the evictor may have removed this semaphore from
                // the map; a later same-key caller then mints a FRESH one and
                // the two bodies would run concurrently. Only proceed while
                // holding the semaphore that is still registered for the key;
                // otherwise release the orphan and retry against the live one.
                if (_idempotencyLocks.TryGetValue(key!, out var current)
                    && ReferenceEquals(current, candidate))
                {
                    sem = candidate;
                    break;
                }
                candidate.Release();
            }
            if (sem == null)
            {
                // Eight consecutive evictions inside our GetOrAdd→WaitAsync
                // window is not a realistic schedule. Degrade to unlocked
                // execution — equivalent to a cache miss, the documented
                // worst-case behavior.
                return await body().ConfigureAwait(false);
            }
            // P18-032 — stamp the acquire timestamp AFTER WaitAsync returns
            // so a snapshot reflects ACTUAL hold time (not enqueue time).
            // Stopwatch.GetTimestamp() is monotonic and never throws.
            _idempotencyLockHeldSince[key!] = Stopwatch.GetTimestamp();
            try
            {
                return await body().ConfigureAwait(false);
            }
            finally
            {
                // Clear the held-since marker BEFORE Release so a concurrent
                // observer can't see "still held" after the semaphore went
                // back to CurrentCount=1.
                _idempotencyLockHeldSince.TryRemove(key!, out _);
                // Symmetric race: if eviction won between our successful
                // WaitAsync and this finally, Release on a disposed
                // semaphore throws ObjectDisposedException. The body already
                // ran and the caller's contract is met — swallow.
                try { sem.Release(); }
                catch (ObjectDisposedException) { /* see comment above */ }
            }
        }

        // P15-012 / P15-055 — atomic remove + dispose of the lock entry
        // alongside the cache entry, so the lock map stays a strict subset
        // of the cache map. Uses the ConcurrentDictionary KeyValuePair
        // overload of TryRemove (atomic compare-and-remove) so a concurrent
        // GetOrAdd that swapped in a new semaphore between TryGetValue and
        // TryRemove does NOT get its semaphore destroyed.
        //
        // Skip dispose if CurrentCount != 1 (held or waiters present): the
        // next eviction cycle will catch it once the holder releases. This
        // bounds the worst-case lock-map size at IdempotencyCacheMaxEntries +
        // (currently held entries) — practically the same as the cache cap.
        /// <summary>
        /// Drops a cached write result so a retry with the same key re-executes.
        /// Used when a write the SDK accepted fails read-back verification
        /// (9022): the cached Success must not replay over a write that didn't
        /// stick, or every retry would short-circuit and fail again.
        /// </summary>
        /// <summary>
        /// True when a failed live detail write's row is, or may be, in the
        /// detail file: a failed read-back (9022), or a worker failure whose
        /// re-read said the row is there or couldn't tell.
        /// </summary>
        internal static bool DetailRowMayHaveLanded(LacerteSDKError ex)
        {
            if (ex.StatusCode == SyntheticStatusCodes.WriteNotVerified) return true;
            return ex.Context != null
                   && ex.Context.TryGetValue("rowWritten", out var w)
                   && (string.Equals(w as string, "yes", StringComparison.Ordinal)
                       || string.Equals(w as string, "unknown", StringComparison.Ordinal));
        }

        internal void ForgetIdempotencyKey(string? key)
        {
            if (string.IsNullOrEmpty(key)) return;
            if (_idempotencyCache.TryRemove(key!, out _))
            {
                PersistIdempotencyCacheToDisk();
            }
        }

        private void EvictIdempotencyEntry(string key)
        {
            _idempotencyCache.TryRemove(key, out _);
            // R7-03 — take the semaphore non-blockingly before removing it.
            // The old CurrentCount==1 check raced: a waiter could acquire
            // between the check and the Remove, after which the semaphore
            // was disposed under it and the next same-key caller minted a
            // fresh one (two bodies running concurrently). Holding it across
            // the Remove closes that window; and we no longer Dispose — a
            // SemaphoreSlim whose AvailableWaitHandle was never touched owns
            // no unmanaged state, while disposing one a concurrent caller
            // still references throws ObjectDisposedException in its Wait.
            // A caller that captured this semaphore before the Remove but
            // waits on it afterwards is handled by the ownership re-check in
            // ExecuteWithIdempotencyLock (it releases the orphan and retries).
            if (_idempotencyLocks.TryGetValue(key, out var sem) && sem.Wait(0))
            {
                try
                {
                    var pair = new KeyValuePair<string, SemaphoreSlim>(key, sem);
                    // ConcurrentDictionary's KeyValuePair overload is atomic:
                    // removes only if the current value still equals the snapshot.
                    ((ICollection<KeyValuePair<string, SemaphoreSlim>>)_idempotencyLocks).Remove(pair);
                }
                finally
                {
                    sem.Release();
                }
            }
        }

        /// <summary>
        /// Round 10 — the key a write uses in the idempotency cache: none for a dry
        /// run. A dry run has no side effect to protect, and caching it used up the
        /// key: the real call with the same key and arguments differed only in
        /// <c>dryRun</c>, so it was refused with 9102 (the v0.2.19 run, brief
        /// Stage 5.7). The key still serializes concurrent same-key calls.
        /// </summary>
        internal static string? CacheKeyFor(string? idempotencyKey, bool dryRun) => dryRun ? null : idempotencyKey;

        private bool TryReplayIdempotent<T>(string? key, string payload, out T cached, string? dryRunPayload = null)
        {
            cached = default!;
            if (string.IsNullOrEmpty(key)) return false;

            if (_idempotencyCache.TryGetValue(key!, out var entry))
            {
                // P14-013/P14-064 — expired entries: treat as miss + evict.
                if (DateTimeOffset.UtcNow - entry.CreatedAt > IdempotencyTtl)
                {
                    // P18-027 — expired-entry path observationally a miss for
                    // counter purposes (the caller will re-execute the body).
                    try { LacertMCP.Server.Diagnostics.StatsRegistry.BumpIdempotencyMiss(); }
                    catch { /* never poison */ }
                    // P15-016 — log the expiry so an operator can attribute
                    // a silent re-execute to TTL expiry rather than first
                    // time. PII-safe: the key is operator-supplied.
                    try
                    {
                        var ageMs = (DateTimeOffset.UtcNow - entry.CreatedAt).TotalMilliseconds;
                        WireLog.RecordSync<bool>("Idempotency.expired",
                            new { key, ageMs },
                            () => true);
                    }
                    catch { /* logging is best-effort */ }
                    EvictIdempotencyEntry(key!);
                    return false;
                }
                if (!string.IsNullOrEmpty(dryRunPayload) && entry.PayloadFingerprint == dryRunPayload)
                {
                    // Round 10 — a dry run of exactly this call, cached by v0.2.19 or
                    // earlier (the cache survives restarts). Nothing was written
                    // under the key: drop it and run the real call.
                    try
                    {
                        WireLog.RecordSync<bool>("Idempotency.dryRunEntryDropped", new { key }, () => true);
                    }
                    catch { /* logging is best-effort */ }
                    EvictIdempotencyEntry(key!);
                    try { LacertMCP.Server.Diagnostics.StatsRegistry.BumpIdempotencyMiss(); }
                    catch { /* never poison */ }
                    return false;
                }
                if (entry.PayloadFingerprint == payload)
                {
                    if (entry.Result is T match)
                    {
                        // P18-027 — true cache hit: caller replays the cached
                        // result without re-executing the body.
                        try { LacertMCP.Server.Diagnostics.StatsRegistry.BumpIdempotencyHit(); }
                        catch { /* never poison */ }
                        // P15-016 — log the cache hit so the operator can
                        // tell a successful tool call apart from one that
                        // actually hit the wire. Without this, a cached
                        // replay produces NO log line at all (the outer
                        // WireLog.Record wrapper sits BELOW the cache check),
                        // which is the opposite of what an audit log needs.
                        try
                        {
                            var ageMs = (DateTimeOffset.UtcNow - entry.CreatedAt).TotalMilliseconds;
                            WireLog.RecordSync<bool>("Idempotency.hit",
                                new { key, ageMs },
                                () => true);
                        }
                        catch { /* logging is best-effort */ }
                        cached = match;
                        return true;
                    }
                    // P15-074 — fingerprint MATCHES but cached return type
                    // does not (e.g., key reused across operations where the
                    // first cached a CreateClientResult and the second
                    // requests int). The legacy throw used the "different
                    // payload fingerprint" reason, which was factually wrong
                    // for this branch and sent diagnosticians chasing a
                    // canonicalization bug that wasn't there. Split into a
                    // dedicated branch with the correct reason + the
                    // cached + requested type names in the context dict.
                    var typeData = new Dictionary<string, object?>
                    {
                        ["idempotencyKey"] = key,
                        ["reason"] = "Idempotency key reused across operations with different return types. Nothing was written: the call was refused before anything was sent to Lacerte.",
                        ["cachedType"] = entry.Result?.GetType().FullName ?? "null",
                        ["requestedType"] = typeof(T).FullName,
                        ["existingEntryCreatedAt"] = entry.CreatedAt.ToString("O"),
                        ["existingEntryAgeMs"] = (DateTimeOffset.UtcNow - entry.CreatedAt).TotalMilliseconds,
                    };
                    // P18-027 — type-mismatch reuse counts as a conflict for
                    // the aggregate.
                    try { LacertMCP.Server.Diagnostics.StatsRegistry.BumpIdempotencyConflict(); }
                    catch { /* never poison */ }
                    throw new LacerteSDKError(SyntheticStatusCodes.IdempotencyConflict, typeData);
                }
                // P15-016 — attach the existing entry's CreatedAt to the
                // 9102 context dict so the operator sees BOTH timestamps
                // when triaging a key collision; P15-074 — fingerprint-
                // mismatch branch USED TO carry cachedFingerprintPrefix +
                // requestedFingerprintPrefix unconditionally.
                //
                // P17-007 / R6-01 — the prefixes ship in the wire envelope
                // ONLY when LACERTE_DEBUG_WIRE=1 is enabled. In the default
                // ops posture the operator triages via
                // existingEntryCreatedAt + existingEntryAgeMs (the most
                // actionable signal anyway) and no fingerprint material
                // touches the wire. The fingerprints themselves are plain
                // SHA-256 again (R6-01 removed the per-process HMAC key
                // because it broke P17-004 cross-restart replay); the
                // debug-wire gate here is what forecloses the P17-007
                // offline brute-force on small-search-space PII — turning
                // on LACERTE_DEBUG_WIRE is an explicit operator action that
                // already enables full wire-payload logging, so an 8-char
                // truncated-SHA prefix on that controlled diagnostic
                // surface adds no new exposure.
                var data = new Dictionary<string, object?>
                {
                    ["idempotencyKey"] = key,
                    ["reason"] = "Idempotency key reused with a different payload. Nothing was written: the call was refused before anything was sent to Lacerte. Pick a fresh key, or replay the original payload byte-for-byte.",
                    ["existingEntryCreatedAt"] = entry.CreatedAt.ToString("O"),
                    ["existingEntryAgeMs"] = (DateTimeOffset.UtcNow - entry.CreatedAt).TotalMilliseconds,
                };
                if (Logging.WireLog.IsEnabled)
                {
                    var cachedFp = entry.PayloadFingerprint ?? string.Empty;
                    var requestedFp = payload ?? string.Empty;
                    data["cachedFingerprintPrefix"] = cachedFp.Substring(0, Math.Min(8, cachedFp.Length));
                    data["requestedFingerprintPrefix"] = requestedFp.Substring(0, Math.Min(8, requestedFp.Length));
                }
                // P18-027 — fingerprint-mismatch reuse counts as a conflict.
                try { LacertMCP.Server.Diagnostics.StatsRegistry.BumpIdempotencyConflict(); }
                catch { /* never poison */ }
                throw new LacerteSDKError(SyntheticStatusCodes.IdempotencyConflict, data);
            }
            // P18-027 — no cached entry → caller will execute body → miss.
            try { LacertMCP.Server.Diagnostics.StatsRegistry.BumpIdempotencyMiss(); }
            catch { /* never poison */ }
            return false;
        }

        private void StoreIdempotent(string? key, string payload, object? result)
        {
            if (string.IsNullOrEmpty(key)) return;
            _idempotencyCache[key!] = new IdempotencyCacheEntry(
                payload, result, DateTimeOffset.UtcNow);

            // P18-030 — bump the peak counter so lacerte_cache_state can
            // report the high-water mark across the process lifetime. Lock-
            // free CAS loop: read current peak, compare to current count,
            // swap only if we'd raise the bar. A torn read here is harmless
            // (the cache size is already moving anyway).
            long peakBefore;
            long currentCount = _idempotencyCache.Count;
            do
            {
                peakBefore = Interlocked.Read(ref _idempotencyPeakCount);
                if (currentCount <= peakBefore) break;
            }
            while (Interlocked.CompareExchange(ref _idempotencyPeakCount, currentCount, peakBefore) != peakBefore);

            // P17-004 — persist on every Store so a crash after this point
            // still has the entry on disk for the next process to pick up.
            // PersistIdempotencyCacheToDisk is best-effort and single-flight
            // gated so concurrent writers don't pile on the file lock;
            // logging failure inside StoreIdempotent must not poison the
            // happy path of an already-successful wire write.
            PersistIdempotencyCacheToDisk();

            // P14-013/P14-064 — opportunistic eviction when over cap. Drop
            // expired entries first; if still over cap, batch-drop the
            // oldest ~10% so the OrderBy sort cost is paid once every
            // IdempotencyEvictionBatchSize writes instead of every write
            // at steady-state-at-cap.
            //
            // P15-041 — gate the eviction work behind a single-flight
            // Interlocked.CompareExchange so concurrent writers crossing
            // the cap don't each independently sort the whole dictionary.
            // Losers just skip eviction; if still over cap on the next
            // write they get another turn.
            //
            // P15-012/P15-055 — every cache removal here goes through
            // EvictIdempotencyEntry, which also disposes the matching
            // _idempotencyLocks entry. Keeps the lock map bounded by
            // the same cap.
            if (_idempotencyCache.Count > IdempotencyCacheMaxEntries
                && Interlocked.CompareExchange(ref _evictingIdempotency, 1, 0) == 0)
            {
                try
                {
                    var cutoff = DateTimeOffset.UtcNow - IdempotencyTtl;
                    int expiredDropped = 0;
                    foreach (var kv in _idempotencyCache)
                    {
                        if (kv.Value.CreatedAt < cutoff)
                        {
                            EvictIdempotencyEntry(kv.Key);
                            expiredDropped++;
                        }
                    }
                    string? oldestDroppedKey = null;
                    string? oldestDroppedCreatedAt = null;
                    if (_idempotencyCache.Count > IdempotencyCacheMaxEntries)
                    {
                        var toDrop = _idempotencyCache
                            .OrderBy(kv => kv.Value.CreatedAt)
                            .Take(IdempotencyEvictionBatchSize)
                            .Select(kv => new { kv.Key, kv.Value.CreatedAt })
                            .ToArray();
                        if (toDrop.Length > 0)
                        {
                            oldestDroppedKey = toDrop[0].Key;
                            oldestDroppedCreatedAt = toDrop[0].CreatedAt.ToString("O");
                            foreach (var item in toDrop)
                            {
                                EvictIdempotencyEntry(item.Key);
                            }
                        }
                    }
                    // P15-016 — emit one summary line per eviction pass so
                    // an evicted-then-replayed key that silently becomes a
                    // double-write is post-hoc traceable.
                    try
                    {
                        WireLog.RecordSync<bool>("Idempotency.evicted",
                            new
                            {
                                cacheSize = _idempotencyCache.Count,
                                expiredDropped,
                                oldestDroppedKey,
                                oldestDroppedCreatedAt,
                            },
                            () => true);
                    }
                    catch { /* logging is best-effort */ }
                }
                finally
                {
                    Volatile.Write(ref _evictingIdempotency, 0);
                }
            }
        }

        // ===================================================================
        // P17-004 — Idempotency cache disk persistence
        //
        // Default ON (R6-26 — the code now matches this long-documented
        // intent; see ResolveIdempotencyPersistEnabled); disable via
        // LACERTE_IDEMPOTENCY_PERSIST=0. Storage at
        // %APPDATA%/lacerte-mcp/idempotency-cache.json (Windows) or
        // ~/.config/lacerte-mcp/idempotency-cache.json (POSIX). Overridable
        // via LACERTE_IDEMPOTENCY_PERSIST_PATH for tests + ops who want a
        // custom location.
        //
        // Writes are best-effort and never throw out of StoreIdempotent —
        // persistence failure must not poison an already-successful wire
        // write. Reads filter out expired (> IdempotencyTtl) entries and
        // skip unknown result-type discriminators rather than throwing,
        // so a forward-compat file (written by a newer build) loads
        // partially in an older build rather than crashing the cold start.
        //
        // R6-11 — multi-instance discipline (Claude Desktop + Cursor both
        // running their own server against the same profile, the scenario
        // P17-014 explicitly supports for heartbeat):
        //   * each instance writes a PER-PID tmp file
        //     (idempotency-cache.json.<pid>.tmp) so two instances never
        //     race the same tmp;
        //   * every persist is merge-on-write — the current disk file is
        //     re-read and its non-expired entries merged under ours
        //     (in-memory wins on key collision), so instance B's entries
        //     survive instance A's persist;
        //   * cold-start tmp cleanup only touches the legacy bare ".tmp"
        //     name, OUR pid's tmp, or tmps older than 1 hour — a recent
        //     other-pid tmp may belong to a live instance mid-persist.
        // Residual races (accepted): the read→merge→Replace window is not
        // atomic across processes, so two simultaneous persists can each
        // miss entries the other added inside that window — the loser's
        // entries reappear on its own next merge-on-write persist; and a
        // cold-starting instance that promotes another instance's
        // in-flight tmp makes that instance's File.Replace fail once
        // (caught by the best-effort handler, retried on its next Store).
        // Full cross-process atomicity would need a named mutex or lock
        // file; not worth it for the single-operator profile.
        // ===================================================================

        // R6-11 — cached once; used for the per-PID tmp name.
        private static readonly int s_processId = Process.GetCurrentProcess().Id;

        private string ResolveIdempotencyCachePath()
            => ResolveIdempotencyCachePath(ReadProcessEnv());

        private string ResolveIdempotencyCachePath(IDictionary<string, string?> env)
        {
            var explicitPath = TryGet(env, "LACERTE_IDEMPOTENCY_PERSIST_PATH");
            if (!string.IsNullOrEmpty(explicitPath))
            {
                return explicitPath!;
            }
            string baseDir;
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                baseDir = TryGet(env, "APPDATA")
                    ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            }
            else
            {
                var xdg = TryGet(env, "XDG_CONFIG_HOME");
                if (!string.IsNullOrEmpty(xdg)) baseDir = xdg!;
                else
                {
                    var home = TryGet(env, "HOME")
                        ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    baseDir = Path.Combine(home, ".config");
                }
            }
            // R7-02 — simulation keeps its own default file so a sim session
            // on the operator's box never shares (or evicts) the live
            // cache. Live keeps the historical name.
            var fileName = Mode == SessionMode.Simulation
                ? "idempotency-cache.sim.json"
                : "idempotency-cache.json";
            return Path.Combine(baseDir, "lacerte-mcp", fileName);
        }

        // Persisted file shape:
        //   {
        //     "version": 1,
        //     "entries": [
        //       { "key": "...", "fingerprint": "...", "resultType": "int",
        //         "resultValue": 1, "createdAt": "2026-..." }
        //     ]
        //   }
        private sealed class PersistedEntry
        {
            public string Key { get; set; } = string.Empty;
            public string Fingerprint { get; set; } = string.Empty;
            public string ResultType { get; set; } = string.Empty;
            public JsonElement ResultValue { get; set; }
            public DateTimeOffset CreatedAt { get; set; }
        }

        private sealed class PersistedCache
        {
            public int Version { get; set; } = 1;
            public List<PersistedEntry> Entries { get; set; } = new List<PersistedEntry>();
        }

        private static readonly JsonSerializerOptions s_persistJsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = false,
        };

        private void LoadIdempotencyCacheFromDisk()
        {
            if (string.IsNullOrEmpty(_idempotencyCachePath)) return;
            try
            {
                // P18 / R6-11 — orphaned-tmp recovery + multi-instance-aware
                // cleanup. See RecoverOrCleanupTmpFiles for the rules.
                RecoverOrCleanupTmpFiles();
                if (!File.Exists(_idempotencyCachePath)) return;
                var json = File.ReadAllText(_idempotencyCachePath);
                if (string.IsNullOrWhiteSpace(json)) return;
                var parsed = JsonSerializer.Deserialize<PersistedCache>(json, s_persistJsonOptions);
                if (parsed?.Entries == null) return;
                var now = DateTimeOffset.UtcNow;
                int loaded = 0;
                int expired = 0;
                int skipped = 0;
                // R7-05 — load at most the newest IdempotencyCacheMaxEntries.
                foreach (var p in CapNewest(parsed.Entries.Where(e => e != null)))
                {
                    if (string.IsNullOrEmpty(p.Key) || string.IsNullOrEmpty(p.Fingerprint)) { skipped++; continue; }
                    if (now - p.CreatedAt > IdempotencyTtl) { expired++; continue; }
                    object? result = TryRehydrateResult(p.ResultType, p.ResultValue);
                    if (result == null && !string.Equals(p.ResultType, "null", StringComparison.Ordinal))
                    {
                        // Unknown discriminator (forward-compat) — skip, do
                        // NOT crash the cold start.
                        skipped++;
                        continue;
                    }
                    _idempotencyCache[p.Key] = new IdempotencyCacheEntry(p.Fingerprint, result, p.CreatedAt);
                    loaded++;
                }
                try
                {
                    WireLog.RecordSync<bool>("Idempotency.loadedFromDisk",
                        new
                        {
                            path = _idempotencyCachePath,
                            loaded,
                            expired,
                            skipped,
                        },
                        () => true);
                }
                catch { /* logging is best-effort */ }
            }
            catch (Exception ex)
            {
                // Best-effort load. A corrupted file becomes a cold start —
                // never a startup crash. The next StoreIdempotent will
                // overwrite the bad file with a fresh serialization.
                try
                {
                    WireLog.RecordSync<bool>("Idempotency.loadFromDiskFailed",
                        new
                        {
                            path = _idempotencyCachePath,
                            reason = ex.Message,
                        },
                        () => true);
                }
                catch { /* logging is best-effort */ }
            }
        }

        // R6-11 — cold-start .tmp handling, multi-instance aware.
        //
        // 1. If the canonical file is MISSING but tmp candidates exist
        //    (our pid-shaped tmp, another instance's, or the legacy bare
        //    ".tmp" from a pre-R6-11 build), promote the NEWEST candidate:
        //    it holds the most recent successfully-serialized snapshot from
        //    a persist that crashed between WriteAllText and Replace/Move.
        // 2. Delete leftover tmps only when they are (a) the legacy bare
        //    ".tmp" name — this build never writes it, so it is always
        //    orphaned (a concurrently-running PRE-R6-11 build mid-persist
        //    could lose one tmp write here; accepted, it re-persists on
        //    its next Store); (b) OUR pid's tmp — a freshly-constructed
        //    manager cannot have an in-flight persist yet, so a same-pid
        //    tmp is definitionally stale (pid reuse after reboot included);
        //    or (c) older than 1 hour — no persist takes an hour, the
        //    owner is gone. A RECENT other-pid tmp is left alone: it may
        //    belong to a live instance mid-persist.
        private void RecoverOrCleanupTmpFiles()
        {
            var canonical = _idempotencyCachePath!;
            string? dir;
            try { dir = Path.GetDirectoryName(canonical); }
            catch { return; }
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;

            var fileName = Path.GetFileName(canonical);
            var legacyTmp = canonical + ".tmp";
            var ourTmp = canonical + "." + s_processId.ToString(CultureInfo.InvariantCulture) + ".tmp";

            var candidates = new List<string>();
            if (File.Exists(legacyTmp)) candidates.Add(legacyTmp);
            try
            {
                // Matches "<name>.<something>.tmp" (the pid-shaped tmps).
                // The legacy "<name>.tmp" does NOT match this pattern (the
                // wildcard segment sits between two literal dots), so it is
                // only ever added once via the explicit check above.
                foreach (var f in Directory.GetFiles(dir!, fileName + ".*.tmp"))
                {
                    if (!string.Equals(f, legacyTmp, StringComparison.OrdinalIgnoreCase))
                    {
                        candidates.Add(f);
                    }
                }
            }
            catch { /* enumeration is best-effort */ }
            if (candidates.Count == 0) return;

            if (!File.Exists(canonical))
            {
                string? newest = null;
                var newestUtc = DateTime.MinValue;
                foreach (var f in candidates)
                {
                    try
                    {
                        var ts = File.GetLastWriteTimeUtc(f);
                        if (newest == null || ts > newestUtc)
                        {
                            newest = f;
                            newestUtc = ts;
                        }
                    }
                    catch { /* skip unreadable candidate */ }
                }
                if (newest != null)
                {
                    try
                    {
                        File.Move(newest, canonical);
                        candidates.Remove(newest);
                        try
                        {
                            WireLog.RecordSync<bool>("Idempotency.recoveredFromOrphanedTmp",
                                new { path = canonical, promotedFrom = newest }, () => true);
                        }
                        catch { /* logging is best-effort */ }
                    }
                    catch { /* fall through to cold start */ }
                }
            }

            foreach (var f in candidates)
            {
                bool isLegacy = string.Equals(f, legacyTmp, StringComparison.OrdinalIgnoreCase);
                bool isOurs = string.Equals(f, ourTmp, StringComparison.OrdinalIgnoreCase);
                bool stale = false;
                if (!isLegacy && !isOurs)
                {
                    try
                    {
                        stale = DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TimeSpan.FromHours(1);
                    }
                    catch { stale = false; }
                }
                if (isLegacy || isOurs || stale)
                {
                    try { File.Delete(f); } catch { /* best-effort */ }
                }
            }
        }

        private static object? TryRehydrateResult(string resultType, JsonElement value)
        {
            // Two well-known result types live in the manager today; future
            // chokepoints that introduce new result types must add a case
            // here. Unknown types return null (signal to caller to skip).
            switch (resultType)
            {
                case "int":
                    if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var i))
                        return i;
                    return null;
                case "create-client":
                    if (value.ValueKind != JsonValueKind.Object) return null;
                    int status = 0;
                    string? clientNumber = null;
                    if (value.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.Number
                        && s.TryGetInt32(out var statusInt)) status = statusInt;
                    if (value.TryGetProperty("clientNumber", out var c))
                    {
                        clientNumber = c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                    }
                    return new CreateClientResult(status, clientNumber);
                case "null":
                    return null;
                default:
                    return null;
            }
        }

        private void PersistIdempotencyCacheToDisk()
        {
            if (!_idempotencyPersistEnabled) return;
            if (string.IsNullOrEmpty(_idempotencyCachePath)) return;
            // Single-flight with a re-run request flag (R7-04). Previously a
            // Store that lost the CompareExchange simply returned; if the
            // in-flight persist had already snapshotted the cache before that
            // Store landed, the entry never reached disk until some LATER
            // Store — and a crash in between lost it, so a post-restart retry
            // re-executed the write (e.g. a duplicate detail-row append).
            // Now the loser raises _persistRequested and the winner loops
            // until no request is outstanding; the post-release re-check
            // covers a request raised after the winner's last iteration.
            Volatile.Write(ref _persistRequested, 1);
            while (Volatile.Read(ref _persistRequested) == 1
                   && Interlocked.CompareExchange(ref _persistingIdempotency, 1, 0) == 0)
            {
                try
                {
                    // R7-04c — full fence so the clear cannot reorder after
                    // the cache snapshot taken in PersistOnce.
                    Interlocked.Exchange(ref _persistRequested, 0);
                    PersistIdempotencyCacheToDiskOnce();
                }
                finally
                {
                    // R7-04b — full fence on release. A Volatile.Write followed by
                    // the loop's Volatile.Read of _persistRequested may be
                    // reordered (store→load), letting a concurrent request be
                    // missed by both threads.
                    Interlocked.Exchange(ref _persistingIdempotency, 0);
                }
            }
        }

        // R7-05 — newest-first cap applied to the merged disk snapshot and at
        // load time, so entries the in-memory eviction dropped do not come
        // back from disk forever (unbounded file growth + post-restart
        // memory above IdempotencyCacheMaxEntries).
        private static IEnumerable<PersistedEntry> CapNewest(IEnumerable<PersistedEntry> entries)
            => entries.OrderByDescending(e => e.CreatedAt).Take(IdempotencyCacheMaxEntries);

        private void PersistIdempotencyCacheToDiskOnce()
        {
            try
            {
                // R6-11 — merge-on-write. Re-read the current disk file and
                // carry its non-expired entries under ours (in-memory wins
                // on key collision) so a sibling instance's persisted
                // entries survive OUR persist instead of being clobbered by
                // a full-cache overwrite. A torn/corrupt disk file degrades
                // to "our snapshot only" — same as pre-R6-11.
                var merged = new Dictionary<string, PersistedEntry>(StringComparer.Ordinal);
                try
                {
                    if (File.Exists(_idempotencyCachePath))
                    {
                        var diskJson = File.ReadAllText(_idempotencyCachePath);
                        if (!string.IsNullOrWhiteSpace(diskJson))
                        {
                            var diskCache = JsonSerializer.Deserialize<PersistedCache>(diskJson, s_persistJsonOptions);
                            if (diskCache?.Entries != null)
                            {
                                var now = DateTimeOffset.UtcNow;
                                foreach (var e in diskCache.Entries)
                                {
                                    if (string.IsNullOrEmpty(e.Key) || string.IsNullOrEmpty(e.Fingerprint)) continue;
                                    if (now - e.CreatedAt > IdempotencyTtl) continue;
                                    merged[e.Key] = e;
                                }
                            }
                        }
                    }
                }
                catch { /* disk merge is best-effort; our snapshot still lands */ }

                foreach (var kv in _idempotencyCache)
                {
                    var persisted = TryPersistEntry(kv.Key, kv.Value);
                    if (persisted != null) merged[kv.Key] = persisted; // in-memory wins
                }
                var snapshot = new PersistedCache();
                snapshot.Entries.AddRange(CapNewest(merged.Values));

                var dir = Path.GetDirectoryName(_idempotencyCachePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir!);
                }
                // P18 — atomic create-or-replace. The prior Delete-then-Move
                // sequence had a crash window where the canonical path was
                // observably missing; a process kill / OS reboot / AV lock
                // landing in that window left the canonical gone AND the
                // .tmp orphaned, so the next process start cold-missed every
                // idempotency key — defeating P17-004's promise on the exact
                // retry scenario it was built to prevent (multi-row
                // WriteDetail batches without replaceIndex APPEND on
                // re-execution). File.Replace is a single NTFS atomic
                // rename: the destination is never observably missing.
                // destinationBackupFileName=null skips creating a .bak
                // sibling; ignoreMetadataErrors=true tolerates ACL
                // inheritance quirks on %APPDATA% under Windows Defender.
                //
                // R6-11 — the tmp is PER-PID so two concurrently-running
                // instances never WriteAllText into the same tmp path (the
                // old shared ".tmp" raced: one instance's Replace could
                // consume the other's half-written serialization).
                var tmp = _idempotencyCachePath + "." + s_processId.ToString(CultureInfo.InvariantCulture) + ".tmp";
                var json = JsonSerializer.Serialize(snapshot, s_persistJsonOptions);
                File.WriteAllText(tmp, json);
                if (File.Exists(_idempotencyCachePath))
                {
                    File.Replace(tmp, _idempotencyCachePath,
                        destinationBackupFileName: null,
                        ignoreMetadataErrors: true);
                }
                else
                {
                    // First-ever persist: no canonical to replace.
                    File.Move(tmp, _idempotencyCachePath);
                }
            }
            catch (Exception ex)
            {
                // Best-effort persist. A disk full / permission denied / etc.
                // must not poison the happy path — the cache stays in
                // memory and the worst case is a process restart loses
                // the prior writes (back to pre-P17-004 behavior).
                try
                {
                    WireLog.RecordSync<bool>("Idempotency.persistToDiskFailed",
                        new
                        {
                            path = _idempotencyCachePath,
                            reason = ex.Message,
                        },
                        () => true);
                }
                catch { /* logging is best-effort */ }
            }
        }

        private static PersistedEntry? TryPersistEntry(string key, IdempotencyCacheEntry entry)
        {
            string discriminator;
            object? valueForJson;
            switch (entry.Result)
            {
                case null:
                    discriminator = "null";
                    valueForJson = null;
                    break;
                case int i:
                    discriminator = "int";
                    valueForJson = i;
                    break;
                case CreateClientResult ccr:
                    discriminator = "create-client";
                    valueForJson = new { status = ccr.Status, clientNumber = ccr.ClientNumber };
                    break;
                default:
                    // Unknown result type — skip this entry rather than
                    // crashing or persisting an opaque blob we can't
                    // rehydrate. The next process gets a cold-miss for
                    // this key, which is no worse than pre-P17-004.
                    return null;
            }
            // Round-trip the value through JsonElement so the stored shape
            // matches the load shape.
            var rendered = JsonSerializer.SerializeToElement(valueForJson, s_persistJsonOptions);
            return new PersistedEntry
            {
                Key = key,
                Fingerprint = entry.PayloadFingerprint,
                ResultType = discriminator,
                ResultValue = rendered,
                CreatedAt = entry.CreatedAt,
            };
        }

        // Internal test seam — let tests force a persist outside the normal
        // StoreIdempotent path for isolation.
        internal bool IdempotencyPersistEnabled => _idempotencyPersistEnabled;
        internal string? IdempotencyCachePath => _idempotencyCachePath;
        internal void ForcePersistIdempotencyCacheForTest() => PersistIdempotencyCacheToDisk();

        // P15-050 / P15-043 — internal test seam. Some bridge-fake tests
        // (live-mode + a recording / fake ILacerteBridge) bypass the real
        // Register() path because it would call Bridge.Registration.
        // GetStoredAppId() and throw AppNotRegistered on a CI box with no
        // credential store entry. The seam pretends Register() AccessGranted
        // happened so the new RequireRegistered + ThrowIfAuthExpired gates
        // pass without round-tripping the COM call. Also lets the P15-043
        // expiry test pin ExpiresAt in the past without re-running Register.
        internal void SetRegisteredForTest(bool value)
        {
            IsRegistered = value;
            RegisteredAt = value ? DateTimeOffset.UtcNow : (DateTimeOffset?)null;
            ExpiresAt = value ? DateTimeOffset.UtcNow.AddHours(24) : (DateTimeOffset?)null;
        }
        internal void SetExpiresAtForTest(DateTimeOffset? expiresAt) => ExpiresAt = expiresAt;

        // R6-23 — internal test seam: exposes the sim backend so tests can
        // flip SimulationStore.ToggleLock / ToggleExpired through the SAME
        // store instance the manager routes writes to. Null in live mode.
        internal SimulationStore? SimulationStoreForTest => _sim;

        // P15-062 — internal test seam. Lets tests pin the eviction +
        // expiry behavior via a real entry without round-tripping every
        // write through the chokepoint (which would make the cap test
        // O(10k+) actual write operations). Production never calls this.
        internal int IdempotencyCacheCount => _idempotencyCache.Count;
        internal int IdempotencyLockCount => _idempotencyLocks.Count;
        internal bool TryGetIdempotencyEntryForTest(string key, out IdempotencyCacheEntry entry)
            => _idempotencyCache.TryGetValue(key, out entry!);
        internal void ForceExpireIdempotencyEntryForTest(string key)
        {
            if (_idempotencyCache.TryGetValue(key, out var e))
            {
                _idempotencyCache[key] = new IdempotencyCacheEntry(
                    e.PayloadFingerprint, e.Result,
                    DateTimeOffset.UtcNow - IdempotencyTtl - TimeSpan.FromSeconds(1));
            }
        }
        /// <summary>Round 10 — the fingerprint a write builds, for seeding an older version's cache entry.</summary>
        internal string BuildPayloadForTest(string op, params object?[] args) => BuildPayload(op, args);

        internal void SeedIdempotencyEntryForTest(string key, string fingerprint, object? result)
            => _idempotencyCache[key] = new IdempotencyCacheEntry(fingerprint, result, DateTimeOffset.UtcNow);

        internal void SeedIdempotencyEntryForTest(string key, DateTimeOffset createdAt)
        {
            _idempotencyCache[key] = new IdempotencyCacheEntry(
                PayloadFingerprint: "test", Result: 0, CreatedAt: createdAt);
        }

        // P15-051 — type-whitelist for FieldWriteTools.value. The bridge
        // layer's BridgeInputValidation.ValidateValue only branches on
        // string-typed values (with a self-aware comment "type whitelisting
        // is the session-manager's job"); a JsonElement(Array) or arbitrary
        // CLR object reaches the wire unchecked and either marshals as a
        // junk DBF value (silent corruption) or surfaces as a generic COM
        // HRESULT (loses the precise reason). The session-level normalizer
        // runs BEFORE BuildPayload so int 42 and JsonElement(42) produce
        // the SAME fingerprint — idempotency replay stays stable across
        // JSON-binding pathways. Throws FieldWriteInvalid (9015) for any
        // non-scalar shape with {field, clrType, reason} context.
        //
        // CONTRACT (audit-finding P15-051 refined recommendation):
        // - null → passes through as null (writable fields may legitimately
        //   clear a value).
        // - JsonElement → only Null/String/True/False/Number kinds accepted;
        //   Number coerced to long > decimal > double in that priority so
        //   the in-sim CLR type closely matches what a JSON-bound caller
        //   would observe at the tool surface.
        // - CLR types: string, bool, integer family (sbyte..ulong), float,
        //   double, decimal, DateTime, DateTimeOffset are whitelisted.
        // - Everything else → FieldWriteInvalid with clrType.GetType().FullName.
        internal static object? NormalizeFieldWriteValue(object? value, string field)
        {
            if (value is null) return null;
            if (value is JsonElement je)
            {
                switch (je.ValueKind)
                {
                    case JsonValueKind.Null:
                        return null;
                    case JsonValueKind.String:
                        return je.GetString();
                    case JsonValueKind.True:
                        return true;
                    case JsonValueKind.False:
                        return false;
                    case JsonValueKind.Number:
                        if (je.TryGetInt64(out var l)) return l;
                        if (je.TryGetDecimal(out var d)) return d;
                        return je.GetDouble();
                    default:
                        throw new LacerteSDKError(
                            SyntheticStatusCodes.FieldWriteInvalid,
                            new Dictionary<string, object?>
                            {
                                ["field"] = field,
                                ["clrType"] = $"JsonElement({je.ValueKind})",
                                ["reason"] = "value must be a JSON scalar (string/number/bool/null); arrays and objects are not accepted.",
                            });
                }
            }
            switch (value)
            {
                case string:
                case bool:
                case sbyte:
                case byte:
                case short:
                case ushort:
                case int:
                case uint:
                case long:
                case ulong:
                case float:
                case double:
                case decimal:
                case DateTime:
                case DateTimeOffset:
                    return value;
                default:
                    throw new LacerteSDKError(
                        SyntheticStatusCodes.FieldWriteInvalid,
                        new Dictionary<string, object?>
                        {
                            ["field"] = field,
                            ["clrType"] = value.GetType().FullName ?? "<unknown>",
                            ["reason"] = "value must be a JSON-serializable scalar (string, number, bool, DateTime, or null).",
                        });
            }
        }

        // P14-042 — single cached JsonSerializerOptions to avoid the default-
        // options allocation per call. Once the no-key path is short-circuited
        // upstream, BuildPayload only runs for explicit idempotency-key
        // writes, but the options cache is essentially free.
        private static readonly JsonSerializerOptions s_payloadJsonOptions = new JsonSerializerOptions();

        // R6-01 — payload fingerprints are UNKEYED SHA-256, hex-encoded.
        //
        // History: P17-007 keyed these with a per-process random HMAC key
        // to foreclose an offline brute-force on the 9102 envelope's
        // fingerprint prefix (small-search-space PII like SSN ~30 bits).
        // That key made every fingerprint persisted by P17-004 structurally
        // dead across a REAL restart: the key regenerated, a byte-identical
        // retry hashed differently, and the operator got 9102
        // IdempotencyConflict whose remediation ("pick a fresh key")
        // re-executed the write — producing the exact duplicate row the
        // persistence feature exists to prevent. The same-process round-trip
        // test passed only because both managers shared the static key.
        //
        // The fingerprint must therefore be stable across processes:
        // deterministic SHA-256 of the canonical (op, context, args) JSON.
        // P17-007's disclosure concern is handled at the DISCLOSURE site
        // instead of the hash function: the prefix only ships in the 9102
        // envelope when LACERTE_DEBUG_WIRE=1 (see TryReplayIdempotent), an
        // explicit operator diagnostic posture that already writes full
        // wire payloads to the debug log. In the default posture no
        // fingerprint material reaches the wire, so a deterministic hash
        // is not an offline oracle.
        private string BuildPayload(string op, params object?[] args)
        {
            // Canonicalize the operation + args to a JSON blob, then
            // SHA-256 it. JsonSerializer's default contract is stable for
            // the primitive/record args used at the three call sites
            // (WriteField/WriteDetail/CreateClient), so byte-identical
            // retries hash identically in ANY process — which is what the
            // P17-004 disk persistence requires.
            // R7-02 — the backend mode is part of the fingerprint. The
            // persisted cache outlives the process, and sim seeds use the
            // real install datapaths (e.g. the 24Tax IData folder), so without
            // the mode a sim-mode success cached under a key could be
            // replayed by a later LIVE process: Success returned, the wire
            // never fired. Cross-mode same-key reuse now surfaces 9102.
            var canon = new Dictionary<string, object?>
            {
                ["op"] = op,
                ["mode"] = Mode.ToString(),
                ["args"] = args,
            };
            var json = JsonSerializer.Serialize(canon, s_payloadJsonOptions);
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(json));
                var sb = new StringBuilder(bytes.Length * 2);
                for (int i = 0; i < bytes.Length; i++)
                {
                    sb.Append(bytes[i].ToString("x2"));
                }
                return sb.ToString();
            }
        }

        // ===================================================================
        // Internals — env helpers
        // ===================================================================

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

        private static bool ReadEnvFlag(IDictionary<string, string?> env, string name)
        {
            return TryGet(env, name) == "1";
        }

        private static string? TryGet(IDictionary<string, string?> env, string name)
        {
            return env.TryGetValue(name, out var v) ? v : null;
        }

        // ===================================================================
        // Disposal
        // ===================================================================

        public void Dispose()
        {
            // Sim store + Phase-9 bridge are owned here. SimulationStore has
            // no disposable resources today; the live bridge will when Phase 9
            // wires it.
            (_bridge as IDisposable)?.Dispose();
            // P14-060 — _odbc is typed LacerteDsnReader? now; direct dispose
            // is cleaner than the as-IDisposable cast that hid the type.
            _odbc?.Dispose();
            DisposeLiveReaders();
            // Dispose all idempotency-lock semaphores.
            foreach (var sem in _idempotencyLocks.Values) sem.Dispose();
            // R7-35c — ReaderWriterLockSlim.Dispose throws
            // SynchronizationLockException on net48 while any thread holds or
            // waits on it (shutdown racing an in-flight tool call). Disposal
            // is best-effort cleanup; never let it abort shutdown.
            try { _simGate.Dispose(); }
            catch (SynchronizationLockException) { /* in use at shutdown */ }
        }

        // ===================================================================
        // P18-030 — Cache state introspection for lacerte_cache_state
        // ===================================================================

        /// <summary>
        /// P18-030 — Pure in-memory snapshot of the three per-process caches
        /// (idempotency, new-APIs branch decisions, edition probe). Safe to
        /// call pre-Register — no wire I/O, no bridge access — so the LLM
        /// can use this for cold-start diagnostics. O(N) on the idempotency
        /// cache (single Linq pass; 10k cap) and O(1) on the others.
        /// </summary>
        public CacheStateSnapshot GetCacheSnapshot()
        {
            // _idempotencyCache is a ConcurrentDictionary; the enumeration
            // is a best-effort snapshot which is exactly what we want — a
            // strongly-consistent freeze would require global locking on the
            // write path, which is not worth it for a diagnostic surface.
            int count = _idempotencyCache.Count;
            int cap = IdempotencyCacheMaxEntries;
            bool nearCap = count >= (int)(cap * 0.9);
            DateTimeOffset? oldest = null;
            DateTimeOffset? newest = null;
            foreach (var kv in _idempotencyCache)
            {
                var ts = kv.Value.CreatedAt;
                if (oldest == null || ts < oldest.Value) oldest = ts;
                if (newest == null || ts > newest.Value) newest = ts;
            }

            // _newApisCache is small (one entry per (year, module) pair the
            // session has touched — typically <10). Enumerate trivially.
            var newApisEntries = new List<NewApiCacheEntry>(_newApisCache.Count);
            foreach (var kv in _newApisCache)
            {
                newApisEntries.Add(new NewApiCacheEntry(kv.Key.Year, kv.Key.Module.ToString(), kv.Value));
            }

            // _edition is single-value; read under the lock so we don't see
            // a torn write during a probe.
            EditionInfo? editionCopy;
            lock (_editionLock)
            {
                editionCopy = _edition;
            }
            bool probed = editionCopy != null;
            bool sentinelFailure = probed && string.Equals(editionCopy!.LacerteEdition, "Unavailable", StringComparison.Ordinal);

            return new CacheStateSnapshot(
                IdempotencyCount: count,
                IdempotencyCap: cap,
                IdempotencyTtlHours: (int)IdempotencyTtl.TotalHours,
                IdempotencyNearCap: nearCap,
                IdempotencyOldestCreatedAt: oldest,
                IdempotencyNewestCreatedAt: newest,
                IdempotencyPeakCount: Interlocked.Read(ref _idempotencyPeakCount),
                IdempotencyPersistEnabled: _idempotencyPersistEnabled,
                IdempotencyPersistPath: _idempotencyCachePath,
                NewApisEntries: newApisEntries,
                EditionProbed: probed,
                EditionSentinelFailure: sentinelFailure,
                Edition: probed ? editionCopy!.LacerteEdition : null,
                EditionBuild: probed ? editionCopy!.LacerteBuild : null,
                EditionSdkVersion: probed ? editionCopy!.SdkVersion : null);
        }

        // ===================================================================
        // P18-032 — Active-lock introspection for lacerte_active_locks
        // ===================================================================

        /// <summary>
        /// P18-032 — Pure in-memory snapshot of currently-held idempotency
        /// semaphores. The introspection path itself never takes the lock,
        /// so it cannot deadlock or perturb the system under observation.
        /// Returns up to <paramref name="cap"/> held entries (default 20);
        /// totals are reported regardless so a flood scenario is visible
        /// without producing a runaway response.
        /// </summary>
        public ActiveLocksSnapshot GetActiveLocks(int cap = 20)
        {
            if (cap < 1) cap = 1;
            if (cap > 500) cap = 500;
            int totalTracked = _idempotencyLocks.Count;
            int heldCount = 0;
            var held = new List<ActiveLockEntry>();
            long nowTicks = Stopwatch.GetTimestamp();
            double tickFreq = Stopwatch.Frequency;
            foreach (var kv in _idempotencyLocks)
            {
                SemaphoreSlim sem = kv.Value;
                // ObjectDisposedException can fire if the evictor disposed
                // the semaphore mid-enumeration. Skip — the entry will be
                // gone from the next snapshot anyway.
                int current;
                try { current = sem.CurrentCount; }
                catch (ObjectDisposedException) { continue; }
                if (current == 0)
                {
                    heldCount++;
                    if (held.Count >= cap) continue;
                    double? heldForSec = null;
                    if (_idempotencyLockHeldSince.TryGetValue(kv.Key, out var startTicks))
                    {
                        long elapsed = nowTicks - startTicks;
                        if (elapsed > 0) heldForSec = elapsed / tickFreq;
                    }
                    // P18-032 — SHA256-prefix the key so an operator-supplied
                    // idempotency identifier never leaks verbatim into the
                    // diagnostic surface. 8 hex chars (32 bits) is enough
                    // distinct space to correlate with WireLog cid lines and
                    // the operator can recompute the prefix from the original
                    // client-supplied key to identify which write is stuck.
                    held.Add(new ActiveLockEntry(
                        KeyHashPrefix: HashIdempotencyKeyForDiag(kv.Key),
                        Held: true,
                        HeldForSeconds: heldForSec));
                }
            }
            return new ActiveLocksSnapshot(
                Idempotency: held,
                TotalLockEntries: totalTracked,
                HeldCount: heldCount,
                ReturnedCap: cap,
                SnapshotAtUtc: DateTimeOffset.UtcNow);
        }

        // P18-032 — short SHA-256 prefix of an idempotency key, used only
        // by the diagnostic snapshot surface. Cheap (8 hex chars) and
        // operator-reproducible — they can compute the same prefix from
        // the original key client-side to identify which write is stuck.
        private static string HashIdempotencyKeyForDiag(string key)
        {
            try
            {
                using var sha = SHA256.Create();
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(key));
                var sb = new StringBuilder(8);
                for (int i = 0; i < 4; i++) sb.Append(bytes[i].ToString("x2"));
                return sb.ToString();
            }
            catch
            {
                // Defensive — return a sentinel so the envelope shape stays
                // stable even if the hash op fails (it won't, but the
                // diagnostic path must never throw).
                return "00000000";
            }
        }
    }

    /// <summary>
    /// P18-030 — Snapshot returned by <see cref="LacerteSessionManager.GetCacheSnapshot"/>.
    /// </summary>
    public sealed record CacheStateSnapshot(
        int IdempotencyCount,
        int IdempotencyCap,
        int IdempotencyTtlHours,
        bool IdempotencyNearCap,
        DateTimeOffset? IdempotencyOldestCreatedAt,
        DateTimeOffset? IdempotencyNewestCreatedAt,
        long IdempotencyPeakCount,
        bool IdempotencyPersistEnabled,
        string? IdempotencyPersistPath,
        IReadOnlyList<NewApiCacheEntry> NewApisEntries,
        bool EditionProbed,
        bool EditionSentinelFailure,
        string? Edition,
        string? EditionBuild,
        string? EditionSdkVersion);

    /// <summary>
    /// P18-030 — One row in <see cref="CacheStateSnapshot.NewApisEntries"/>.
    /// </summary>
    public sealed record NewApiCacheEntry(int TaxYear, string Module, bool Value);

    /// <summary>
    /// P18-032 — Snapshot returned by <see cref="LacerteSessionManager.GetActiveLocks"/>.
    /// </summary>
    public sealed record ActiveLocksSnapshot(
        IReadOnlyList<ActiveLockEntry> Idempotency,
        int TotalLockEntries,
        int HeldCount,
        int ReturnedCap,
        DateTimeOffset SnapshotAtUtc);

    /// <summary>
    /// P18-032 — One held idempotency-key entry. <see cref="KeyHashPrefix"/>
    /// is the 8-hex-char SHA-256 prefix of the operator-supplied key so the
    /// raw identifier never leaks into the diagnostic surface.
    /// </summary>
    public sealed record ActiveLockEntry(
        string KeyHashPrefix,
        bool Held,
        double? HeldForSeconds);

    /// <summary>
    /// Args for <see cref="LacerteSessionManager.CreateClient"/>. Matches the
    /// SDK's <c>IClient</c> properties (TaxType, ClientID, EmailID, FirstName, LastName — set on a blank client from ILacerteAccess.CreateClient(), R7-SRC)
    /// constructor signature.
    /// <para>
    /// P16-054/P16-080 — record fields renamed from ClientID/EmailID to
    /// ClientId/EmailId so the C# casing matches the canonical wire form
    /// (camelCase clientId/emailId) one-to-one. No SQL/DBF column mapping
    /// crosses this seam — purely an in-process record.
    /// </para>
    /// </summary>
    public sealed record CreateClientArgs(
        string ClientId,
        string TaxType,
        string? FirstName = null,
        string? LastName = null,
        string? EmailId = null);

    /// <summary>
    /// Result of <see cref="LacerteSessionManager.CreateClient"/>. <c>Status</c>
    /// is a TAPIStatus value (1 = Success). <c>ClientNumber</c> is the
    /// sim-assigned monotonic identifier on success; null on failure.
    /// </summary>
    public sealed record CreateClientResult(int Status, string? ClientNumber);
}
