using System;
using System.Collections.Generic;
using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LacertMCP.Server.Odbc;
using LacertMCP.Server.Schema;
using LacertMCP.Server.Session;

namespace LacertMCP.Cli.Commands
{
    /// <summary>
    /// Round 7 — <c>lacerte-mcp lock-check</c>: what is holding Lacerte's data file.
    /// The v0.2.16 run found that with Lacerte 2025 open on the PC, every read of
    /// the data folder on the file server waited until Lacerte closed, while
    /// earlier the same morning reads worked with Lacerte open. This command
    /// records, in one go: the Lacerte programs running on this PC, the data
    /// files and SQLite side files in the folder, whether the data file opens for
    /// reading alongside Lacerte (and its SQLite header), and how long a one-row
    /// read through Lacerte's ODBC driver takes. Run it with Lacerte in each state
    /// (closed, at the client list, a client open, just after a save) to find
    /// which state holds the file. Read-only: it opens the data file for reading
    /// with full sharing, reads its first 100 bytes, and closes it.
    /// </summary>
    public static class LockCheckCommand
    {
        public sealed class ProgramInfo
        {
            public string Name { get; set; } = string.Empty;
            public int Pid { get; set; }
            public int? Session { get; set; }
            public DateTime? StartedLocal { get; set; }
        }

        public sealed class FileInfoRow
        {
            public string Name { get; set; } = string.Empty;
            public long Bytes { get; set; }
            public DateTime ModifiedLocal { get; set; }
        }

        public sealed class FileList
        {
            public List<FileInfoRow> Files { get; } = new List<FileInfoRow>();
            public int OtherDbFiles { get; set; }
            public string? Error { get; set; }
        }

        public sealed class FileProbe
        {
            /// <summary>opened | sharing-violation | lock-violation | error | no-answer</summary>
            public string Outcome { get; set; } = "error";
            public string? Error { get; set; }
            public byte[]? Header { get; set; }
        }

        public sealed class ReadProbe
        {
            public bool Answered { get; set; }
            public double Seconds { get; set; }
            public string? Error { get; set; }
            /// <summary>
            /// Round 13 — set when the read stopped on a sign-in window instead (what
            /// opened, and whether it was closed), or did not start because one was open.
            /// </summary>
            public string? NotSignedIn { get; set; }
        }

        public sealed class Deps
        {
            public Func<IReadOnlyList<ProgramInfo>> Programs { get; set; } = RunningPrograms;
            public Func<string?, LacerteDataPathScan> Scan { get; set; } = root => LacerteDataPaths.ScanThisPc(root);
            public Func<string, FileList> ListFiles { get; set; } = path => ListDataFiles(path, TimeSpan.FromSeconds(20));
            public Func<string, FileProbe> ProbeFile { get; set; } = path => OpenForReading(path, TimeSpan.FromSeconds(10));
            public Func<string, char, int, TimeSpan, ReadProbe> ProbeRead { get; set; } = OneRowRead;
            public Func<int?> SignInYear { get; set; } = () =>
            {
                try { return CliTaxYear.Resolve(null).Year; }
                catch (Exception) { return null; }
            };
            public Func<string?> ConfiguredRoot { get; set; } = () => DoctorCommand.ConfiguredDataRootForCli(out _);
            public Func<DateTime> NowLocal { get; set; } = () => DateTime.Now;
        }

        public static Command Build()
        {
            var cmd = new Command("lock-check",
                "Read-only: is Lacerte holding its data file? Lists the Lacerte programs running on this PC, the data files " +
                "and SQLite side files in the data folder, whether the data file opens for reading alongside Lacerte, and how " +
                "long a one-row read through Lacerte's ODBC driver takes. Run it with Lacerte closed, at the client list, with a " +
                "client open and just after a save, and keep each output.");
            var dataPathOpt = new Option<string?>("--data-path", () => null,
                "The data folder to check (e.g. \\\\server\\share\\Lacerte\\25TAX\\IDATA). Default: the folder Lacerte's own settings use for the module and year.");
            var moduleOpt = new Option<string>("--module", () => "I", "Return type: I, P, C, S, F, E, ... (default I).");
            var yearOpt = new Option<int?>("--tax-year", () => null, "Tax year (default: the sign-in tax year).");
            var waitOpt = new Option<int>("--wait", () => 30, "Seconds to wait for the one-row read (default 30).");
            foreach (var o in new Option[] { dataPathOpt, moduleOpt, yearOpt, waitOpt }) cmd.AddOption(o);
            cmd.SetHandler(context =>
            {
                var r = context.ParseResult;
                context.ExitCode = Run(r.GetValueForOption(dataPathOpt), r.GetValueForOption(moduleOpt) ?? "I",
                    r.GetValueForOption(yearOpt), r.GetValueForOption(waitOpt), new Deps(), Console.Out, Console.Error);
            });
            return cmd;
        }

        /// <summary>0: the read answered. 1: it did not (or the folder could not be found). 2: bad input.</summary>
        public static int Run(string? dataPath, string module, int? taxYear, int waitSeconds, Deps deps, TextWriter stdout, TextWriter stderr)
        {
            var m = (module ?? string.Empty).Trim();
            if (m.Length != 1 || Modules.GetByChar(char.ToUpperInvariant(m[0])) == null)
            {
                stderr.WriteLine($"--module must be one of {string.Join("/", Modules.All.Select(x => x.Char))} (got '{module}').");
                return 2;
            }
            var moduleChar = char.ToUpperInvariant(m[0]);
            if (waitSeconds < 1 || waitSeconds > 900)
            {
                stderr.WriteLine($"--wait must be 1..900 seconds (got {waitSeconds}).");
                return 2;
            }
            var year = taxYear ?? deps.SignInYear();
            if (year == null)
            {
                stderr.WriteLine("Couldn't tell the tax year: pass --tax-year.");
                return 2;
            }

            stdout.WriteLine("Lacerte lock check, " + deps.NowLocal().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) +
                             $" (module {moduleChar}, tax year {year})");

            // 1. Lacerte on this PC.
            var programs = deps.Programs();
            var lacerte = programs.Where(p => LacerteProcesses.IsLacerteProgram(p.Name)).ToList();
            var others = programs.Where(p => !LacerteProcesses.IsLacerteProgram(p.Name)).ToList();
            stdout.WriteLine();
            stdout.WriteLine("Lacerte programs on this PC:");
            if (lacerte.Count == 0) stdout.WriteLine("  none (W" + (year.Value % 100).ToString("00", CultureInfo.InvariantCulture) + "TAX.EXE is not running)");
            foreach (var p in lacerte) stdout.WriteLine("  " + DescribeProgram(p, deps.NowLocal()));
            foreach (var p in others) stdout.WriteLine("  also running, name mentions Lacerte: " + DescribeProgram(p, deps.NowLocal()));
            stdout.WriteLine("  (Lacerte open on another workstation can't be seen from here.)");

            // 2. The data folder.
            string? folder = string.IsNullOrWhiteSpace(dataPath) ? null : dataPath!.Trim();
            string folderSource = "--data-path";
            if (folder == null)
            {
                try
                {
                    var inUse = deps.Scan(deps.ConfiguredRoot()).InUse(year.Value, moduleChar);
                    if (inUse != null)
                    {
                        folder = inUse.Folder;
                        folderSource = "the folder Lacerte's own settings use for this return type (" + inUse.Chosen.Sources.FirstOrDefault() + ")";
                    }
                }
                catch (Exception ex)
                {
                    stderr.WriteLine("Couldn't read Lacerte's data-path settings: " + ex.Message);
                }
            }
            stdout.WriteLine();
            if (folder == null)
            {
                stdout.WriteLine($"Data folder: not found in Lacerte's settings for {year} module {moduleChar}. Pass --data-path <the folder>.");
                return 1;
            }
            stdout.WriteLine("Data folder: " + folder);
            stdout.WriteLine("  from " + folderSource);

            // 3. Files: Lacerte's data file(s) and SQLite side files.
            var list = deps.ListFiles(folder);
            stdout.WriteLine();
            stdout.WriteLine("Data files and SQLite side files in that folder:");
            if (list.Error != null) stdout.WriteLine("  couldn't list the folder: " + list.Error);
            else if (list.Files.Count == 0) stdout.WriteLine("  none named PTDATA* and no -journal / -wal / -shm files");
            foreach (var f in list.Files)
            {
                stdout.WriteLine($"  {f.Name}  {f.Bytes.ToString("N0", CultureInfo.InvariantCulture)} bytes, changed {f.ModifiedLocal.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}");
            }
            if (list.Error == null && list.OtherDbFiles > 0) stdout.WriteLine($"  ({list.OtherDbFiles} other .db file(s) not listed)");
            var sideFiles = list.Files.Where(f => IsSideFile(f.Name)).ToList();
            if (sideFiles.Count > 0)
            {
                stdout.WriteLine("  A -journal file means a program is in the middle of a write (or one was cut off); -wal / -shm mean the file is in WAL mode.");
            }

            // 4. Does each data file open for reading alongside Lacerte?
            foreach (var f in list.Files.Where(f => !IsSideFile(f.Name) && f.Name.EndsWith(".db", StringComparison.OrdinalIgnoreCase)))
            {
                var probe = deps.ProbeFile(Path.Combine(folder, f.Name));
                stdout.WriteLine();
                stdout.WriteLine(f.Name + ": " + DescribeFileProbe(probe));
                var header = DescribeSqliteHeader(probe.Header);
                if (header != null) stdout.WriteLine("  " + header);
            }

            // 5. A one-row read through the driver.
            stdout.WriteLine();
            stdout.WriteLine($"One-row read through Lacerte's ODBC driver (waits up to {waitSeconds} s)...");
            var read = deps.ProbeRead(folder, moduleChar, year.Value, TimeSpan.FromSeconds(waitSeconds));
            if (read.Answered)
            {
                stdout.WriteLine("  answered in " + read.Seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s");
            }
            else if (read.NotSignedIn != null)
            {
                stdout.WriteLine("  stopped after " + read.Seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s: " + read.NotSignedIn);
            }
            else if (read.Error != null)
            {
                stdout.WriteLine("  failed after " + read.Seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s: " + read.Error);
            }
            else
            {
                stdout.WriteLine($"  no answer in {waitSeconds} s");
            }

            // 6. What it means.
            stdout.WriteLine();
            stdout.WriteLine(Verdict(lacerte.Count > 0, read, sideFiles.Count > 0));
            stdout.WriteLine("Write down next to this output what Lacerte was doing: closed, open at the client list, a client open, or just saved.");
            return read.Answered ? 0 : 1;
        }

        internal static string Verdict(bool lacerteOpen, ReadProbe read, bool sideFiles)
        {
            if (read.Answered)
            {
                return lacerteOpen
                    ? "Result: reads work right now with Lacerte open on this PC."
                    : "Result: reads work right now (Lacerte is not open on this PC).";
            }
            if (read.NotSignedIn != null)
            {
                return "Result: not signed in. The read waited on an Intuit sign-in, not on Lacerte: this says nothing about Lacerte holding the file. " +
                       "Run `lacerte-mcp login` in a normal PowerShell window, finish the Intuit window, then run lock-check again.";
            }
            if (read.Error != null)
            {
                return "Result: the read failed (see above); that is a different problem from Lacerte holding the file.";
            }
            return lacerteOpen
                ? "Result: Lacerte is holding the data file. Reads of this folder wait until Lacerte lets go of it" +
                  (sideFiles ? " (a SQLite side file is present: Lacerte is probably in the middle of a write)." : ".") +
                  " The MCP reports this as 9207 DataHeldByLacerte."
                : "Result: no answer, and Lacerte is not open on this PC. Lacerte open on another workstation may be holding the file, or the share is not answering.";
        }

        internal static bool IsSideFile(string name)
            => name.EndsWith("-journal", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith("-wal", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith("-shm", StringComparison.OrdinalIgnoreCase);

        private static string DescribeProgram(ProgramInfo p, DateTime nowLocal)
        {
            var sb = new StringBuilder();
            sb.Append(p.Name.ToUpperInvariant()).Append(".EXE, pid ").Append(p.Pid.ToString(CultureInfo.InvariantCulture));
            if (p.Session.HasValue) sb.Append(", Windows session ").Append(p.Session.Value.ToString(CultureInfo.InvariantCulture));
            if (p.StartedLocal.HasValue)
            {
                var up = nowLocal - p.StartedLocal.Value;
                sb.Append(", started ").Append(p.StartedLocal.Value.ToString("HH:mm:ss", CultureInfo.InvariantCulture));
                if (up >= TimeSpan.Zero) sb.Append(" (").Append((int)up.TotalMinutes).Append(" min ago)");
            }
            return sb.ToString();
        }

        internal static string DescribeFileProbe(FileProbe p)
        {
            switch (p.Outcome)
            {
                case "opened": return "opens for reading alongside other programs (no program opened it without sharing).";
                case "sharing-violation": return "a program opened it without sharing (Lacerte, most likely): nothing else can open it until that program closes it.";
                case "lock-violation": return "its first bytes are locked by another program.";
                case "no-answer": return "opening it got no answer in 10 s.";
                default: return "couldn't open it: " + (p.Error ?? "unknown error");
            }
        }

        /// <summary>SQLite header facts (format string, page size, journal mode, change counter), or null when it isn't a SQLite file.</summary>
        internal static string? DescribeSqliteHeader(byte[]? h)
        {
            if (h == null || h.Length < 28) return null;
            var magic = Encoding.ASCII.GetString(h, 0, 16);
            if (magic != "SQLite format 3\0") return "not a SQLite file (its first bytes are not the SQLite header).";
            var pageSize = (h[16] << 8) | h[17];
            if (pageSize == 1) pageSize = 65536;
            string journal = h[18] == 2 && h[19] == 2 ? "WAL" : h[18] == 1 && h[19] == 1 ? "rollback journal" : $"write version {h[18]}, read version {h[19]}";
            var counter = ((uint)h[24] << 24) | ((uint)h[25] << 16) | ((uint)h[26] << 8) | h[27];
            return $"SQLite file: page size {pageSize}, journal mode {journal}, change counter {counter} (it goes up on every write; compare two runs).";
        }

        // ---- production probes -----------------------------------------------------------------

        private static IReadOnlyList<ProgramInfo> RunningPrograms()
        {
            var list = new List<ProgramInfo>();
            Process[] all;
            try { all = Process.GetProcesses(); }
            catch (Exception) { return list; }
            var self = Process.GetCurrentProcess().Id;
            foreach (var p in all)
            {
                try
                {
                    var name = p.ProcessName;
                    var isLacerte = LacerteProcesses.IsLacerteProgram(name);
                    var mentions = name.IndexOf("lacerte", StringComparison.OrdinalIgnoreCase) >= 0
                                   && name.IndexOf("lacerte-mcp", StringComparison.OrdinalIgnoreCase) < 0
                                   && name.IndexOf("LacertMCP", StringComparison.OrdinalIgnoreCase) < 0;
                    if (p.Id == self || (!isLacerte && !mentions)) continue;
                    var info = new ProgramInfo { Name = name, Pid = p.Id };
                    try { info.Session = p.SessionId; } catch (Exception) { }
                    try { info.StartedLocal = p.StartTime; } catch (Exception) { /* another user's process */ }
                    list.Add(info);
                }
                catch (Exception)
                {
                    // gone already
                }
                finally
                {
                    p.Dispose();
                }
            }
            return list.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Pid).ToList();
        }

        internal static FileList ListDataFiles(string folder, TimeSpan timeout)
        {
            var task = Task.Run(() =>
            {
                var result = new FileList();
                foreach (var path in Directory.EnumerateFiles(folder))
                {
                    var name = Path.GetFileName(path);
                    var isData = name.StartsWith("PTDATA", StringComparison.OrdinalIgnoreCase);
                    if (isData || IsSideFile(name))
                    {
                        var fi = new System.IO.FileInfo(path);
                        result.Files.Add(new FileInfoRow { Name = name, Bytes = fi.Length, ModifiedLocal = fi.LastWriteTime });
                    }
                    else if (name.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
                    {
                        result.OtherDbFiles++;
                    }
                }
                result.Files.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                return result;
            });
            try
            {
                if (task.Wait(timeout)) return task.Result;
                return new FileList { Error = $"no answer in {timeout.TotalSeconds:0} s" };
            }
            catch (AggregateException ex)
            {
                return new FileList { Error = ex.InnerException?.Message ?? ex.Message };
            }
        }

        internal static FileProbe OpenForReading(string path, TimeSpan timeout)
        {
            var task = Task.Run(() =>
            {
                try
                {
                    // Full sharing: never stops Lacerte from reading, writing or deleting it.
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    var buffer = new byte[100];
                    var n = 0;
                    while (n < buffer.Length)
                    {
                        var got = fs.Read(buffer, n, buffer.Length - n);
                        if (got <= 0) break;
                        n += got;
                    }
                    var header = new byte[n];
                    Array.Copy(buffer, header, n);
                    return new FileProbe { Outcome = "opened", Header = header };
                }
                catch (IOException ex)
                {
                    var code = ex.HResult & 0xFFFF;
                    if (code == 32) return new FileProbe { Outcome = "sharing-violation", Error = ex.Message };
                    if (code == 33) return new FileProbe { Outcome = "lock-violation", Error = ex.Message };
                    return new FileProbe { Outcome = "error", Error = ex.Message };
                }
                catch (Exception ex)
                {
                    return new FileProbe { Outcome = "error", Error = ex.Message };
                }
            });
            return task.Wait(timeout) ? task.Result : new FileProbe { Outcome = "no-answer" };
        }

        internal static ReadProbe OneRowRead(string folder, char module, int year, TimeSpan wait)
            => OneRowRead(folder, module, year, wait, new SignInWatch(), w => SignInWindows.Close(w, TimeSpan.FromSeconds(2)), CliSignInState.Record);

        /// <summary>
        /// Round 13 — the one-row read under the sign-in watch (<see cref="OdbcReadGuard"/>'s
        /// rules, without ending the process): it does not start while an Intuit sign-in
        /// window is open, and stops (closing the window) when one opens during the read.
        /// Without this, a missing sign-in looked like "Lacerte is holding the data file".
        /// </summary>
        internal static ReadProbe OneRowRead(string folder, char module, int year, TimeSpan wait, SignInWatch watch,
            Func<IReadOnlyList<SignInWindows.WindowInfo>, (IReadOnlyList<SignInWindows.WindowInfo> Closed, IReadOnlyList<SignInWindows.WindowInfo> Left)> close,
            Action<string, string?>? record)
        {
            var info = Modules.GetByChar(module)!;
            var sw = Stopwatch.StartNew();
            var openBefore = watch.Baseline();
            if (openBefore.Count > 0)
            {
                var windows = SignInWindows.Describe(openBefore);
                record?.Invoke(CliSignInState.NotSignedIn, "An Intuit sign-in window was already open: " + windows + ".");
                return new ReadProbe
                {
                    Answered = false,
                    Seconds = sw.Elapsed.TotalSeconds,
                    NotSignedIn = "not read: an Intuit sign-in window is already open on this PC (" + windows + "). Finish it if it is the `lacerte-mcp login` you started; otherwise close it.",
                };
            }
            Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> task;
            try
            {
                var reader = new LacerteDsnReader(ConnectionStringBuilder.Build(folder, info.ReturnType, year));
                task = Task.Run(() =>
                {
                    try { return reader.Query(SqlTemplates.Data1Top(1)); }
                    finally { reader.Dispose(); }
                });
            }
            catch (Exception ex)
            {
                return new ReadProbe { Answered = false, Seconds = sw.Elapsed.TotalSeconds, Error = ex.Message };
            }
            try
            {
                var step = TimeSpan.FromMilliseconds(250);
                while (!task.Wait(step))
                {
                    var seen = watch.Check();
                    if (seen != null)
                    {
                        var (closed, left) = seen.NewIntuitWindows.Count > 0
                            ? close(seen.NewIntuitWindows)
                            : (Array.Empty<SignInWindows.WindowInfo>(), Array.Empty<SignInWindows.WindowInfo>());
                        var note = SignInWindows.ClosedNote(closed, left);
                        record?.Invoke(CliSignInState.NotSignedIn, "The sign-in window: " + seen.Describe() + (left.Count > 0 ? " (left open)." : "."));
                        return new ReadProbe
                        {
                            Answered = false,
                            Seconds = sw.Elapsed.TotalSeconds,
                            NotSignedIn = "a sign-in window opened (" + seen.Describe() + ") instead of the read answering: not signed in" +
                                          (note.Length > 0 ? "; " + note : string.Empty) + ".",
                        };
                    }
                    if (sw.Elapsed >= wait) return new ReadProbe { Answered = false, Seconds = sw.Elapsed.TotalSeconds };
                }
                record?.Invoke(CliSignInState.ReadOk, null);
                return new ReadProbe { Answered = true, Seconds = sw.Elapsed.TotalSeconds };
            }
            catch (AggregateException ex)
            {
                return new ReadProbe { Answered = false, Seconds = sw.Elapsed.TotalSeconds, Error = FirstLine(ex.InnerException?.Message ?? ex.Message) };
            }
        }

        private static string FirstLine(string s)
        {
            var i = s.IndexOfAny(new[] { '\r', '\n' });
            return i >= 0 ? s.Substring(0, i) : s;
        }
    }
}
