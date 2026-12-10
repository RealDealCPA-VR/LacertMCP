using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LacertMCP.Cli.Commands;
using LacertMCP.Cli.Update;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Session;
using LacertMCP.Server.Startup;
using LacertMCP.Server.Tools;
using LacertMCP.Server.Web;
using Xunit;

namespace LacertMCP.Tests.Session
{
    /// <summary>
    /// Round 5: Lacerte's data on a network share. On the first real-data PC
    /// Lacerte kept its data under B:\ (a mapped drive to a file-server share),
    /// while the MCP read a stale local copy in C:\Lacerte. These tests use made-up
    /// share and folder names, never real client data.
    /// </summary>
    public sealed class NetworkDataRootTests : IDisposable
    {
        private const string Share = @"\\FileSrv\Office Files";
        private static string? MapB(char letter) => letter == 'B' ? Share : null;
        private static string? NoMaps(char letter) => null;

        private readonly string _tmp = Path.Combine(Path.GetTempPath(), "lacertmcp-r5-" + Guid.NewGuid().ToString("N"));

        public NetworkDataRootTests() => Directory.CreateDirectory(_tmp);

        public void Dispose()
        {
            try { Directory.Delete(_tmp, true); } catch (Exception) { /* best effort */ }
        }

        private string Dir(params string[] parts)
        {
            var p = Path.Combine(new[] { _tmp }.Concat(parts).ToArray());
            Directory.CreateDirectory(p);
            return p;
        }

        private static void WriteCp1252(string path, string text)
            => File.WriteAllBytes(path, Encoding.GetEncoding(1252).GetBytes(text.Replace("\n", "\r\n")));

        // -----------------------------------------------------------------
        // NetworkPaths
        // -----------------------------------------------------------------

        [Fact]
        public void ToUnc_ReplacesAMappedDriveAndLeavesEverythingElse()
        {
            Assert.Equal(Share + @"\Lacerte\25TAX\IDATA", NetworkPaths.ToUnc(@"B:\Lacerte\25TAX\IDATA", MapB));
            Assert.Equal(Share, NetworkPaths.ToUnc(@"B:\", MapB));
            Assert.Equal(@"C:\Lacerte\25TAX\IDATA", NetworkPaths.ToUnc(@"C:\Lacerte\25TAX\IDATA", MapB));
            Assert.Equal(@"B:relative", NetworkPaths.ToUnc(@"B:relative", MapB));
            Assert.Equal(Share + @"\x", NetworkPaths.ToUnc(Share + @"\x", MapB));
        }

        [Fact]
        public void IsUnder_ComparesTheUncFormsCaseInsensitively()
        {
            Assert.True(NetworkPaths.IsUnder(@"B:\Lacerte\25TAX\IDATA", Share + @"\lacerte", MapB));
            Assert.True(NetworkPaths.IsUnder(Share + @"\Lacerte", @"B:\Lacerte\", MapB));
            Assert.False(NetworkPaths.IsUnder(Share + @"\Lacerte2\25TAX", Share + @"\Lacerte", MapB));
            Assert.False(NetworkPaths.IsUnder(@"C:\Lacerte\25TAX\IDATA", Share + @"\Lacerte", MapB));
        }

        // -----------------------------------------------------------------
        // LacerteDataPaths.Scan: Lacerte's own settings
        // -----------------------------------------------------------------

        private string OfficeProgramRoot()
        {
            // C:\Lacerte\25tax\OPTION25: two users' option files and OPMaster, naming the share by drive letter.
            var program = Dir("program");
            var option = Dir("program", "25tax", "OPTION25");
            WriteCp1252(Path.Combine(option, "OPT001.w5"), "[IND]\n1=B:\\Lacerte\\25TAX\\IDATA\n2=other\n[PAR]\n1=B:\\Lacerte\\25TAX\\PDATA\n[GEN]\n1=C:\\NotAModule\n");
            WriteCp1252(Path.Combine(option, "OPT002.w5"), "[IND]\n1=B:\\Lacerte\\25TAX\\IDATA\n");
            WriteCp1252(Path.Combine(option, "OPMaster.w5"), "[IND]\n1=B:\\Lacerte\\25TAX\\IDATA\n");
            // A different year's file in the same folder is not 2025's.
            WriteCp1252(Path.Combine(option, "OPT001.w4"), "[IND]\n1=B:\\Lacerte\\24TAX\\IDATA\n");
            return program;
        }

        [Fact]
        public void Scan_ReadsOptionFilesAndTranslatesTheMappedDrive()
        {
            var scan = LacerteDataPaths.Scan(new[] { OfficeProgramRoot() }, null, MapB);

            Assert.True(scan.Found);
            Assert.Equal(new[] { 2025 }, scan.Years);
            var ind = Assert.Single(scan.Paths, p => p.Module == 'I');
            Assert.Equal(Share + @"\Lacerte\25TAX\IDATA", ind.Effective);
            Assert.Equal(@"B:\Lacerte\25TAX\IDATA", ind.Configured);
            Assert.Equal(3, ind.Sources.Count);
            Assert.Contains(ind.Sources, s => s.EndsWith("OPT001.w5 [IND] 1", StringComparison.Ordinal));
            Assert.Equal(Share + @"\Lacerte", ind.Root);
            Assert.Single(scan.Paths, p => p.Module == 'P');
            Assert.DoesNotContain(scan.Paths, p => p.Configured.Contains("NotAModule"));
        }

        [Fact]
        public void Scan_FollowsNetDirToTheSharedOptionFolder_AndReadsTheUserIni()
        {
            var program = Dir("program");
            var system = Dir("system");
            File.WriteAllText(Path.Combine(Dir("program", "25tax"), "NetDir.w5"), system + "\r\n");
            WriteCp1252(Path.Combine(Dir("system", "25tax", "OPTION25"), "OPT003.w5"), "[COR]\n1=" + Share + "\\Lacerte\\25TAX\\CDATA\n");
            var ini = Dir("appdata");
            WriteCp1252(Path.Combine(ini, "w25tax.ini"), "[Paths]\nLastClientFolder=" + Share + "\\Lacerte\\25TAX\\SDATA\\\n");

            var scan = LacerteDataPaths.Scan(new[] { program }, ini, NoMaps);

            Assert.Contains(scan.Paths, p => p.Module == 'C' && p.Effective == Share + @"\Lacerte\25TAX\CDATA");
            Assert.Contains(scan.Paths, p => p.Module == 'S' && p.Effective == Share + @"\Lacerte\25TAX\SDATA");
            Assert.Contains(scan.FilesRead, f => f.EndsWith("NetDir.w5", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void Scan_NothingThere_IsNotFound_AndSaysWhereItLooked()
        {
            var scan = LacerteDataPaths.Scan(new[] { Path.Combine(_tmp, "nope") }, null, NoMaps);
            Assert.False(scan.Found);
            Assert.NotEmpty(scan.LookedIn);
        }

        // -----------------------------------------------------------------
        // LacerteDataPaths.Judge / RootFromLacerte
        // -----------------------------------------------------------------

        [Fact]
        public void Judge_StaleLocalCopy_IsBad_AndSaysWhichCopyIsOlder()
        {
            var scan = LacerteDataPaths.Scan(new[] { OfficeProgramRoot() }, null, MapB);
            var old = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
            var live = new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);
            (DateTime?, string?) Newest(string folder) => folder.StartsWith(@"C:\", StringComparison.OrdinalIgnoreCase) ? (old, null) : (live, null);

            var v = LacerteDataPaths.Judge(@"C:\Lacerte", scan, 2025, Newest, MapB);

            Assert.Equal("bad", v.Status);
            Assert.Contains("is not where Lacerte keeps its data", v.Summary);
            // Individual and Partnership are both on the share: named together, under it.
            Assert.Contains("Individual, Partnership under " + Share + @"\Lacerte", v.Summary);
            Assert.Contains("older copy", v.Summary);
            Assert.Equal(Share + @"\Lacerte", v.LacerteRoot);
            Assert.Contains("--from-lacerte", v.Fix);
        }

        [Fact]
        public void Judge_RootIsLacertesFolder_EvenAsTheDriveLetter_IsOk()
        {
            var scan = LacerteDataPaths.Scan(new[] { OfficeProgramRoot() }, null, MapB);
            Assert.Equal("ok", LacerteDataPaths.Judge(Share + @"\Lacerte", scan, 2025, null, MapB).Status);
            Assert.Equal("ok", LacerteDataPaths.Judge(@"B:\Lacerte", scan, 2025, null, MapB).Status);
        }

        [Fact]
        public void Judge_NoSettingsFound_IsUnknown_AndOptionFilesThatDisagreeAreWarn()
        {
            Assert.Equal("unknown", LacerteDataPaths.Judge(@"C:\Lacerte", new LacerteDataPathScan(), 2025, null, NoMaps).Status);

            var program = OfficeProgramRoot();
            WriteCp1252(Path.Combine(_tmp, "program", "25tax", "OPTION25", "OPT004.w5"), "[IND]\n1=B:\\Lacerte\\25TAX\\IDATA2\\Old\\25TAX\\IDATA\n");
            var scan = LacerteDataPaths.Scan(new[] { program }, null, MapB);
            var v = LacerteDataPaths.Judge(Share, scan, 2025, null, MapB);
            Assert.Equal("warn", v.Status);
            Assert.Contains("more than one folder", v.Summary);
        }

        [Fact]
        public void RootsFromLacerte_OneRoot_OrOneRootPerPlace()
        {
            var scan = LacerteDataPaths.Scan(new[] { OfficeProgramRoot() }, null, MapB);
            Assert.Equal(new[] { Share + @"\Lacerte" }, LacerteDataPaths.RootsFromLacerte(scan, 2025, MapB, out _));

            // Round 6: return types in two places give two roots (Individual's first), not a refusal.
            WriteCp1252(Path.Combine(_tmp, "program", "25tax", "OPTION25", "OPT005.w5"), "[COR]\n1=D:\\Elsewhere\\25TAX\\CDATA\n");
            var two = LacerteDataPaths.Scan(new[] { Path.Combine(_tmp, "program") }, null, MapB);
            Assert.Equal(new[] { Share + @"\Lacerte", @"D:\Elsewhere" }, LacerteDataPaths.RootsFromLacerte(two, 2025, MapB, out _));
        }

        // -----------------------------------------------------------------
        // PathValidation: UNC only under the data root; mapped drives as UNC
        // -----------------------------------------------------------------

        private const string LocalShare = @"\\localhost\lacertmcp-r5-test";

        [Fact]
        public void Unc_WithAllowUncButNoDataRoot_IsRejected()
        {
            var env = new Dictionary<string, string?> { ["LACERTE_ALLOW_UNC"] = "1" };
            var ex = Assert.Throws<LacerteSDKError>(() => PathValidation.ValidateDataPath(LocalShare + @"\25TAX\IDATA", env, NoMaps));
            Assert.Equal(SyntheticStatusCodes.InvalidDataPath, ex.StatusCode);
            Assert.Contains("only allows paths under LACERTE_DATA_ROOT", (string)ex.Context!["reason"]!);
        }

        [Fact]
        public void Unc_UnderTheDataRoot_IsAllowed_OutsideIt_IsNot()
        {
            var env = new Dictionary<string, string?> { ["LACERTE_ALLOW_UNC"] = "1", ["LACERTE_DATA_ROOT"] = LocalShare + @"\Lacerte" };
            var ok = PathValidation.ValidateDataPath(LocalShare + @"\Lacerte\25TAX\IDATA", env, NoMaps);
            Assert.StartsWith(LocalShare + @"\Lacerte\25TAX\IDATA", ok, StringComparison.OrdinalIgnoreCase);

            var ex = Assert.Throws<LacerteSDKError>(() => PathValidation.ValidateDataPath(@"\\otherserver\share\25TAX\IDATA", env, NoMaps));
            Assert.Contains("outside LACERTE_DATA_ROOT", (string)ex.Context!["reason"]!);
        }

        [Fact]
        public void MappedDrivePath_IsCheckedAndReturnedAsItsUncForm()
        {
            string? MapLocal(char l) => l == 'B' ? LocalShare : null;
            var env = new Dictionary<string, string?> { ["LACERTE_ALLOW_UNC"] = "1", ["LACERTE_DATA_ROOT"] = LocalShare + @"\Lacerte" };
            var full = PathValidation.ValidateDataPath(@"B:\Lacerte\25TAX\IDATA", env, MapLocal);
            Assert.StartsWith(LocalShare + @"\Lacerte\25TAX\IDATA", full, StringComparison.OrdinalIgnoreCase);

            // The data root itself may be written with the drive letter too.
            var env2 = new Dictionary<string, string?> { ["LACERTE_ALLOW_UNC"] = "1", ["LACERTE_DATA_ROOT"] = @"B:\Lacerte" };
            PathValidation.ValidateDataPath(@"B:\Lacerte\25TAX\IDATA", env2, MapLocal);

            // Without the network setup, the message names the share the drive is.
            var ex = Assert.Throws<LacerteSDKError>(() => PathValidation.ValidateDataPath(@"B:\Lacerte\25TAX\IDATA", new Dictionary<string, string?>(), MapLocal));
            Assert.Contains(LocalShare, (string)ex.Context!["reason"]!);
            Assert.Equal(@"B:\Lacerte\25TAX\IDATA", ex.Context["dataPath"]);
        }

        // -----------------------------------------------------------------
        // TaxYearDefault: the program folder when the data root is a share
        // -----------------------------------------------------------------

        [Fact]
        public void InstalledYearsFor_FallsBackToTheProgramFolder()
        {
            var share = Dir("share");
            Dir("share", "25TAX", "IDATA"); // data only, no OPTION25
            var program = Dir("program");
            Dir("program", "25tax", "OPTION25");

            var years = TaxYearDefault.InstalledYearsFor(share, program, out var foundUnder);
            Assert.Equal(new[] { 2025 }, years);
            Assert.Equal(program, foundUnder);

            Dir("share", "24TAX", "OPTION24");
            Assert.Equal(new[] { 2024 }, TaxYearDefault.InstalledYearsFor(share, program, out foundUnder));
            Assert.Equal(share, foundUnder);
        }

        // -----------------------------------------------------------------
        // LauncherPatch: data root + LACERTE_ALLOW_UNC
        // -----------------------------------------------------------------

        private const string Launcher =
            "' Lacerte MCP launcher, added by install-http.ps1.\r\n" +
            "Set sh = CreateObject(\"WScript.Shell\")\r\n" +
            "Set env = sh.Environment(\"PROCESS\")\r\n" +
            "sh.CurrentDirectory = \"C:\\Users\\op\\AppData\\Local\\LacertMCP\"\r\n" +
            "env(\"LACERTE_LIVE\") = \"1\"\r\n" +
            "env(\"LACERTE_HTTP_PORT\") = \"8767\"\r\n" +
            "env(\"LACERTE_DATA_ROOT\") = \"C:\\Lacerte\"\r\n" +
            "env(\"LACERTE_DEFAULT_TAX_YEAR\") = \"2025\"\r\n" +
            "fastExits = 0\r\n" +
            "Do\r\n" +
            "  sh.Run \"\"\"C:\\x\\server\\LacertMCP.Server.exe\"\" --http\", 0, True\r\n" +
            "Loop\r\n";

        [Fact]
        public void WithDataRoot_SetsTheRootAndAllowUnc_AndTakesAllowUncAwayForALocalRoot()
        {
            var unc = LauncherPatch.WithDataRoot(Launcher, Share + @"\Lacerte", out var changes);
            var env = LauncherPatch.EnvValues(unc);
            Assert.Equal(Share + @"\Lacerte", env["LACERTE_DATA_ROOT"]);
            Assert.Equal("1", env["LACERTE_ALLOW_UNC"]);
            Assert.Equal(2, changes.Count);
            Assert.Contains("\r\n", unc);
            Assert.Equal("2025", env["LACERTE_DEFAULT_TAX_YEAR"]);

            LauncherPatch.WithDataRoot(unc, Share + @"\Lacerte", out var none);
            Assert.Empty(none);

            var local = LauncherPatch.WithDataRoot(unc, @"D:\Lacerte", out _);
            Assert.False(LauncherPatch.EnvValues(local).ContainsKey("LACERTE_ALLOW_UNC"));

            Assert.Equal("not a launcher", LauncherPatch.WithDataRoot("not a launcher", Share, out var nothing));
            Assert.Empty(nothing);
        }

        [Fact]
        public void Apply_AddsAllowUncForANetworkRootThatLacksIt()
        {
            var old = Launcher.Replace("env(\"LACERTE_DATA_ROOT\") = \"C:\\Lacerte\"", "env(\"LACERTE_DATA_ROOT\") = \"" + Share + "\\Lacerte\"");
            var patched = LauncherPatch.Apply(old, 2025, null, out var changes);
            Assert.Equal("1", LauncherPatch.EnvValues(patched)["LACERTE_ALLOW_UNC"]);
            Assert.Contains(changes, c => c.Contains("LACERTE_ALLOW_UNC"));

            LauncherPatch.Apply(patched, 2025, null, out var again);
            Assert.Empty(again);
            LauncherPatch.Apply(Launcher, 2025, null, out var local);
            Assert.Empty(local);
        }

        // -----------------------------------------------------------------
        // lacerte-mcp data-root
        // -----------------------------------------------------------------

        private sealed class FakeService
        {
            public int Stops;
            public int Starts;
        }

        private (DataRootCommand.Deps Deps, FakeService Service, string InstallJson, string LauncherPath, InstallInfo Install) CommandSetup(LacerteDataPathScan scan)
        {
            var installRoot = Dir("install");
            var installJson = Path.Combine(installRoot, "install.json");
            File.WriteAllText(installJson, "{\r\n  \"dataRoot\": \"C:\\\\Lacerte\",\r\n  \"port\": 8767,\r\n  \"liveDetailWrites\": true,\r\n  \"defaultTaxYear\": 2025\r\n}", new UTF8Encoding(true));
            var launcher = Path.Combine(installRoot, "LacertMCP.vbs");
            File.WriteAllText(launcher, Launcher, Encoding.Unicode);
            var svc = new FakeService();
            var deps = new DataRootCommand.Deps
            {
                Scan = _ => scan,
                DriveRemote = MapB,
                Newest = _ => (null, "not read in tests"),
                Reach = p => p.StartsWith(Share, StringComparison.OrdinalIgnoreCase) ? (true, null) : (false, "not found"),
                CountFolders = p => p.StartsWith(Share, StringComparison.OrdinalIgnoreCase) ? 3 : 0,
                Env = _ => null,
                FindService = _ => new ServiceInfo(launcher, 8767),
                StopService = (_, __) => svc.Stops++,
                StartService = _ => svc.Starts++,
                WaitAnswering = _ => true,
                SignInYear = () => 2025,
            };
            return (deps, svc, installJson, launcher, new InstallInfo(InstallLayout.Release, installRoot));
        }

        [Fact]
        public void DataRoot_FromLacerte_WritesInstallJsonAndLauncher_AndRestartsTheLoop()
        {
            var scan = LacerteDataPaths.Scan(new[] { OfficeProgramRoot() }, null, MapB);
            var (deps, svc, installJson, launcher, install) = CommandSetup(scan);
            var o = new StringWriter();
            var e = new StringWriter();

            var code = DataRootCommand.Run(new DataRootCommand.Options { FromLacerte = true }, install, installJson, deps, o, e);

            Assert.True(code == 0, o + "\n" + e);
            using (var doc = JsonDocument.Parse(File.ReadAllText(installJson)))
            {
                Assert.Equal(Share + @"\Lacerte", doc.RootElement.GetProperty("dataRoot").GetString());
                Assert.Equal(8767, doc.RootElement.GetProperty("port").GetInt32());
                Assert.True(doc.RootElement.GetProperty("liveDetailWrites").GetBoolean());
                Assert.Equal(2025, doc.RootElement.GetProperty("defaultTaxYear").GetInt32());
            }
            var bytes = File.ReadAllBytes(installJson);
            Assert.True(bytes.Length > 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "install.json keeps a UTF-8 BOM for Windows PowerShell");
            var env = LauncherPatch.EnvValues(File.ReadAllText(launcher));
            Assert.Equal(Share + @"\Lacerte", env["LACERTE_DATA_ROOT"]);
            Assert.Equal("1", env["LACERTE_ALLOW_UNC"]);
            Assert.Equal(1, svc.Stops);
            Assert.Equal(1, svc.Starts);
        }

        [Fact]
        public void DataRoot_Set_MappedDriveIsStoredAsUnc_AndAFolderWithoutLacerteDataIsRefused()
        {
            var (deps, svc, installJson, _, install) = CommandSetup(new LacerteDataPathScan());
            var o = new StringWriter();
            var e = new StringWriter();

            Assert.Equal(1, DataRootCommand.Run(new DataRootCommand.Options { Set = @"C:\Empty" }, install, installJson, deps, o, e));
            Assert.Contains("Nothing was changed", e.ToString());
            Assert.Equal(0, svc.Stops);

            Assert.Equal(0, DataRootCommand.Run(new DataRootCommand.Options { Set = @"B:\Lacerte", NoRestart = true }, install, installJson, deps, o, e));
            Assert.Contains("storing the network path " + Share + @"\Lacerte", o.ToString());
            Assert.Equal(0, svc.Stops); // --no-restart
            using var doc = JsonDocument.Parse(File.ReadAllText(installJson));
            Assert.Equal(Share + @"\Lacerte", doc.RootElement.GetProperty("dataRoot").GetString());
        }

        [Fact]
        public void DataRoot_Show_StaleCopyExitsOne_AndPrintsLacertesFolders()
        {
            var scan = LacerteDataPaths.Scan(new[] { OfficeProgramRoot() }, null, MapB);
            var (deps, _, installJson, _, install) = CommandSetup(scan);
            var o = new StringWriter();

            var code = DataRootCommand.Run(new DataRootCommand.Options(), install, installJson, deps, o, new StringWriter());

            Assert.Equal(1, code);
            var text = o.ToString();
            Assert.Contains(@"The MCP's data root: C:\Lacerte", text);
            Assert.Contains("2025  Individual", text);
            Assert.Contains(@"written as B:\Lacerte\25TAX\IDATA", text);
            Assert.Contains("WRONG FOLDER", text);
        }

        [Fact]
        public void DataRoot_InstallerHelpers_PrintOneLine()
        {
            var scan = LacerteDataPaths.Scan(new[] { OfficeProgramRoot() }, null, MapB);
            var (deps, _, installJson, _, install) = CommandSetup(scan);
            var o = new StringWriter();
            Assert.Equal(0, DataRootCommand.Run(new DataRootCommand.Options { LacerteRoot = true }, install, installJson, deps, o, new StringWriter()));
            Assert.Equal(Share + @"\Lacerte", o.ToString().Trim());

            o = new StringWriter();
            Assert.Equal(0, DataRootCommand.Run(new DataRootCommand.Options { ToUnc = @"B:\Lacerte\" }, install, installJson, deps, o, new StringWriter()));
            Assert.Equal(Share + @"\Lacerte", o.ToString().Trim());

            var (none, _, json2, _, install2) = CommandSetup(new LacerteDataPathScan());
            var e = new StringWriter();
            Assert.Equal(1, DataRootCommand.Run(new DataRootCommand.Options { LacerteRoot = true }, install2, json2, none, new StringWriter(), e));
            Assert.Contains("not found", e.ToString());
        }

        // -----------------------------------------------------------------
        // Doctor rows
        // -----------------------------------------------------------------

        private DoctorCommand.LacerteMCPDataPathInputs Inputs(LacerteDataPathScan scan, bool reachable = true) => new DoctorCommand.LacerteMCPDataPathInputs
        {
            Scan = _ => scan,
            DriveRemote = MapB,
            Reach = _ => reachable ? (true, null) : (false, "no answer within 10 s"),
            Newest = _ => (null, null),
            LacerteInstalled = true,
        };

        [Fact]
        public void Doctor_LacerteDataPath_StaleRootIsAFail_TheRightRootPasses()
        {
            var scan = LacerteDataPaths.Scan(new[] { OfficeProgramRoot() }, null, MapB);
            var bad = DoctorCommand.ProbeLacerteDataPath(@"C:\Lacerte", "install.json", true, null, Inputs(scan), 2025)!;
            Assert.Equal(DoctorCommand.ProbeStatus.Fail, bad.Status);
            Assert.Contains("--from-lacerte", bad.Remediation);

            var launcherEnv = new Dictionary<string, string> { ["LACERTE_ALLOW_UNC"] = "1" };
            var good = DoctorCommand.ProbeLacerteDataPath(Share + @"\Lacerte", "install.json", true, launcherEnv, Inputs(scan), 2025)!;
            Assert.Equal(DoctorCommand.ProbeStatus.Pass, good.Status);

            var mapped = DoctorCommand.ProbeLacerteDataPath(@"B:\Lacerte", "install.json", true, launcherEnv, Inputs(scan), 2025)!;
            Assert.Equal(DoctorCommand.ProbeStatus.Warn, mapped.Status);
            Assert.Contains("--set \"" + Share + @"\Lacerte" + "\"", mapped.Remediation);
        }

        [Fact]
        public void Doctor_LacerteDataPath_UnreachableShare_AndMissingAllowUnc_AreFails()
        {
            var scan = LacerteDataPaths.Scan(new[] { OfficeProgramRoot() }, null, MapB);
            var down = DoctorCommand.ProbeLacerteDataPath(Share + @"\Lacerte", "install.json", true, null, Inputs(scan, reachable: false), 2025)!;
            Assert.Equal(DoctorCommand.ProbeStatus.Fail, down.Status);
            Assert.Contains("can't be opened from here", down.Detail);

            var noAllow = DoctorCommand.ProbeLacerteDataPath(Share + @"\Lacerte", "install.json", true, new Dictionary<string, string>(), Inputs(scan), 2025)!;
            Assert.Equal(DoctorCommand.ProbeStatus.Fail, noAllow.Status);
            Assert.Contains("LACERTE_ALLOW_UNC", noAllow.Detail);
        }

        [Fact]
        public void Doctor_EndpointAccess_ReportsNoTokenAndTheGrants()
        {
            var none = DoctorCommand.ProbeEndpointAccess(new List<DeviceGrant>(), 8767);
            Assert.Equal(DoctorCommand.ProbeStatus.Pass, none.Status);
            Assert.Contains("no API key or token", none.Detail);
            Assert.Contains("Tailscale ACL", none.Detail);

            var grants = new List<DeviceGrant>
            {
                new DeviceGrant { StableId = "n1", Name = "ai-server", Level = "write" },
                new DeviceGrant { StableId = "n2", Name = "laptop", Level = "read" },
                new DeviceGrant { StableId = "n3", Name = "phone", Level = "read" },
                new DeviceGrant { StableId = "n4", Name = "old", Level = "none" },
            };
            var many = DoctorCommand.ProbeEndpointAccess(grants, 8767);
            Assert.Equal(DoctorCommand.ProbeStatus.Warn, many.Status);
            Assert.Contains("write: ai-server", many.Detail);
            Assert.DoesNotContain("old", many.Detail);
        }

        // -----------------------------------------------------------------
        // DataRootWatch (/healthz)
        // -----------------------------------------------------------------

        [Fact]
        public void Watch_SaysSinceWhenTheShareAnswered()
        {
            var start = new DateTime(2026, 12, 9, 8, 0, 0, DateTimeKind.Utc);
            var up = false;
            var verdicts = 0;
            var watch = new DataRootWatch(Share + @"\Lacerte", allowUnc: true, start,
                _ => up ? (true, null) : (false, "The network path was not found"),
                _ => { verdicts++; return new DataRootVerdict { Status = "ok", Summary = "fine" }; },
                _ => 4, NoMaps);

            Assert.Contains("Checking", Assert.Single(watch.Rows(start)).Summary);

            watch.Refresh(start.AddSeconds(5));
            var down = watch.Rows(start.AddSeconds(5)).Single(r => r.Name == DataRootWatch.ReachName);
            Assert.Equal("bad", down.Status);
            Assert.Contains("has not been able to open", down.Summary);
            Assert.Equal(0, verdicts);

            up = true;
            watch.Refresh(start.AddSeconds(45));
            var rows = watch.Rows(start.AddSeconds(45));
            var reach = rows.Single(r => r.Name == DataRootWatch.ReachName);
            Assert.Equal("ok", reach.Status);
            Assert.Contains("first answered 45 s after the server started", reach.Summary);
            Assert.Equal("ok", rows.Single(r => r.Name == DataRootWatch.LacerteName).Status);
            Assert.Equal("ok", rows.Single(r => r.Name == DataRootWatch.FoldersName).Status);
            Assert.Equal(1, verdicts);

            watch.Refresh(start.AddSeconds(75)); // verdict cached for 10 minutes
            Assert.Equal(1, verdicts);

            up = false;
            watch.Refresh(start.AddSeconds(105));
            Assert.Contains("until 08:01:15 UTC", watch.Rows(start.AddSeconds(105)).Single(r => r.Name == DataRootWatch.ReachName).Summary);
        }

        [Fact]
        public void Watch_NetworkRootWithoutAllowUnc_IsBad()
        {
            var watch = new DataRootWatch(Share, allowUnc: false, DateTime.UtcNow, _ => (true, null), _ => null, _ => 1, NoMaps);
            watch.Refresh(DateTime.UtcNow);
            Assert.Contains(watch.Rows(DateTime.UtcNow), r => r.Status == "bad" && r.Summary.Contains("LACERTE_ALLOW_UNC"));
        }

        // -----------------------------------------------------------------
        // lacerte_list_datapaths: Lacerte's configured folders
        // -----------------------------------------------------------------

        [Fact]
        public void ListDatapaths_ShowsLacertesFoldersOutsideTheRoot_WithAHint()
        {
            var scan = LacerteDataPaths.Scan(new[] { OfficeProgramRoot() }, null, MapB);
            var localCopy = Dir("localcopy");
            Dir("localcopy", "25Tax", "IData");

            var json = JsonSerializer.Serialize(SessionTools.BuildListDatapathsPayload(localCopy, scan, MapB));
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            Assert.Equal(1, r.GetProperty("count").GetInt32());
            var configured = r.GetProperty("configured").EnumerateArray().ToList();
            Assert.Equal(2, configured.Count);
            Assert.All(configured, c => Assert.False(c.GetProperty("underRoot").GetBoolean()));
            Assert.Contains(configured, c => c.GetProperty("path").GetString() == Share + @"\Lacerte\25TAX\IDATA" && c.GetProperty("writtenAs").GetString() == @"B:\Lacerte\25TAX\IDATA");
            Assert.Contains("--from-lacerte", r.GetProperty("hint").GetString());

            // Simulation (no scan): same shape, empty list, no hint.
            using var sim = JsonDocument.Parse(JsonSerializer.Serialize(SessionTools.BuildListDatapathsPayload(localCopy)));
            Assert.Equal(0, sim.RootElement.GetProperty("configured").GetArrayLength());
            Assert.Equal(JsonValueKind.Null, sim.RootElement.GetProperty("hint").ValueKind);
        }

        // -----------------------------------------------------------------
        // Live reads give up instead of hanging (a share that stops answering)
        // -----------------------------------------------------------------

        [Fact]
        public async Task LiveRead_ThatDoesNotFinish_FailsWithDataReadTimeout_ThenRecovers()
        {
            var db = new FakeDetailDb();
            using var mgr = LiveDetailWriteHarness.NewLive();
            mgr.LiveReaderFactory = db.Factory;
            mgr.LiveReadTimeout = TimeSpan.FromMilliseconds(200);
            using var release = new ManualResetEventSlim(false);
            db.FailReads = () => { release.Wait(TimeSpan.FromSeconds(10)); return null; };

            var ex = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.ListClients());
            Assert.Equal(SyntheticStatusCodes.DataReadTimeout, ex.StatusCode);
            Assert.Equal(0, ex.Context!["timeoutSeconds"]);
            Assert.Equal("DataReadTimeout", SyntheticStatusCodes.StatusTable[SyntheticStatusCodes.DataReadTimeout].Name);

            release.Set();
            db.FailReads = null;
            var opened = db.ConnectionsOpened;
            await mgr.ListClients();
            Assert.True(db.ConnectionsOpened > opened, "the stuck reader is not reused");
        }
    }
}
