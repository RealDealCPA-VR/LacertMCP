using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace LacertMCP.Server.Session
{
    /// <summary>
    /// The server's own view of its data root (round 5): can this process open it
    /// (a share may not be connected yet when the server starts at logon), since
    /// when, how many Lacerte data folders it holds, and does Lacerte's own
    /// configuration keep its data there. Checked in the background and cached, so
    /// a health check never waits on a slow or dead share. Never throws.
    /// </summary>
    public sealed class DataRootWatch
    {
        private readonly object _gate = new object();
        private readonly Func<string, (bool Ok, string? Error)> _reach;
        private readonly Func<string, DataRootVerdict?> _judge;
        private readonly Func<string, int> _countFolders;
        private readonly Func<char, string?> _driveRemote;
        private int _refreshing;

        public DataRootWatch(string root, bool allowUnc, DateTime startedUtc,
            Func<string, (bool Ok, string? Error)> reach,
            Func<string, DataRootVerdict?> judge,
            Func<string, int> countFolders,
            Func<char, string?> driveRemote)
        {
            Root = root;
            AllowUnc = allowUnc;
            StartedUtc = startedUtc;
            _reach = reach;
            _judge = judge;
            _countFolders = countFolders;
            _driveRemote = driveRemote;
        }

        /// <summary>The data root setting (round 6: one or more folders, <c>;</c>-separated).</summary>
        public string Root { get; }
        /// <summary>Each folder in <see cref="Root"/>.</summary>
        public IReadOnlyList<string> Roots => DataRoots.Split(Root);
        public bool AllowUnc { get; }
        public DateTime StartedUtc { get; }
        public DateTime? FirstReachedUtc { get; private set; }
        public DateTime? LastReachedUtc { get; private set; }
        public DateTime? LastCheckedUtc { get; private set; }
        public bool LastOk { get; private set; }
        public string? LastError { get; private set; }
        public int? FolderCount { get; private set; }
        public DataRootVerdict? Verdict { get; private set; }
        public DateTime? VerdictAtUtc { get; private set; }

        /// <summary>How often Lacerte's configuration is read again once the root answers.</summary>
        public TimeSpan VerdictEvery { get; set; } = TimeSpan.FromMinutes(10);

        /// <summary>
        /// One check now (skipped when one is already running). Reads Lacerte's
        /// configuration the first time the root answers and every
        /// <see cref="VerdictEvery"/> after that.
        /// </summary>
        public void Refresh(DateTime nowUtc, bool forceVerdict = false)
        {
            if (System.Threading.Interlocked.Exchange(ref _refreshing, 1) == 1) return;
            try
            {
                // Every root must answer: each holds return types Lacerte uses.
                (bool Ok, string? Error) r = (true, null);
                var roots = Roots.Count > 0 ? Roots : new[] { Root };
                var errors = new List<string>();
                foreach (var one in roots)
                {
                    (bool Ok, string? Error) each;
                    try { each = _reach(one); }
                    catch (Exception ex) { each = (false, ex.Message); }
                    if (!each.Ok) errors.Add(roots.Count > 1 ? one + ": " + (each.Error ?? "no answer") : (each.Error ?? "no answer"));
                }
                if (errors.Count > 0) r = (false, string.Join("; ", errors));
                bool needVerdict;
                lock (_gate)
                {
                    LastCheckedUtc = nowUtc;
                    LastOk = r.Ok;
                    LastError = r.Ok ? null : r.Error;
                    if (r.Ok)
                    {
                        FirstReachedUtc ??= nowUtc;
                        LastReachedUtc = nowUtc;
                    }
                    needVerdict = r.Ok && (forceVerdict || Verdict == null || !VerdictAtUtc.HasValue || nowUtc - VerdictAtUtc.Value >= VerdictEvery);
                }
                if (!needVerdict) return;

                int? count = 0;
                foreach (var one in roots)
                {
                    try { count += _countFolders(one); }
                    catch (Exception) { count = null; break; }
                }
                DataRootVerdict? verdict;
                try { verdict = _judge(Root); }
                catch (Exception ex) { verdict = new DataRootVerdict { Status = "unknown", Summary = "Lacerte's data-path setting could not be read: " + ex.Message }; }
                lock (_gate)
                {
                    FolderCount = count;
                    Verdict = verdict;
                    VerdictAtUtc = nowUtc;
                }
            }
            finally
            {
                System.Threading.Interlocked.Exchange(ref _refreshing, 0);
            }
        }

        /// <summary>One health row: name, status (ok / warn / bad), summary, fix.</summary>
        public sealed class Row
        {
            public Row(string name, string status, string summary, string? fix)
            {
                Name = name;
                Status = status;
                Summary = summary;
                Fix = fix;
            }

            public string Name { get; }
            public string Status { get; }
            public string Summary { get; }
            public string? Fix { get; }
        }

        public const string ReachName = "Data root";
        public const string FoldersName = "Data folders";
        public const string LacerteName = "Lacerte data path";

        /// <summary>The rows for /healthz and the control page.</summary>
        public IReadOnlyList<Row> Rows(DateTime nowUtc)
        {
            var rows = new List<Row>();
            lock (_gate)
            {
                var unc = DataRoots.AnyUnc(Root);
                var noun = DataRoots.Noun(Root);
                var shown = DataRoots.Describe(Root);
                if (unc && !AllowUnc)
                {
                    rows.Add(new Row(ReachName, "bad",
                        "The " + noun + " " + shown + " " + (Roots.Count > 1 ? "include" : "is") + " a network path, but LACERTE_ALLOW_UNC is not 1, so lacerte_set_context refuses every folder on the share.",
                        "Run `lacerte-mcp data-root --set \"" + Root + "\"` (writes both settings and restarts the server)."));
                }

                if (!LastCheckedUtc.HasValue)
                {
                    rows.Add(new Row(ReachName, "warn", "Checking whether the server can open the " + noun + " " + shown + ".", null));
                    return rows;
                }

                var since = Minutes(nowUtc - StartedUtc);
                if (LastOk)
                {
                    var late = FirstReachedUtc.HasValue && FirstReachedUtc.Value - StartedUtc > TimeSpan.FromSeconds(20)
                        ? " It first answered " + Duration(FirstReachedUtc.Value - StartedUtc) + " after the server started."
                        : string.Empty;
                    string? mappedRoot = null, mapped = null;
                    foreach (var one in Roots)
                    {
                        if (NetworkPaths.IsUnc(one) || one.Length < 2 || one[1] != ':') continue;
                        try { mapped = _driveRemote(one[0]); } catch (Exception) { mapped = null; }
                        if (mapped != null)
                        {
                            mappedRoot = one;
                            break;
                        }
                    }
                    if (mappedRoot != null)
                    {
                        var uncForm = DataRoots.Join(Roots.Select(x => NetworkPaths.ToUnc(x, _driveRemote)));
                        rows.Add(new Row(ReachName, "warn",
                            "The server can open the " + noun + " " + shown + ", but " + mappedRoot.Substring(0, 2) + " is a mapped network drive (" + mapped
                            + "), which may not be connected when the server starts at logon." + late,
                            "Use the network path: `lacerte-mcp data-root --set \"" + uncForm + "\"`."));
                    }
                    else
                    {
                        rows.Add(new Row(ReachName, "ok", "The server can open the " + noun + " " + shown + "." + late, null));
                    }
                }
                else if (LastReachedUtc.HasValue)
                {
                    rows.Add(new Row(ReachName, "bad",
                        "The server could open the " + noun + " " + shown + " until " + Clock(LastReachedUtc.Value) + " UTC, but not now: " + (LastError ?? "no answer") + ".",
                        unc ? "Check that the file server is on and the network is up. The server tries again every 30 s." : "Check that the folder still exists."));
                }
                else
                {
                    rows.Add(new Row(ReachName, "bad",
                        "The server has not been able to open the " + noun + " " + shown + " since it started " + since + " ago: " + (LastError ?? "no answer") + ".",
                        unc
                            ? "Check that the file server is on and that this Windows user can open " + shown + " in File Explorer. The server tries again every 30 s."
                            : "If Lacerte's data is elsewhere, run `lacerte-mcp data-root --from-lacerte` on this PC."));
                }

                if (FolderCount.HasValue)
                {
                    rows.Add(FolderCount.Value > 0
                        ? new Row(FoldersName, "ok", FolderCount.Value + " Lacerte data folder(s) under " + shown + ".", null)
                        : new Row(FoldersName, "warn", "No {YY}TAX\\{Module}DATA folders under " + shown + ".", "Run `lacerte-mcp data-root` on this PC to see where Lacerte keeps its data."));
                }

                if (Verdict != null)
                {
                    var status = Verdict.Status == "unknown" ? "warn" : Verdict.Status;
                    rows.Add(new Row(LacerteName, status, Verdict.Summary, status == "ok" ? null : Verdict.Fix));
                }
            }
            return rows;
        }

        private static string Minutes(TimeSpan t) => t.TotalMinutes < 1 ? ((int)Math.Max(0, t.TotalSeconds)) + " s" : ((int)t.TotalMinutes) + " min";

        private static string Duration(TimeSpan t) => t.TotalMinutes < 2 ? ((int)t.TotalSeconds) + " s" : ((int)t.TotalMinutes) + " min";

        private static string Clock(DateTime utc) => utc.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    }
}
