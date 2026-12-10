using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using LacertMCP.Cli.Commands;
using LacertMCP.Server.Session;
using Xunit;

namespace LacertMCP.Tests.Cli
{
    /// <summary>Round 7 — <c>lacerte-mcp lock-check</c> and doctor's "Lacerte open on this PC" row.</summary>
    public sealed class LockCheckCommandTests
    {
        private const string Folder = @"\\FileSrv\Office Files\Lacerte\25TAX\IDATA";

        private static byte[] SqliteHeader(uint changeCounter, byte journal = 1)
        {
            var h = new byte[100];
            var magic = Encoding.ASCII.GetBytes("SQLite format 3\0");
            Array.Copy(magic, h, magic.Length);
            h[16] = 0x10; h[17] = 0x00; // 4096
            h[18] = journal; h[19] = journal;
            h[24] = (byte)(changeCounter >> 24); h[25] = (byte)(changeCounter >> 16); h[26] = (byte)(changeCounter >> 8); h[27] = (byte)changeCounter;
            return h;
        }

        private static LockCheckCommand.Deps Deps(bool lacerteOpen, bool answered, params string[] files)
        {
            var programs = new List<LockCheckCommand.ProgramInfo>();
            if (lacerteOpen) programs.Add(new LockCheckCommand.ProgramInfo { Name = "W25TAX", Pid = 4242, Session = 1, StartedLocal = new DateTime(2026, 12, 10, 8, 0, 0) });
            var list = new LockCheckCommand.FileList();
            foreach (var f in files) list.Files.Add(new LockCheckCommand.FileInfoRow { Name = f, Bytes = 1_234_567, ModifiedLocal = new DateTime(2026, 12, 10, 11, 6, 2) });
            list.OtherDbFiles = 3;
            return new LockCheckCommand.Deps
            {
                Programs = () => programs,
                Scan = _ => LacerteDataPaths.Scan(Array.Empty<string>(), null, _ => null),
                ListFiles = _ => list,
                ProbeFile = _ => new LockCheckCommand.FileProbe { Outcome = "opened", Header = SqliteHeader(1106) },
                ProbeRead = (_, __, ___, wait) => answered
                    ? new LockCheckCommand.ReadProbe { Answered = true, Seconds = 2.3 }
                    : new LockCheckCommand.ReadProbe { Answered = false, Seconds = wait.TotalSeconds },
                SignInYear = () => 2025,
                ConfiguredRoot = () => null,
                NowLocal = () => new DateTime(2026, 12, 10, 11, 30, 0),
            };
        }

        private static (int exit, string stdout, string stderr) Run(string? dataPath, LockCheckCommand.Deps deps, string module = "I", int wait = 30)
        {
            var o = new StringWriter();
            var e = new StringWriter();
            var exit = LockCheckCommand.Run(dataPath, module, null, wait, deps, o, e);
            return (exit, o.ToString(), e.ToString());
        }

        [Fact]
        public void LacerteOpen_NoAnswer_SaysLacerteIsHoldingTheFile()
        {
            var r = Run(Folder, Deps(lacerteOpen: true, answered: false, "PTDATAI25.db", "PTDATAI25.db-journal"));
            Assert.Equal(1, r.exit);
            Assert.Contains("W25TAX.EXE, pid 4242, Windows session 1, started 08:00:00 (210 min ago)", r.stdout);
            Assert.Contains("Data folder: " + Folder, r.stdout);
            Assert.Contains("PTDATAI25.db-journal", r.stdout);
            Assert.Contains("(3 other .db file(s) not listed)", r.stdout);
            Assert.Contains("A -journal file means", r.stdout);
            Assert.Contains("PTDATAI25.db: opens for reading alongside other programs", r.stdout);
            Assert.Contains("SQLite file: page size 4096, journal mode rollback journal, change counter 1106", r.stdout);
            Assert.Contains("no answer in 30 s", r.stdout);
            Assert.Contains("Result: Lacerte is holding the data file", r.stdout);
            Assert.Contains("9207 DataHeldByLacerte", r.stdout);
            Assert.Contains("Write down next to this output what Lacerte was doing", r.stdout);
        }

        [Fact]
        public void LacerteClosed_Answered_ReadsWork()
        {
            var r = Run(Folder, Deps(lacerteOpen: false, answered: true, "PTDATAI25.db"));
            Assert.Equal(0, r.exit);
            Assert.Contains("none (W25TAX.EXE is not running)", r.stdout);
            Assert.Contains("answered in 2.3 s", r.stdout);
            Assert.Contains("Result: reads work right now (Lacerte is not open on this PC).", r.stdout);
        }

        [Fact]
        public void NoAnswer_WithoutLacerte_PointsAtAnotherWorkstationOrTheShare()
        {
            var r = Run(Folder, Deps(lacerteOpen: false, answered: false));
            Assert.Equal(1, r.exit);
            Assert.Contains("another workstation", r.stdout);
        }

        [Fact]
        public void NoFolderInLacertesSettings_AsksForDataPath()
        {
            var r = Run(null, Deps(lacerteOpen: true, answered: true));
            Assert.Equal(1, r.exit);
            Assert.Contains("Pass --data-path", r.stdout);
        }

        [Fact]
        public void BadInput_Exit2()
        {
            Assert.Equal(2, Run(Folder, Deps(false, true), module: "Q").exit);
            Assert.Equal(2, Run(Folder, Deps(false, true), wait: 0).exit);
        }

        [Fact]
        public void FileProbe_AndHeader_Descriptions()
        {
            Assert.Contains("opened it without sharing", LockCheckCommand.DescribeFileProbe(new LockCheckCommand.FileProbe { Outcome = "sharing-violation" }));
            Assert.Contains("no answer in 10 s", LockCheckCommand.DescribeFileProbe(new LockCheckCommand.FileProbe { Outcome = "no-answer" }));
            Assert.Contains("journal mode WAL", LockCheckCommand.DescribeSqliteHeader(SqliteHeader(5, journal: 2))!);
            Assert.Contains("not a SQLite file", LockCheckCommand.DescribeSqliteHeader(new byte[100])!);
            Assert.Null(LockCheckCommand.DescribeSqliteHeader(new byte[10]));
            Assert.True(LockCheckCommand.IsSideFile("PTDATAI25.db-wal"));
            Assert.False(LockCheckCommand.IsSideFile("PTDATAI25.db"));
        }

        [Fact]
        public void OpenForReading_AFileInUseWithSharing_OpensAndReadsTheHeader()
        {
            var path = Path.Combine(Path.GetTempPath(), "lockcheck-" + Guid.NewGuid().ToString("N") + ".db");
            File.WriteAllBytes(path, SqliteHeader(7));
            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                {
                    var p = LockCheckCommand.OpenForReading(path, TimeSpan.FromSeconds(5));
                    Assert.Equal("opened", p.Outcome);
                    Assert.Equal(100, p.Header!.Length);
                }
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    Assert.Equal("sharing-violation", LockCheckCommand.OpenForReading(path, TimeSpan.FromSeconds(5)).Outcome);
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        // ---- doctor ---------------------------------------------------------------------------

        [Fact]
        public void DoctorRow_LacerteNotOpen_Passes()
        {
            var row = DoctorCommand.LacerteOpenRow(Array.Empty<string>(), Folder, () => throw new InvalidOperationException("no read without Lacerte"));
            Assert.Equal(DoctorCommand.ProbeStatus.Pass, row.Status);
            Assert.Equal("no", row.Detail);
        }

        [Fact]
        public void DoctorRow_LacerteOpen_ReadAnswers_Passes_NoAnswer_WarnsHeld()
        {
            var open = new[] { "W25TAX (pid 4242)" };
            var ok = DoctorCommand.LacerteOpenRow(open, Folder, () => new LockCheckCommand.ReadProbe { Answered = true, Seconds = 1.5 });
            Assert.Equal(DoctorCommand.ProbeStatus.Pass, ok.Status);
            Assert.Contains("answered in 1.5 s", ok.Detail);

            var held = DoctorCommand.LacerteOpenRow(open, Folder, () => new LockCheckCommand.ReadProbe { Answered = false, Seconds = 15 });
            Assert.Equal(DoctorCommand.ProbeStatus.Warn, held.Status);
            Assert.Contains("Lacerte is holding the data file", held.Detail);
            Assert.Contains("lock-check", held.Remediation!);
            Assert.Contains("Never delete", held.Remediation!);
        }
    }
}
