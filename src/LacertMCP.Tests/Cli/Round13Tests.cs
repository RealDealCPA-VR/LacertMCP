using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LacertMCP.Cli.Commands;
using LacertMCP.Server.Odbc;
using LacertMCP.Server.Web;
using Xunit;

namespace LacertMCP.Tests.Cli
{
    /// <summary>
    /// Round 13 — from the v0.2.22 run on the office PC (Run 17b):
    /// <list type="bullet">
    ///   <item><description>the sign-in window was Intuit's (<c>"Sign In"</c>, <c>AccountServer</c>), so the CLI stopped only at 120 s, and every run left one more open;</description></item>
    ///   <item><description>the control page said "Signed in" while lacerte-mcp's own reads needed <c>lacerte-mcp login</c>;</description></item>
    ///   <item><description>re-running the installer asked about the data root.</description></item>
    /// </list>
    /// </summary>
    public sealed class Round13Tests
    {
        private static SignInWindows.WindowInfo Win(long handle, string title = "Sign In", uint pid = 25812)
            => new SignInWindows.WindowInfo(new IntPtr(handle), title, "AccountServer", pid);

        private static readonly IReadOnlyList<SignInWindows.WindowInfo> None = Array.Empty<SignInWindows.WindowInfo>();

        private sealed class FakeSource : ISnapshotQuerySource
        {
            public Func<string, IReadOnlyList<IReadOnlyDictionary<string, object?>>> OnQuery = _ => new List<IReadOnlyDictionary<string, object?>>();
            public IReadOnlyList<IReadOnlyDictionary<string, object?>> Query(string sql) => OnQuery(sql);
            public void Dispose() { }
        }

        private sealed class Harness
        {
            public readonly StringWriter Err = new StringWriter();
            public readonly List<int> Ends = new List<int>();
            public readonly List<(string State, string? Detail)> Recorded = new List<(string, string?)>();
            public readonly List<IReadOnlyList<SignInWindows.WindowInfo>> CloseCalls = new List<IReadOnlyList<SignInWindows.WindowInfo>>();
            public volatile IReadOnlyList<SignInWindows.WindowInfo> Open = None;
            public bool CloseFails;
            public readonly OdbcReadGuard Guard;

            public Harness()
            {
                Guard = new OdbcReadGuard
                {
                    OwnWindow = () => null,
                    SignInLikeWindows = () => Array.Empty<string>(),
                    IntuitWindows = () => Open,
                    CloseWindows = w =>
                    {
                        lock (CloseCalls) CloseCalls.Add(w);
                        return CloseFails ? (None, w) : (w, None);
                    },
                    Record = (state, detail) => { lock (Recorded) Recorded.Add((state, detail)); },
                    Deadline = TimeSpan.FromSeconds(30),
                    Poll = TimeSpan.FromMilliseconds(20),
                    Stderr = Err,
                    End = code => Ends.Add(code),
                };
            }
        }

        // ---- the guard: Intuit's AccountServer window ---------------------------------------------

        [Fact]
        public void Guard_AnIntuitSignInWindowAlreadyOpen_RefusesBeforeReading_AndLeavesItAlone()
        {
            var h = new Harness { Open = new[] { Win(1), Win(2), Win(3), Win(4) } };
            var started = false;
            var inner = new FakeSource { OnQuery = _ => { started = true; return new List<IReadOnlyDictionary<string, object?>>(); } };

            Assert.Throws<OperationCanceledException>(() => OdbcReadGuard.Wrap(inner, h.Guard).Query("SELECT * FROM [ZZTEST3-Detail]"));

            Assert.False(started);
            Assert.Equal(new[] { OdbcReadGuard.ExitNotSignedIn }, h.Ends);
            var text = h.Err.ToString();
            Assert.StartsWith("STOPPED: not signed in. An Intuit sign-in window is already open on this PC: \"Sign In\" (AccountServer, pid 25812) x4. This command read nothing", text);
            Assert.Contains("lacerte-mcp login", text);
            Assert.Contains("does not carry over to lacerte-mcp commands", text);
            Assert.Empty(h.CloseCalls);
            Assert.Equal(CliSignInState.NotSignedIn, h.Recorded.Single().State);
        }

        [Fact]
        public void Guard_ANewIntuitWindowDuringARead_StopsAtOnce_AndClosesOnlyThatOne()
        {
            var h = new Harness();
            using var release = new ManualResetEventSlim(false);
            var inner = new FakeSource();
            var source = OdbcReadGuard.Wrap(inner, h.Guard);

            // First read: nothing open, it answers.
            source.Query("SELECT 1");
            Assert.Empty(h.Ends);

            // Second read: someone else's window was open before it (no refusal after the
            // first read), and the driver's appears while it runs.
            var older = Win(10, pid: 900);
            var driver = Win(11);
            h.Open = new[] { older };
            inner.OnQuery = _ =>
            {
                h.Open = new[] { older, driver };
                release.Wait(TimeSpan.FromSeconds(30));
                return new List<IReadOnlyDictionary<string, object?>>();
            };
            Assert.Throws<OperationCanceledException>(() => source.Query("SELECT 2"));
            release.Set();

            Assert.Equal(new[] { OdbcReadGuard.ExitNotSignedIn }, h.Ends);
            Assert.Same(driver, h.CloseCalls.Single().Single());
            var text = h.Err.ToString();
            Assert.StartsWith("STOPPED: not signed in. A sign-in window opened (\"Sign In\" (AccountServer, pid 25812)) instead of the read answering", text);
            Assert.Contains("it closed the sign-in window it caused (\"Sign In\" (AccountServer, pid 25812))", text);
            Assert.Equal(new[] { CliSignInState.ReadOk, CliSignInState.NotSignedIn }, h.Recorded.Select(r => r.State));
        }

        [Fact]
        public void Guard_AWindowItCannotClose_IsNamed()
        {
            var h = new Harness { CloseFails = true };
            using var release = new ManualResetEventSlim(false);
            var inner = new FakeSource
            {
                OnQuery = _ =>
                {
                    h.Open = new[] { Win(20) };
                    release.Wait(TimeSpan.FromSeconds(30));
                    return new List<IReadOnlyDictionary<string, object?>>();
                },
            };
            Assert.Throws<OperationCanceledException>(() => OdbcReadGuard.Wrap(inner, h.Guard).Query("SELECT 1"));
            release.Set();

            Assert.Contains("could not close \"Sign In\" (AccountServer, pid 25812): close it by hand", h.Err.ToString());
            Assert.EndsWith("(left open).", h.Recorded.Single().Detail);
        }

        [Fact]
        public void Guard_ReadsThatAnswer_RecordOneReadOk()
        {
            var h = new Harness();
            var source = OdbcReadGuard.Wrap(new FakeSource(), h.Guard);
            source.Query("SELECT 1");
            source.Query("SELECT 2");
            Assert.Equal(new[] { (CliSignInState.ReadOk, (string?)null) }, h.Recorded);
            Assert.Equal(string.Empty, h.Err.ToString());
        }

        // ---- the watch ----------------------------------------------------------------------------

        [Fact]
        public void Watch_SeesOnlyWindowsThatWereNotOpenAtTheBaseline_AndItsOwn()
        {
            IReadOnlyList<SignInWindows.WindowInfo> open = new[] { Win(1) };
            string? own = null;
            var watch = new SignInWatch { OwnWindow = () => own, IntuitWindows = () => open };

            Assert.Single(watch.Baseline());
            Assert.Null(watch.Check());

            open = new[] { Win(1), Win(2) };
            var seen = watch.Check()!;
            Assert.Equal(new IntPtr(2), seen.NewIntuitWindows.Single().Handle);
            Assert.Null(seen.OwnWindowTitle);

            open = new[] { Win(1) };
            own = "Intuit";
            seen = watch.Check()!;
            Assert.Empty(seen.NewIntuitWindows);
            Assert.Equal("\"Intuit\" (this process)", seen.Describe());
        }

        [Fact]
        public void Describe_GroupsLikeWindows()
        {
            Assert.Equal("none", SignInWindows.Describe(None));
            Assert.Equal("\"Sign In\" (AccountServer, pid 25812) x4", SignInWindows.Describe(new[] { Win(1), Win(2), Win(3), Win(4) }));
            Assert.Equal("\"Sign In\" (AccountServer, pid 25812); \"(untitled window)\" (AccountServer, pid 3)",
                SignInWindows.Describe(new[] { Win(1), Win(2, "", 3) }));
            Assert.Equal(string.Empty, SignInWindows.ClosedNote(None, None));
        }

        [Fact]
        public void IntuitSignInWindows_NeverThrows_AndCloseOfNothingIsNothing()
        {
            Assert.NotNull(SignInWindows.IntuitSignInWindows());
            var (closed, left) = SignInWindows.Close(None, TimeSpan.FromMilliseconds(10));
            Assert.Empty(closed);
            Assert.Empty(left);
            Assert.Contains("AccountServer", SignInWindows.IntuitSignInProcesses);
        }

        [Fact]
        public void Worker_SaysWhichWindowItClosed()
        {
            var text = DetailWriteWorker.NotSignedInError("\"Sign In\" (AccountServer, pid 25812)", "connecting",
                SignInWindows.ClosedNote(new[] { Win(1) }, None));
            Assert.Contains("a sign-in window opened (\"Sign In\" (AccountServer, pid 25812))", text);
            Assert.Contains("(its last step: connecting); it closed the sign-in window it caused (\"Sign In\" (AccountServer, pid 25812))", text);
        }

        // ---- the CLI's sign-in, shown apart from the server's -------------------------------------

        private static readonly DateTime Now = new DateTime(2026, 12, 12, 15, 0, 0, DateTimeKind.Utc);

        private static CliSignInState.Entry Entry(string state, double hoursAgo, string? detail = null)
            => new CliSignInState.Entry { State = state, AtUtc = Now.AddHours(-hoursAgo), Command = "detail-restore plan", Detail = detail };

        [Fact]
        public void State_WriteThenRead_AndAMissingOrBadFileIsNone()
        {
            var dir = Path.Combine(Path.GetTempPath(), "lacertmcp-r13-" + Guid.NewGuid().ToString("N"));
            try
            {
                var path = Path.Combine(dir, CliSignInState.FileName);
                Assert.Null(CliSignInState.Read(path));
                CliSignInState.Write(path, Entry(CliSignInState.NotSignedIn, 1, "The sign-in window: x."));
                var back = CliSignInState.Read(path)!;
                Assert.Equal(CliSignInState.NotSignedIn, back.State);
                Assert.Equal(Now.AddHours(-1), back.AtUtc);
                Assert.Equal("detail-restore plan", back.Command);
                File.WriteAllText(path, "{ not json");
                Assert.Null(CliSignInState.Read(path));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void State_Describe()
        {
            var (status, summary, fix) = CliSignInState.Describe(null, Now, None);
            Assert.Equal("ok", status);
            Assert.StartsWith("Not recorded yet. The server's sign-in does not carry over to lacerte-mcp commands", summary);
            Assert.Null(fix);

            (status, summary, _) = CliSignInState.Describe(Entry(CliSignInState.ReadOk, 1), Now, None);
            Assert.Equal("ok", status);
            Assert.Contains("A lacerte-mcp read worked at ", summary);
            Assert.Contains("(1 h ago) (detail-restore plan).", summary);
            Assert.DoesNotContain("24 hours", summary);

            (status, summary, _) = CliSignInState.Describe(Entry(CliSignInState.ReadOk, 30), Now, None);
            Assert.Equal("ok", status);
            Assert.Contains("over 24 hours ago", summary);

            (status, summary, fix) = CliSignInState.Describe(Entry(CliSignInState.NotSignedIn, 0.5, "The sign-in window: \"Sign In\" (AccountServer, pid 1)."), Now, None);
            Assert.Equal("warn", status);
            Assert.Contains("Not signed in: a lacerte-mcp read stopped at ", summary);
            Assert.Contains("(30 min ago)", summary);
            Assert.Contains("lacerte-mcp login", fix);

            // Round 16 — an SDK refresh alone no longer counts as signed in (office PC, Run 20).
            (status, summary, _) = CliSignInState.Describe(Entry(CliSignInState.LoginOk, 2), Now, None);
            Assert.Equal("warn", status);
            Assert.StartsWith("Not confirmed: the last record is a `lacerte-mcp login` at ", summary);

            // A sign-in window open now wins over the record.
            (status, summary, fix) = CliSignInState.Describe(Entry(CliSignInState.LoginOk, 2), Now, new[] { Win(1), Win(2) });
            Assert.Equal("warn", status);
            Assert.StartsWith("An Intuit sign-in window is open on this PC: \"Sign In\" (AccountServer, pid 25812) x2.", summary);
            Assert.Contains("Finish the sign-in if it is the `lacerte-mcp login` you started", fix);
        }

        [Theory]
        [InlineData(CliSignInState.ReadOk)]
        [InlineData(CliSignInState.NotSignedIn)]
        [InlineData(CliSignInState.TimedOut)]
        [InlineData(CliSignInState.LoginOk)]
        [InlineData(CliSignInState.LoginFailed)]
        [InlineData("something-new")]
        public void HealthRow_IsNeverBad_SoHealthzNeverTurns503(string state)
        {
            var row = HttpServer.CliSignInCheck(Entry(state, 1), Now, None);
            Assert.Equal(CliSignInState.RowName, row.Name);
            Assert.Contains(row.Status, new[] { "ok", "warn" });
            Assert.Contains(HttpServer.CliSignInCheck(null, Now, new[] { Win(1) }).Status, new[] { "ok", "warn" });
        }

        [Fact]
        public void Doctor_CliSignInRow_ReadDecides_ElseTheRecord()
        {
            Func<CliSignInState.Entry?> noRecord = () => null;
            Func<IReadOnlyList<SignInWindows.WindowInfo>> noWindows = () => None;

            var ok = DoctorCommand.CliSignInRow("B:\\25TAX\\IDATA", () => new LockCheckCommand.ReadProbe { Answered = true, Seconds = 0.4 }, noRecord, noWindows, Now);
            Assert.Equal(DoctorCommand.ProbeStatus.Pass, ok.Status);
            Assert.Equal("signed in: a one-row read of B:\\25TAX\\IDATA answered in 0.4 s", ok.Detail);

            var no = DoctorCommand.CliSignInRow("B:\\25TAX\\IDATA",
                () => new LockCheckCommand.ReadProbe { Answered = false, Seconds = 2, NotSignedIn = "a sign-in window opened (x) instead of the read answering: not signed in." },
                noRecord, noWindows, Now);
            Assert.Equal(DoctorCommand.ProbeStatus.Warn, no.Status);
            Assert.StartsWith("not signed in: a sign-in window opened (x)", no.Detail);
            Assert.Contains("lacerte-mcp login", no.Remediation);

            var none = DoctorCommand.CliSignInRow(null, null, noRecord, noWindows, Now);
            Assert.Equal(DoctorCommand.ProbeStatus.Pass, none.Status);
            Assert.StartsWith("no data folder to try a read on; Not recorded yet.", none.Detail);

            var window = DoctorCommand.CliSignInRow(null, null, noRecord, () => new[] { Win(1) }, Now);
            Assert.Equal(DoctorCommand.ProbeStatus.Warn, window.Status);
            Assert.Equal(CliSignInState.RowName, window.Name);
        }

        [Fact]
        public void Doctor_LacerteOpenRow_DoesNotBlameLacerte_WhenTheReadStoppedOnASignIn()
        {
            var row = DoctorCommand.LacerteOpenRow(new[] { "W25TAX (pid 1)" }, "B:\\25TAX\\IDATA",
                () => new LockCheckCommand.ReadProbe { Answered = false, Seconds = 1, NotSignedIn = "x" });
            Assert.Equal(DoctorCommand.ProbeStatus.Pass, row.Status);
            Assert.Contains("whether Lacerte holds the data file is unknown: the one-row read stopped on a sign-in", row.Detail);
            Assert.DoesNotContain("holding the data file.", row.Detail);
        }

        // ---- lock-check -------------------------------------------------------------------------

        [Fact]
        public void LockCheck_ASignInWindowAlreadyOpen_IsNotRead_AndNotCalledHeld()
        {
            var recorded = new List<string>();
            var watch = new SignInWatch { OwnWindow = () => null, IntuitWindows = () => new[] { Win(1) } };
            var probe = LockCheckCommand.OneRowRead("C:\\does-not-matter", 'I', 2025, TimeSpan.FromSeconds(5), watch,
                w => throw new InvalidOperationException("nothing of ours to close"), (state, _) => recorded.Add(state));

            Assert.False(probe.Answered);
            Assert.StartsWith("not read: an Intuit sign-in window is already open on this PC (\"Sign In\" (AccountServer, pid 25812))", probe.NotSignedIn);
            Assert.Equal(new[] { CliSignInState.NotSignedIn }, recorded);

            var verdict = LockCheckCommand.Verdict(true, probe, false);
            Assert.StartsWith("Result: not signed in. The read waited on an Intuit sign-in, not on Lacerte", verdict);
        }

        // ---- the installer keeps the saved data root -----------------------------------------------

        private static string Installer()
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            {
                var candidate = Path.Combine(d.FullName, "scripts", "install-http.ps1");
                if (File.Exists(candidate)) return File.ReadAllText(candidate);
            }
            throw new FileNotFoundException("scripts/install-http.ps1");
        }

        [Fact]
        public void Installer_KeepsTheSavedDataRoot_WithoutAsking()
        {
            var script = Installer();
            Assert.DoesNotContain("from now on? [Y/n]", script);
            Assert.Contains("NOTE: keeping this install's data root $DataRoot (saved in install.json).", script);
            Assert.Contains("to use that instead, re-run with -DataRoot", script);
            // The only data-root question left is on a first install that can't tell.
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(script, "Read-Host \"The folder that holds Lacerte's").Cast<object>());
        }
    }
}
