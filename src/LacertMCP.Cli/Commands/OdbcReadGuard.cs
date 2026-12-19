using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using LacertMCP.Server.Odbc;

namespace LacertMCP.Cli.Commands
{
    /// <summary>
    /// Round 12 — the CLI's Lacerte reads (<c>map-diff snapshot</c>, <c>detail-restore plan /
    /// apply</c>) never wait on a sign-in window. On the office PC, with no live Intuit
    /// sign-in, the Lacerte ODBC driver opened an interactive "Intuit Sign In" window in
    /// the CLI and the read waited forever. Each read now runs on its own thread while
    /// this one watches:
    /// <list type="bullet">
    ///   <item><description>a window of this process appears (the driver's: a console program shows none) → "not signed in", the process ends at once and the window with it;</description></item>
    ///   <item><description>no answer within <see cref="ReadSecondsEnvVar"/> seconds (default 120; 0 = no limit) → the process ends, naming any sign-in window open on the desktop.</description></item>
    /// </list>
    /// The read thread is still inside the driver, so the process is ended rather than the
    /// read abandoned. Whatever the command finished before stays done.
    ///
    /// <para>
    /// Round 13 — on the PC the sign-in window was Intuit's (<c>"Sign In"</c>, process
    /// <c>AccountServer</c>), not the CLI's, so the read ran into the 120 s limit, and each
    /// run left one more window open. Now:
    /// </para>
    /// <list type="bullet">
    ///   <item><description>before its first read, a guard refuses to start while an Intuit sign-in window is open (exit 4, nothing read);</description></item>
    ///   <item><description>an Intuit sign-in window that appears during a read stops it at once (exit 4), and that window is closed;</description></item>
    ///   <item><description>each outcome is recorded for the control page and <c>doctor</c> (<see cref="CliSignInState"/>).</description></item>
    /// </list>
    /// </summary>
    internal sealed class OdbcReadGuard
    {
        public const string ReadSecondsEnvVar = "LACERTE_CLI_READ_SECONDS";
        public const int DefaultReadSeconds = 120;
        public const int ExitNotSignedIn = 4;
        public const int ExitReadTimedOut = 5;

        public Func<string?> OwnWindow { get; set; } = SignInWindows.OwnVisibleWindow;
        public Func<IReadOnlyList<string>> SignInLikeWindows { get; set; } = SignInWindows.SignInLikeWindows;
        /// <summary>Round 13 — Intuit's sign-in windows open now (AccountServer).</summary>
        public Func<IReadOnlyList<SignInWindows.WindowInfo>> IntuitWindows { get; set; } = SignInWindows.IntuitSignInWindows;
        /// <summary>Round 13 — closes the windows a read of ours made appear.</summary>
        public Func<IReadOnlyList<SignInWindows.WindowInfo>, (IReadOnlyList<SignInWindows.WindowInfo> Closed, IReadOnlyList<SignInWindows.WindowInfo> Left)> CloseWindows { get; set; }
            = w => SignInWindows.Close(w, TimeSpan.FromSeconds(2));
        /// <summary>Round 13 — records an outcome (state, detail) for the control page and doctor; null records nothing.</summary>
        public Action<string, string?>? Record { get; set; } = CliSignInState.Record;
        /// <summary>Null: no limit.</summary>
        public TimeSpan? Deadline { get; set; } = DeadlineFrom(Environment.GetEnvironmentVariable(ReadSecondsEnvVar));
        public TimeSpan Poll { get; set; } = TimeSpan.FromMilliseconds(250);
        public TextWriter Stderr { get; set; } = Console.Error;
        /// <summary>Ends the process (production). A test's stand-in returns, and the read then throws.</summary>
        public Action<int> End { get; set; } = SignInWindows.TerminateThisProcess;

        /// <summary>The wrapper production commands read through.</summary>
        public static ISnapshotQuerySource Wrap(ISnapshotQuerySource inner) => new GuardedSource(inner, new OdbcReadGuard());

        internal static ISnapshotQuerySource Wrap(ISnapshotQuerySource inner, OdbcReadGuard guard) => new GuardedSource(inner, guard);

        /// <summary><c>LACERTE_CLI_READ_SECONDS</c>: unset or unreadable → 120 s; 0 → no limit; else 10–3600 s.</summary>
        internal static TimeSpan? DeadlineFrom(string? value)
        {
            if (!int.TryParse((value ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) || s < 0)
                return TimeSpan.FromSeconds(DefaultReadSeconds);
            if (s == 0) return null;
            return TimeSpan.FromSeconds(Math.Min(3600, Math.Max(10, s)));
        }

        internal const string AfterStop =
            "Anything this command finished before this read stays done; if it was `detail-restore apply`, run `detail-restore plan` next: it shows where the restore stopped.";

        internal const string SignInFirst =
            "Sign in first: in a normal PowerShell window on this PC run `lacerte-mcp login` and finish the Intuit window, then run this command again "
            + "(since v0.2.26 login checks with a read: when Lacerte asks for a sign-in it brings Intuit's Sign In window to the front and waits while you finish it). "
            + "(The server's sign-in on the control page does not carry over to lacerte-mcp commands, and neither does signing in inside Lacerte. "
            + "`lacerte-mcp map-diff record` and `compare` read only snapshot files and need no sign-in.) ";

        internal static string NotSignedInMessage(string window, string? closedNote)
            => "STOPPED: not signed in. A sign-in window opened (" + window + ") instead of the read answering: "
               + "lacerte-mcp on this PC has no live Lacerte (Intuit) sign-in. This command stopped at once"
               + (string.IsNullOrEmpty(closedNote) ? "" : "; it " + closedNote)
               + ". " + SignInFirst + AfterStop;

        /// <summary>Round 13 — before the first read: an Intuit sign-in window is already open.</summary>
        internal static string AlreadyOpenMessage(string windows)
            => "STOPPED: not signed in. An Intuit sign-in window is already open on this PC: " + windows + ". "
               + "This command read nothing: while one is open, the Lacerte driver opens another and waits on it. "
               + "If it is the `lacerte-mcp login` you started, finish it; otherwise close those windows (they can be left from earlier runs). "
               + SignInFirst + AfterStop;

        internal static string TimedOutMessage(TimeSpan deadline, IReadOnlyList<string> signInWindows)
            => "STOPPED: a read of Lacerte's data did not answer within " + ((int)deadline.TotalSeconds).ToString(CultureInfo.InvariantCulture)
               + " s (" + ReadSecondsEnvVar + " sets the limit; 0 = none). "
               + (signInWindows.Count > 0
                   ? "A sign-in window is open on this PC: " + string.Join("; ", signInWindows) + ". With no live Intuit sign-in the driver waits on it: finish it (or run `lacerte-mcp login`), then run this command again. "
                   : "Likely causes: no live Lacerte (Intuit) sign-in on this PC (run `lacerte-mcp login`), or Lacerte holding the data file while it is open (README, 9207). ")
               + AfterStop;

        /// <summary>Runs <paramref name="read"/> under the watch; returns its result or rethrows its exception.</summary>
        private bool _checkedBefore;
        private bool _recordedOk;

        public T Run<T>(Func<T> read)
        {
            if (read == null) throw new ArgumentNullException(nameof(read));
            var watch = new SignInWatch { OwnWindow = OwnWindow, IntuitWindows = IntuitWindows };
            var openBefore = watch.Baseline();
            if (!_checkedBefore)
            {
                _checkedBefore = true;
                if (openBefore.Count > 0)
                {
                    var windows = SignInWindows.Describe(openBefore);
                    Stop(ExitNotSignedIn, AlreadyOpenMessage(windows), CliSignInState.NotSignedIn, "An Intuit sign-in window was already open: " + windows + ".");
                    throw new OperationCanceledException("Stopped: an Intuit sign-in window is already open (not signed in).");
                }
            }
            T result = default!;
            ExceptionDispatchInfo? failure = null;
            var done = new ManualResetEventSlim(false);
            var thread = new Thread(() =>
            {
                try { result = read(); }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
                finally { done.Set(); }
            })
            {
                IsBackground = true,
                Name = "lacerte read",
            };
            thread.SetApartmentState(Thread.CurrentThread.GetApartmentState());
            thread.Start();
            var clock = Stopwatch.StartNew();
            while (!done.Wait(Poll))
            {
                var seen = watch.Check();
                if (seen != null)
                {
                    var (closed, left) = seen.NewIntuitWindows.Count > 0
                        ? CloseWindows(seen.NewIntuitWindows)
                        : (Array.Empty<SignInWindows.WindowInfo>(), Array.Empty<SignInWindows.WindowInfo>());
                    var window = seen.Describe();
                    Stop(ExitNotSignedIn, NotSignedInMessage(window, SignInWindows.ClosedNote(closed, left)), CliSignInState.NotSignedIn,
                        "The sign-in window: " + window + (left.Count > 0 ? " (left open)." : "."));
                    throw new OperationCanceledException("Stopped: a sign-in window opened during the read (not signed in).");
                }
                if (Deadline is TimeSpan limit && clock.Elapsed >= limit)
                {
                    Stop(ExitReadTimedOut, TimedOutMessage(limit, SignInLikeWindows()), CliSignInState.TimedOut,
                        "No answer within " + ((int)limit.TotalSeconds).ToString(CultureInfo.InvariantCulture) + " s.");
                    throw new OperationCanceledException("Stopped: a Lacerte read did not answer in time.");
                }
            }
            done.Dispose();
            failure?.Throw();
            if (!_recordedOk)
            {
                _recordedOk = true;
                Record?.Invoke(CliSignInState.ReadOk, null);
            }
            return result;
        }

        private void Stop(int exitCode, string message, string state, string detail)
        {
            Stderr.WriteLine(message);
            Stderr.Flush();
            Record?.Invoke(state, detail);
            End(exitCode);
        }

        private sealed class GuardedSource : ISnapshotQuerySource, ISnapshotColumnWidths
        {
            private readonly ISnapshotQuerySource _inner;
            private readonly OdbcReadGuard _guard;

            public GuardedSource(ISnapshotQuerySource inner, OdbcReadGuard guard)
            {
                _inner = inner ?? throw new ArgumentNullException(nameof(inner));
                _guard = guard;
            }

            public IReadOnlyList<IReadOnlyDictionary<string, object?>> Query(string sql) => _guard.Run(() => _inner.Query(sql));

            public IReadOnlyDictionary<string, int> TextColumnWidths(string sql)
                => _inner is ISnapshotColumnWidths widths
                    ? _guard.Run(() => widths.TextColumnWidths(sql))
                    : new Dictionary<string, int>();

            public void Dispose() => _inner.Dispose();
        }
    }
}
