using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LacertMCP.Cli.Commands;
using LacertMCP.Cli.Storage;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Session;
using LacertMCP.Server.Startup;
using LacertMCP.Tests.Session;
using Xunit;

namespace LacertMCP.Tests.Cli
{
    /// <summary>
    /// <c>lacerte-mcp register</c> / <c>login</c> and the server's startup sign-in ask
    /// Lacerte for the SAME tax year, a failure names the year that was asked for, and
    /// <c>install-http.ps1</c> writes that year into the Startup launcher.
    /// </summary>
    [Collection(CliCollection.Name)]
    public sealed class SignInTaxYearTests : IDisposable
    {
        private static readonly DateTime Dec2026 = new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc);
        private readonly string _temp;
        private readonly string _root;
        private readonly string? _originalAppData;
        private readonly string? _originalForceFlag;

        public SignInTaxYearTests()
        {
            _originalAppData = Environment.GetEnvironmentVariable("APPDATA");
            _originalForceFlag = Environment.GetEnvironmentVariable("LACERTE_MCP_FORCE_FILE_STORE");
            _temp = Path.Combine(Path.GetTempPath(), "lacerte-mcp-signin-year-" + Guid.NewGuid().ToString("N"));
            _root = Path.Combine(_temp, "Lacerte");
            Directory.CreateDirectory(_root);
            Environment.SetEnvironmentVariable("APPDATA", _temp);
            Environment.SetEnvironmentVariable("LACERTE_MCP_FORCE_FILE_STORE", "1");

            // The office PC's layout: TY24 + TY25 installed, next year's data folders only.
            foreach (var p in new[] { @"24tax\OPTION24", @"25tax\OPTION25", @"25tax\Setup25", @"25taxpln\OPTION25", @"26TAX\CData", @"26TAX\SData" })
            {
                Directory.CreateDirectory(Path.Combine(_root, p));
            }
        }

        public void Dispose()
        {
            StartupRegistration.ResetForTest();
            try { AppIdStore.Reset(); } catch { /* best-effort */ }
            Environment.SetEnvironmentVariable("APPDATA", _originalAppData);
            Environment.SetEnvironmentVariable("LACERTE_MCP_FORCE_FILE_STORE", _originalForceFlag);
            try { if (Directory.Exists(_temp)) Directory.Delete(_temp, recursive: true); } catch { }
        }

        private static bool OnWindows => Environment.OSVersion.Platform == PlatformID.Win32NT;

        private static (int Exit, string Stdout, string Stderr) Capture(Func<int> action)
        {
            var originalOut = Console.Out;
            var originalErr = Console.Error;
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            try
            {
                Console.SetOut(stdout);
                Console.SetError(stderr);
                return (action(), stdout.ToString(), stderr.ToString());
            }
            finally
            {
                Console.SetOut(originalOut);
                Console.SetError(originalErr);
            }
        }

        private Func<string, string?> Env(string? year = null, string? dataRoot = null)
            => name => name == TaxYearDefault.EnvVar ? year : name == TaxYearDefault.DataRootEnvVar ? dataRoot : null;

        private string InstallJson(string body)
        {
            var path = Path.Combine(_temp, "install.json");
            File.WriteAllText(path, body);
            return path;
        }

        private static string Json(string path) => path.Replace("\\", "\\\\");

        // ---------------------------------------------------------------
        // Which year the CLI picks
        // ---------------------------------------------------------------

        [Fact]
        public void Cli_TypedYearWins()
        {
            var c = CliTaxYear.Resolve(2024, Env(year: "2026", dataRoot: _root), null, Dec2026);
            Assert.Equal(new[] { 2024 }, c.Candidates);
            Assert.Equal("--tax-year", c.Source);
        }

        [Fact]
        public void Cli_NoYearAnywhere_NewestInstalledLacerteYear()
        {
            var c = CliTaxYear.Resolve(null, Env(dataRoot: _root), null, Dec2026);
            Assert.Equal(2025, c.Year);   // not 2026: 26TAX holds data folders only
            Assert.Equal(new[] { 2025, 2024 }, c.Candidates);
        }

        [Fact]
        public void Cli_ReadsTheAlwaysOnServersYearFromInstallJson()
        {
            // A console doesn't share the Startup launcher's environment; install.json carries the same settings.
            var path = InstallJson("{ \"dataRoot\": \"" + Json(_root) + "\", \"port\": 8767, \"defaultTaxYear\": 2024, \"defaultTaxYearPinned\": true }");
            var c = CliTaxYear.Resolve(null, Env(), path, Dec2026);

            Assert.Equal(new[] { 2024 }, c.Candidates);
            Assert.True(c.IsExplicit);
            Assert.Contains("install.json", c.Source);
        }

        [Fact]
        public void Cli_InstallJsonWithoutAYear_UsesItsDataRootForDetection()
        {
            var path = InstallJson("{ \"dataRoot\": \"" + Json(_root) + "\", \"port\": 8767, \"defaultTaxYear\": null }");
            Assert.Equal(2025, CliTaxYear.Resolve(null, Env(), path, Dec2026).Year);
        }

        [Fact]
        public void Cli_ThisConsolesEnvironmentBeatsInstallJson()
        {
            var path = InstallJson("{ \"dataRoot\": \"" + Json(_root) + "\", \"defaultTaxYear\": 2024 }");
            var c = CliTaxYear.Resolve(null, Env(year: "2025"), path, Dec2026);
            Assert.Equal(2025, c.Year);
            Assert.Equal(TaxYearDefault.EnvVar, c.Source);
        }

        [Fact]
        public void Cli_UnreadableInstallJson_IsTheSameAsNone()
        {
            var path = InstallJson("{ not json");
            Assert.Equal(2025, CliTaxYear.Resolve(null, Env(dataRoot: _root), path, Dec2026).Year);
        }

        // ---------------------------------------------------------------
        // register / login output
        // ---------------------------------------------------------------

        [Fact]
        public void Register_DetectedYearNotSetUp_MovesToTheNextAndSaysWhichYearSignedIn()
        {
            if (!OnWindows) return; // the ceremony only runs on Windows
            var choice = new TaxYearChoice(new[] { 2026, 2025 }, false, "the Lacerte years installed under C:\\Lacerte, newest first");
            var asked = new List<int>();
            var r = Capture(() => RegisterCommand.Run("Test App", choice, reset: true, (_, _, y) =>
            {
                asked.Add(y);
                return y == 2026 ? StatusCodes.LacerteTaxSetupRequired : StatusCodes.AccessGranted;
            }));

            Assert.Equal(0, r.Exit);
            Assert.Equal(new[] { 2026, 2025 }, asked);
            Assert.Contains("Signed in for tax year 2025", r.Stdout);
            Assert.Contains("2026 is not set up", r.Stdout);
        }

        [Fact]
        public void Register_SetupRequired_NamesTheYearItTried()
        {
            if (!OnWindows) return;
            var r = Capture(() => RegisterCommand.Run("Test App", 2026, reset: true, (_, _, _) => StatusCodes.LacerteTaxSetupRequired));

            Assert.Equal(1, r.Exit);
            Assert.Contains("LacerteTaxSetupRequired", r.Stderr);
            Assert.Contains("Tried tax year 2026 (--tax-year).", r.Stderr);
        }

        [Fact]
        public void Register_PrintsTheYearAndWhereItCameFrom()
        {
            var choice = CliTaxYear.Resolve(null, Env(dataRoot: _root), null, Dec2026);
            var r = Capture(() => RegisterCommand.Run("Test App", choice, reset: true, (_, _, _) => StatusCodes.AccessGranted));

            Assert.Equal(0, r.Exit);
            Assert.Contains("TaxYear: 2025 (the Lacerte years installed under " + _root, r.Stdout);
        }

        [Fact]
        public void Login_SetupRequired_NamesEveryYearItTried()
        {
            if (!OnWindows) return;
            AppIdStore.Set(Guid.NewGuid());
            var choice = new TaxYearChoice(new[] { 2026, 2025 }, false, "the Lacerte years installed under C:\\Lacerte, newest first");
            var r = Capture(() => LoginCommand.Run("Test App", choice, (_, _, _) => StatusCodes.LacerteTaxSetupRequired));

            Assert.Equal(1, r.Exit);
            Assert.Contains("Tried tax years 2026, then 2025 (", r.Stderr);
        }

        // ---------------------------------------------------------------
        // The server signs in for the same year
        // ---------------------------------------------------------------

        private sealed class YearBridge : Server.Bridge.ILacerteBridge
        {
            private readonly DetailTestBridge _inner = new DetailTestBridge();
            public List<int> Asked { get; } = new List<int>();
            public Func<int, int> Answer { get; set; } = _ => StatusCodes.AccessGranted;

            public int Register(string appName, string appId, int taxYear) { Asked.Add(taxYear); return Answer(taxYear); }
            public void Dispose() { }
            public IReadOnlyList<IReadOnlyDictionary<string, object?>> ListClients(string dataPath, int year, char module) => _inner.ListClients(dataPath, year, module);
            public IReadOnlyDictionary<string, object?>? ReadClient(string dataPath, int year, char module, string clientNumber) => _inner.ReadClient(dataPath, year, module, clientNumber);
            public IReadOnlyList<IReadOnlyDictionary<string, object?>> ReadTable(string dataPath, int year, char module, int table, string? clientNumber = null, string? stateAbbrev = null) => _inner.ReadTable(dataPath, year, module, table, clientNumber, stateAbbrev);
            public bool CanUseNewApis(string appId, int year, char module) => true;
            public int WriteField(string appId, string dataPath, int year, char module, int table, int rowNum, string field, object? value) => StatusCodes.Success;
            public int UpdateTaxReturn(string appId, string dataPath, int year, char module, int table, string clientNumber, string field, object? value, int? subClientId, string? stateAbbrev) => StatusCodes.Success;
            public int WriteDetail(string appId, string dataPath, int year, char module, string clientNumber, DetailRow row, int? replaceIndex) => StatusCodes.Success;
            public Server.Bridge.BridgeCreateClientResult CreateClient(string appId, string dataPath, int year, char module, string clientId, string taxType, string? firstName, string? lastName, string? emailId)
                => new Server.Bridge.BridgeCreateClientResult(StatusCodes.Success, clientId);
        }

        private LacerteSessionManager LiveServer(YearBridge bridge, string? envYear = null)
        {
            AppIdStore.Set(Guid.NewGuid());
            var env = new Dictionary<string, string?> { [TaxYearDefault.DataRootEnvVar] = _root };
            if (envYear != null) env[TaxYearDefault.EnvVar] = envYear;
            var ctor = typeof(LacerteSessionManager).GetConstructor(
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null,
                new[] { typeof(Server.Bridge.ILacerteBridge), typeof(IDictionary<string, string?>) }, null);
            return (LacerteSessionManager)ctor!.Invoke(new object?[] { bridge, env });
        }

        [Fact]
        public async Task Server_NoYearConfigured_AsksForTheYearTheCliAsksFor()
        {
            var bridge = new YearBridge();
            using var mgr = LiveServer(bridge);

            var status = await mgr.Register(CancellationToken.None);

            Assert.Equal(StatusCodes.AccessGranted, status);
            var cliYear = CliTaxYear.Resolve(null, Env(dataRoot: _root), null, DateTime.UtcNow).Year;
            Assert.Equal(2025, cliYear);
            Assert.Equal(new[] { cliYear }, bridge.Asked);
            Assert.Equal(2025, mgr.LastSignIn!.Year);
        }

        [Fact]
        public async Task Server_DetectedYearNotSetUp_TriesTheNextInstalledYear()
        {
            var bridge = new YearBridge { Answer = y => y == 2025 ? StatusCodes.LacerteTaxSetupRequired : StatusCodes.AccessGranted };
            using var mgr = LiveServer(bridge);

            var status = await mgr.Register(CancellationToken.None);

            Assert.Equal(StatusCodes.AccessGranted, status);
            Assert.Equal(new[] { 2025, 2024 }, bridge.Asked);
            Assert.True(mgr.IsRegistered);
            Assert.Equal(2024, mgr.LastSignIn!.Year);
        }

        [Fact]
        public async Task Server_ConfiguredYear_IsAskedOnce_AndTheFailureNamesIt()
        {
            var bridge = new YearBridge { Answer = _ => StatusCodes.LacerteTaxSetupRequired };
            using var mgr = LiveServer(bridge, envYear: "2026");

            var ok = await StartupRegistration.TryRegisterAsync(mgr, null, CancellationToken.None);

            Assert.False(ok);
            Assert.Equal(new[] { 2026 }, bridge.Asked);
            Assert.Equal("Tried tax year 2026 (LACERTE_DEFAULT_TAX_YEAR).", mgr.LastSignIn!.TriedNote);
            Assert.False(mgr.IsRegistered);
        }

        [Fact]
        public async Task Server_SessionContextYear_WinsOverEverything()
        {
            var bridge = new YearBridge();
            using var mgr = LiveServer(bridge, envYear: "2025");
            mgr.SetRegisteredForTest(true);
            mgr.SetContext(Path.Combine(_root, "24tax", "IDATA"), 2024, 'I');

            await mgr.Register(CancellationToken.None);

            Assert.Equal(new[] { 2024 }, bridge.Asked);
        }

        // ---------------------------------------------------------------
        // A sign-in the SDK never answers (first real-data run: no live
        // Intuit ticket, hidden server, Register blocked for ever)
        // ---------------------------------------------------------------

        private static async Task WaitForAsync(Func<bool> condition)
        {
            for (int i = 0; i < 400 && !condition(); i++) await Task.Delay(25);
            Assert.True(condition(), "condition not met within 10 s");
        }

        [Fact]
        public async Task Server_SignInThatNeverAnswers_IsGivenUpOn_AndSaysRunLogin()
        {
            StartupRegistration.ResetForTest();
            StartupRegistration.RegisterTimeout = TimeSpan.FromMilliseconds(200);
            using var release = new ManualResetEventSlim(false);
            var bridge = new YearBridge { Answer = _ => { release.Wait(TimeSpan.FromSeconds(30)); return StatusCodes.AccessGranted; } };
            using var mgr = LiveServer(bridge);
            var reports = new List<StartupRegistration.Report>();
            Action<StartupRegistration.Report> onReport = r => { lock (reports) reports.Add(r); };
            StartupRegistration.Reported += onReport;
            try
            {
                var ok = await StartupRegistration.TryRegisterAsync(mgr, null, CancellationToken.None);

                Assert.False(ok);
                Assert.True(StartupRegistration.LastTimedOut);
                Assert.Contains("No live Intuit sign-in: run `lacerte-mcp login`", StartupRegistration.LastResult);
                Assert.Null(StartupRegistration.InProgressSince);
                Assert.Equal(1, StartupRegistration.StuckCalls);
                Assert.False(mgr.IsRegistered);
                lock (reports) Assert.True(Assert.Single(reports).TimedOut);

                // The call answers after all (someone signed in): the session is signed in by it.
                release.Set();
                await WaitForAsync(() => StartupRegistration.StuckCalls == 0);
                await WaitForAsync(() => mgr.IsRegistered);
                Assert.False(StartupRegistration.LastTimedOut);
                Assert.StartsWith("Connected to Lacerte", StartupRegistration.LastResult);
                lock (reports) Assert.Contains(reports, r => r.Ok && r.Source == "late");
            }
            finally
            {
                StartupRegistration.Reported -= onReport;
                release.Set();
            }
        }

        [Fact]
        public async Task Server_Reconnect_DoesNotShareAHungSignIn_ItStartsANewOne()
        {
            StartupRegistration.ResetForTest();
            StartupRegistration.RegisterTimeout = TimeSpan.FromSeconds(30);
            using var release = new ManualResetEventSlim(false);
            int calls = 0;
            var bridge = new YearBridge
            {
                // The startup call hangs; a later one (after `lacerte-mcp login`) is answered.
                Answer = _ =>
                {
                    if (Interlocked.Increment(ref calls) == 1) release.Wait(TimeSpan.FromSeconds(30));
                    return StatusCodes.AccessGranted;
                },
            };
            using var mgr = LiveServer(bridge);
            try
            {
                var startup = StartupRegistration.TryRegisterAsync(mgr, null, CancellationToken.None);
                await WaitForAsync(() => Volatile.Read(ref calls) == 1);

                // Not fresh: shares the attempt that is running.
                Assert.Same(startup, StartupRegistration.TryRegisterAsync(mgr, null, CancellationToken.None));

                var reconnect = StartupRegistration.TryRegisterAsync(mgr, null, CancellationToken.None, source: "reconnect", fresh: true);
                Assert.True(await reconnect);
                Assert.False(await startup);
                Assert.True(mgr.IsRegistered);
                Assert.False(StartupRegistration.LastTimedOut);
                Assert.Equal(2, Volatile.Read(ref calls));
            }
            finally
            {
                release.Set();
            }
        }

        [Fact]
        public async Task Server_AfterThreeUnansweredSignIns_StartsNoMore()
        {
            StartupRegistration.ResetForTest();
            StartupRegistration.RegisterTimeout = TimeSpan.FromMilliseconds(100);
            using var release = new ManualResetEventSlim(false);
            int calls = 0;
            var bridge = new YearBridge { Answer = _ => { Interlocked.Increment(ref calls); release.Wait(TimeSpan.FromSeconds(30)); return StatusCodes.NotSignedIn; } };
            using var mgr = LiveServer(bridge);
            try
            {
                for (int i = 0; i < StartupRegistration.MaxStuckCalls; i++)
                {
                    Assert.False(await StartupRegistration.TryRegisterAsync(mgr, null, CancellationToken.None));
                }
                Assert.Equal(StartupRegistration.MaxStuckCalls, StartupRegistration.StuckCalls);

                Assert.False(await StartupRegistration.TryRegisterAsync(mgr, null, CancellationToken.None));

                Assert.Equal(StartupRegistration.MaxStuckCalls, Volatile.Read(ref calls));
                Assert.Contains("no new one was started", StartupRegistration.LastResult);
                Assert.Contains("lacerte-mcp login", StartupRegistration.LastResult);
            }
            finally
            {
                release.Set();
                await WaitForAsync(() => StartupRegistration.StuckCalls == 0);
            }
        }

        [Theory]
        [InlineData(null, 60)]
        [InlineData("", 60)]
        [InlineData("90", 90)]
        [InlineData("5", 60)]      // too short to be a sign-in
        [InlineData("9999", 60)]
        [InlineData("soon", 60)]
        public void SignInTimeout_ComesFromTheEnvironment_WithinSaneLimits(string? raw, int seconds)
            => Assert.Equal(TimeSpan.FromSeconds(seconds), StartupRegistration.ReadTimeout(raw));

        // ---------------------------------------------------------------
        // default-year, doctor, installer
        // ---------------------------------------------------------------

        [Fact]
        public void DefaultYear_Installed_PrintsOnlyTheNewestInstalledYear()
        {
            var w = new StringWriter();
            Assert.Equal(0, DefaultYearCommand.Run(_root, installedOnly: true, w));
            Assert.Equal("2025", w.ToString().Trim());
        }

        [Fact]
        public void DefaultYear_Installed_NothingFound_PrintsNothing_Exit1()
        {
            var empty = Path.Combine(_temp, "empty");
            Directory.CreateDirectory(empty);
            var w = new StringWriter();
            Assert.Equal(1, DefaultYearCommand.Run(empty, installedOnly: true, w));
            Assert.Equal(string.Empty, w.ToString());
        }

        [Fact]
        public void Doctor_ShowsTheSignInYearAndItsSource()
        {
            var r = DoctorCommand.ProbeSignInTaxYear(Env(dataRoot: _root), null, Dec2026);
            Assert.NotNull(r);
            Assert.Equal(DoctorCommand.ProbeStatus.Pass, r!.Status);
            Assert.StartsWith("2025 (", r.Detail);
        }

        [Fact]
        public void Doctor_WarnsWhenTheConfiguredYearIsNotInstalled()
        {
            var path = InstallJson("{ \"dataRoot\": \"" + Json(_root) + "\", \"defaultTaxYear\": 2026, \"defaultTaxYearPinned\": true }");
            var r = DoctorCommand.ProbeSignInTaxYear(Env(), path, Dec2026);

            Assert.Equal(DoctorCommand.ProbeStatus.Warn, r!.Status);
            Assert.Contains("Lacerte 2026 is not installed", r.Detail);
            Assert.Contains("-DefaultTaxYear 2025", r.Remediation);
        }

        [Fact]
        public void Doctor_NotesANewerInstalledLacerte()
        {
            var path = InstallJson("{ \"dataRoot\": \"" + Json(_root) + "\", \"defaultTaxYear\": 2024 }");
            var r = DoctorCommand.ProbeSignInTaxYear(Env(), path, Dec2026);

            Assert.Equal(DoctorCommand.ProbeStatus.Pass, r!.Status);
            Assert.Contains("a newer Lacerte (2025) is installed", r.Detail);
        }

        [Fact]
        public void Doctor_NothingConfiguredAndNothingInstalled_NoRow()
        {
            var empty = Path.Combine(_temp, "empty");
            Directory.CreateDirectory(empty);
            Assert.Null(DoctorCommand.ProbeSignInTaxYear(Env(dataRoot: empty), null, Dec2026));
        }

        [Fact]
        public void Installer_WritesTheSignInYearIntoTheLauncher_AndRemembersIt()
        {
            string? script = null;
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            {
                var candidate = Path.Combine(d.FullName, "scripts", "install-http.ps1");
                if (File.Exists(candidate)) { script = File.ReadAllText(candidate); break; }
            }
            Assert.NotNull(script);
            Assert.Contains("env(\"\"LACERTE_DEFAULT_TAX_YEAR\"\") = \"\"$taxYear\"\"", script);
            Assert.Contains("[int]$DefaultTaxYear = 0", script);
            // the same lookup the CLI and server use, not a second copy of the rule
            Assert.Contains("@('default-year', '--installed', '--data-root', $DataRoot)", script);
            Assert.Contains("defaultTaxYear = $taxYear; defaultTaxYearPinned = [bool]$taxYearPinned", script);
        }
    }
}
