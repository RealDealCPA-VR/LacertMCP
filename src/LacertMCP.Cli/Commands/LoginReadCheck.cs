using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LacertMCP.Server.Odbc;
using LacertMCP.Server.Schema;
using LacertMCP.Server.Session;

namespace LacertMCP.Cli.Commands
{
    /// <summary>
    /// Round 16 — the step of <c>lacerte-mcp login</c> (and <c>setup</c>) that shows whether
    /// lacerte-mcp commands can read Lacerte, and lets the operator finish the sign-in when
    /// they can't.
    ///
    /// <para>
    /// On the office PC (Run 20) <c>login</c> printed "AccessGranted … login refresh complete"
    /// with no window, yet every CLI read stopped with "not signed in": the SDK's refresh
    /// succeeds while Lacerte's data driver still wants an interactive Intuit sign-in, and
    /// since v0.2.23 the CLI's reads close the driver's "Sign In" window at once. Every fix
    /// text said "finish the Intuit window", and there was none to finish.
    /// </para>
    ///
    /// <para>This check makes one one-row read of the Individual data folder Lacerte uses:</para>
    /// <list type="bullet">
    ///   <item><description>an Intuit "Sign In" window already open (often the server's, after a restart) is brought to the front, and the check waits for the operator to finish or close it before reading;</description></item>
    ///   <item><description>a "Sign In" window the read opens is NOT closed: it is brought to the front, and the read waits up to <see cref="DefaultWaitSeconds"/> s for the operator to finish it;</description></item>
    ///   <item><description>the outcome is recorded for the control page and <c>doctor</c> (<see cref="CliSignInState"/>), from the read, never from the SDK's refresh.</description></item>
    /// </list>
    /// Exit codes: 0 the read answered (or there was no data folder to try), 1 the read failed
    /// for another reason, 4 still not signed in, 5 no answer and no sign-in window.
    /// </summary>
    public static class LoginReadCheck
    {
        public const int DefaultWaitSeconds = 180;
        public const int ExitNotSignedIn = OdbcReadGuard.ExitNotSignedIn;
        public const int ExitNoAnswer = OdbcReadGuard.ExitReadTimedOut;

        /// <summary>Seams (production: Windows, the Lacerte ODBC driver).</summary>
        public sealed class Deps
        {
            /// <summary>The Individual data folder Lacerte uses for the year, or null with why.</summary>
            public Func<int, (string? Folder, string? Why)> Folder { get; set; } = FolderFromSettings;
            /// <summary>Starts the one-row read of (folder, year); the task ends when the driver answers.</summary>
            public Func<string, int, Task> StartRead { get; set; } = StartOneRowRead;
            public Func<IReadOnlyList<SignInWindows.WindowInfo>> IntuitWindows { get; set; } = SignInWindows.IntuitSignInWindows;
            public Func<string?> OwnWindow { get; set; } = SignInWindows.OwnVisibleWindow;
            public Func<SignInWindows.WindowInfo, bool> BringToFront { get; set; } = SignInWindows.BringToFront;
            public Func<SignInWindows.WindowInfo, bool> StillOpen { get; set; } = SignInWindows.StillOpen;
            public Func<IReadOnlyList<SignInWindows.WindowInfo>, (IReadOnlyList<SignInWindows.WindowInfo> Closed, IReadOnlyList<SignInWindows.WindowInfo> Left)> Close { get; set; }
                = w => SignInWindows.Close(w, TimeSpan.FromSeconds(2));
            /// <summary>Records the outcome (state, detail); null records nothing.</summary>
            public Action<string, string?>? Record { get; set; } = CliSignInState.Record;
            public TimeSpan Wait { get; set; } = TimeSpan.FromSeconds(DefaultWaitSeconds);
            public TimeSpan Poll { get; set; } = TimeSpan.FromMilliseconds(250);
        }

        internal const string Heading = "Checking that lacerte-mcp commands can read Lacerte (the SDK's refresh doesn't show that):";

        internal static string Seconds(TimeSpan t) => ((int)Math.Round(t.TotalSeconds)).ToString(CultureInfo.InvariantCulture) + " s";

        internal static string FinishIt(TimeSpan wait)
            => "Finish it there: sign in with the Intuit account this PC uses for Lacerte. It was brought to the front; if you don't see it, "
               + "look on the taskbar for \"Sign In\" (it can open on another monitor). Waiting up to " + Seconds(wait) + ".";

        /// <summary>Runs the check for <paramref name="year"/>; returns the exit code (see the class summary).</summary>
        public static int Run(int year, Deps deps, TextWriter stdout, TextWriter stderr)
        {
            if (deps == null) throw new ArgumentNullException(nameof(deps));
            stdout.WriteLine();
            stdout.WriteLine(Heading);

            var (folder, why) = deps.Folder(year);
            if (folder == null)
            {
                stdout.WriteLine("  Skipped: " + (why ?? "no Individual data folder for TY" + year + " was found in Lacerte's settings") + ".");
                stdout.WriteLine("  `lacerte-mcp doctor`'s \"" + CliSignInState.RowName + "\" row shows whether reads work once a data folder is known.");
                return 0;
            }
            stdout.WriteLine("  A one-row read of " + folder + " (TY" + year + ").");

            // 1. A sign-in window already open: the driver would open another and wait on it.
            var clock = Stopwatch.StartNew();
            var before = deps.IntuitWindows() ?? Array.Empty<SignInWindows.WindowInfo>();
            if (before.Count > 0)
            {
                var desc = SignInWindows.Describe(before);
                stdout.WriteLine("  An Intuit sign-in window is already open: " + desc + ".");
                stdout.WriteLine("  It is often the always-on server's: after a restart it can ask for a sign-in, and its window opens behind the others.");
                foreach (var w in before) deps.BringToFront(w);
                stdout.WriteLine("  " + FinishIt(deps.Wait));
                stdout.Flush();
                while (before.Any(deps.StillOpen) && clock.Elapsed < deps.Wait) Thread.Sleep(deps.Poll);
                var left = before.Where(deps.StillOpen).ToList();
                if (left.Count > 0)
                {
                    var leftDesc = SignInWindows.Describe(left);
                    deps.Record?.Invoke(CliSignInState.NotSignedIn, "An Intuit sign-in window stayed open: " + leftDesc + ".");
                    stderr.WriteLine("STOPPED: not signed in. The Intuit sign-in window (" + leftDesc + ") was still open after " + Seconds(deps.Wait)
                        + ", so nothing was read. It was left open: finish it, then run `lacerte-mcp login` again.");
                    return ExitNotSignedIn;
                }
                stdout.WriteLine("  It was closed after " + Seconds(clock.Elapsed) + ".");
            }

            // 2. The read. A sign-in window it causes stays open for the operator.
            var watch = new SignInWatch { OwnWindow = deps.OwnWindow, IntuitWindows = deps.IntuitWindows };
            watch.Baseline();
            var readClock = Stopwatch.StartNew();
            Task read;
            try
            {
                read = deps.StartRead(folder, year);
            }
            catch (Exception ex)
            {
                stderr.WriteLine("FAIL: the read could not start: " + FirstLine(ex.Message));
                return 1;
            }

            var shown = new HashSet<IntPtr>();
            var caused = new List<SignInWindows.WindowInfo>();
            string? sawWindow = null;
            var deadline = readClock.Elapsed + deps.Wait;
            while (!Ended(read, deps.Poll))
            {
                var seen = watch.Check();
                if (seen != null)
                {
                    var fresh = seen.NewIntuitWindows.Where(w => shown.Add(w.Handle)).ToList();
                    if (fresh.Count > 0 || (sawWindow == null && seen.OwnWindowTitle != null))
                    {
                        sawWindow = seen.Describe();
                        caused.AddRange(fresh);
                        foreach (var w in fresh) deps.BringToFront(w);
                        stdout.WriteLine("  Lacerte's data driver asked for a sign-in: " + sawWindow + ".");
                        stdout.WriteLine("  " + FinishIt(deps.Wait));
                        stdout.Flush();
                    }
                }
                if (readClock.Elapsed >= deadline)
                {
                    var stillOpen = caused.Where(deps.StillOpen).ToList();
                    var (closed, left) = stillOpen.Count > 0
                        ? deps.Close(stillOpen)
                        : (Array.Empty<SignInWindows.WindowInfo>(), Array.Empty<SignInWindows.WindowInfo>());
                    var note = SignInWindows.ClosedNote(closed, left);
                    if (sawWindow != null)
                    {
                        deps.Record?.Invoke(CliSignInState.NotSignedIn, "`lacerte-mcp login` waited " + Seconds(deps.Wait) + " on the sign-in window: " + sawWindow + ".");
                        stderr.WriteLine("STOPPED: not signed in. The read waited " + Seconds(deps.Wait) + " while Intuit's sign-in window (" + sawWindow + ") was open"
                            + (note.Length > 0 ? "; it " + note : string.Empty)
                            + ". Run `lacerte-mcp login` again and finish the window while it waits (`--wait <seconds>` gives more time).");
                        return ExitNotSignedIn;
                    }
                    deps.Record?.Invoke(CliSignInState.TimedOut, "`lacerte-mcp login`'s read got no answer in " + Seconds(deps.Wait) + " and no sign-in window opened.");
                    stderr.WriteLine("STOPPED: the read got no answer in " + Seconds(deps.Wait) + " and no sign-in window opened. "
                        + "If Lacerte has a client open, close the client; then run `lacerte-mcp lock-check` (README, 9207).");
                    return ExitNoAnswer;
                }
            }

            if (read.IsFaulted || read.IsCanceled)
            {
                var msg = read.Exception?.GetBaseException().Message ?? "cancelled";
                stderr.WriteLine("FAIL: the read of " + folder + " failed: " + FirstLine(msg));
                return 1;
            }
            deps.Record?.Invoke(CliSignInState.ReadOk, sawWindow == null ? null : "After the sign-in window was finished.");
            stdout.WriteLine("  lacerte-mcp commands can read Lacerte: the read answered in "
                + readClock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s"
                + (sawWindow == null ? "." : ", after the sign-in window was finished."));
            return 0;
        }

        /// <summary>Waits up to <paramref name="poll"/>; true once the read has ended, however it ended.</summary>
        private static bool Ended(Task read, TimeSpan poll)
        {
            try { return read.Wait(poll); }
            catch (AggregateException) { return true; }
        }

        private static string FirstLine(string s)
        {
            var i = s.IndexOfAny(new[] { '\r', '\n' });
            return i >= 0 ? s.Substring(0, i) : s;
        }

        /// <summary>The Individual data folder Lacerte's settings name for the year (as <c>doctor</c> finds it).</summary>
        internal static (string? Folder, string? Why) FolderFromSettings(int year)
        {
            try
            {
                var root = DoctorCommand.ConfiguredDataRootForCli(out _) ?? Environment.GetEnvironmentVariable("LACERTE_DATA_ROOT");
                var folder = LacerteDataPaths.ScanThisPc(root).InUse(year, 'I')?.Folder;
                return folder == null
                    ? (null, "no Individual data folder for TY" + year.ToString(CultureInfo.InvariantCulture) + " was found under the data root or in Lacerte's settings")
                    : (folder, null);
            }
            catch (Exception ex)
            {
                return (null, "the data folder could not be found (" + FirstLine(ex.Message) + ")");
            }
        }

        /// <summary>The same one-row read as <c>doctor</c> and <c>lock-check</c>, on a pool thread.</summary>
        internal static Task StartOneRowRead(string folder, int year)
        {
            var info = Modules.GetByChar('I')!;
            var reader = new LacerteDsnReader(ConnectionStringBuilder.Build(folder, info.ReturnType, year));
            return Task.Run(() =>
            {
                try { reader.Query(SqlTemplates.Data1Top(1)); }
                finally { reader.Dispose(); }
            });
        }
    }
}
