using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Schema;
using LacertMCP.Server.Session;
using ModelContextProtocol.Server;

namespace LacertMCP.Server.Tools
{
    /// <summary>
    /// Session-level read tools. None of these touch the SDK wire — they read
    /// in-memory state on the session manager, the static schema catalogs, or
    /// the local filesystem (for <c>lacerte_list_datapaths</c>). Per
    /// <c>Todo.md</c> Phase 5 task #41.
    /// </summary>
    [McpServerToolType]
    public sealed class SessionTools
    {
        /// <summary>
        /// Fallback Lacerte install root used by <c>lacerte_list_datapaths</c>
        /// when <c>LACERTE_DATA_ROOT</c> is not set. Matches the SDK default.
        /// </summary>
        public const string LacerteInstallRootFallback = @"C:\Lacerte";

        // YY folder pattern: 2-digit year followed by "Tax" (e.g. "20Tax", "24Tax").
        private static readonly Regex YearFolderRegex =
            new Regex(@"^(\d{2})Tax$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // YY-module data folder pattern: single module character followed by "Data" (e.g. "IData").
        private static readonly Regex ModuleFolderRegex =
            new Regex(@"^([ICPSFRTNB])Data$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly LacerteSessionManager _session;

        public SessionTools(LacerteSessionManager session) => _session = session;

        [McpServerTool]
        [Description("Return a snapshot of the active session — mode, registration state, 24h expiry, active context (datapath/taxYear/module/readOnly), wire-log diagnostic state (debugWireEnabled + wireLogPath, for the 9201/9203 'inspect logs/...' remediation), and a `nextSteps` array of bootstrap hints (empty on the happy path). Zero wire I/O. Tip: call this FIRST on every fresh session — `nextSteps` will preemptively surface 'run lacerte-mcp register' / 'call lacerte_set_context' / 'lacerte-mcp login (auth expires in N min)' instead of forcing you to call a read tool and parse a 9006/9007/9009 error envelope to learn the same thing.")]
        public Task<string> LacerteSessionStatus()
            => WrapToolHandler.Run(() =>
            {
                var s = _session.SessionStatus();
                // P16-083 (boundary rounding) — clamp the human-rendered
                // minutes-until-expiry to one decimal so chat summaries don't
                // splat 13 fractional digits (e.g. 1439.9333333333334).
                double? minutesUntilExpiry = s.MinutesUntilExpiry.HasValue
                    ? Math.Round(s.MinutesUntilExpiry.Value, 1, MidpointRounding.AwayFromZero)
                    : (double?)null;
                // P18-016 — preemptive bootstrap guidance. The 9006/9007/9009
                // remediation strings already encode the canonical recovery
                // paths; surface them on the snapshot the LLM ALREADY calls
                // first so it can pivot WITHOUT first eating a reactive
                // error envelope from any other tool. Empty array on the
                // happy path keeps the shape stable.
                var nextSteps = BuildNextSteps(s, minutesUntilExpiry);
                return Task.FromResult<object>(new
                {
                    // Lowercase mode ("simulation"/"live") aligned with
                    // lacerte_health + HeartbeatWriter so every surface emits
                    // the same casing for the same conceptual field.
                    mode = s.Mode.ToString().ToLowerInvariant(),
                    isRegistered = s.IsRegistered,
                    registeredAt = s.RegisteredAt,
                    expiresAt = s.ExpiresAt,
                    minutesUntilExpiry,
                    context = s.Context == null ? null : new
                    {
                        dataPath = s.Context.DataPath,
                        // P16-069/P16-079 — canonical wire name `taxYear`
                        // (replaces `year`). Aligns input parameter +
                        // response field across the tool surface.
                        taxYear = s.Context.Year,
                        module = s.Context.Module.ToString(),
                        readOnly = s.Context.ReadOnly,
                    },
                    appName = s.AppName,
                    appId = s.AppId,
                    // P16-066 — surface debug-log state so the operator hitting
                    // the 9201/9203 remediation ('inspect logs/lacerte-...log')
                    // can see whether logging is on AND where the log lives
                    // in one tool call. wireLogPath is always populated — when
                    // logging is off it carries the would-be path so the
                    // operator can enable LACERTE_DEBUG_WIRE=1, restart, and
                    // grep at the exact location.
                    debugWireEnabled = s.DebugWireEnabled,
                    wireLogPath = s.WireLogPath,
                    // P18-016 — preemptive bootstrap guidance. Always emitted
                    // (empty array on the happy path) so the wire shape stays
                    // stable for clients that key off the field's presence.
                    nextSteps,
                });
            });

        /// <summary>
        /// P18-016 — assemble the <c>nextSteps</c> bootstrap-guidance array
        /// for <see cref="LacerteSessionStatus"/>. Pulls remediation text
        /// from <see cref="SyntheticStatusCodes.StatusTable"/> so a future
        /// edit to a 9006/9007/9009 remediation string auto-propagates to
        /// the session-status snapshot — single source of truth.
        ///
        /// <para>Public so <c>SessionToolsTests</c> can exercise the priority
        /// ordering without spinning up the WrapToolHandler envelope.</para>
        ///
        /// <para>Priority order: registration gap (9006) takes precedence
        /// over context gap (9009) because <c>lacerte_set_context</c>
        /// requires registration; context gap takes precedence over
        /// near-expiry (9007) because writes will throw 9009 before they
        /// throw 9007. The happy path (registered + context set + not near
        /// expiry) yields an empty array.</para>
        /// </summary>
        public static IReadOnlyList<string> BuildNextSteps(
            SessionStatusSnapshot snapshot, double? minutesUntilExpiry)
        {
            var steps = new List<string>(3);
            if (snapshot == null) return steps;

            // (1) Not registered — the cold-start case for every fresh box.
            if (!snapshot.IsRegistered)
            {
                steps.Add(GetRemediation(SyntheticStatusCodes.AppNotRegistered));
                return steps;
            }
            // (2) Registered but no context — the most common state after a
            // process restart on an already-registered box.
            if (snapshot.Context == null)
            {
                steps.Add(GetRemediation(SyntheticStatusCodes.ContextNotSet));
                // Don't fall through to the expiry check — without context
                // the operator can't write yet, so the expiry warning is
                // noise until they call set_context first.
                return steps;
            }
            // (3) Registered + context set + auth ticket within 10 min of
            // expiry — give the operator a chance to refresh BEFORE the
            // next write fails.
            if (minutesUntilExpiry.HasValue && minutesUntilExpiry.Value < ExpirySoonThresholdMinutes)
            {
                var minutesFmt = minutesUntilExpiry.Value.ToString("0.#",
                    System.Globalization.CultureInfo.InvariantCulture);
                steps.Add(
                    $"Auth ticket expires in {minutesFmt} min — preempt: "
                    + GetRemediation(SyntheticStatusCodes.LoginExpired));
            }
            return steps;
        }

        /// <summary>
        /// P18-016 — minutes-until-expiry threshold below which the snapshot
        /// surfaces a preemptive "refresh auth ticket" nextStep. Picked at
        /// 10 minutes so the operator has time to run <c>lacerte-mcp login</c>
        /// before the next write call, but not so far ahead that the hint
        /// becomes noise for an actively-used session.
        /// </summary>
        public const double ExpirySoonThresholdMinutes = 10.0;

        private static string GetRemediation(int code)
        {
            // The StatusTable is the single source of truth for every
            // synthetic remediation string. Fall back to a terse
            // synthetic-code reference when an entry is missing rather
            // than throwing — SessionStatus is the operator's escape
            // hatch and must never poison itself.
            if (SyntheticStatusCodes.StatusTable.TryGetValue(code, out var info)
                && !string.IsNullOrEmpty(info?.Remediation))
            {
                return info!.Remediation!;
            }
            return $"Synthetic status {code} — see SyntheticStatusCodes.StatusTable for remediation.";
        }

        [McpServerTool]
        [Description("Set the active (dataPath, taxYear, module) triple used by every subsequent read/write tool. Validates year >= 2018 and module in I/C/P/S/F/R/T/N/B. taxYear may be omitted when the server was started with LACERTE_DEFAULT_TAX_YEAR. Pass readOnly=true to lock the session against any write tool.")]
        public Task<string> LacerteSetContext(
            // P16-051/P16-078 — example renders as `C:\Lacerte\24Tax\IData`
            // on the wire (single backslashes), matching the rest of the
            // codebase. The pre-P16 form `C:\\Lacerte\\24Tax\\IData` was a
            // C#-source escape leak that smaller LLMs would mimic verbatim
            // into the call payload, triggering InvalidDataPath 9013.
            [Description("Absolute path to a Lacerte data folder (e.g. C:\\Lacerte\\24Tax\\IData).")] string dataPath,
            [Description("Single-character module code: one of I, C, P, S, F, R, T, N, B.")] string module,
            // R7-17 — optional (defaults to LACERTE_DEFAULT_TAX_YEAR); placed
            // after `module` because C# optional params must trail. MCP
            // binds arguments by name, so the order is not wire-visible.
            [Description("Four-digit tax year. SDK floor is 2018. Optional: when omitted, the server's LACERTE_DEFAULT_TAX_YEAR is used (an error is returned if that is not configured).")] int? taxYear = null,
            [Description("If true, every write tool short-circuits to 9001 (FieldIsReadOnly) before any side effect. Default false.")] bool readOnly = false)
            => WrapToolHandler.Run(() =>
            {
                if (string.IsNullOrEmpty(module) || module.Length != 1)
                {
                    throw new LacerteSDKError(
                        StatusCodes.InValidClientName,
                        new Dictionary<string, object?>
                        {
                            ["module"] = module,
                            ["reason"] = "module must be a single character (I/C/P/S/F/R/T/N/B).",
                        });
                }

                // R7-17 — honor LACERTE_DEFAULT_TAX_YEAR when taxYear is
                // omitted. README / HelpTools / the code 11 + 25 remediation
                // text all promised this fallback, but the parameter was a
                // required int and nothing read DefaultTaxYear here.
                var effectiveYear = taxYear ?? _session.DefaultTaxYear;
                if (!effectiveYear.HasValue)
                {
                    throw new LacerteSDKError(
                        SyntheticStatusCodes.InvalidArgument,
                        new Dictionary<string, object?>
                        {
                            ["argument"] = "taxYear",
                            ["reason"] = "taxYear is required: pass a four-digit year (>= 2018), or start the server with LACERTE_DEFAULT_TAX_YEAR set.",
                        });
                }
                _session.SetContext(dataPath, effectiveYear.Value, module[0], readOnly);
                var ctx = _session.SessionStatus().Context!;
                // P16-069/P16-079 — response field is `taxYear` to match the
                // input parameter (was `year` pre-P16; renamed for input/
                // output symmetry).
                return Task.FromResult<object>(new
                {
                    dataPath = ctx.DataPath,
                    taxYear = ctx.Year,
                    module = ctx.Module.ToString(),
                    readOnly = ctx.ReadOnly,
                });
            });

        [McpServerTool]
        [Description("Return whether the (taxYear, module) pair supports the TY21+ UpdateTaxReturn API path. Cached per pair. Sim returns year >= 2021.")]
        public Task<string> LacerteCanUseNewApis(
            [Description("Four-digit tax year (>= 2018).")] int taxYear,
            [Description("Single-character module code: one of I, C, P, S, F, R, T, N, B.")] string module)
            => WrapToolHandler.Run(() =>
            {
                if (string.IsNullOrEmpty(module) || module.Length != 1)
                {
                    throw new LacerteSDKError(
                        StatusCodes.InValidClientName,
                        new Dictionary<string, object?>
                        {
                            ["module"] = module,
                            ["reason"] = "module must be a single character.",
                        });
                }
                // R7-22 — same year-bounds + known-module validation as
                // lacerte_set_context (9003 / 9014 / 24 with validModules).
                _session.ValidateYearAndModule(taxYear, module[0]);
                var canUseNew = _session.CanUseNewApis(taxYear, module[0]);
                return Task.FromResult<object>(new
                {
                    taxYear,
                    module,
                    canUseNewApis = canUseNew,
                    apiPath = canUseNew ? "UpdateTaxReturn" : "WriteToDBFDatabase",
                });
            });

        [McpServerTool]
        [Description("Return the 9-module Lacerte catalog (I/C/P/S/F/R/T/N/B) with names and ODBC ReturnType strings. Static schema; no wire I/O.")]
        public Task<string> LacerteListModules()
            => WrapToolHandler.Run(() =>
            {
                var rows = Modules.All
                    .Select(m => new
                    {
                        module = m.Char.ToString(),
                        name = m.Name,
                        returnType = m.ReturnType,
                    })
                    .ToList();
                // P16-024 — canonical `rows` key for cross-tool consistency.
                // `modules` retained as a v0.1 alias (removed in v0.2).
                return Task.FromResult<object>(new { count = rows.Count, rows, modules = rows });
            });

        [McpServerTool]
        [Description("Discover Lacerte data paths: `rows` are the {YY}Tax\\{Module}Data folders under the data root(s) (LACERTE_DATA_ROOT, `;`-separated, else C:\\Lacerte). Use a row with `lacerteUses: true` (or null when Lacerte's settings can't be read): a row with `lacerteUses: false` is not the folder Lacerte uses for that return type and year (an old copy), and lacerte_set_context refuses it. `configured` lists the folders Lacerte's own settings name, per return type and year (live mode; empty in simulation): `inUse` marks the one Lacerte uses, `underRoot` false means the server can't open it. Returns a `hint` when there is nothing usable or the two disagree.")]
        public Task<string> LacerteListDatapaths()
            => WrapToolHandler.Run(() =>
            {
                var rootEnv = Environment.GetEnvironmentVariable("LACERTE_DATA_ROOT");
                var root = string.IsNullOrEmpty(rootEnv) ? LacerteInstallRootFallback : rootEnv!;
                // Round 5: the folders Lacerte itself uses (its option files), so an
                // agent can see when a folder is a stale copy. Live only: in
                // simulation there is no Lacerte install to read. Round 6: cached and
                // time-limited, so a share that doesn't answer can't hang the call.
                var scan = _session.Mode == SessionMode.Live && Environment.OSVersion.Platform == PlatformID.Win32NT
                    ? LacerteDataPaths.CachedScanThisPc(root, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(15))
                    : null;
                return Task.FromResult(BuildListDatapathsPayload(root, scan));
            });

        /// <summary>
        /// P16-030 — pure helper that builds the LacerteListDatapaths response
        /// payload for a given root. Extracted so tests can exercise the hint
        /// branches without mutating <c>LACERTE_DATA_ROOT</c> (which is
        /// process-wide and would race against parallel test fixtures).
        ///
        /// <para>
        /// Payload shape:
        /// <list type="bullet">
        ///   <item><c>root</c>, <c>rootExists</c>, <c>count</c></item>
        ///   <item><c>rows</c> / <c>datapaths</c> — canonical key + v0.1 alias</item>
        ///   <item><c>hint</c> — guided remediation string, null on the happy
        ///     path (count > 0); differentiates root-missing vs root-empty so
        ///     the LLM can suggest the right next step.</item>
        /// </list>
        /// </para>
        /// </summary>
        public static object BuildListDatapathsPayload(string root, LacerteDataPathScan? scan = null)
            => BuildListDatapathsPayload(root, scan, Environment.OSVersion.Platform == PlatformID.Win32NT ? NetworkPaths.DriveRemote : (Func<char, string?>)(_ => null));

        public static object BuildListDatapathsPayload(string root, LacerteDataPathScan? scan, Func<char, string?> driveRemote)
        {
            // Round 6: the data root may name several folders (`;`): Lacerte can keep
            // each return type in its own place (Individual on a share, the rest on C:\).
            var roots = DataRoots.Split(root);
            bool Under(string path) => roots.Any(r => NetworkPaths.IsUnder(path, r, driveRemote));
            var rootExists = roots.Count > 0 && roots.All(Directory.Exists);
            var found = DiscoverDatapaths(root);

            // Which folder Lacerte uses for each (year, return type), when its settings say.
            var inUse = new Dictionary<string, ModuleDataFolder>(StringComparer.Ordinal);
            if (scan != null)
            {
                foreach (var year in scan.Years)
                {
                    foreach (var m in scan.InUse(year)) inUse[year + "|" + m.Module] = m;
                }
            }
            bool IsInUse(ModuleDataFolder m, string path)
                => new[] { m.Chosen }.Concat(m.Conflicts).Any(p => string.Equals(NetworkPaths.Normalize(p.Effective, driveRemote), NetworkPaths.Normalize(path, driveRemote), StringComparison.OrdinalIgnoreCase));

            var entries = new List<object>();
            var stale = 0;
            foreach (var e in found)
            {
                var path = (string)e.GetType().GetProperty("path")!.GetValue(e)!;
                var year = (int)e.GetType().GetProperty("taxYear")!.GetValue(e)!;
                var module = (string)e.GetType().GetProperty("module")!.GetValue(e)!;
                bool? uses = inUse.TryGetValue(year + "|" + module, out var m) ? IsInUse(m, path) : (bool?)null;
                if (uses == false) stale++;
                entries.Add(new
                {
                    path,
                    taxYear = year,
                    module,
                    moduleName = (string)e.GetType().GetProperty("moduleName")!.GetValue(e)!,
                    lacerteUses = uses,
                });
            }

            var configured = new List<object>();
            var outside = 0;
            if (scan != null)
            {
                foreach (var year in scan.Years)
                {
                    foreach (var p in scan.ForYear(year))
                    {
                        var under = Under(p.Effective);
                        var used = inUse.TryGetValue(year + "|" + p.Module, out var m) && IsInUse(m, p.Effective);
                        if (used && !under) outside++;
                        configured.Add(new
                        {
                            path = p.Effective,
                            taxYear = p.TaxYear,
                            module = p.Module.ToString(),
                            writtenAs = string.Equals(p.Configured, p.Effective, StringComparison.OrdinalIgnoreCase) ? null : p.Configured,
                            inUse = used,
                            setting = LacerteDataPaths.RankName(p.Rank),
                            underRoot = under,
                            source = p.Sources.Count > 0 ? p.Sources[0] : null,
                        });
                    }
                }
            }
            string? hint = null;
            if (!rootExists)
            {
                hint = "Discovery root '" + root + "' does not exist. If Lacerte is installed elsewhere, set the LACERTE_DATA_ROOT env var to that path and restart the MCP. Expected layout: {root}\\{YY}Tax\\{Module}Data (e.g. C:\\Lacerte\\24Tax\\IData for Individual TY24, 23Tax\\CData for Corporate TY23). Modules: I/C/P/S/F/R/T/N/B.";
            }
            else if (entries.Count == 0)
            {
                hint = "Root '" + root + "' exists but contains no {YY}Tax\\{Module}Data subfolders. Either Lacerte is installed at a different root (set LACERTE_DATA_ROOT and restart), or this box uses the alternate shared-module layout C:\\Lacerte\\{YY}data\\ (in that case pass the leaf to lacerte_set_context directly — the scanner only finds the per-module shape).";
            }
            if (stale > 0)
            {
                hint = (hint == null ? string.Empty : hint + " ")
                    + stale + " folder(s) in `rows` have lacerteUses=false: Lacerte keeps that return type and year elsewhere (see `configured`, inUse=true), so they are old copies. Use only rows with lacerteUses=true; lacerte_set_context refuses the others.";
            }
            if (outside > 0)
            {
                // The round-5 finding: the root held a stale local copy while Lacerte
                // used a network share.
                hint = (hint == null ? string.Empty : hint + " ")
                    + "Lacerte's own settings keep " + outside + " data folder(s) it uses outside the data root '" + root
                    + "' (see `configured`, inUse=true and underRoot=false), so the server can't open those return types. Ask the operator to run `lacerte-mcp data-root --from-lacerte` on the Lacerte PC (it sets the data root(s) to Lacerte's folders and restarts the server).";
            }
            // P16-024 — canonical `rows` key for cross-tool consistency.
            // `datapaths` retained as a v0.1 alias (removed in v0.2).
            return new
            {
                root,
                roots,
                rootExists,
                count = entries.Count,
                rows = entries,
                datapaths = entries,
                configured,
                hint,
            };
        }

        // -----------------------------------------------------------------
        // Internals
        // -----------------------------------------------------------------

        /// <summary>
        /// Walk <paramref name="root"/> for <c>{YY}Tax\{Module}Data</c> folders.
        /// Returns an empty list if the root doesn't exist (graceful, no throw —
        /// the caller often just wants to know the box has no installs).
        /// Public so the tests in <c>SessionToolsTests</c> can drive it directly
        /// with a temp tree (no real Lacerte install needed).
        /// </summary>
        public static List<object> DiscoverDatapaths(string root)
        {
            // Round 6 — a `;`-separated list of roots: walk each.
            var roots = DataRoots.Split(root);
            if (roots.Count > 1)
            {
                var all = new List<object>();
                foreach (var one in roots) all.AddRange(DiscoverDatapaths(one));
                return all;
            }
            if (roots.Count == 1) root = roots[0];

            var result = new List<object>();
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return result;

            string[] yearDirs;
            try
            {
                yearDirs = Directory.GetDirectories(root);
            }
            catch
            {
                // Permission / IO error — return empty rather than poisoning the tool call.
                return result;
            }

            foreach (var yearDir in yearDirs)
            {
                var yName = Path.GetFileName(yearDir);
                var yMatch = YearFolderRegex.Match(yName);
                if (!yMatch.Success) continue;

                // "20" → 2020. Lacerte's 2-digit convention is 21st century.
                if (!int.TryParse(yMatch.Groups[1].Value, out var yy)) continue;
                var year = 2000 + yy;

                string[] modDirs;
                try
                {
                    modDirs = Directory.GetDirectories(yearDir);
                }
                catch
                {
                    continue;
                }

                foreach (var modDir in modDirs)
                {
                    var mName = Path.GetFileName(modDir);
                    var mMatch = ModuleFolderRegex.Match(mName);
                    if (!mMatch.Success) continue;

                    var moduleChar = char.ToUpperInvariant(mMatch.Groups[1].Value[0]);
                    var moduleInfo = Modules.GetByChar(moduleChar);
                    if (moduleInfo == null) continue;

                    // P16-069/P16-079 — canonical wire field name `taxYear`
                    // (was `year`) — uniform with the rest of the surface.
                    result.Add(new
                    {
                        path = modDir,
                        taxYear = year,
                        module = moduleChar.ToString(),
                        moduleName = moduleInfo.Name,
                    });
                }
            }

            return result;
        }
    }
}
