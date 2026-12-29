using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using LacertMCP.Cli.Commands;
using LacertMCP.Cli.Update;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Schema;
using LacertMCP.Server.Session;
using LacertMCP.Server.Session.Fixtures;
using LacertMCP.Server.Tools;
using LacertMCP.Tests.Session;
using Xunit;
using static LacertMCP.Tests.Session.LiveDetailWriteHarness;

namespace LacertMCP.Tests.Cli
{
    /// <summary>
    /// Round 10 — on the v0.2.19 run, brief Stage 5.7's dry run used up the
    /// idempotency key: the real call with the same key and arguments got 9102
    /// (dryRun was part of the fingerprint and the dry run was cached), and nothing
    /// was written. A dry run now stays out of the cache.
    /// </summary>
    [Collection(LacertMCP.Tests.AccessMapMutationCollection.Name)]
    public sealed class DryRunKeyRound10Tests : IDisposable
    {
        private readonly string _dir = NewTempDir();

        public void Dispose()
        {
            FieldDictionaryLoader.RootOverrideForTests.Value = null;
            FieldDictionaryLoader.ReloadCaches();
            TryDelete(_dir);
        }

        private static async Task<LacerteSessionManager> NewSim()
        {
            var mgr = new LacerteSessionManager(new Dictionary<string, string?>());
            await mgr.Register();
            mgr.SetContext(SeedData.DataPathIData2024, 2024, 'I');
            return mgr;
        }

        private static DetailRow SimW2(string description)
            => new DetailRow("11", "", "1", "", "", "", "Source", "T", "", 2345.67, description);

        [Fact]
        public void CacheKeyFor_IsNoneForADryRun()
        {
            Assert.Null(LacerteSessionManager.CacheKeyFor("k", dryRun: true));
            Assert.Equal("k", LacerteSessionManager.CacheKeyFor("k", dryRun: false));
            Assert.Null(LacerteSessionManager.CacheKeyFor(null, dryRun: false));
        }

        [Fact]
        public async Task Sim_DetailDryRunThenReal_OneKey_WritesOnce_AndTheRetryReplays()
        {
            using var mgr = await NewSim();
            var before = (await mgr.ReadDetail("1001")).Count;
            var row = SimW2("R10 one key");

            Assert.Equal(StatusCodes.Success, await mgr.WriteDetail("1001", row, dryRun: true, idempotencyKey: "r10-w2"));
            Assert.False(mgr.TryGetIdempotencyEntryForTest("r10-w2", out _));
            Assert.Equal(StatusCodes.Success, await mgr.WriteDetail("1001", row, dryRun: true, idempotencyKey: "r10-w2"));
            Assert.Equal(before, (await mgr.ReadDetail("1001")).Count);

            Assert.Equal(StatusCodes.Success, await mgr.WriteDetail("1001", row, idempotencyKey: "r10-w2"));
            Assert.Equal(before + 1, (await mgr.ReadDetail("1001")).Count);
            Assert.True(mgr.TryGetIdempotencyEntryForTest("r10-w2", out _));

            // The same-key retry replays the real write; a dry run after it neither
            // conflicts nor appends.
            Assert.Equal(StatusCodes.Success, await mgr.WriteDetail("1001", row, idempotencyKey: "r10-w2"));
            Assert.Equal(StatusCodes.Success, await mgr.WriteDetail("1001", row, dryRun: true, idempotencyKey: "r10-w2"));
            Assert.Equal(before + 1, (await mgr.ReadDetail("1001")).Count);

            // Different arguments under a used key are still refused before anything is written.
            var ex = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.WriteDetail("1001", SimW2("other"), idempotencyKey: "r10-w2"));
            Assert.Equal(SyntheticStatusCodes.IdempotencyConflict, ex.StatusCode);
            Assert.Equal(before + 1, (await mgr.ReadDetail("1001")).Count);
        }

        [Fact]
        public async Task Sim_CreateClientDryRunThenReal_OneKey_CreatesTheClient()
        {
            using var mgr = await NewSim();
            var args = new CreateClientArgs("R10CC", "Individual", "Zq", "Test", "zq@example.com");
            var before = (await mgr.ListClients(limit: 10_000)).Count;

            var dry = await mgr.CreateClient(args, dryRun: true, idempotencyKey: "r10-cc");
            Assert.Equal(StatusCodes.Success, dry.Status);
            var real = await mgr.CreateClient(args, idempotencyKey: "r10-cc");
            Assert.Equal(StatusCodes.Success, real.Status);
            Assert.NotNull(real.ClientNumber);
            var again = await mgr.CreateClient(args, idempotencyKey: "r10-cc");
            Assert.Equal(real.ClientNumber, again.ClientNumber);
            Assert.Equal(before + 1, (await mgr.ListClients(limit: 10_000)).Count);
        }

        [Fact]
        public async Task ADryRunCachedByAnOlderVersion_IsDropped_AndTheRealCallRuns()
        {
            using var mgr = await NewSim();
            var before = (await mgr.ReadDetail("1001")).Count;
            var row = SimW2("R10 old cache");
            var ctx = mgr.Context!;
            // What v0.2.19 stored for the dry run (the cache survives restarts).
            var normalized = LacerteSessionManager.NormalizeDetailVocabulary(row);
            var oldDryRun = mgr.BuildPayloadForTest("WriteDetail", ctx.DataPath, ctx.Year, ctx.Module.ToString(), "1001", normalized, null, true);
            mgr.SeedIdempotencyEntryForTest("r10-old", oldDryRun, StatusCodes.Success);

            Assert.Equal(StatusCodes.Success, await mgr.WriteDetail("1001", row, idempotencyKey: "r10-old"));
            Assert.Equal(before + 1, (await mgr.ReadDetail("1001")).Count);
            Assert.True(mgr.TryGetIdempotencyEntryForTest("r10-old", out var entry));
            Assert.NotEqual(oldDryRun, entry.PayloadFingerprint);
        }

        [Fact]
        public async Task Live_SecondW2_DryRunThenReal_OneKey_AppendsOnce()
        {
            // Brief Stage 5.7: Prefix 2, dry run first, then for real, one key.
            var db = new FakeDetailDb();
            db.For("ZZTEST3");
            var runner = new FakeDetailWriteRunner();
            using var mgr = NewEnabled(db, runner, _dir);
            var row = new DetailRow("11", "2", "1", "1000", "US", "", "Source", "Taxpayer", "", 2345.67, "MCP TEST");
            runner.Behavior = AppendOnRun(db, "ZZTEST3", row);

            Assert.Equal(StatusCodes.Success, await mgr.WriteDetail("ZZTEST3", row, dryRun: true, idempotencyKey: "phase-a-5.7"));
            Assert.Empty(runner.Calls);

            var outcome = await mgr.WriteDetailWithOutcome("ZZTEST3", row, idempotencyKey: "phase-a-5.7");
            Assert.Equal(StatusCodes.Success, outcome.Status);
            Assert.True(outcome.Verified);
            Assert.Single(runner.Calls);

            Assert.Equal(StatusCodes.Success, await mgr.WriteDetail("ZZTEST3", row, idempotencyKey: "phase-a-5.7"));
            Assert.Single(runner.Calls);
            Assert.Single(db.For("ZZTEST3"));
        }

        [Fact]
        public async Task BulkDetail_PreviewAndCommit_ShareOnePrefix()
        {
            using var mgr = await NewSim();
            var tool = new DetailWriteBulkTools(mgr);
            var before = (await mgr.ReadDetail("1001")).Count;
            var entries = new[]
            {
                new DetailWriteBulkTools.BulkDetailEntry { ClientNumber = "1001", Series = SeedData.SeriesIds.Wages, Code = "1", Amount = 10, Description = "r10 row 0", Source = "Source", Tsj = "T" },
                new DetailWriteBulkTools.BulkDetailEntry { ClientNumber = "1001", Series = SeedData.SeriesIds.Wages, Code = "1", Amount = 20, Description = "r10 row 1", Source = "Source", Tsj = "T" },
            };

            var preview = JsonDocument.Parse(await tool.LacerteDetailWriteBulk(entries, dryRun: true, idempotencyKey: "detail-r10")).RootElement;
            Assert.True(preview.GetProperty("success").GetBoolean(), preview.ToString());
            var token = preview.GetProperty("result").GetProperty("previewToken").GetString();

            var commit = JsonDocument.Parse(await tool.LacerteDetailWriteBulk(entries, idempotencyKey: "detail-r10", previewToken: token)).RootElement;
            Assert.True(commit.GetProperty("success").GetBoolean(), commit.ToString());
            Assert.Equal(2, commit.GetProperty("result").GetProperty("succeededCount").GetInt32());
            Assert.Equal(before + 2, (await mgr.ReadDetail("1001")).Count);
        }
    }

    /// <summary>
    /// Round 10 — `update` runs the CLI already installed, so on the first update
    /// to v0.2.19 the old merge kept `"prefix": 1` on the recorded W-2 entry. The
    /// loader now reads a map-diff detail entry's Prefix as unset.
    /// </summary>
    [Collection(LacertMCP.Tests.AccessMapMutationCollection.Name)]
    public sealed class LoaderPrefixRound10Tests : IDisposable
    {
        private readonly string _dir = NewTempDir();

        public void Dispose()
        {
            FieldDictionaryLoader.RootOverrideForTests.Value = null;
            FieldDictionaryLoader.ReloadCaches();
            TryDelete(_dir);
        }

        private static FieldDictionaryEntry Detail(string id, int code, int? prefix, string source, int suffix = 1000, int[]? years = null)
            => new FieldDictionaryEntry(id, "concept " + id, "W-2", "1", FieldDictionaryLoader.KindDetail,
                null, null, 11, code, prefix, suffix, false, true, "amount", null, years ?? new[] { 2024, 2025 },
                "TY2025 on TEST-PC, 2026-12-11", source, "10 - Wages, Salaries, Tips", "label " + id);

        [Fact]
        public void RecordedEntry_IsReadForEveryInstance_HandWrittenAndSharedRowsKeepTheirPrefix()
        {
            var json = FieldDictionaryLoader.Serialize('I', new[]
            {
                Detail("1040.w2.wages", 3, 1, FieldDictionaryLoader.SourceMapDiff),
                Detail("1040.w2.medicare", 7, 2, FieldDictionaryLoader.SourceManual),
                Detail("1040.w2.fed.first", 9, 1, FieldDictionaryLoader.SourceMapDiff),
                Detail("1040.w2.fed.second", 9, 2, FieldDictionaryLoader.SourceMapDiff),
            });

            var file = FieldDictionaryLoader.Parse(json, 'I');

            Assert.Null(file.Entries.Single(e => e.Id == "1040.w2.wages").Prefix);
            Assert.Equal(2, file.Entries.Single(e => e.Id == "1040.w2.medicare").Prefix);
            Assert.Equal(1, file.Entries.Single(e => e.Id == "1040.w2.fed.first").Prefix);
            Assert.Equal(2, file.Entries.Single(e => e.Id == "1040.w2.fed.second").Prefix);
            Assert.Equal(new[] { "1040.w2.wages (was Prefix 1)" }, file.UnpinnedOnLoad);
            Assert.Equal(1, file.AsWritten.Single(e => e.Id == "1040.w2.wages").Prefix);
        }

        [Fact]
        public async Task ThePcsDictionary_WithPrefix1Kept_AcceptsASecondW2()
        {
            // What v0.2.18's merge left on the PC: the recorded entry with "prefix": 1.
            var db = new FakeDetailDb();
            db.For("ZZTEST3");
            var runner = new FakeDetailWriteRunner();
            using var mgr = NewEnabled(db, runner, _dir);
            File.WriteAllText(Path.Combine(FieldDictionaryLoader.RootOverrideForTests.Value!, "individual.json"),
                FieldDictionaryLoader.Serialize('I', new[] { Detail("1040.w2.wages", 3, 1, FieldDictionaryLoader.SourceMapDiff) }));
            FieldDictionaryLoader.ReloadCaches();

            var second = new DetailRow("11", "2", "3", "1000", "US", "", "Source", "Taxpayer", "", 2345.67, "MCP TEST");
            Assert.Equal(StatusCodes.Success, await mgr.WriteDetail("ZZTEST3", second, dryRun: true));
            Assert.Empty(runner.Calls);
        }

        [Fact]
        public void Merge_ReportsTheEntryTheLoaderUnpinned_AndWritesItWithoutPrefix()
        {
            var installed = Path.Combine(_dir, "installed");
            var release = Path.Combine(_dir, "release");
            Directory.CreateDirectory(installed);
            Directory.CreateDirectory(release);
            File.WriteAllText(Path.Combine(installed, "individual.json"),
                FieldDictionaryLoader.Serialize('I', new[] { Detail("1040.w2.wages", 3, 1, FieldDictionaryLoader.SourceMapDiff) }));
            File.WriteAllText(Path.Combine(release, "individual.json"), FieldDictionaryLoader.Serialize('I', Array.Empty<FieldDictionaryEntry>()));

            var result = FieldDictionaryMerge.Merge(installed, release);

            Assert.Equal(new[] { "1040.w2.wages (was Prefix 1)" }, result.Unpinned);
            var written = FieldDictionaryLoader.ValidateFile(Path.Combine(release, "individual.json"), 'I', out var err);
            Assert.True(written != null, err);
            Assert.Null(written!.AsWritten.Single().Prefix);
            Assert.DoesNotContain("\"prefix\"", File.ReadAllText(Path.Combine(release, "individual.json")));
        }
    }

    /// <summary>
    /// Round 10 — `map-diff record --replace` died with an unhandled IOException
    /// ("Unable to remove the file to be replaced") when the dictionary file was
    /// held for a moment; the second identical run worked.
    /// </summary>
    [Collection(CliCollection.Name)]
    public sealed class RecordLockedFileRound10Tests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "lacerte-record10-" + Guid.NewGuid().ToString("N"));

        public RecordLockedFileRound10Tests() => Directory.CreateDirectory(_dir);

        public void Dispose()
        {
            FieldDictionaryStore.ReplaceFileForTests.Value = null;
            FieldDictionaryStore.PauseForTests.Value = null;
            try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
        }

        [Fact]
        public void ABriefLock_IsRetried_AndTheFileIsWritten()
        {
            var path = Path.Combine(_dir, "individual.json");
            File.WriteAllText(path, "old");
            var pauses = new List<int>();
            var tries = 0;
            FieldDictionaryStore.PauseForTests.Value = pauses.Add;
            FieldDictionaryStore.ReplaceFileForTests.Value = (tmp, p) =>
            {
                if (++tries < 3) throw new IOException("Unable to remove the file to be replaced.");
                File.Replace(tmp, p, null);
            };

            FieldDictionaryStore.WriteAtomically(path, System.Text.Encoding.UTF8.GetBytes("new"));

            Assert.Equal("new", File.ReadAllText(path));
            Assert.Equal(new[] { 200, 400 }, pauses);
            Assert.Single(Directory.GetFiles(_dir));
        }

        [Fact]
        public void ALockThatStays_IsThrownAfterFiveTries_AndTheOldFileIsKept()
        {
            var path = Path.Combine(_dir, "individual.json");
            File.WriteAllText(path, "old");
            var pauses = new List<int>();
            FieldDictionaryStore.PauseForTests.Value = pauses.Add;
            FieldDictionaryStore.ReplaceFileForTests.Value = (_, __) => throw new IOException("Unable to remove the file to be replaced.");

            Assert.Throws<IOException>(() => FieldDictionaryStore.WriteAtomically(path, System.Text.Encoding.UTF8.GetBytes("new")));

            Assert.Equal(FieldDictionaryStore.WriteAttempts - 1, pauses.Count);
            Assert.Equal("old", File.ReadAllText(path));
            Assert.Single(Directory.GetFiles(_dir));
        }
    }
}
