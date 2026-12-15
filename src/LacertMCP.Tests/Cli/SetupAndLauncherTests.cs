using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using LacertMCP.Cli.Commands;
using LacertMCP.Cli.Update;
using LacertMCP.Server.Bridge;
using LacertMCP.Server.Session;
using Xunit;

namespace LacertMCP.Tests.Cli
{
    /// <summary>
    /// Round 3 (first real-data run): <c>lacerte-mcp setup</c>, <c>login</c> telling
    /// the server to reconnect, the doctor reading the server's own health checks,
    /// and older Startup launchers being brought up to date.
    /// </summary>
    public sealed class SetupAndLauncherTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "lacerte-mcp-setup-" + Guid.NewGuid().ToString("N"));

        public SetupAndLauncherTests() => Directory.CreateDirectory(Path.Combine(_dir, "server"));

        public void Dispose()
        {
            try { Directory.Delete(_dir, recursive: true); } catch { /* best-effort */ }
        }

        private const string NotReadyBody =
            "{\"ok\":false,\"checks\":[" +
            "{\"name\":\"Mode\",\"status\":\"ok\",\"summary\":\"Live\",\"fix\":null}," +
            "{\"name\":\"Lacerte sign-in\",\"status\":\"bad\",\"summary\":\"No live Intuit sign-in. Agents get NotSignedIn errors.\",\"fix\":\"No live Intuit sign-in: run `lacerte-mcp login` on the Lacerte PC.\"}," +
            "{\"name\":\"Tailscale\",\"status\":\"warn\",\"summary\":\"slow\",\"fix\":\"wait\"}]}";

        private const string ReadyBody =
            "{\"ok\":true,\"checks\":[{\"name\":\"Lacerte sign-in\",\"status\":\"ok\",\"summary\":\"Signed in (23 h left).\",\"fix\":null}]}";

        // ---------------------------------------------------------------
        // /healthz answers
        // ---------------------------------------------------------------

        [Fact]
        public void Healthz_503WithChecks_IsAnAnswer_ThatNamesWhatFails()
        {
            var a = HealthzAnswer.Parse(503, NotReadyBody);
            Assert.True(a.Answered);
            Assert.False(a.Ready);
            Assert.Equal("Lacerte sign-in", Assert.Single(a.Failing).Name);
            Assert.Equal("Lacerte sign-in: No live Intuit sign-in. Agents get NotSignedIn errors.", a.DescribeFailing());
            Assert.Contains("lacerte-mcp login", a.FixForFailing());
        }

        [Fact]
        public void Healthz_UnreadableBody_IsStillAnAnswer()
        {
            var a = HealthzAnswer.Parse(503, "<html>busy</html>");
            Assert.True(a.Answered);
            Assert.Empty(a.Checks);
            Assert.Equal("HTTP 503", a.DescribeFailing());
            Assert.False(HealthzAnswer.None().Answered);
        }

        // ---------------------------------------------------------------
        // doctor: "running, not ready", not "not answering"
        // ---------------------------------------------------------------

        private string InstallJson(string body = "{\"port\": 8767, \"simulation\": false}")
        {
            var path = Path.Combine(_dir, "install.json");
            File.WriteAllText(path, body);
            return path;
        }

        [Fact]
        public void Doctor_ServerUpButNotSignedIn_SaysRunningNotReady_WithTheServersFix()
        {
            var r = DoctorCommand.ProbeAlwaysOnServerAnswer(InstallJson(), Path.Combine(_dir, "LacertMCP.vbs"), _ => HealthzAnswer.Parse(503, NotReadyBody));

            Assert.Equal(DoctorCommand.ProbeStatus.Warn, r!.Status);
            Assert.StartsWith("running, not ready: Lacerte sign-in: No live Intuit sign-in", r.Detail);
            Assert.DoesNotContain("not answering", r.Detail);
            Assert.Contains("lacerte-mcp login", r.Remediation);
            Assert.DoesNotContain("wscript", r.Remediation);
        }

        [Fact]
        public void Doctor_ServerCannotLoadLacertesDataComponent_IsRed_RestartWindows()
        {
            var body = "{\"ok\":false,\"checks\":[{\"name\":\"Lacerte data access\",\"status\":\"bad\",\"summary\":\"can't load in this server\",\"fix\":\"" + DataAccessProbe.RestartFix + "\"}]}";
            var r = DoctorCommand.ProbeAlwaysOnServerAnswer(InstallJson(), Path.Combine(_dir, "LacertMCP.vbs"), _ => HealthzAnswer.Parse(503, body));

            Assert.Equal(DoctorCommand.ProbeStatus.Fail, r!.Status);
            Assert.StartsWith("Restart Windows after installing the Lacerte SDK", r.Remediation);
        }

        [Fact]
        public void Doctor_ServerReady_Passes_AndNoServer_StillSaysNotAnswering()
        {
            Assert.Equal(DoctorCommand.ProbeStatus.Pass,
                DoctorCommand.ProbeAlwaysOnServerAnswer(InstallJson(), Path.Combine(_dir, "LacertMCP.vbs"), _ => HealthzAnswer.Parse(200, ReadyBody))!.Status);
            var down = DoctorCommand.ProbeAlwaysOnServerAnswer(InstallJson(), Path.Combine(_dir, "LacertMCP.vbs"), _ => HealthzAnswer.None());
            Assert.Contains("not answering", down!.Detail);
        }

        [Fact]
        public void Doctor_DataComponent_MissingDll_IsRed_RestartWindows()
        {
            var r = DoctorCommand.ProbeDataAccess(DataAccessProbe.TryCreate(2025, new[] { "ClientDataAccess.ClientDataAccess.2025" },
                _ => throw new FileNotFoundException("8007007e The specified module could not be found.")));
            Assert.Equal(DoctorCommand.ProbeStatus.Fail, r!.Status);
            Assert.StartsWith("Restart Windows after installing the Lacerte SDK", r.Remediation);

            Assert.Equal(DoctorCommand.ProbeStatus.Pass,
                DoctorCommand.ProbeDataAccess(DataAccessProbe.TryCreate(2025, new[] { "ClientDataAccess.ClientDataAccess.2025" }, _ => { }))!.Status);
            Assert.Null(DoctorCommand.ProbeDataAccess(DataAccessProbe.TryCreate(2025, Array.Empty<string>(), _ => { })));
        }

        // ---------------------------------------------------------------
        // login tells the running server to reconnect
        // ---------------------------------------------------------------

        [Fact]
        public void Login_TellsAServerThatIsNotSignedIn_ToConnect()
        {
            var asked = new List<int>();
            var output = new StringWriter();
            LoginCommand.TellServer(8767, (_, __) => HealthzAnswer.Parse(503, NotReadyBody), port => { asked.Add(port); return (true, true, "Connected to Lacerte (live mode)."); }, output);

            Assert.Equal(new[] { 8767 }, asked);
            Assert.Contains("The server is connected to Lacerte.", output.ToString());
        }

        [Fact]
        public void Login_LeavesASignedInServer_AndNoServer_Alone()
        {
            var output = new StringWriter();
            LoginCommand.TellServer(8767, (_, __) => HealthzAnswer.Parse(200, ReadyBody), _ => throw new InvalidOperationException("must not be asked"), output);
            LoginCommand.TellServer(8767, (_, __) => HealthzAnswer.None(), _ => throw new InvalidOperationException("must not be asked"), output);
            Assert.Equal(string.Empty, output.ToString());
        }

        [Fact]
        public void Login_WhenTheServerStillCannotConnect_SaysWhy()
        {
            var output = new StringWriter();
            LoginCommand.TellServer(8767, (_, __) => HealthzAnswer.Parse(503, NotReadyBody), _ => (true, false, "Lacerte did not grant access: NotSignedIn."), output);
            Assert.Contains("The server did not connect: Lacerte did not grant access: NotSignedIn.", output.ToString());
            Assert.Contains("http://localhost:8767/", output.ToString());
        }

        // ---------------------------------------------------------------
        // setup
        // ---------------------------------------------------------------

        private sealed class Scene
        {
            public List<string> Calls { get; } = new List<string>();
            public Queue<HealthzAnswer> Health { get; } = new Queue<HealthzAnswer>();
            public HealthzAnswer Last = HealthzAnswer.None();
            public DateTime Now = new DateTime(2026, 12, 9, 9, 0, 0, DateTimeKind.Utc);
            public bool HasAppId = true;
            public int SignInExit;
            public int ReadExit;
            public ServiceInfo? Service;

            public SetupCommand.Deps Deps()
            {
                return new SetupCommand.Deps
                {
                    HasAppId = () => HasAppId,
                    Register = (app, year) => { Calls.Add("register " + year.Year); return SignInExit; },
                    Login = (app, year) => { Calls.Add("login " + year.Year); return SignInExit; },
                    // Round 16 — login's read check (passes unless a test sets ReadExit).
                    ReadCheck = (year, o, e) => { Calls.Add("read " + year); return ReadExit; },
                    FindService = _ => Service,
                    StartService = _ => Calls.Add("start"),
                    Health = _ => { if (Health.Count > 0) Last = Health.Dequeue(); return Last; },
                    Reconnect = _ => { Calls.Add("reconnect"); return (true, true, "Connected to Lacerte (live mode)."); },
                    PatchLauncher = (path, year, dir) => new List<string>(),
                    Sleep = span => Now += span,
                    UtcNow = () => Now,
                };
            }
        }

        private InstallInfo Install() => new InstallInfo(InstallLayout.Release, _dir);

        private (int Exit, string Out, string Err) RunSetup(Scene scene)
        {
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            var exit = SetupCommand.Run("Operator Lacerte MCP", CliTaxYear.Explicit(2025), Install(), null, scene.Deps(), stdout, stderr);
            return (exit, stdout.ToString(), stderr.ToString());
        }

        [Fact]
        public void Setup_SignsIn_StartsTheServer_Reconnects_AndPrintsReady()
        {
            var scene = new Scene { Service = new ServiceInfo(Path.Combine(_dir, "LacertMCP.vbs"), 8767) };
            scene.Health.Enqueue(HealthzAnswer.None());                       // not running
            scene.Health.Enqueue(HealthzAnswer.None());                       // still starting
            scene.Health.Enqueue(HealthzAnswer.Parse(503, NotReadyBody));     // up, not signed in
            scene.Health.Enqueue(HealthzAnswer.Parse(503, NotReadyBody));
            scene.Health.Enqueue(HealthzAnswer.Parse(200, ReadyBody));

            var (exit, output, err) = RunSetup(scene);

            Assert.Equal(0, exit);
            Assert.Equal(new[] { "login 2025", "read 2025", "start", "reconnect" }, scene.Calls);
            Assert.Contains("Ready: the Lacerte MCP is signed in and answering, and lacerte-mcp commands can read Lacerte.", output);
            Assert.Equal(string.Empty, err);
        }

        [Fact]
        public void Setup_FirstTime_Registers_InsteadOfLoggingIn()
        {
            var scene = new Scene { Service = new ServiceInfo(Path.Combine(_dir, "LacertMCP.vbs"), 8767), HasAppId = false };
            scene.Health.Enqueue(HealthzAnswer.Parse(200, ReadyBody));

            var (exit, _, _) = RunSetup(scene);

            Assert.Equal(0, exit);
            Assert.Equal(new[] { "register 2025", "read 2025" }, scene.Calls);   // already ready: nothing to start or reconnect
        }

        [Fact]
        public void Setup_Round16_ServerReadyButTheCliCantRead_NoReady_Exit4()
        {
            // Office PC, Run 20: step 3 said "CLI sign-in: Not signed in" and setup still printed "Ready".
            var scene = new Scene { Service = new ServiceInfo(Path.Combine(_dir, "LacertMCP.vbs"), 8767), ReadExit = 4 };
            scene.Health.Enqueue(HealthzAnswer.Parse(200, ReadyBody));

            var (exit, output, err) = RunSetup(scene);

            Assert.Equal(4, exit);
            Assert.Equal(new[] { "login 2025", "read 2025" }, scene.Calls);   // the server's steps still ran
            Assert.DoesNotContain("Ready:", output);
            Assert.Contains("Not ready: the server is signed in and answering", err);
            Assert.Contains("lacerte-mcp commands can't read Lacerte yet", err);
        }

        [Fact]
        public void Setup_Round16_NoServer_TheCliCantRead_Exit4()
        {
            var scene = new Scene { Service = null, ReadExit = 4 };

            var (exit, _, err) = RunSetup(scene);

            Assert.Equal(4, exit);
            Assert.Contains("lacerte-mcp commands can't read Lacerte yet", err);
        }

        [Fact]
        public void Setup_SignInFails_StopsThere_WithItsExitCode()
        {
            var scene = new Scene { Service = new ServiceInfo(Path.Combine(_dir, "LacertMCP.vbs"), 8767), SignInExit = 2 };

            var (exit, _, err) = RunSetup(scene);

            Assert.Equal(2, exit);
            Assert.Equal(new[] { "login 2025" }, scene.Calls);
            Assert.Contains("Not ready: the Lacerte sign-in did not complete", err);
        }

        [Fact]
        public void Setup_ServerNeverBecomesReady_SaysWhichCheckFails_Exit1()
        {
            var scene = new Scene { Service = new ServiceInfo(Path.Combine(_dir, "LacertMCP.vbs"), 8767) };
            scene.Health.Enqueue(HealthzAnswer.Parse(503, NotReadyBody));   // and it stays that way

            var (exit, output, err) = RunSetup(scene);

            Assert.Equal(1, exit);
            Assert.DoesNotContain("Ready:", output);
            Assert.Contains("Not ready: the server is running, but: Lacerte sign-in: No live Intuit sign-in", err);
            Assert.Contains("lacerte-mcp login", err);
        }

        [Fact]
        public void Setup_ServerNeverStarts_PointsAtDoctor_Exit1()
        {
            var scene = new Scene { Service = new ServiceInfo(Path.Combine(_dir, "LacertMCP.vbs"), 8767) };

            var (exit, _, err) = RunSetup(scene);

            Assert.Equal(1, exit);
            Assert.Contains("start", scene.Calls);
            Assert.Contains("did not answer on http://localhost:8767/healthz", err);
            Assert.Contains("lacerte-mcp doctor", err);
        }

        [Fact]
        public void Setup_NoAlwaysOnServer_SignsIn_AndSaysThereIsNothingToStart()
        {
            var scene = new Scene { Service = null };

            var (exit, output, _) = RunSetup(scene);

            Assert.Equal(0, exit);
            Assert.Equal(new[] { "login 2025", "read 2025" }, scene.Calls);
            Assert.Contains("No always-on server is installed", output);
            Assert.DoesNotContain("Ready:", output);
        }

        // ---------------------------------------------------------------
        // Startup launcher written by an older installer
        // ---------------------------------------------------------------

        private const string OldLauncher =
            "' Lacerte MCP launcher, added by install-http.ps1.\r\n" +
            "Set sh = CreateObject(\"WScript.Shell\")\r\n" +
            "Set env = sh.Environment(\"PROCESS\")\r\n" +
            "env(\"LACERTE_LIVE\") = \"1\"\r\n" +
            "env(\"LACERTE_HTTP_PORT\") = \"8767\"\r\n" +
            "env(\"LACERTE_DATA_ROOT\") = \"C:\\Lacerte\"\r\n" +
            "fastExits = 0\r\n" +
            "Do\r\n" +
            "  sh.Run \"\"\"C:\\Users\\op\\AppData\\Local\\LacertMCP\\server\\LacertMCP.Server.exe\"\" --http\", 0, True\r\n" +
            "Loop\r\n";

        [Fact]
        public void Launcher_FromAnOlderInstaller_GetsTheTaxYear_AndAWorkingDirectory()
        {
            var patched = LacertMCP.Server.Startup.LauncherPatch.Apply(OldLauncher, 2025, @"C:\Users\op\AppData\Local\LacertMCP", out var changes);

            Assert.Equal(2, changes.Count);
            var lines = patched.Split(new[] { "\r\n" }, StringSplitOptions.None);
            Assert.Equal("sh.CurrentDirectory = \"C:\\Users\\op\\AppData\\Local\\LacertMCP\"", lines[3]);
            Assert.Contains("env(\"LACERTE_DEFAULT_TAX_YEAR\") = \"2025\"", lines);
            Assert.True(Array.IndexOf(lines, "env(\"LACERTE_DEFAULT_TAX_YEAR\") = \"2025\"") < Array.IndexOf(lines, "fastExits = 0"));
            Assert.Equal("2025", LacertMCP.Server.Startup.LauncherPatch.EnvValues(patched)["LACERTE_DEFAULT_TAX_YEAR"]);
            Assert.Equal(@"C:\Lacerte", LacertMCP.Server.Startup.LauncherPatch.EnvValues(patched)["LACERTE_DATA_ROOT"]);

            // A second pass has nothing left to add.
            Assert.Equal(patched, LacertMCP.Server.Startup.LauncherPatch.Apply(patched, 2025, @"C:\Users\op\AppData\Local\LacertMCP", out var again));
            Assert.Empty(again);
        }

        [Fact]
        public void Launcher_AYearSomeoneSet_IsNeverChanged_AndSimulationGetsNoYear()
        {
            var pinned = OldLauncher.Replace("fastExits = 0", "env(\"LACERTE_DEFAULT_TAX_YEAR\") = \"2024\"\r\nfastExits = 0");
            var patched = LacertMCP.Server.Startup.LauncherPatch.Apply(pinned, 2025, null, out var changes);
            Assert.Empty(changes);
            Assert.Equal(pinned, patched);

            var sim = OldLauncher.Replace("env(\"LACERTE_LIVE\") = \"1\"", "env(\"LACERTE_SIMULATION\") = \"1\"");
            LacertMCP.Server.Startup.LauncherPatch.Apply(sim, 2025, null, out var simChanges);
            Assert.Empty(simChanges);
        }

        [Fact]
        public void Launcher_ThatIsNotOurs_IsLeftAlone()
        {
            const string other = "MsgBox \"hello\"\r\n";
            Assert.Equal(other, LacertMCP.Server.Startup.LauncherPatch.Apply(other, 2025, @"C:\x", out var changes));
            Assert.Empty(changes);
        }

        [Fact]
        public void Launcher_File_StaysUtf16_AndAMissingFileIsNotAnError()
        {
            var path = Path.Combine(_dir, "LacertMCP.vbs");
            File.WriteAllText(path, OldLauncher, Encoding.Unicode);

            var changes = LacertMCP.Server.Startup.LauncherPatch.ApplyToFile(path, 2025, _dir, out var error);

            Assert.Null(error);
            Assert.Equal(2, changes.Count);
            var bytes = File.ReadAllBytes(path);
            Assert.Equal(new byte[] { 0xFF, 0xFE }, bytes.Take(2).ToArray());   // UTF-16 LE BOM: Windows Script Host reads it
            Assert.Contains("LACERTE_DEFAULT_TAX_YEAR", File.ReadAllText(path));
            // The updater still recognises it as this install's launcher.
            Assert.Equal(8767, LauncherService.Parse(path, File.ReadAllText(path), @"C:\Users\op\AppData\Local\LacertMCP\server")!.Port);

            Assert.Empty(LacertMCP.Server.Startup.LauncherPatch.ApplyToFile(Path.Combine(_dir, "missing.vbs"), 2025, _dir, out var missing));
            Assert.NotNull(missing);
        }

        [Fact]
        public void Installer_WritesTheWorkingDirectory_AndPointsAtSetup()
        {
            var script = File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "install-http.ps1"));
            Assert.Contains("sh.CurrentDirectory = \"$installDir\"", script);
            Assert.Contains("' setup\"", script.Replace("$cliExe", string.Empty));
        }

        private static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LacertMCP.sln"))) dir = dir.Parent;
            Assert.NotNull(dir);
            return dir!.FullName;
        }
    }
}
