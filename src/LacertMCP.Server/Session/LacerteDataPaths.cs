using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace LacertMCP.Server.Session
{
    /// <summary>One module's data folder as one of Lacerte's own files names it.</summary>
    public sealed class ConfiguredDataPath
    {
        public ConfiguredDataPath(int taxYear, char module, string configured, string effective)
        {
            TaxYear = taxYear;
            Module = module;
            Configured = configured;
            Effective = effective;
        }

        public int TaxYear { get; }
        public char Module { get; }
        /// <summary>The path as written in Lacerte's file (may use a drive letter).</summary>
        public string Configured { get; }
        /// <summary>The same path in UNC form when it is on a mapped drive, else <see cref="Configured"/>.</summary>
        public string Effective { get; }
        /// <summary>The files (and INI keys) that name it.</summary>
        public List<string> Sources { get; } = new List<string>();
        /// <summary>
        /// How strongly the best of <see cref="Sources"/> says "Lacerte uses this
        /// folder" (lower is stronger): <see cref="LacerteDataPaths.RankUserOptionFile"/> …
        /// <see cref="LacerteDataPaths.RankHistory"/>.
        /// </summary>
        public int Rank { get; internal set; } = int.MaxValue;
        /// <summary>Only a history list names it (a folder used before, not the setting).</summary>
        public bool IsHistory => Rank >= LacerteDataPaths.RankHistory;
        /// <summary>The folder holding <c>{YY}TAX</c>, or null when the path is not shaped <c>{root}\{YY}TAX\{M}DATA</c>.</summary>
        public string? Root => LacerteDataPaths.RootOf(Effective);
    }

    /// <summary>The folder Lacerte uses for one return type and year, after weighing every file that names one.</summary>
    public sealed class ModuleDataFolder
    {
        public ModuleDataFolder(int taxYear, char module, ConfiguredDataPath chosen,
            IReadOnlyList<ConfiguredDataPath> conflicts, IReadOnlyList<ConfiguredDataPath> overridden)
        {
            TaxYear = taxYear;
            Module = module;
            Chosen = chosen;
            Conflicts = conflicts;
            Overridden = overridden;
        }

        public int TaxYear { get; }
        public char Module { get; }
        /// <summary>The folder the strongest setting names.</summary>
        public ConfiguredDataPath Chosen { get; }
        /// <summary>Other folders named by settings just as strong (e.g. two users' option files that disagree).</summary>
        public IReadOnlyList<ConfiguredDataPath> Conflicts { get; }
        /// <summary>Folders named by weaker settings (e.g. OPMaster when a user's option file names another folder), and history entries.</summary>
        public IReadOnlyList<ConfiguredDataPath> Overridden { get; }
        public string Folder => Chosen.Effective;
    }

    /// <summary>What <see cref="LacerteDataPaths.Scan"/> found, and where it looked.</summary>
    public sealed class LacerteDataPathScan
    {
        public List<ConfiguredDataPath> Paths { get; } = new List<ConfiguredDataPath>();
        public List<string> FilesRead { get; } = new List<string>();
        public List<string> LookedIn { get; } = new List<string>();
        /// <summary>A setting (not just a history entry) names at least one folder.</summary>
        public bool Found => Paths.Any(p => !p.IsHistory);

        /// <summary>Years a setting names folders for, newest first.</summary>
        public IReadOnlyList<int> Years => Paths.Where(p => !p.IsHistory).Select(p => p.TaxYear).Distinct().OrderByDescending(y => y).ToList();

        /// <summary>Every path named for <paramref name="year"/>, history entries last.</summary>
        public IReadOnlyList<ConfiguredDataPath> ForYear(int year)
            => Paths.Where(p => p.TaxYear == year)
                .OrderBy(p => p.IsHistory ? 1 : 0)
                .ThenBy(p => LacerteDataPaths.ModuleOrder(p.Module))
                .ThenBy(p => p.Rank)
                .ToList();

        /// <summary>
        /// The folder Lacerte uses for each return type in <paramref name="year"/>
        /// (Individual first): the folder named by the strongest setting. A
        /// user's option file beats OPMaster (defaults for new users), which beats
        /// any other value; history entries never decide.
        /// </summary>
        public IReadOnlyList<ModuleDataFolder> InUse(int year)
        {
            var result = new List<ModuleDataFolder>();
            foreach (var g in Paths.Where(p => p.TaxYear == year).GroupBy(p => p.Module).OrderBy(g => LacerteDataPaths.ModuleOrder(g.Key)))
            {
                var settings = g.Where(p => !p.IsHistory).ToList();
                if (settings.Count == 0) continue;
                var best = settings.Min(p => p.Rank);
                var top = settings.Where(p => p.Rank == best).OrderByDescending(p => p.Sources.Count).ThenBy(p => p.Effective, StringComparer.OrdinalIgnoreCase).ToList();
                var chosen = top[0];
                var conflicts = top.Skip(1).ToList();
                var overridden = g.Where(p => p.Rank > best).OrderBy(p => p.Rank).ToList();
                result.Add(new ModuleDataFolder(year, g.Key, chosen, conflicts, overridden));
            }
            return result;
        }

        /// <summary>The folder Lacerte uses for one return type and year, or null when no setting names one.</summary>
        public ModuleDataFolder? InUse(int year, char module)
            => InUse(year).FirstOrDefault(m => m.Module == char.ToUpperInvariant(module));

        /// <summary><paramref name="preferred"/> when Lacerte's settings name folders for it, else the newest year they name.</summary>
        public int? BestYear(int? preferred)
        {
            if (preferred.HasValue && Paths.Any(p => p.TaxYear == preferred.Value && !p.IsHistory)) return preferred;
            var years = Years;
            return years.Count > 0 ? years[0] : (int?)null;
        }
    }

    /// <summary>The data root(s) compared with Lacerte's configuration.</summary>
    public sealed class DataRootVerdict
    {
        /// <summary><c>ok</c>, <c>warn</c>, <c>bad</c>, or <c>unknown</c> (Lacerte's setting was not found).</summary>
        public string Status { get; set; } = "unknown";
        public string Summary { get; set; } = string.Empty;
        public string? Fix { get; set; }
        public int? TaxYear { get; set; }
        /// <summary>The roots that hold every folder Lacerte uses for <see cref="TaxYear"/> (main one first), when they can be told.</summary>
        public IReadOnlyList<string> LacerteRoots { get; set; } = Array.Empty<string>();
        /// <summary>The roots as one setting value, or null.</summary>
        public string? LacerteRoot => LacerteRoots.Count > 0 ? DataRoots.Join(LacerteRoots) : null;
    }

    /// <summary>
    /// Where Lacerte keeps each module's client data, read from Lacerte's own
    /// files. Read only: the MCP never writes them.
    ///
    /// <para>
    /// Not documented by Intuit; the layout below comes from third-party tools,
    /// a user forum and the office PC's round-5 run. Each workstation has
    /// <c>C:\Lacerte\{YY}tax\NetDir.w{Y}</c> (the "system file path": the option
    /// folder Lacerte uses on a network install); the option folder
    /// <c>OPTION{YY}</c> holds one option file per user (<c>OPT001.w{Y}</c>, …)
    /// and <c>OPMaster.w{Y}</c> (defaults for new users). The option files are
    /// INI text: sections <c>[IND]</c>, <c>[PAR]</c>, <c>[COR]</c>, <c>[SCO]</c>,
    /// <c>[FID]</c>, <c>[EXM]</c>, <c>[EST]</c>, <c>[GFT]</c>, <c>[BFT]</c>, key
    /// <c>1</c> = that module's data folder, and each return type has its own, so
    /// Individual can be on a file server and the rest on <c>C:\</c>.
    /// <c>%APPDATA%\Lacerte\w{YY}tax.ini</c> is read too. Any value shaped
    /// <c>…\{YY}TAX\{M}DATA</c> counts, whatever its key; a value holding a list
    /// (<c>a,b</c>) is split. Sections named "…History" hold folders used before:
    /// they are shown, never used to decide. Which user's option file Lacerte
    /// uses (<c>OPINDEX</c>) is not read: when two user files disagree, the
    /// verdict says so.
    /// </para>
    /// </summary>
    public static class LacerteDataPaths
    {
        public const string ProgramRoot = @"C:\Lacerte";

        /// <summary>A user's option file (<c>OPT###.w{Y}</c>) in the option folder <c>NetDir</c> names.</summary>
        public const int RankUserOptionFile = 1;
        /// <summary>A user's option file in another option folder (e.g. the local one when NetDir points elsewhere).</summary>
        public const int RankOtherUserOptionFile = 2;
        /// <summary><c>OPMaster.w{Y}</c> in the option folder NetDir names.</summary>
        public const int RankMasterOptionFile = 3;
        /// <summary><c>OPMaster.w{Y}</c> elsewhere.</summary>
        public const int RankOtherMasterOptionFile = 4;
        /// <summary>Any other value shaped like a data folder (another key, the user's w{YY}tax.ini).</summary>
        public const int RankOtherValue = 5;
        /// <summary>A history list: never decides.</summary>
        public const int RankHistory = 9;

        /// <summary>Option-file sections and the module each one holds.</summary>
        private static readonly Dictionary<string, char> SectionModules = new Dictionary<string, char>(StringComparer.OrdinalIgnoreCase)
        {
            ["IND"] = 'I', ["PAR"] = 'P', ["COR"] = 'C', ["SCO"] = 'S', ["FID"] = 'F',
            ["EXM"] = 'R', ["EST"] = 'T', ["GFT"] = 'N', ["BFT"] = 'B',
        };

        private const string ModuleOrderText = "ICPSFRTNB";

        private static readonly Regex YearFolder = new Regex(@"^(\d{2})tax$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex UserIni = new Regex(@"^w(\d{2})tax\.ini$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ModuleFolder = new Regex(@"^(?<root>.+?)[\\/](?<yy>\d{2})tax[\\/](?<m>[ICPSFRTNB])data[\\/]?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex AbsolutePath = new Regex(@"(?:[A-Za-z]:[\\/]|\\\\)[^\r\n\0""=;|<>*?,]*", RegexOptions.CultureInvariant);
        private const int MaxFileBytes = 1 << 20;
        private const int MaxOptionFiles = 500;

        internal static int ModuleOrder(char module)
        {
            var i = ModuleOrderText.IndexOf(char.ToUpperInvariant(module));
            return i < 0 ? 99 : i;
        }

        /// <summary>The root of a <c>{root}\{YY}TAX\{M}DATA</c> folder, or null.</summary>
        public static string? RootOf(string? moduleFolder)
        {
            if (string.IsNullOrWhiteSpace(moduleFolder)) return null;
            var m = ModuleFolder.Match(moduleFolder!.Trim());
            if (!m.Success) return null;
            var root = m.Groups["root"].Value;
            return root.Length == 2 && root[1] == ':' ? root + "\\" : root;
        }

        /// <summary>Looks on this PC: <c>C:\Lacerte</c>, the configured data root(s), and this user's <c>%APPDATA%\Lacerte</c>.</summary>
        public static LacerteDataPathScan ScanThisPc(string? dataRoots)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return new LacerteDataPathScan();
            var roots = new List<string> { ProgramRoot };
            roots.AddRange(DataRoots.Split(dataRoots));
            string? appData = null;
            try { appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lacerte"); }
            catch (Exception) { appData = null; }
            return Scan(roots, appData, NetworkPaths.DriveRemote);
        }

        private static readonly object CacheGate = new object();
        private static (string Key, DateTime AtUtc, LacerteDataPathScan Scan)? _cached;

        /// <summary>
        /// <see cref="ScanThisPc"/>, at most every <paramref name="maxAge"/>, and
        /// null when it takes longer than <paramref name="timeout"/> (a share that
        /// does not answer) or this is not Windows. For the per-call checks
        /// (<c>lacerte_set_context</c>, <c>lacerte_list_datapaths</c>).
        /// </summary>
        public static LacerteDataPathScan? CachedScanThisPc(string? dataRoots, TimeSpan maxAge, TimeSpan timeout)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return null;
            var key = DataRoots.Join(DataRoots.Split(dataRoots));
            var now = DateTime.UtcNow;
            lock (CacheGate)
            {
                if (_cached.HasValue && _cached.Value.Key == key && now - _cached.Value.AtUtc < maxAge) return _cached.Value.Scan;
            }
            var task = Task.Run(() => ScanThisPc(dataRoots));
            try
            {
                if (!task.Wait(timeout)) return null;
            }
            catch (AggregateException)
            {
                return null;
            }
            lock (CacheGate)
            {
                _cached = (key, now, task.Result);
            }
            return task.Result;
        }

        /// <summary>Forget the cached scan (tests, and after the data root changes).</summary>
        public static void ClearCache()
        {
            lock (CacheGate) _cached = null;
        }

        /// <summary>
        /// Reads Lacerte's configuration under <paramref name="programRoots"/>
        /// (each holding <c>{YY}tax</c> folders) and <paramref name="userIniFolder"/>.
        /// Never throws; files that can't be read are skipped.
        /// </summary>
        public static LacerteDataPathScan Scan(IEnumerable<string> programRoots, string? userIniFolder, Func<char, string?> driveRemote)
        {
            var scan = new LacerteDataPathScan();
            var optionFolders = new List<OptionFolder>();
            var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in programRoots ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var root = NetworkPaths.Normalize(raw, driveRemote);
                if (!seenRoots.Add(root)) continue;
                scan.LookedIn.Add(root);
                foreach (var (year, yearDir) in YearDirs(root))
                {
                    var yy = (year % 100).ToString("00", CultureInfo.InvariantCulture);
                    var y = (year % 10).ToString(CultureInfo.InvariantCulture);
                    AddFolder(optionFolders, year, Path.Combine(yearDir, "OPTION" + yy), named: false);
                    // NetDir.w{Y}: the system file path; the option folder Lacerte uses lives there (network installs).
                    var netDir = Path.Combine(yearDir, "NetDir.w" + y);
                    var text = ReadText(netDir);
                    if (text == null) continue;
                    scan.FilesRead.Add(netDir);
                    foreach (Match m in AbsolutePath.Matches(text))
                    {
                        var system = NetworkPaths.Normalize(m.Value.Trim(), driveRemote);
                        if (system.Length == 0) continue;
                        AddFolder(optionFolders, year, Path.Combine(system, "OPTION" + yy), named: true);
                        AddFolder(optionFolders, year, Path.Combine(system, yy + "tax", "OPTION" + yy), named: true);
                    }
                }
            }

            foreach (var folder in optionFolders)
            {
                scan.LookedIn.Add(folder.Path);
                var y = (folder.Year % 10).ToString(CultureInfo.InvariantCulture);
                string[] files;
                try
                {
                    files = Directory.GetFiles(folder.Path, "OPT*.w" + y)
                        .Concat(Directory.GetFiles(folder.Path, "OPMaster.w" + y))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                        .Take(MaxOptionFiles)
                        .ToArray();
                }
                catch (Exception)
                {
                    continue;
                }
                foreach (var file in files)
                {
                    // ".w5" matches only two-letter extensions, but be exact anyway.
                    if (!string.Equals(Path.GetExtension(file), ".w" + y, StringComparison.OrdinalIgnoreCase)) continue;
                    var master = Path.GetFileName(file).StartsWith("OPMaster", StringComparison.OrdinalIgnoreCase);
                    var rank = master
                        ? (folder.NamedByNetDir ? RankMasterOptionFile : RankOtherMasterOptionFile)
                        : (folder.NamedByNetDir ? RankUserOptionFile : RankOtherUserOptionFile);
                    ReadConfigFile(scan, folder.Year, file, rank, driveRemote);
                }
            }

            if (!string.IsNullOrWhiteSpace(userIniFolder))
            {
                scan.LookedIn.Add(userIniFolder!);
                string[] inis;
                try { inis = Directory.Exists(userIniFolder) ? Directory.GetFiles(userIniFolder!, "w*tax.ini") : new string[0]; }
                catch (Exception) { inis = new string[0]; }
                foreach (var ini in inis.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    var m = UserIni.Match(Path.GetFileName(ini));
                    if (!m.Success) continue;
                    ReadConfigFile(scan, 2000 + int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), ini, RankOtherValue, driveRemote);
                }
            }
            return scan;
        }

        /// <summary>
        /// Compares the server's data root(s) (<paramref name="dataRoots"/>, <c>;</c>-separated)
        /// with the folder Lacerte uses for each return type.
        /// <list type="bullet">
        ///   <item><description><c>ok</c>: every type's folder is under a data root.</description></item>
        ///   <item><description><c>warn</c>: some types' folders are outside (the MCP can't open those types), or two user option files disagree.</description></item>
        ///   <item><description><c>bad</c>: no type's folder is under a data root.</description></item>
        /// </list>
        /// </summary>
        /// <param name="newest">Last change of a folder's files (UTC), or an error; used to say which copy is older.</param>
        public static DataRootVerdict Judge(string dataRoots, LacerteDataPathScan scan, int? preferredYear,
            Func<string, (DateTime? NewestUtc, string? Error)>? newest, Func<char, string?> driveRemote)
        {
            var verdict = new DataRootVerdict();
            var roots = DataRoots.Split(dataRoots).Select(r => NetworkPaths.Normalize(r, driveRemote)).ToList();
            var rootsText = DataRoots.Describe(dataRoots);
            var noun = roots.Count > 1 ? "data roots" : "data root";
            if (scan == null || !scan.Found)
            {
                verdict.Status = "unknown";
                verdict.Summary = "Lacerte's data-path setting was not found"
                    + (scan != null && scan.LookedIn.Count > 0 ? " (looked in " + string.Join(", ", scan.LookedIn.Distinct(StringComparer.OrdinalIgnoreCase).Take(6)) + ")" : string.Empty)
                    + ", so the " + noun + " " + rootsText + " could not be checked against it.";
                verdict.Fix = "Check in Lacerte (Settings > Options > Setup, Data Path, for each return type) that its data is under " + rootsText + "; if not, run `lacerte-mcp data-root --set <the folder that holds the {YY}TAX folders>`.";
                return verdict;
            }

            var year = scan.BestYear(preferredYear)!.Value;
            verdict.TaxYear = year;
            var inUse = scan.InUse(year);
            verdict.LacerteRoots = RootsOf(inUse, driveRemote, out _);
            bool Under(string folder) => roots.Any(r => NetworkPaths.IsUnder(folder, r, driveRemote));
            var inside = inUse.Where(m => Under(m.Folder)).ToList();
            var outside = inUse.Where(m => !Under(m.Folder)).ToList();
            var conflicts = inUse.Where(m => m.Conflicts.Count > 0).ToList();

            var fixRoots = verdict.LacerteRoot != null
                ? "Run `lacerte-mcp data-root --from-lacerte` (sets the data root" + (verdict.LacerteRoots.Count > 1 ? "s" : string.Empty) + " to " + verdict.LacerteRoot
                  + " and restarts the server), or re-run install-http.ps1 with -DataRoot \"" + verdict.LacerteRoot + "\"."
                : "Run `lacerte-mcp data-root --set <the folder(s) that hold Lacerte's {YY}TAX folders, separated by ;>`.";

            var sb = new StringBuilder();
            if (outside.Count == 0)
            {
                verdict.Status = conflicts.Count == 0 ? "ok" : "warn";
                sb.Append("Lacerte ").Append(year).Append(" keeps each return type's data under the ").Append(noun).Append(' ').Append(rootsText).Append(": ")
                  .Append(DescribeByFolder(inUse)).Append('.');
            }
            else
            {
                verdict.Status = inside.Count == 0 ? "bad" : "warn";
                var main = outside[0];
                if (inside.Count == 0)
                {
                    sb.Append("The ").Append(noun).Append(' ').Append(rootsText).Append(" is not where Lacerte keeps its data: Lacerte ").Append(year)
                      .Append(" uses ").Append(DescribeByFolder(outside)).Append('.');
                }
                else
                {
                    sb.Append("Lacerte ").Append(year).Append(" keeps ").Append(DescribeByFolder(outside))
                      .Append(", outside the ").Append(noun).Append(' ').Append(rootsText)
                      .Append(": the MCP can't open ").Append(outside.Count == 1 ? "that return type" : "those return types")
                      .Append(" (lacerte_set_context refuses the copies under the ").Append(noun).Append("). ")
                      .Append(DescribeByFolder(inside)).Append(" ").Append(inside.Count == 1 ? "is" : "are").Append(" fine.");
                }
                AppendOlderCopy(sb, roots, year, main, newest);
            }
            foreach (var c in conflicts)
            {
                sb.Append(" Lacerte's option files name more than one folder for ").Append(ModuleName(c.Module)).Append(": ")
                  .Append(string.Join("; ", new[] { c.Chosen }.Concat(c.Conflicts).Select(p => p.Effective + " (" + Describe(p) + ")"))).Append('.');
            }
            verdict.Summary = sb.ToString();
            if (outside.Count > 0) verdict.Fix = fixRoots;
            else if (conflicts.Count > 0) verdict.Fix = "Check in Lacerte which folder each user's Data Path names (Settings > Options > Setup).";
            return verdict;
        }

        /// <summary>
        /// The data root(s) that hold every folder Lacerte uses for <paramref name="year"/>
        /// (newest when null), main one first, or null with the reason. One root
        /// per distinct <c>{root}\{YY}TAX</c> parent: a layout with Individual on
        /// a share and the rest on <c>C:\</c> gives two.
        /// </summary>
        public static IReadOnlyList<string>? RootsFromLacerte(LacerteDataPathScan scan, int? year, Func<char, string?> driveRemote, out string reason)
        {
            reason = string.Empty;
            if (scan == null || !scan.Found)
            {
                reason = "Lacerte's data-path setting was not found"
                    + (scan != null && scan.LookedIn.Count > 0 ? " (looked in " + string.Join(", ", scan.LookedIn.Distinct(StringComparer.OrdinalIgnoreCase).Take(6)) + ")" : string.Empty) + ".";
                return null;
            }
            var y = scan.BestYear(year)!.Value;
            var roots = RootsOf(scan.InUse(y), driveRemote, out var unshaped);
            if (unshaped.Count > 0)
            {
                reason = "Lacerte " + y + "'s data folder for " + string.Join(", ", unshaped.Select(m => ModuleName(m.Module)))
                    + " is not shaped <root>\\" + (y % 100).ToString("00", CultureInfo.InvariantCulture) + "TAX\\<M>DATA: "
                    + string.Join("; ", unshaped.Select(m => m.Folder)) + ".";
                return null;
            }
            return roots;
        }

        /// <summary>
        /// Round 6 — the set_context check: null when <paramref name="dataPath"/>
        /// is the folder Lacerte uses for (<paramref name="year"/>, <paramref name="module"/>)
        /// or Lacerte's settings name none; otherwise why it is refused.
        /// </summary>
        public static string? NotInUseReason(LacerteDataPathScan? scan, int year, char module, string dataPath, Func<char, string?> driveRemote)
        {
            if (scan == null) return null;
            var m = scan.InUse(year, module);
            if (m == null) return null;
            var path = NetworkPaths.Normalize(dataPath, driveRemote);
            foreach (var p in new[] { m.Chosen }.Concat(m.Conflicts))
            {
                if (string.Equals(NetworkPaths.Normalize(p.Effective, driveRemote), path, StringComparison.OrdinalIgnoreCase)) return null;
            }
            return "Lacerte " + year + " keeps " + ModuleName(module) + " returns in " + m.Folder + " (" + Describe(m.Chosen) + "), not "
                + path + ". " + path + " is not the folder Lacerte uses for this return type and year (an old copy, or another type's setting), so reading it would give wrong answers.";
        }

        /// <summary>Last change (UTC) of the files directly in <paramref name="folder"/>, giving up after <paramref name="timeout"/> (a share that does not answer).</summary>
        public static (DateTime? NewestUtc, string? Error) FolderNewest(string folder, TimeSpan timeout)
        {
            var task = Task.Run(() =>
            {
                var dir = new DirectoryInfo(folder);
                if (!dir.Exists) return ((DateTime?)null, (string?)"not found");
                DateTime? newest = null;
                foreach (var f in dir.EnumerateFiles().Take(5000))
                {
                    var t = f.LastWriteTimeUtc;
                    if (!newest.HasValue || t > newest.Value) newest = t;
                }
                return (newest, newest.HasValue ? null : "no files");
            });
            try
            {
                if (!task.Wait(timeout)) return (null, "no answer within " + (int)timeout.TotalSeconds + " s");
                return task.Result;
            }
            catch (AggregateException ex)
            {
                return (null, (ex.InnerException ?? ex).Message);
            }
        }

        /// <summary>Can this process open <paramref name="folder"/> within <paramref name="timeout"/>?</summary>
        public static (bool Ok, string? Error) Reach(string folder, TimeSpan timeout)
        {
            var task = Task.Run(() =>
            {
                var dir = new DirectoryInfo(folder);
                if (!dir.Exists) return (false, (string?)"not found (or this Windows user can't open it)");
                using (var e = dir.EnumerateFileSystemInfos().GetEnumerator()) e.MoveNext();
                return (true, (string?)null);
            });
            try
            {
                if (!task.Wait(timeout)) return (false, "no answer within " + (int)timeout.TotalSeconds + " s");
                return task.Result;
            }
            catch (AggregateException ex)
            {
                return (false, (ex.InnerException ?? ex).Message);
            }
        }

        public static string ModuleName(char module)
            => Schema.Modules.GetByChar(module)?.Name ?? module.ToString();

        /// <summary>Where a path came from, for messages: <c>from OPT001.w5 [IND] 1 and 1 more, written as B:\…</c>.</summary>
        public static string Describe(ConfiguredDataPath p)
        {
            var first = p.Sources.Count > 0 ? p.Sources[0] : "?";
            var more = p.Sources.Count > 1 ? " and " + (p.Sources.Count - 1) + " more" : string.Empty;
            var mapped = !string.Equals(p.Configured, p.Effective, StringComparison.OrdinalIgnoreCase) ? ", written as " + p.Configured : string.Empty;
            return "from " + first + more + mapped;
        }

        /// <summary>What kind of setting a rank is, for messages.</summary>
        public static string RankName(int rank)
        {
            switch (rank)
            {
                case RankUserOptionFile: return "a user's option file";
                case RankOtherUserOptionFile: return "a user's option file (not in the option folder NetDir names)";
                case RankMasterOptionFile: return "OPMaster (defaults for new users)";
                case RankOtherMasterOptionFile: return "OPMaster (not in the option folder NetDir names)";
                case RankHistory: return "a history list (used before; not the setting)";
                default: return "another value in Lacerte's settings";
            }
        }

        /// <summary><c>Individual: X (from …); Corporate, Partnership: under Y</c>.</summary>
        private static string DescribeByFolder(IReadOnlyList<ModuleDataFolder> folders)
        {
            var parts = new List<string>();
            foreach (var g in folders.GroupBy(m => m.Chosen.Root ?? m.Folder, StringComparer.OrdinalIgnoreCase))
            {
                var list = g.ToList();
                if (list.Count == 1)
                {
                    parts.Add(ModuleName(list[0].Module) + " in " + list[0].Folder + " (" + Describe(list[0].Chosen) + ")");
                }
                else
                {
                    var sources = list.Select(m => m.Chosen.Sources.Count > 0 ? FileOf(m.Chosen.Sources[0]) : "?").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    parts.Add(string.Join(", ", list.Select(m => ModuleName(m.Module))) + " under " + g.Key
                        + " (from " + string.Join(", ", sources.Take(3)) + (sources.Count > 3 ? " and more" : string.Empty) + ")");
                }
            }
            return string.Join("; ", parts);
        }

        private static string FileOf(string source)
        {
            var i = source.IndexOf(" [", StringComparison.Ordinal);
            var file = i > 0 ? source.Substring(0, i) : source;
            try { return Path.GetFileName(file); } catch (Exception) { return file; }
        }

        private static IReadOnlyList<string> RootsOf(IReadOnlyList<ModuleDataFolder> inUse, Func<char, string?> driveRemote, out List<ModuleDataFolder> unshaped)
        {
            unshaped = new List<ModuleDataFolder>();
            var roots = new List<string>();
            foreach (var m in inUse)
            {
                var r = m.Chosen.Root;
                if (r == null)
                {
                    unshaped.Add(m);
                    continue;
                }
                var n = NetworkPaths.Normalize(r, driveRemote);
                if (!roots.Any(x => string.Equals(x, n, StringComparison.OrdinalIgnoreCase))) roots.Add(n);
            }
            return roots;
        }

        private static void AppendOlderCopy(StringBuilder sb, IReadOnlyList<string> roots, int year, ModuleDataFolder main,
            Func<string, (DateTime? NewestUtc, string? Error)>? newest)
        {
            if (newest == null) return;
            var sub = Path.Combine((year % 100).ToString("00", CultureInfo.InvariantCulture) + "TAX", main.Module + "DATA");
            string? copy = null;
            foreach (var r in roots)
            {
                var candidate = Path.Combine(r, sub);
                var c = SafeNewest(newest, candidate);
                if (c.NewestUtc.HasValue || c.Error != "not found")
                {
                    copy = candidate;
                    break;
                }
            }
            if (copy == null) return;
            var cn = SafeNewest(newest, copy);
            var ln = SafeNewest(newest, main.Folder);
            if (cn.NewestUtc.HasValue && ln.NewestUtc.HasValue)
            {
                sb.Append(cn.NewestUtc.Value < ln.NewestUtc.Value
                    ? " " + copy + " is an older copy: last changed " + Day(cn.NewestUtc.Value) + ", Lacerte's folder " + Day(ln.NewestUtc.Value) + "."
                    : " " + copy + " was changed more recently (" + Day(cn.NewestUtc.Value) + ") than Lacerte's folder (" + Day(ln.NewestUtc.Value) + "): check which one Lacerte really uses.");
            }
            else if (ln.Error != null)
            {
                sb.Append(" Lacerte's folder could not be read from here: ").Append(ln.Error).Append('.');
            }
        }

        private static string Day(DateTime utc) => utc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC";

        private static (DateTime? NewestUtc, string? Error) SafeNewest(Func<string, (DateTime?, string?)> newest, string folder)
        {
            try { return newest(folder); }
            catch (Exception ex) { return (null, ex.Message); }
        }

        private static IEnumerable<(int Year, string Dir)> YearDirs(string root)
        {
            string[] dirs;
            try
            {
                if (!Directory.Exists(root)) yield break;
                dirs = Directory.GetDirectories(root);
            }
            catch (Exception)
            {
                yield break;
            }
            foreach (var dir in dirs)
            {
                var m = YearFolder.Match(Path.GetFileName(dir) ?? string.Empty);
                if (!m.Success) continue;
                var year = 2000 + int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                if (year < TaxYearDefault.Floor) continue;
                yield return (year, dir);
            }
        }

        private sealed class OptionFolder
        {
            public OptionFolder(int year, string path, bool named)
            {
                Year = year;
                Path = path;
                NamedByNetDir = named;
            }

            public int Year { get; }
            public string Path { get; }
            public bool NamedByNetDir { get; set; }
        }

        private static void AddFolder(List<OptionFolder> folders, int year, string folder, bool named)
        {
            try
            {
                if (!Directory.Exists(folder)) return;
            }
            catch (Exception)
            {
                return;
            }
            var existing = folders.FirstOrDefault(f => f.Year == year && string.Equals(f.Path, folder, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.NamedByNetDir |= named;
                return;
            }
            folders.Add(new OptionFolder(year, folder, named));
        }

        private static void ReadConfigFile(LacerteDataPathScan scan, int year, string file, int fileRank, Func<char, string?> driveRemote)
        {
            var text = ReadText(file);
            if (text == null) return;
            scan.FilesRead.Add(file);
            string? section = null;
            foreach (var rawLine in text.Split('\n'))
            {
                var line = rawLine.Trim().TrimEnd('\r').Trim();
                if (line.Length == 0 || line[0] == ';') continue;
                if (line[0] == '[' && line.IndexOf(']') > 0)
                {
                    section = line.Substring(1, line.IndexOf(']') - 1).Trim();
                    continue;
                }
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var key = line.Substring(0, eq).Trim();
                var value = line.Substring(eq + 1).Trim().Trim('"').Trim();
                if (value.Length == 0) continue;
                var history = section != null && section.IndexOf("history", StringComparison.OrdinalIgnoreCase) >= 0;

                // A value may hold a list ("C:\LACERTE\25TAX\TDATA,C:\LACERTE"): each part is its own path.
                var parts = value.Split(',').Select(p => p.Trim().Trim('"').Trim()).Where(p => p.Length > 0).ToList();
                for (var i = 0; i < parts.Count; i++)
                {
                    var part = parts[i];
                    char? module = null;
                    int rank;
                    var shaped = ModuleFolder.Match(part);
                    if (!history && i == 0 && section != null && key == "1" && SectionModules.TryGetValue(section, out var fromSection) && LooksAbsolute(part))
                    {
                        module = fromSection;
                        rank = fileRank;
                    }
                    else if (shaped.Success)
                    {
                        module = char.ToUpperInvariant(shaped.Groups["m"].Value[0]);
                        rank = history ? RankHistory : Math.Max(fileRank, RankOtherValue);
                    }
                    else
                    {
                        continue;
                    }

                    var configured = part.Replace('/', '\\').TrimEnd('\\');
                    var effective = NetworkPaths.Normalize(configured, driveRemote);
                    var existing = scan.Paths.FirstOrDefault(p => p.TaxYear == year && p.Module == module.Value
                        && string.Equals(p.Effective, effective, StringComparison.OrdinalIgnoreCase));
                    if (existing == null)
                    {
                        existing = new ConfiguredDataPath(year, module.Value, configured, effective);
                        scan.Paths.Add(existing);
                    }
                    existing.Rank = Math.Min(existing.Rank, rank);
                    existing.Sources.Add(file + (section != null ? " [" + section + "] " + key : " " + key));
                }
            }
        }

        private static bool LooksAbsolute(string value)
            => NetworkPaths.IsUnc(value) || (value.Length >= 3 && char.IsLetter(value[0]) && value[1] == ':' && (value[2] == '\\' || value[2] == '/'));

        /// <summary>A small text file read without locking it (Lacerte may have it open), or null.</summary>
        private static string? ReadText(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Length > MaxFileBytes) return null;
                    var bytes = new byte[fs.Length];
                    var read = 0;
                    while (read < bytes.Length)
                    {
                        var n = fs.Read(bytes, read, bytes.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    return Encoding.GetEncoding(1252).GetString(bytes, 0, read);
                }
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
