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
    /// </summary>
    internal sealed class OdbcReadGuard
    {
        public const string ReadSecondsEnvVar = "LACERTE_CLI_READ_SECONDS";
        public const int DefaultReadSeconds = 120;
        public const int ExitNotSignedIn = 4;
        public const int ExitReadTimedOut = 5;

        public Func<string?> OwnWindow { get; set; } = SignInWindows.OwnVisibleWindow;
        public Func<IReadOnlyList<string>> SignInLikeWindows { get; set; } = SignInWindows.SignInLikeWindows;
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

        internal static string NotSignedInMessage(string title)
            => "STOPPED: not signed in. The Lacerte ODBC driver opened a window (\"" + title + "\") instead of answering the read, "
               + "which means this PC has no live Lacerte (Intuit) sign-in. This command stopped at once and the window closed with it. "
               + "Sign in first: in a normal PowerShell window on this PC run `lacerte-mcp login` and finish the Intuit window "
               + "(or press Sign in to Lacerte on the control page), then run this command again. " + AfterStop;

        internal static string TimedOutMessage(TimeSpan deadline, IReadOnlyList<string> signInWindows)
            => "STOPPED: a read of Lacerte's data did not answer within " + ((int)deadline.TotalSeconds).ToString(CultureInfo.InvariantCulture)
               + " s (" + ReadSecondsEnvVar + " sets the limit; 0 = none). "
               + (signInWindows.Count > 0
                   ? "A sign-in window is open on this PC: " + string.Join("; ", signInWindows) + ". With no live Intuit sign-in the driver waits on it: finish it (or run `lacerte-mcp login`), then run this command again. "
                   : "Likely causes: no live Lacerte (Intuit) sign-in on this PC (run `lacerte-mcp login`), or Lacerte holding the data file while it is open (README, 9207). ")
               + AfterStop;

        /// <summary>Runs <paramref name="read"/> under the watch; returns its result or rethrows its exception.</summary>
        public T Run<T>(Func<T> read)
        {
            if (read == null) throw new ArgumentNullException(nameof(read));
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
                var title = OwnWindow();
                if (title != null)
                {
                    Stderr.WriteLine(NotSignedInMessage(title));
                    Stderr.Flush();
                    End(ExitNotSignedIn);
                    throw new OperationCanceledException("Stopped: the Lacerte ODBC driver opened a window (not signed in).");
                }
                if (Deadline is TimeSpan limit && clock.Elapsed >= limit)
                {
                    Stderr.WriteLine(TimedOutMessage(limit, SignInLikeWindows()));
                    Stderr.Flush();
                    End(ExitReadTimedOut);
                    throw new OperationCanceledException("Stopped: a Lacerte read did not answer in time.");
                }
            }
            done.Dispose();
            failure?.Throw();
            return result;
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
