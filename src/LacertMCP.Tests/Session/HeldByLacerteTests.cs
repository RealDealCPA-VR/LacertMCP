using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Session;
using Xunit;

namespace LacertMCP.Tests.Session
{
    /// <summary>
    /// Round 7 — with Lacerte open on the PC, reads of the data folder on the file
    /// server waited until Lacerte closed (the MCP gave up after 120 s). Now a short
    /// check read reports 9207 DataHeldByLacerte in seconds, and a folder with a read
    /// still waiting fails at once instead of piling up.
    /// </summary>
    public sealed class HeldByLacerteTests
    {
        private static readonly IReadOnlyList<string> LacerteOpen = new[] { "W25TAX (pid 42)" };

        private static int CheckReads(FakeDetailDb db)
            => db.Sql.ToList().Count(s => s.IndexOf("select top 1 *", StringComparison.OrdinalIgnoreCase) >= 0);

        [Fact]
        public async Task WithLacerteOpen_AHangingRead_Is9207InSeconds_ThenAtOnce_ThenRecovers()
        {
            var db = new FakeDetailDb();
            using var mgr = LiveDetailWriteHarness.NewLive();
            mgr.LiveReaderFactory = db.Factory;
            mgr.LacerteRunning = () => LacerteOpen;
            mgr.HeldCheckTimeout = TimeSpan.FromMilliseconds(200);
            mgr.LiveReadTimeout = TimeSpan.FromSeconds(30);
            using var release = new ManualResetEventSlim(false);
            db.FailReads = () => { release.Wait(TimeSpan.FromSeconds(15)); return null; };

            var sw = Stopwatch.StartNew();
            var ex = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.ListClients());
            Assert.Equal(SyntheticStatusCodes.DataHeldByLacerte, ex.StatusCode);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(8), "reported in seconds, not after the read timeout");
            Assert.Equal("W25TAX (pid 42)", ex.Context!["lacerteRunning"]);
            Assert.StartsWith("Lacerte is holding the data file.", (string)ex.Context["reason"]!);
            Assert.Contains("check read", (string)ex.Context["reason"]!);

            // The check read is still waiting: the next read fails at once, without a new one.
            var sqlBefore = db.Sql.Count;
            var again = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.ListClients());
            Assert.Equal(SyntheticStatusCodes.DataHeldByLacerte, again.StatusCode);
            Assert.Contains("earlier read", (string)again.Context!["reason"]!);
            Assert.Equal(sqlBefore, db.Sql.Count);

            release.Set();
            db.FailReads = null;
            await mgr.ListClients();
        }

        [Fact]
        public async Task WithLacerteOpen_TheCheckAnswers_ButTheReadHangs_Is9207AfterTheReadTimeout()
        {
            var db = new FakeDetailDb();
            using var mgr = LiveDetailWriteHarness.NewLive();
            mgr.LiveReaderFactory = db.Factory;
            mgr.LacerteRunning = () => LacerteOpen;
            mgr.HeldCheckTimeout = TimeSpan.FromSeconds(5);
            mgr.LiveReadTimeout = TimeSpan.FromMilliseconds(300);
            using var release = new ManualResetEventSlim(false);
            var calls = 0;
            db.FailReads = () =>
            {
                if (Interlocked.Increment(ref calls) > 1) release.Wait(TimeSpan.FromSeconds(15));
                return null;
            };

            var ex = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.ListClients());
            Assert.Equal(SyntheticStatusCodes.DataHeldByLacerte, ex.StatusCode);
            Assert.Contains("The read got no answer", (string)ex.Context!["reason"]!);
            release.Set();
        }

        [Fact]
        public async Task WithLacerteOpen_ACheckThatAnswered_CountsForAMinute()
        {
            var db = new FakeDetailDb();
            using var mgr = LiveDetailWriteHarness.NewLive();
            mgr.LiveReaderFactory = db.Factory;
            mgr.LacerteRunning = () => LacerteOpen;
            mgr.HeldCheckTimeout = TimeSpan.FromSeconds(5);

            await mgr.ListClients();
            await mgr.ListClients();
            Assert.Equal(1, CheckReads(db));
        }

        [Fact]
        public async Task WithoutLacerte_OrWithTheCheckOff_NoCheckRead()
        {
            var db = new FakeDetailDb();
            using var mgr = LiveDetailWriteHarness.NewLive();
            mgr.LiveReaderFactory = db.Factory;
            mgr.LacerteRunning = () => Array.Empty<string>();
            await mgr.ListClients();
            Assert.Equal(0, CheckReads(db));

            var db2 = new FakeDetailDb();
            using var off = LiveDetailWriteHarness.NewLive();
            off.LiveReaderFactory = db2.Factory;
            off.LacerteRunning = () => LacerteOpen;
            off.HeldCheckTimeout = TimeSpan.Zero;
            await off.ListClients();
            Assert.Equal(0, CheckReads(db2));
        }

        [Fact]
        public async Task WithoutLacerte_AFolderWithAReadStillWaiting_Is9206AtOnce()
        {
            var db = new FakeDetailDb();
            using var mgr = LiveDetailWriteHarness.NewLive();
            mgr.LiveReaderFactory = db.Factory;
            mgr.LacerteRunning = () => Array.Empty<string>();
            mgr.LiveReadTimeout = TimeSpan.FromMilliseconds(200);
            using var release = new ManualResetEventSlim(false);
            db.FailReads = () => { release.Wait(TimeSpan.FromSeconds(15)); return null; };

            var first = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.ListClients());
            Assert.Equal(SyntheticStatusCodes.DataReadTimeout, first.StatusCode);
            var second = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.ListClients());
            Assert.Equal(SyntheticStatusCodes.DataReadTimeout, second.StatusCode);
            Assert.Contains("earlier read", (string)second.Context!["reason"]!);
            release.Set();
        }

        [Theory]
        [InlineData("W25TAX", true)]
        [InlineData("w19tax", true)]
        [InlineData(" W24Tax ", true)]
        [InlineData("W25TAXX", false)]
        [InlineData("LacertMCP.Server", false)]
        [InlineData("lacerte-mcp", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void LacerteProgramName(string? name, bool expected)
            => Assert.Equal(expected, LacerteProcesses.IsLacerteProgram(name));

        [Fact]
        public void StatusCode9207_SaysWhatToDo_AndNeverToTouchLacertesFiles()
        {
            var info = SyntheticStatusCodes.StatusTable[SyntheticStatusCodes.DataHeldByLacerte];
            Assert.Equal(9207, SyntheticStatusCodes.DataHeldByLacerte);
            Assert.Equal("DataHeldByLacerte", info.Name);
            Assert.Contains("lock-check", info.Remediation!);
            Assert.Contains("Never delete", info.Remediation!);
        }
    }
}
