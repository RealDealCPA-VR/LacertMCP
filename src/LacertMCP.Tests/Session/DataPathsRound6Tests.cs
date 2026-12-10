using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LacertMCP.Cli.Commands;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Session;
using LacertMCP.Server.Session.Fixtures;
using Xunit;

namespace LacertMCP.Tests.Session
{
    /// <summary>
    /// Round 6 — the office PC's mixed layout: 2025 Individual on a file server
    /// (a user's option file names it), every other return type on
    /// C:\LACERTE\25TAX* (OPMaster names those). Each return type has its own
    /// data folder; the data root may name several folders.
    /// </summary>
    public sealed class DataPathsRound6Tests : IDisposable
    {
        private const string Share = @"\\FileSrv\Office Files\TAX DATA";
        private static string? NoMaps(char letter) => null;

        private readonly string _tmp = Path.Combine(Path.GetTempPath(), "lacertmcp-r6-" + Guid.NewGuid().ToString("N"));

        public DataPathsRound6Tests() => Directory.CreateDirectory(_tmp);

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

        /// <summary>Program folder whose NetDir names a system folder holding OPT001 (Individual on the share) and OPMaster (everything on C:).</summary>
        private LacerteDataPathScan MixedLayout(bool withHistory = true)
        {
            var program = Dir("program");
            var system = Dir("system");
            File.WriteAllText(Path.Combine(Dir("program", "25tax"), "NetDir.w5"), system + "\r\n");
            var option = Dir("system", "OPTION25");
            WriteCp1252(Path.Combine(option, "OPT001.W5"), "[IND]\n1=" + Share + "\\25TAX\\IDATA\n");
            WriteCp1252(Path.Combine(option, "OPMASTER.W5"),
                "[IND]\n1=C:\\LACERTE\\25TAX\\IDATA\n[COR]\n1=C:\\LACERTE\\25TAX\\CDATA\n[PAR]\n1=C:\\LACERTE\\25TAX\\PDATA\n" +
                "[SCO]\n1=C:\\LACERTE\\25TAX\\SDATA\n[FID]\n1=C:\\LACERTE\\25TAX\\FDATA\n");
            string? ini = null;
            if (withHistory)
            {
                ini = Dir("appdata");
                WriteCp1252(Path.Combine(ini, "w25tax.ini"), "[DataPathHistory]\nEST=C:\\LACERTE\\25TAX\\TDATA,C:\\LACERTE\nIND=" + Share + "\\25TAX\\IDATA,C:\\OLD\\25TAX\\IDATA\n");
            }
            return LacerteDataPaths.Scan(new[] { program }, ini, NoMaps);
        }

        [Fact]
        public void InUse_UserOptionFileBeatsOPMaster_PerReturnType()
        {
            var scan = MixedLayout();
            var ind = scan.InUse(2025, 'I')!;
            Assert.Equal(Share + @"\25TAX\IDATA", ind.Folder);
            Assert.Equal(LacerteDataPaths.RankUserOptionFile, ind.Chosen.Rank);
            Assert.Contains(ind.Overridden, p => p.Effective == @"C:\LACERTE\25TAX\IDATA");
            Assert.Equal(@"C:\LACERTE\25TAX\CDATA", scan.InUse(2025, 'C')!.Folder);
            Assert.Equal(@"C:\LACERTE\25TAX\SDATA", scan.InUse(2025, 'S')!.Folder);
            Assert.Equal(LacerteDataPaths.RankMasterOptionFile, scan.InUse(2025, 'C')!.Chosen.Rank);
            Assert.Empty(ind.Conflicts);
        }

        [Fact]
        public void HistoryValues_AreSplitAtTheComma_AndNeverDecide()
        {
            var scan = MixedLayout();
            // "C:\LACERTE\25TAX\TDATA,C:\LACERTE" is two values, not one path.
            Assert.Contains(scan.Paths, p => p.Module == 'T' && p.Effective == @"C:\LACERTE\25TAX\TDATA" && p.IsHistory);
            Assert.DoesNotContain(scan.Paths, p => p.Effective.Contains(","));
            // History alone names no Estate folder in use.
            Assert.Null(scan.InUse(2025, 'T'));
            // A history entry for Individual does not outvote the option file.
            Assert.Equal(Share + @"\25TAX\IDATA", scan.InUse(2025, 'I')!.Folder);
            Assert.Contains(scan.InUse(2025, 'I')!.Overridden, p => p.Effective == @"C:\OLD\25TAX\IDATA" && p.IsHistory);
        }

        [Fact]
        public void RootsFromLacerte_MixedLayout_GivesBothRoots_IndividualsFirst()
        {
            var roots = LacerteDataPaths.RootsFromLacerte(MixedLayout(), 2025, NoMaps, out var reason);
            Assert.True(roots != null, reason);
            Assert.Equal(new[] { Share, @"C:\LACERTE" }, roots);
        }

        [Fact]
        public void Judge_BothRoots_IsOk_OneRoot_IsWarn_NeitherIsBad()
        {
            var scan = MixedLayout();
            var both = LacerteDataPaths.Judge(Share + ";C:\\Lacerte", scan, 2025, null, NoMaps);
            Assert.Equal("ok", both.Status);
            Assert.Equal(Share + ";C:\\LACERTE", both.LacerteRoot);

            var shareOnly = LacerteDataPaths.Judge(Share, scan, 2025, null, NoMaps);
            Assert.Equal("warn", shareOnly.Status);
            Assert.Contains("outside the data root", shareOnly.Summary);
            Assert.Contains("Individual", shareOnly.Summary);
            Assert.Contains("--from-lacerte", shareOnly.Fix);

            Assert.Equal("bad", LacerteDataPaths.Judge(@"D:\Elsewhere", scan, 2025, null, NoMaps).Status);
        }

        [Fact]
        public void NotInUseReason_RefusesTheStaleShareCopies_AndTheOldLocalIndividual()
        {
            var scan = MixedLayout();
            Assert.Null(LacerteDataPaths.NotInUseReason(scan, 2025, 'I', Share + @"\25TAX\IDATA", NoMaps));
            Assert.Null(LacerteDataPaths.NotInUseReason(scan, 2025, 'C', @"C:\Lacerte\25tax\CData", NoMaps));

            var staleCorp = LacerteDataPaths.NotInUseReason(scan, 2025, 'C', Share + @"\25TAX\CDATA", NoMaps);
            Assert.NotNull(staleCorp);
            Assert.Contains(@"C:\LACERTE\25TAX\CDATA", staleCorp);
            Assert.NotNull(LacerteDataPaths.NotInUseReason(scan, 2025, 'I', @"C:\LACERTE\25TAX\IDATA", NoMaps));

            // No setting for the year or type: nothing to refuse on.
            Assert.Null(LacerteDataPaths.NotInUseReason(scan, 2024, 'I', @"C:\Lacerte\24tax\IData", NoMaps));
            Assert.Null(LacerteDataPaths.NotInUseReason(scan, 2025, 'T', @"C:\Lacerte\25tax\TData", NoMaps));
        }

        [Fact]
        public void DataRoots_SplitJoinAndDescribe()
        {
            Assert.Equal(new[] { Share, @"C:\Lacerte" }, DataRoots.Split(" \"" + Share + "\\\" ; C:\\Lacerte\\ ; c:\\lacerte "));
            Assert.Equal(new[] { @"C:\" }, DataRoots.Split("C:"));
            Assert.Equal(new[] { @"C:\" }, DataRoots.Split(@"C:\"));
            Assert.Empty(DataRoots.Split("  ;  "));
            Assert.Equal(Share + ";C:\\Lacerte", DataRoots.Join(new[] { Share, @"C:\Lacerte" }));
            Assert.Equal(Share + " and C:\\Lacerte", DataRoots.Describe(Share + ";C:\\Lacerte"));
            Assert.Equal("data roots", DataRoots.Noun("a;b"));
            Assert.True(DataRoots.AnyUnc(@"C:\Lacerte;" + Share));
            Assert.False(DataRoots.AnyUnc(@"C:\Lacerte"));
        }

        [Fact]
        public void PathValidation_AllowsFoldersUnderAnyRoot()
        {
            var a = Dir("rootA", "25tax", "IDATA");
            var b = Dir("rootB", "25tax", "CDATA");
            var env = new Dictionary<string, string?> { ["LACERTE_DATA_ROOT"] = Path.Combine(_tmp, "rootA") + ";" + Path.Combine(_tmp, "rootB") };
            PathValidation.ValidateDataPath(a, env);
            PathValidation.ValidateDataPath(b, env);
            var outside = Dir("rootC", "25tax", "IDATA");
            var ex = Assert.Throws<LacerteSDKError>(() => PathValidation.ValidateDataPath(outside, env));
            Assert.Equal(SyntheticStatusCodes.InvalidDataPath, ex.StatusCode);
        }

        [Fact]
        public void SetContext_RefusesAFolderLacerteDoesNotUse()
        {
            var mgr = new LacerteSessionManager(new Dictionary<string, string?>());
            mgr.LacerteFolderCheck = (path, year, module) => module == 'C' ? "Lacerte 2024 keeps Corporate returns elsewhere" : null;
            mgr.SetContext(SeedData.DataPathIData2024, 2024, 'I');
            var ex = Assert.Throws<LacerteSDKError>(() => mgr.SetContext(SeedData.DataPathCData2024, 2024, 'C'));
            Assert.Equal(SyntheticStatusCodes.InvalidDataPath, ex.StatusCode);
            Assert.Contains("elsewhere", ex.Context["reason"]?.ToString());
        }

        // ---- doctor ------------------------------------------------------------------

        private static DoctorCommand.LacerteMCPDataPathInputs Inputs(LacerteDataPathScan scan, Func<string, bool>? reachable = null) => new DoctorCommand.LacerteMCPDataPathInputs
        {
            Scan = _ => scan,
            DriveRemote = NoMaps,
            Reach = p => (reachable ?? (_ => true))(p) ? (true, null) : (false, "no answer within 10 s"),
            Newest = _ => (null, null),
            LacerteInstalled = true,
        };

        [Fact]
        public void Doctor_MixedLayout_WithBothRoots_IsGreen()
        {
            var scan = MixedLayout();
            var env = new Dictionary<string, string> { ["LACERTE_ALLOW_UNC"] = "1" };
            var r = DoctorCommand.ProbeLacerteDataPath(Share + ";C:\\Lacerte", "the Startup launcher", true, env, Inputs(scan), 2025)!;
            Assert.Equal(DoctorCommand.ProbeStatus.Pass, r.Status);

            var shareOnly = DoctorCommand.ProbeLacerteDataPath(Share, "the Startup launcher", true, env, Inputs(scan), 2025)!;
            Assert.Equal(DoctorCommand.ProbeStatus.Warn, shareOnly.Status);
        }

        [Fact]
        public void Doctor_EachRootMustOpen_AndAnyNetworkRootNeedsAllowUnc()
        {
            var scan = MixedLayout();
            var r = DoctorCommand.ProbeLacerteDataPath(Share + ";C:\\Lacerte", "install.json", true,
                new Dictionary<string, string> { ["LACERTE_ALLOW_UNC"] = "1" }, Inputs(scan, p => !p.StartsWith("C:", StringComparison.OrdinalIgnoreCase)), 2025)!;
            Assert.Equal(DoctorCommand.ProbeStatus.Fail, r.Status);
            Assert.Contains(@"C:\Lacerte", r.Detail);

            var noAllow = DoctorCommand.ProbeLacerteDataPath(@"C:\Lacerte;" + Share, "install.json", true,
                new Dictionary<string, string>(), Inputs(scan), 2025)!;
            Assert.Equal(DoctorCommand.ProbeStatus.Fail, noAllow.Status);
            Assert.Contains("LACERTE_ALLOW_UNC", noAllow.Detail);
        }
    }
}
