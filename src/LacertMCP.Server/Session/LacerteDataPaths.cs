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
    /// <summary>One module's data folder as Lacerte's own configuration names it.</summary>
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
        /// <summary>The folder holding <c>{YY}TAX</c>, or null when the path is not shaped <c>{root}\{YY}TAX\{M}DATA</c>.</summary>
        public string? Root => LacerteDataPaths.RootOf(Effective);
    }

    /// <summary>What <see cref="LacerteDataPaths.Scan"/> found, and where it looked.</summary>
    public sealed class LacerteDataPathScan
    {
        public List<ConfiguredDataPath> Paths { get; } = new List<ConfiguredDataPath>();
        public List<string> FilesRead { get; } = new List<string>();
        public List<string> LookedIn { get; } = new List<string>();
        public bool Found => Paths.Count > 0;

        public IReadOnlyList<int> Years => Paths.Select(p => p.TaxYear).Distinct().OrderByDescending(y => y).ToList();

        public IReadOnlyList<ConfiguredDataPath> ForYear(int year)
            => Paths.Where(p => p.TaxYear == year)
                .OrderBy(p => p.Module == 'I' ? 0 : 1)
                .ThenByDescending(p => p.Sources.Count)
                .ThenBy(p => p.Module)
                .ToList();

        /// <summary><paramref name="preferred"/> when Lacerte's files name paths for it, else the newest year they name.</summary>
        public int? BestYear(int? preferred)
        {
            if (preferred.HasValue && Paths.Any(p => p.TaxYear == preferred.Value)) return preferred;
            var years = Years;
            return years.Count > 0 ? years[0] : (int?)null;
        }
    }

    /// <summary>The data root compared with Lacerte's configuration.</summary>
    public sealed class DataRootVerdict
    {
        /// <summary><c>ok</c>, <c>warn</c>, <c>bad</c>, or <c>unknown</c> (Lacerte's setting was not found).</summary>
        public string Status { get; set; } = "unknown";
        public string Summary { get; set; } = string.Empty;
        public string? Fix { get; set; }
        public int? TaxYear { get; set; }
        /// <summary>The root Lacerte uses, when there is exactly one.</summary>
        public string? LacerteRoot { get; set; }
    }

    /// <summary>
    /// Where Lacerte keeps each module's client data, read from Lacerte's own
    /// files. Read only: the MCP never writes them.
    ///
    /// <para>
    /// Not documented by Intuit; the layout below comes from third-party tools
    /// and a user forum and is UNVERIFIED on a real install. Each workstation
    /// has <c>C:\Lacerte\{YY}tax\NetDir.w{Y}</c> (the "system file path", where
    /// the option folder lives on a network install); the option folder
    /// <c>OPTION{YY}</c> holds one option file per user (<c>OPT001.w{Y}</c>, …)
    /// and <c>OPMaster.w{Y}</c> (defaults for new users). The option files are
    /// INI text: sections <c>[IND]</c>, <c>[PAR]</c>, <c>[COR]</c>, <c>[SCO]</c>,
    /// <c>[FID]</c>, <c>[EXM]</c>, <c>[EST]</c>, <c>[GFT]</c>, <c>[BFT]</c>, key
    /// <c>1</c> = that module's data folder. <c>%APPDATA%\Lacerte\w{YY}tax.ini</c>
    /// is read too. So that a different layout still turns up something, any
    /// value shaped <c>…\{YY}TAX\{M}DATA</c> in those files counts, whatever its
    /// key, and every path keeps the file it came from. Which user's option file
    /// Lacerte uses (<c>OPINDEX</c>) is not read: when option files disagree, the
    /// verdict says so.
    /// </para>
    /// </summary>
    public static class LacerteDataPaths
    {
        public const string ProgramRoot = @"C:\Lacerte";

        /// <summary>Option-file sections and the module each one holds.</summary>
        private static readonly Dictionary<string, char> SectionModules = new Dictionary<string, char>(StringComparer.OrdinalIgnoreCase)
        {
            ["IND"] = 'I', ["PAR"] = 'P', ["COR"] = 'C', ["SCO"] = 'S', ["FID"] = 'F',
            ["EXM"] = 'R', ["EST"] = 'T', ["GFT"] = 'N', ["BFT"] = 'B',
        };

        private static readonly Regex YearFolder = new Regex(@"^(\d{2})tax$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex UserIni = new Regex(@"^w(\d{2})tax\.ini$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ModuleFolder = new Regex(@"^(?<root>.+?)[\\/](?<yy>\d{2})tax[\\/](?<m>[ICPSFRTNB])data[\\/]?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex AbsolutePath = new Regex(@"(?:[A-Za-z]:[\\/]|\\\\)[^\r\n\0""=;|<>*?]*", RegexOptions.CultureInvariant);
        private const int MaxFileBytes = 1 << 20;
        private const int MaxOptionFiles = 500;

        /// <summary>The root of a <c>{root}\{YY}TAX\{M}DATA</c> folder, or null.</summary>
        public static string? RootOf(string? moduleFolder)
        {
            if (string.IsNullOrWhiteSpace(moduleFolder)) return null;
            var m = ModuleFolder.Match(moduleFolder!.Trim());
            if (!m.Success) return null;
            var root = m.Groups["root"].Value;
            return root.Length == 2 && root[1] == ':' ? root + "\\" : root;
        }

        /// <summary>Looks on this PC: <c>C:\Lacerte</c>, the configured data root, and this user's <c>%APPDATA%\Lacerte</c>.</summary>
        public static LacerteDataPathScan ScanThisPc(string? dataRoot)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return new LacerteDataPathScan();
            var roots = new List<string> { ProgramRoot };
            if (!string.IsNullOrWhiteSpace(dataRoot)) roots.Add(dataRoot!);
            string? appData = null;
            try { appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Lacerte"); }
            catch (Exception) { appData = null; }
            return Scan(roots, appData, NetworkPaths.DriveRemote);
        }

        /// <summary>
        /// Reads Lacerte's configuration under <paramref name="programRoots"/>
        /// (each holding <c>{YY}tax</c> folders) and <paramref name="userIniFolder"/>.
        /// Never throws; files that can't be read are skipped.
        /// </summary>
        public static LacerteDataPathScan Scan(IEnumerable<string> programRoots, string? userIniFolder, Func<char, string?> driveRemote)
        {
            var scan = new LacerteDataPathScan();
            var optionFolders = new List<(int Year, string Folder)>();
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
                    AddFolder(optionFolders, year, Path.Combine(yearDir, "OPTION" + yy));
                    // NetDir.w{Y}: the system file path; the option folder may live there (network installs).
                    var netDir = Path.Combine(yearDir, "NetDir.w" + y);
                    var text = ReadText(netDir);
                    if (text == null) continue;
                    scan.FilesRead.Add(netDir);
                    foreach (Match m in AbsolutePath.Matches(text))
                    {
                        var system = NetworkPaths.Normalize(m.Value.Trim(), driveRemote);
                        if (system.Length == 0) continue;
                        AddFolder(optionFolders, year, Path.Combine(system, "OPTION" + yy));
                        AddFolder(optionFolders, year, Path.Combine(system, yy + "tax", "OPTION" + yy));
                    }
                }
            }

            foreach (var (year, folder) in optionFolders)
            {
                scan.LookedIn.Add(folder);
                var y = (year % 10).ToString(CultureInfo.InvariantCulture);
                string[] files;
                try
                {
                    files = Directory.GetFiles(folder, "OPT*.w" + y)
                        .Concat(Directory.GetFiles(folder, "OPMaster.w" + y))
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
                    ReadConfigFile(scan, year, file, driveRemote);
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
                    ReadConfigFile(scan, 2000 + int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), ini, driveRemote);
                }
            }
            return scan;
        }

        /// <summary>Compares the server's data root with what Lacerte's files say.</summary>
        /// <param name="newest">Last change of a folder's files (UTC), or an error; used to say which copy is older.</param>
        public static DataRootVerdict Judge(string dataRoot, LacerteDataPathScan scan, int? preferredYear,
            Func<string, (DateTime? NewestUtc, string? Error)>? newest, Func<char, string?> driveRemote)
        {
            var verdict = new DataRootVerdict();
            if (scan == null || !scan.Found)
            {
                verdict.Status = "unknown";
                verdict.Summary = "Lacerte's data-path setting was not found"
                    + (scan != null && scan.LookedIn.Count > 0 ? " (looked in " + string.Join(", ", scan.LookedIn.Distinct(StringComparer.OrdinalIgnoreCase).Take(6)) + ")" : string.Empty)
                    + ", so the data root " + dataRoot + " could not be checked against it.";
                verdict.Fix = "Check in Lacerte (Settings > Options > Setup, Data Path) that its data is under " + dataRoot + "; if not, run `lacerte-mcp data-root --set <the folder that holds the {YY}TAX folders>`.";
                return verdict;
            }

            var year = scan.BestYear(preferredYear)!.Value;
            verdict.TaxYear = year;
            var paths = scan.ForYear(year);
            var roots = paths.Select(p => p.Root).Where(r => r != null).Select(r => NetworkPaths.Normalize(r!, driveRemote))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            verdict.LacerteRoot = roots.Count == 1 ? roots[0] : null;
            var outside = paths.Where(p => !NetworkPaths.IsUnder(p.Effective, dataRoot, driveRemote)).ToList();
            var disagree = paths.GroupBy(p => p.Module).Where(g => g.Count() > 1).Select(g => g.Key).ToList();

            if (outside.Count == 0)
            {
                verdict.Status = disagree.Count == 0 ? "ok" : "warn";
                verdict.Summary = "Lacerte " + year + " keeps its data under the data root " + dataRoot + " ("
                    + string.Join(", ", paths.Select(p => p.Effective).Distinct(StringComparer.OrdinalIgnoreCase).Take(4)) + ").";
                if (disagree.Count > 0)
                {
                    verdict.Summary += " Lacerte's option files name more than one folder for " + string.Join(", ", disagree.Select(ModuleName))
                        + ": " + string.Join("; ", paths.Where(p => disagree.Contains(p.Module)).Select(p => p.Effective + " (" + Describe(p) + ")")) + ".";
                    verdict.Fix = "Check in Lacerte which folder each user's Data Path names (Settings > Options > Setup).";
                }
                return verdict;
            }

            var main = outside[0];
            verdict.Status = "bad";
            var sb = new StringBuilder();
            sb.Append("The data root ").Append(dataRoot).Append(" is not where Lacerte keeps its data: Lacerte ").Append(year)
              .Append(" uses ").Append(main.Effective).Append(" (").Append(ModuleName(main.Module)).Append(", ").Append(Describe(main)).Append(").");
            if (outside.Count < paths.Count)
            {
                sb.Append(" ").Append(outside.Count).Append(" of ").Append(paths.Count).Append(" module folders are outside the data root.");
            }
            var copy = Path.Combine(NetworkPaths.Normalize(dataRoot, driveRemote), (year % 100).ToString("00", CultureInfo.InvariantCulture) + "TAX", main.Module + "DATA");
            if (newest != null)
            {
                var c = SafeNewest(newest, copy);
                var l = SafeNewest(newest, main.Effective);
                if (c.NewestUtc.HasValue && l.NewestUtc.HasValue)
                {
                    sb.Append(c.NewestUtc.Value < l.NewestUtc.Value
                        ? " " + copy + " is an older copy: last changed " + Day(c.NewestUtc.Value) + ", Lacerte's folder " + Day(l.NewestUtc.Value) + "."
                        : " " + copy + " was changed more recently (" + Day(c.NewestUtc.Value) + ") than Lacerte's folder (" + Day(l.NewestUtc.Value) + "): check which one Lacerte really uses.");
                }
                else if (l.Error != null)
                {
                    sb.Append(" Lacerte's folder could not be read from here: ").Append(l.Error).Append('.');
                }
            }
            verdict.Summary = sb.ToString();
            var suggested = verdict.LacerteRoot ?? main.Root;
            verdict.Fix = suggested != null
                ? "Run `lacerte-mcp data-root --from-lacerte` (sets the data root to " + suggested + " and restarts the server), or re-run install-http.ps1 with -DataRoot \"" + suggested + "\"."
                : "Run `lacerte-mcp data-root --set <the folder that holds Lacerte's {YY}TAX folders>`.";
            return verdict;
        }

        /// <summary>The data root to use from Lacerte's configuration for <paramref name="year"/> (newest when null), or null with the reason.</summary>
        public static string? RootFromLacerte(LacerteDataPathScan scan, int? year, Func<char, string?> driveRemote, out string reason)
        {
            reason = string.Empty;
            if (scan == null || !scan.Found)
            {
                reason = "Lacerte's data-path setting was not found"
                    + (scan != null && scan.LookedIn.Count > 0 ? " (looked in " + string.Join(", ", scan.LookedIn.Distinct(StringComparer.OrdinalIgnoreCase).Take(6)) + ")" : string.Empty) + ".";
                return null;
            }
            var y = scan.BestYear(year)!.Value;
            var paths = scan.ForYear(y);
            var roots = paths.Select(p => p.Root).Where(r => r != null).Select(r => NetworkPaths.Normalize(r!, driveRemote))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (roots.Count == 1) return roots[0];
            reason = roots.Count == 0
                ? "Lacerte " + y + "'s data folders are not shaped <root>\\" + (y % 100).ToString("00", CultureInfo.InvariantCulture) + "TAX\\<M>DATA: " + string.Join("; ", paths.Select(p => p.Effective)) + "."
                : "Lacerte " + y + "'s data folders are under more than one root: " + string.Join("; ", roots) + ".";
            return null;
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

        private static string Describe(ConfiguredDataPath p)
        {
            var first = p.Sources.Count > 0 ? p.Sources[0] : "?";
            var more = p.Sources.Count > 1 ? " and " + (p.Sources.Count - 1) + " more" : string.Empty;
            var mapped = !string.Equals(p.Configured, p.Effective, StringComparison.OrdinalIgnoreCase) ? ", written as " + p.Configured : string.Empty;
            return "from " + first + more + mapped;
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

        private static void AddFolder(List<(int Year, string Folder)> folders, int year, string folder)
        {
            try
            {
                if (!Directory.Exists(folder)) return;
            }
            catch (Exception)
            {
                return;
            }
            if (folders.Any(f => f.Year == year && string.Equals(f.Folder, folder, StringComparison.OrdinalIgnoreCase))) return;
            folders.Add((year, folder));
        }

        private static void ReadConfigFile(LacerteDataPathScan scan, int year, string file, Func<char, string?> driveRemote)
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

                char? module = null;
                var shaped = ModuleFolder.Match(value);
                if (section != null && key == "1" && SectionModules.TryGetValue(section, out var fromSection) && LooksAbsolute(value))
                {
                    module = fromSection;
                }
                else if (shaped.Success)
                {
                    module = char.ToUpperInvariant(shaped.Groups["m"].Value[0]);
                }
                if (!module.HasValue) continue;

                var configured = value.Replace('/', '\\').TrimEnd('\\');
                var effective = NetworkPaths.Normalize(configured, driveRemote);
                var existing = scan.Paths.FirstOrDefault(p => p.TaxYear == year && p.Module == module.Value
                    && string.Equals(p.Effective, effective, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    existing = new ConfiguredDataPath(year, module.Value, configured, effective);
                    scan.Paths.Add(existing);
                }
                existing.Sources.Add(file + (section != null ? " [" + section + "] " + key : " " + key));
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
