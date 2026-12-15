using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using LacertMCP.Cli.Commands;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Odbc;
using LacertMCP.Server.Session;
using LacertMCP.Server.Session.Fixtures;
using LacertMCP.Server.Tools;
using Xunit;
using static LacertMCP.Tests.Session.LiveDetailWriteHarness;

namespace LacertMCP.Tests.Session
{
    /// <summary>
    /// Round 15 — from Runs 18b and 19 on the office PC (v0.2.23 / v0.2.24):
    /// <list type="bullet">
    ///   <item><description>ImportSrc has a third state, "isDeleted,,,": a typed amount deleted on Lacerte's screen (the row stays, amount 0, never calculated again). A detail write there is refused (9030); a typed row there is reported (alreadyAtPlace, warning), not refused;</description></item>
    ///   <item><description><c>lacerte_detail_read</c> shows each row's Entry; a passing dry run says the place was empty;</description></item>
    ///   <item><description>typing over a calculated amount is permanent: 9029 says so; <c>detail-restore plan</c> flags an ImportSrc it can't put back;</description></item>
    ///   <item><description>with live detail writes off, a dry run gets the writes-off refusal (9202) before the place is checked.</description></item>
    /// </list>
    /// </summary>
    public sealed class Round15Tests : IDisposable
    {
        private readonly string _dir = NewTempDir();

        public void Dispose() => TryDelete(_dir);

        private static DetailRow Marked(DetailRow at, string importSrc, double amount)
            => at with { ImportSrc = importSrc, Amount = amount, Description = "" };

        // ---- the three states ----------------------------------------------------------------------

        [Theory]
        [InlineData("isCalculated,,,", DetailRowWriter.EntryCalculated)]
        [InlineData("isDeleted,,,", DetailRowWriter.EntryDeleted)]
        [InlineData(" IsDeleted ", DetailRowWriter.EntryDeleted)]
        [InlineData("", DetailRowWriter.EntryTyped)]
        [InlineData(null, DetailRowWriter.EntryTyped)]
        [InlineData(",,,", DetailRowWriter.EntryTyped)]
        [InlineData("isImported,,,", DetailRowWriter.EntryOther)]
        public void EntryOf_ReadsTheState(string? importSrc, string expected)
            => Assert.Equal(expected, DetailRowWriter.EntryOf(importSrc));

        [Fact]
        public void RowsAt_FindsEveryRowAtThePlace_Only()
        {
            var w2 = W2() with { Prefix = "1", Code = "5" };
            var rows = new[]
            {
                Marked(w2, "isDeleted,,,", 0),
                w2 with { Prefix = "01" },               // the same place (Prefix compares as a number)
                w2 with { Prefix = "2" },                // another W-2
                w2 with { Code = "7" },                  // another box
            };
            Assert.Equal(2, DetailRowWriter.RowsAt(rows, w2).Count);
        }

        // ---- live: a deleted row stops the write; a typed one is reported -----------------------------

        [Fact]
        public async Task Live_WriteOverADeletedAmount_Refused9030_NothingRunNoBackup()
        {
            var db = new FakeDetailDb();
            db.For("SMIT").Add(Marked(W2(), "isDeleted,,,", 0));
            var runner = new FakeDetailWriteRunner();
            using var mgr = NewEnabled(db, runner, _dir);

            var dry = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.WriteDetailWithOutcome("SMIT", W2(), dryRun: true));
            Assert.Equal(SyntheticStatusCodes.FieldDeletedInLacerte, dry.StatusCode);
            Assert.Equal("FieldDeletedInLacerte", dry.StatusName);

            var real = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.WriteDetailWithOutcome("SMIT", W2(), idempotencyKey: "r15-1"));
            Assert.Equal(SyntheticStatusCodes.FieldDeletedInLacerte, real.StatusCode);
            Assert.Equal("isDeleted,,,", ((string)real.Context["importSrc"]!).Trim());
            Assert.Equal(DetailRowWriter.EntryDeleted, real.Context["entry"]);
            Assert.Equal(0.0, real.Context["existingAmount"]);
            var reason = (string)real.Context["reason"]!;
            Assert.Contains("deleted on Lacerte's screen", reason);
            Assert.Contains("Nothing was written.", reason);
            Assert.Empty(runner.Calls);
            Assert.Empty(Directory.GetFiles(_dir));
            Assert.Single(db.For("SMIT"));
        }

        [Fact]
        public async Task Live_AnImportSrcNotSeenYet_IsTreatedLikeADeletedRow()
        {
            var db = new FakeDetailDb();
            db.For("SMIT").Add(Marked(W2(), "isImported,,,", 52000.50));
            using var mgr = NewEnabled(db, new FakeDetailWriteRunner(), _dir);

            var dry = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.WriteDetailWithOutcome("SMIT", W2(), dryRun: true));
            Assert.Equal(SyntheticStatusCodes.FieldDeletedInLacerte, dry.StatusCode);
            Assert.Equal(DetailRowWriter.EntryOther, dry.Context["entry"]);
            Assert.Contains("doesn't know that ImportSrc", (string)dry.Context["reason"]!);
        }

        [Fact]
        public async Task Live_CalculatedAndDeletedAtOnePlace_9029Wins()
        {
            var db = new FakeDetailDb();
            db.For("SMIT").Add(Marked(W2(), "isDeleted,,,", 0));
            db.For("SMIT").Add(Marked(W2(), "isCalculated,,,", 123457));
            using var mgr = NewEnabled(db, new FakeDetailWriteRunner(), _dir);

            var dry = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.WriteDetailWithOutcome("SMIT", W2(), dryRun: true));
            Assert.Equal(SyntheticStatusCodes.FieldCalculatedByLacerte, dry.StatusCode);
            Assert.Equal(DetailRowWriter.EntryCalculated, dry.Context["entry"]);
            Assert.Contains("can't be undone from Lacerte's screen", (string)dry.Context["reason"]!);
        }

        [Fact]
        public async Task Live_ATypedRowAtThePlace_IsReported_NotRefused()
        {
            var db = new FakeDetailDb();
            var typed = W2(123457, "typed on screen");
            db.For("SMIT").Add(typed);
            var runner = new FakeDetailWriteRunner();
            using var mgr = NewEnabled(db, runner, _dir);

            var dry = await mgr.WriteDetailWithOutcome("SMIT", W2(), dryRun: true);
            Assert.Equal(StatusCodes.Success, dry.Status);
            Assert.Single(dry.AlreadyAtPlace!);
            Assert.Equal(123457, dry.AlreadyAtPlace![0].Amount);
            Assert.Contains("a typed row is already at that place", dry.VerificationNote);
            Assert.Empty(runner.Calls);

            runner.Behavior = AppendOnRun(db, "SMIT", W2());
            var real = await mgr.WriteDetailWithOutcome("SMIT", W2(), idempotencyKey: "r15-typed");
            Assert.Equal(StatusCodes.Success, real.Status);
            Assert.True(real.Verified);
            Assert.Single(real.AlreadyAtPlace!);

            var warning = DetailRowWriter.AlreadyAtPlaceWarning(W2(), real.AlreadyAtPlace);
            Assert.Contains("already has a typed row", warning);
            Assert.Contains("123457", warning);
            Assert.Null(DetailRowWriter.AlreadyAtPlaceWarning(W2(), Array.Empty<DetailRow>()));
        }

        [Fact]
        public async Task Live_AnEmptyPlace_DryRunSaysSo()
        {
            var db = new FakeDetailDb();
            db.For("SMIT").Add(Marked(W2(), "isDeleted,,,", 0));
            using var mgr = NewEnabled(db, new FakeDetailWriteRunner(), _dir);

            var dry = await mgr.WriteDetailWithOutcome("SMIT", W2() with { Prefix = "2" }, dryRun: true);
            Assert.Equal(StatusCodes.Success, dry.Status);
            Assert.Empty(dry.AlreadyAtPlace!);
            Assert.Contains(LacerteSessionManager.DryRunEmptyPlaceNote, dry.VerificationNote);
        }

        [Fact]
        public async Task Live_WritesOff_TheWritesOffRefusalComesFirst()
        {
            // Finding 3 asked which fires with live detail writes off: 9202, before any read.
            var db = new FakeDetailDb();
            db.For("SMIT").Add(Marked(W2(), "isCalculated,,,", 123457));
            using var mgr = NewEnabled(db, new FakeDetailWriteRunner(), _dir);
            mgr.LiveDetailWritesEnabled = false;

            var dry = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.WriteDetailWithOutcome("SMIT", W2(), dryRun: true));
            Assert.Equal(SyntheticStatusCodes.SimulationOnly, dry.StatusCode);
        }

        // ---- simulation behaves the same ------------------------------------------------------------

        private static async Task<(LacerteSessionManager mgr, List<DetailRow> rows)> NewSim()
        {
            var mgr = new LacerteSessionManager(new Dictionary<string, string?>());
            await mgr.Register();
            mgr.SetContext(SeedData.DataPathIData2024, 2024, 'I', false);
            return (mgr, mgr.SimulationStoreForTest!.TryGetModule(SeedData.DataPathIData2024, 2024, 'I')!.Details["1001"]);
        }

        [Fact]
        public async Task Sim_Deleted9030_TypedReported_EmptySaysSo()
        {
            var (mgr, rows) = await NewSim();
            using var owner = mgr;
            var ssWages = new DetailRow("11", "1", "5", "1000", "US", "", "Source", "Taxpayer", "", 120001, "");
            lock (rows) rows.Add(Marked(ssWages, "isDeleted,,,", 0));
            var count = rows.Count;

            var dry = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.WriteDetail("1001", ssWages, dryRun: true));
            Assert.Equal(SyntheticStatusCodes.FieldDeletedInLacerte, dry.StatusCode);
            var real = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.WriteDetail("1001", ssWages));
            Assert.Equal(SyntheticStatusCodes.FieldDeletedInLacerte, real.StatusCode);
            Assert.Equal(count, rows.Count);

            // The seed's "Bill primary wages" row is Series 11 Code 1, blank Prefix / Suffix.
            var wages = new DetailRow("11", "", "1", "", "", "", "Source", "Taxpayer", "", 1, "second wages row");
            var typedDry = await mgr.WriteDetailWithOutcome("1001", wages, dryRun: true);
            Assert.Equal(StatusCodes.Success, typedDry.Status);
            Assert.Equal(95000.00, typedDry.AlreadyAtPlace!.Single().Amount);
            Assert.Contains("a typed row is already at that place", typedDry.VerificationNote);
            Assert.Equal(count, rows.Count);

            var empty = await mgr.WriteDetailWithOutcome("1001", ssWages with { Prefix = "2" }, dryRun: true);
            Assert.Empty(empty.AlreadyAtPlace!);
            Assert.Contains(LacerteSessionManager.DryRunEmptyPlaceNote, empty.VerificationNote);
        }

        // ---- the tools show the state --------------------------------------------------------------

        [Fact]
        public async Task Tools_ReadShowsEntry_WriteShowsAlreadyAtPlace()
        {
            var (mgr, rows) = await NewSim();
            using var owner = mgr;
            lock (rows) rows.Add(new DetailRow("11", "1", "5", "1000", "", "", "Source", "Taxpayer", "isDeleted,,,", 0, ""));
            var tool = new DetailsTools(mgr);

            var read = JsonDocument.Parse(await tool.LacerteDetailRead("1001", series: 11)).RootElement.GetProperty("result").GetProperty("rows");
            var entries = read.EnumerateArray().Select(r => r.GetProperty("Entry").GetString()).ToList();
            Assert.Contains(DetailRowWriter.EntryTyped, entries);
            Assert.Contains(DetailRowWriter.EntryDeleted, entries);
            Assert.True(read[0].TryGetProperty("ImportSrc", out _));

            var write = JsonDocument.Parse(await tool.LacerteDetailWrite("1001", "11", "1", 1, "second", tsj: "Taxpayer", source: "Source", dryRun: true))
                .RootElement.GetProperty("result");
            var at = write.GetProperty("alreadyAtPlace");
            Assert.Equal(1, at.GetArrayLength());
            Assert.Equal(DetailRowWriter.EntryTyped, at[0].GetProperty("entry").GetString());
            Assert.Contains("already has a typed row", write.GetProperty("warning").GetString());

            var refused = JsonDocument.Parse(await tool.LacerteDetailWrite("1001", "11", "5", 1, "", prefix: "1", suffix: "1000", dryRun: true)).RootElement;
            Assert.False(refused.GetProperty("success").GetBoolean());
            Assert.Contains("9030", refused.ToString());
        }

        // ---- the catalog ---------------------------------------------------------------------------

        [Fact]
        public void Catalog_9030_And9029_SayWhatToDo()
        {
            var deleted = SyntheticStatusCodes.StatusTable[SyntheticStatusCodes.FieldDeletedInLacerte];
            Assert.Equal(9030, SyntheticStatusCodes.FieldDeletedInLacerte);
            Assert.Equal("FieldDeletedInLacerte", deleted.Name);
            Assert.Contains("Nothing was written.", deleted.UserMessage);
            Assert.Contains("Leave it unless the preparer says otherwise", deleted.Remediation);

            var calculated = SyntheticStatusCodes.StatusTable[SyntheticStatusCodes.FieldCalculatedByLacerte];
            Assert.Contains("can't be undone from Lacerte's screen", calculated.UserMessage);
        }

        // ---- detail-restore plan flags an ImportSrc it can't put back -------------------------------

        [Fact]
        public void Restore_UnsafeWhenLacerteMarkedTheRow()
        {
            var row = W2();
            var reason = DetailRestoreCommand.UnsafeReason(row, new List<DetailRow> { row with { ImportSrc = "isDeleted,,," } });
            Assert.NotNull(reason);
            Assert.Contains("can't put ImportSrc back", reason);
            Assert.Contains("isDeleted,,,", reason);

            var copies = DetailRestoreCommand.UnsafeReason(row, new List<DetailRow> { row with { ImportSrc = "isCalculated,,," }, row with { ImportSrc = "isCalculated,,," } });
            Assert.Contains("can't put ImportSrc back", copies);

            Assert.Null(DetailRestoreCommand.UnsafeReason(row, new List<DetailRow> { row, row }));
        }

        [Fact]
        public void Restore_WarnsWhenTheBackupsMarkIsGone()
        {
            var mcp = W2() with { Prefix = "1", Code = "5" };
            var calculated = Marked(mcp, "isCalculated,,,", 123457);
            var typed = mcp with { Amount = 123457, Description = "" };

            var warning = DetailRestoreCommand.LostMarkWarning(new List<DetailRow> { calculated }, new List<DetailRow> { typed, mcp }, mcp);
            Assert.StartsWith("CAN'T PUT BACK", warning);
            Assert.Contains("isCalculated,,,", warning);
            Assert.Contains("and typing over an amount Lacerte calculates can't be undone", warning);

            Assert.Null(DetailRestoreCommand.LostMarkWarning(new List<DetailRow> { calculated }, new List<DetailRow> { calculated, mcp }, mcp));
            Assert.Null(DetailRestoreCommand.LostMarkWarning(new List<DetailRow> { typed }, new List<DetailRow> { mcp }, mcp));
            Assert.Null(DetailRestoreCommand.LostMarkWarning(null, new List<DetailRow> { mcp }, mcp));
        }

        // ---- map-diff compare names the deleted state -----------------------------------------------

        private static SnapshotDetailRow Row(string importSrc, string? amount)
            => new SnapshotDetailRow { Series = "11", Prefix = "1", Code = "5", Suffix = "1000", StateAbbr = "US", Source = "Source", Tsj = "Taxpayer", ImportSrc = importSrc, Amount = amount };

        [Fact]
        public void Compare_DeletedOnScreen_AsRun19Printed()
        {
            Assert.Equal(
                "ImportSrc (blank) -> \"isDeleted,,,\"; Amount 123457 -> 0 (deleted on Lacerte's screen: the row stays, with amount 0, and Lacerte does not calculate it again)",
                MapDiffCommand.DescribeColumnChanges(Row("", "123457"), Row("isDeleted,,,", "0")));
            Assert.EndsWith("(no longer marked deleted: typed again)", MapDiffCommand.DescribeColumnChanges(Row("isDeleted,,,", "0"), Row("", "123457")));
            Assert.EndsWith("(deleted on Lacerte's screen: the row stays, with amount 0, and Lacerte does not calculate it again)",
                MapDiffCommand.DescribeColumnChanges(Row("isCalculated,,,", "123457"), Row("isDeleted,,,", "0")));
        }
    }
}
