using System;
using System.Collections.Generic;
using System.IO;
using System.CommandLine;
using System.CommandLine.Parsing;
using System.Linq;
using System.Threading.Tasks;
using LacertMCP.Cli.Commands;
using LacertMCP.Cli.Update;
using LacertMCP.Server.Odbc;
using LacertMCP.Server.Startup;
using LacertMCP.Server.Web;
using Xunit;

namespace LacertMCP.Tests.Cli
{
    /// <summary>
    /// Round 16 — from Run 20 on the office PC (v0.2.25):
    /// <list type="bullet">
    ///   <item><description>the server's sign-in timeout was 0 s ("did not answer the sign-in within 0 seconds"): a static-initializer order bug since v0.2.13;</description></item>
    ///   <item><description>the "CLI sign-in" row said "Signed in by `lacerte-mcp login`" from an SDK refresh while every CLI read stopped with "not signed in";</description></item>
    ///   <item><description><c>login</c> said the ticket was live with no window, while the driver wanted an Intuit sign-in and the CLI closed its window: <c>login</c> now checks with a read, brings the window to the front and waits;</description></item>
    ///   <item><description><c>setup</c> printed "Ready" while the CLI couldn't read; the server's row and <c>update</c> point at a Sign In window opened behind the others.</description></item>
    /// </list>
    /// </summary>
    public sealed class Round16Tests
    {
        private static SignInWindows.WindowInfo Win(long handle, uint pid = 33648)
            => new SignInWindows.WindowInfo(new IntPtr(handle), "Sign In", "AccountServer", pid);

        // ---- the server's sign-in timeout ------------------------------------------------------------

        private const string TimeoutKey = "r16-register-timeout-seconds";

        private static void ReadTimeoutInAFreshDomain()
            => AppDomain.CurrentDomain.SetData(TimeoutKey, StartupRegistration.RegisterTimeout.TotalSeconds);

        [Fact]
        public void RegisterTimeout_OnAFreshStart_Is60Seconds_NotZero()
        {
            Assert.Null(Environment.GetEnvironmentVariable(StartupRegistration.TimeoutEnvVar));
            // A new AppDomain runs StartupRegistration's static initializers from scratch, as the server does.
            var domain = AppDomain.CreateDomain("round16", null, AppDomain.CurrentDomain.SetupInformation);
            try
            {
                domain.DoCallBack(ReadTimeoutInAFreshDomain);
                Assert.Equal(60.0, (double)domain.GetData(TimeoutKey));
            }
            finally
            {
                AppDomain.Unload(domain);
            }
        }

        [Theory]
        [InlineData(null, 60)]
        [InlineData("5", 60)]
        [InlineData("120", 120)]
        [InlineData("junk", 60)]
        public void ReadTimeout_DefaultsTo60(string? raw, int seconds)
            => Assert.Equal(TimeSpan.FromSeconds(seconds), StartupRegistration.ReadTimeout(raw));

        // ---- the server's "Lacerte sign-in" row names a hidden window --------------------------------

        [Fact]
        public void ServerSignInRow_NamesAnOpenSignInWindow_AndSaysToRunLogin()
        {
            var now = new DateTime(2026, 12, 15, 16, 10, 0, DateTimeKind.Utc);
            var plain = HttpServer.SignInCheck(null, true, StartupRegistration.NoLiveSignIn, TimeSpan.FromSeconds(60), now);
            var withWindows = HttpServer.SignInCheck(null, true, StartupRegistration.NoLiveSignIn, TimeSpan.FromSeconds(60), now,
                new[] { Win(1), Win(2, 33650) });

            Assert.Equal("bad", withWindows.Status);
            Assert.Equal(plain.Summary, withWindows.Summary);
            Assert.StartsWith("An Intuit sign-in window is open on this PC: ", withWindows.Fix);
            Assert.Contains("behind other windows", withWindows.Fix);
            Assert.Contains(HttpServer.SignInWindowFix, withWindows.Fix);
            Assert.EndsWith(plain.Fix!, withWindows.Fix);
            Assert.Equal(plain, HttpServer.SignInCheck(null, true, StartupRegistration.NoLiveSignIn, TimeSpan.FromSeconds(60), now, Array.Empty<SignInWindows.WindowInfo>()));
        }

        // ---- the CLI sign-in row comes from reads -----------------------------------------------------

        [Fact]
        public void CliSignInRow_AnOldLoginRecord_IsNotConfirmed()
        {
            var now = new DateTime(2026, 12, 15, 16, 12, 0, DateTimeKind.Utc);
            var login = new CliSignInState.Entry { State = CliSignInState.LoginOk, AtUtc = now.AddMinutes(-4), Command = "login" };
            var (status, summary, fix) = CliSignInState.Describe(login, now, null);
            Assert.Equal("warn", status);
            Assert.StartsWith("Not confirmed", summary);
            Assert.DoesNotContain("Signed in by", summary);
            Assert.Contains("lacerte-mcp login", fix);

            var read = new CliSignInState.Entry { State = CliSignInState.ReadOk, AtUtc = now.AddMinutes(-1), Command = "login" };
            var ok = CliSignInState.Describe(read, now, null);
            Assert.Equal("ok", ok.Status);
            Assert.StartsWith("A lacerte-mcp read worked", ok.Summary);
        }

        [Fact]
        public void LoginCommand_NoLongerRecordsTheSdkRefresh()
        {
            var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "LacertMCP.Cli", "Commands", "LoginCommand.cs"));
            Assert.DoesNotContain("CliSignInState.LoginOk", source);
            Assert.DoesNotContain("CliSignInState.Record(", source);
        }

        private static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LacertMCP.sln"))) dir = dir.Parent;
            return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
        }

        // ---- login's read check -----------------------------------------------------------------------

        private sealed class Scene
        {
            public readonly List<SignInWindows.WindowInfo> Open = new List<SignInWindows.WindowInfo>();
            public readonly List<SignInWindows.WindowInfo> Raised = new List<SignInWindows.WindowInfo>();
            public readonly List<SignInWindows.WindowInfo> Closed = new List<SignInWindows.WindowInfo>();
            public readonly List<(string State, string? Detail)> Records = new List<(string, string?)>();
            public readonly TaskCompletionSource<bool> Read = new TaskCompletionSource<bool>();
            public int Reads;
            public string? Folder = @"\\server\share\Lacerte\25tax\IDATA";
            /// <summary>Runs when the read starts (e.g. the driver opens a window).</summary>
            public Action? OnRead;
            /// <summary>Runs when a window is brought to the front (e.g. the operator finishes it).</summary>
            public Action<SignInWindows.WindowInfo>? OnRaise;

            public LoginReadCheck.Deps Deps() => new LoginReadCheck.Deps
            {
                Folder = _ => Folder == null ? (null, "no Individual data folder for TY2025 was found") : (Folder, null),
                StartRead = (f, y) => { Reads++; OnRead?.Invoke(); return Read.Task; },
                IntuitWindows = () => { lock (Open) return Open.ToList(); },
                OwnWindow = () => null,
                BringToFront = w => { Raised.Add(w); OnRaise?.Invoke(w); return true; },
                StillOpen = w => { lock (Open) return Open.Contains(w); },
                Close = ws => { lock (Open) foreach (var w in ws) Open.Remove(w); Closed.AddRange(ws); return (ws, Array.Empty<SignInWindows.WindowInfo>()); },
                Record = (s, d) => Records.Add((s, d)),
                Wait = TimeSpan.FromMilliseconds(400),
                Poll = TimeSpan.FromMilliseconds(10),
            };

            public (int Exit, string Out, string Err) Run()
            {
                var o = new StringWriter();
                var e = new StringWriter();
                var exit = LoginReadCheck.Run(2025, Deps(), o, e);
                return (exit, o.ToString(), e.ToString());
            }
        }

        [Fact]
        public void ReadCheck_TheReadAnswers_RecordsTheRead()
        {
            var scene = new Scene();
            scene.Read.SetResult(true);

            var (exit, output, err) = scene.Run();

            Assert.Equal(0, exit);
            Assert.Contains(LoginReadCheck.Heading, output);
            Assert.Contains("lacerte-mcp commands can read Lacerte", output);
            Assert.Equal(string.Empty, err);
            Assert.Equal(new[] { (CliSignInState.ReadOk, (string?)null) }, scene.Records);
        }

        [Fact]
        public void ReadCheck_TheDriverAsksForASignIn_TheWindowIsRaisedNotClosed_AndTheReadWaitsForIt()
        {
            var window = Win(7);
            var scene = new Scene();
            scene.OnRead = () => { lock (scene.Open) scene.Open.Add(window); };
            scene.OnRaise = w =>
            {
                // The operator finishes it: the window goes, then the driver answers.
                lock (scene.Open) scene.Open.Remove(w);
                scene.Read.TrySetResult(true);
            };

            var (exit, output, err) = scene.Run();

            Assert.Equal(0, exit);
            Assert.Equal(new[] { window }, scene.Raised);
            Assert.Empty(scene.Closed);
            Assert.Contains("Lacerte's data driver asked for a sign-in: \"Sign In\" (AccountServer, pid 33648)", output);
            Assert.Contains("look on the taskbar", output);
            Assert.Contains("after the sign-in window was finished", output);
            Assert.Equal(string.Empty, err);
            Assert.Equal(CliSignInState.ReadOk, scene.Records.Single().State);
        }

        [Fact]
        public void ReadCheck_TheWindowIsNeverFinished_Exit4_TheWindowItCausedIsClosed()
        {
            var window = Win(8);
            var scene = new Scene();
            scene.OnRead = () => { lock (scene.Open) scene.Open.Add(window); };

            var (exit, _, err) = scene.Run();

            Assert.Equal(LoginReadCheck.ExitNotSignedIn, exit);
            Assert.Equal(new[] { window }, scene.Raised);
            Assert.Equal(new[] { window }, scene.Closed);
            Assert.StartsWith("STOPPED: not signed in. The read waited 0 s", err);   // 400 ms rounds to 0 s
            Assert.Contains("Run `lacerte-mcp login` again and finish the window while it waits", err);
            Assert.Equal(CliSignInState.NotSignedIn, scene.Records.Single().State);
        }

        [Fact]
        public void ReadCheck_AWindowAlreadyOpen_IsRaised_ThenTheReadRuns_OnceItIsFinished()
        {
            var serverWindow = Win(9, 33600);
            var scene = new Scene();
            scene.Open.Add(serverWindow);
            scene.OnRaise = w => { lock (scene.Open) scene.Open.Remove(w); };
            scene.Read.SetResult(true);

            var (exit, output, _) = scene.Run();

            Assert.Equal(0, exit);
            Assert.Equal(new[] { serverWindow }, scene.Raised);
            Assert.Empty(scene.Closed);
            Assert.Contains("An Intuit sign-in window is already open: \"Sign In\" (AccountServer, pid 33600)", output);
            Assert.Contains("always-on server's", output);
            Assert.Equal(1, scene.Reads);
        }

        [Fact]
        public void ReadCheck_AWindowAlreadyOpen_StaysOpen_Exit4_NothingReadNothingClosed()
        {
            var scene = new Scene();
            scene.Open.Add(Win(10));

            var (exit, _, err) = scene.Run();

            Assert.Equal(LoginReadCheck.ExitNotSignedIn, exit);
            Assert.Equal(0, scene.Reads);
            Assert.Empty(scene.Closed);
            Assert.Contains("was still open after", err);
            Assert.Contains("It was left open", err);
            Assert.Equal(CliSignInState.NotSignedIn, scene.Records.Single().State);
        }

        [Fact]
        public void ReadCheck_NoAnswerAndNoWindow_Exit5()
        {
            var scene = new Scene();

            var (exit, _, err) = scene.Run();

            Assert.Equal(LoginReadCheck.ExitNoAnswer, exit);
            Assert.Contains("no sign-in window opened", err);
            Assert.Equal(CliSignInState.TimedOut, scene.Records.Single().State);
        }

        [Fact]
        public void ReadCheck_TheReadFails_Exit1_NothingRecorded()
        {
            var scene = new Scene();
            scene.Read.SetException(new InvalidOperationException("ERROR [HY000] driver said no\r\nmore"));

            var (exit, _, err) = scene.Run();

            Assert.Equal(1, exit);
            Assert.Contains("FAIL: the read of", err);
            Assert.Contains("driver said no", err);
            Assert.DoesNotContain("more", err);
            Assert.Empty(scene.Records);
        }

        [Fact]
        public void ReadCheck_NoDataFolder_Skipped_Exit0_NothingRecorded()
        {
            var scene = new Scene { Folder = null };

            var (exit, output, _) = scene.Run();

            Assert.Equal(0, exit);
            Assert.Contains("Skipped: no Individual data folder for TY2025 was found.", output);
            Assert.Equal(0, scene.Reads);
            Assert.Empty(scene.Records);
        }

        [Fact]
        public void TheServersOwnLogin_SkipsTheReadCheck_AndRecordsNothing()
        {
            // The server reconnects only when its login exits 0; the phantom "Signed in by login" rows of Run 20 were these runs.
            Assert.Contains("--no-read-check", HttpServer.LoginArguments);
            Assert.Contains("--no-server-reconnect", HttpServer.LoginArguments);
            var command = LoginCommand.Build();
            var parsed = command.Parse(HttpServer.LoginArguments.Substring("login ".Length));
            Assert.Empty(parsed.Errors);
        }

        [Theory]
        [InlineData(0, 10)]
        [InlineData(180, 180)]
        [InlineData(99999, 1800)]
        public void LoginWait_IsKeptInRange(int given, int seconds)
            => Assert.Equal(TimeSpan.FromSeconds(seconds), LoginCommand.WaitFrom(given));

        [Fact]
        public void BringToFront_AndStillOpen_OnAWindowThatIsGone_AreFalse_AndDoNotThrow()
        {
            var gone = Win(0x7FFF_0001);
            Assert.False(SignInWindows.BringToFront(gone));
            Assert.False(SignInWindows.StillOpen(gone));
        }

        // ---- update's note after the restart ----------------------------------------------------------

        [Fact]
        public void UpdateNote_ServerNotSignedIn_PointsAtLogin()
        {
            var notReady = HealthzAnswer.Parse(503,
                "{\"ok\":false,\"checks\":[{\"name\":\"Lacerte sign-in\",\"status\":\"bad\",\"summary\":\"No live Intuit sign-in. Agents get NotSignedIn errors.\",\"fix\":null}]}");
            var note = UpdateCommand.SignInNoteFrom(notReady);
            Assert.StartsWith("Note, Lacerte sign-in: No live Intuit sign-in.", note);
            Assert.Contains("behind other windows", note);
            Assert.Contains("`lacerte-mcp login`", note);

            Assert.Null(UpdateCommand.SignInNoteFrom(HealthzAnswer.Parse(200,
                "{\"ok\":true,\"checks\":[{\"name\":\"Lacerte sign-in\",\"status\":\"ok\",\"summary\":\"Signed in (23 h left).\",\"fix\":null}]}")));
            Assert.Null(UpdateCommand.SignInNoteFrom(HealthzAnswer.None()));
        }
    }
}
