using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LacertMCP.Cli.Commands;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Odbc;
using LacertMCP.Server.Session;
using LacertMCP.Server.Session.Fixtures;
using Xunit;
using static LacertMCP.Tests.Session.LiveDetailWriteHarness;

namespace LacertMCP.Tests.Session
{
    /// <summary>
    /// Round 14 — from the v0.2.23 run on the office PC (mapping W-2 codes 5 and 7):
    /// <list type="bullet">
    ///   <item><description>Lacerte marks the Social Security and Medicare wages it derives from the wages with ImportSrc "isCalculated,,,"; a detail write only adds rows and can't set ImportSrc, so writing there is refused (9029);</description></item>
    ///   <item><description><c>map-diff compare</c> printed "Amount 123457 -> 123457" for a row whose only change was ImportSrc: it now names the changed columns.</description></item>
    /// </list>
    /// </summary>
    public sealed class Round14Tests : IDisposable
    {
        private readonly string _dir = NewTempDir();

        public void Dispose() => TryDelete(_dir);

        private static DetailRow Calculated(DetailRow at, double amount = 52000.50)
            => at with { ImportSrc = "isCalculated,,,", Amount = amount, Description = "" };

        // ---- the flag and the place ----------------------------------------------------------------

        [Theory]
        [InlineData("isCalculated,,,", true)]
        [InlineData("IsCalculated", true)]
        [InlineData(" ,isCalculated, ", true)]
        [InlineData("isCalculatedX,,,", false)]
        [InlineData(",,,", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void IsCalculated_ReadsTheFlag(string? importSrc, bool expected)
            => Assert.Equal(expected, DetailRowWriter.IsCalculated(importSrc));

        [Fact]
        public void CalculatedRowAt_SameFormInstanceAndCode_Only()
        {
            var ssWages = new DetailRow("11", "1", "5", "1000", "US", "", "Source", "Taxpayer", "", 120001, "");
            var rows = new[]
            {
                new DetailRow("11", "1", "3", "1000", "US", "", "Source", "Taxpayer", "", 123457, ""),          // typed wages
                new DetailRow("11", "01", "5", "1000", "", "", "Source", "Taxpayer", "isCalculated,,,", 123457, ""), // calculated, blank state
            };
            Assert.Same(rows[1], DetailRowWriter.CalculatedRowAt(rows, ssWages));
            Assert.Null(DetailRowWriter.CalculatedRowAt(rows, ssWages with { Prefix = "2" }));          // a new W-2
            Assert.Null(DetailRowWriter.CalculatedRowAt(rows, ssWages with { Code = "3" }));            // typed, not calculated
            Assert.Null(DetailRowWriter.CalculatedRowAt(new[] { rows[1] with { StateAbbr = "CA" } }, ssWages)); // another state

            // A blank Prefix is 0, as RowMatches reads it.
            var blank = new DetailRow("11", "", "5", "1000", "", "", "Source", "Taxpayer", "", 1, "");
            Assert.NotNull(DetailRowWriter.CalculatedRowAt(new[] { blank with { Prefix = "0", ImportSrc = "isCalculated,,," } }, blank));
        }

        // ---- live: refused before anything happens, dry run included --------------------------------

        [Fact]
        public async Task Live_WriteOverACalculatedAmount_Refused9029_NothingRunNoBackup()
        {
            var db = new FakeDetailDb();
            db.For("SMIT").Add(Calculated(W2()));
            var runner = new FakeDetailWriteRunner();
            using var mgr = NewEnabled(db, runner, _dir);

            var dry = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.WriteDetailWithOutcome("SMIT", W2(), dryRun: true));
            Assert.Equal(SyntheticStatusCodes.FieldCalculatedByLacerte, dry.StatusCode);

            var real = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.WriteDetailWithOutcome("SMIT", W2(), idempotencyKey: "r14-1"));
            Assert.Equal(SyntheticStatusCodes.FieldCalculatedByLacerte, real.StatusCode);
            Assert.Equal(52000.50, real.Context["calculatedAmount"]);
            Assert.Equal("isCalculated,,,", ((string)real.Context["importSrc"]!).Trim());
            Assert.Contains("Nothing was written.", (string)real.Context["reason"]!);
            Assert.Empty(runner.Calls);
            Assert.Empty(Directory.GetFiles(_dir));
            Assert.Single(db.For("SMIT"));
            Assert.Equal("FieldCalculatedByLacerte", real.StatusName);
        }

        [Fact]
        public async Task Live_ANewFormInstance_IsNotAffected()
        {
            var db = new FakeDetailDb();
            db.For("SMIT").Add(Calculated(W2()));
            var runner = new FakeDetailWriteRunner();
            using var mgr = NewEnabled(db, runner, _dir);

            var outcome = await mgr.WriteDetailWithOutcome("SMIT", W2() with { Prefix = "2" }, dryRun: true);
            Assert.Equal(StatusCodes.Success, outcome.Status);
        }

        // ---- simulation behaves the same ------------------------------------------------------------

        [Fact]
        public async Task Sim_WriteOverACalculatedAmount_Refused9029_ANewInstanceIsNot()
        {
            using var mgr = new LacerteSessionManager(new Dictionary<string, string?>());
            await mgr.Register();
            mgr.SetContext(SeedData.DataPathIData2024, 2024, 'I', false);
            var rows = mgr.SimulationStoreForTest!.TryGetModule(SeedData.DataPathIData2024, 2024, 'I')!.Details["1001"];
            var ssWages = new DetailRow("11", "1", "5", "1000", "US", "", "Source", "Taxpayer", "", 120001, "");
            lock (rows) rows.Add(Calculated(ssWages, 123457));
            var count = rows.Count;

            var dry = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.WriteDetail("1001", ssWages, dryRun: true));
            Assert.Equal(SyntheticStatusCodes.FieldCalculatedByLacerte, dry.StatusCode);
            var real = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.WriteDetail("1001", ssWages));
            Assert.Equal(SyntheticStatusCodes.FieldCalculatedByLacerte, real.StatusCode);
            Assert.Equal(count, rows.Count);

            Assert.Equal(StatusCodes.Success, await mgr.WriteDetail("1001", ssWages with { Prefix = "2" }));
            Assert.Equal(count + 1, rows.Count);
        }

        [Fact]
        public void Catalog_9029_SaysNothingWasWritten_AndWhatToDo()
        {
            var info = SyntheticStatusCodes.StatusTable[SyntheticStatusCodes.FieldCalculatedByLacerte];
            Assert.Equal("FieldCalculatedByLacerte", info.Name);
            Assert.Contains("Nothing was written.", info.UserMessage);
            // Round 15 — the remediation now says typing over it is for good (Runs 18b / 19).
            Assert.Contains("typing the amount on that form in Lacerte stops Lacerte calculating it for good", info.Remediation);
        }

        // ---- the W-2 entries ship -------------------------------------------------------------------

        [Theory]
        [InlineData("1040.w2.wages", "1", 3, "(1) Wages, tips, etc. (Ctrl+E if multi-state)")]
        [InlineData("1040.w2.ss_wages", "3", 5, "(3) Social security wages")]
        [InlineData("1040.w2.medicare_wages", "5", 7, "(5) Medicare wages and tips")]
        public void ShippedW2Entries_AreTheOnesRecordedOnThePc(string id, string box, int code, string label)
        {
            var e = LacertMCP.Server.Schema.FieldDictionaryLoader.Load('I').Entries.Single(x => x.Id == id);
            Assert.Equal(LacertMCP.Server.Schema.FieldDictionaryLoader.KindDetail, e.Kind);
            Assert.Equal("W-2", e.Form);
            Assert.Equal(box, e.Line);
            Assert.Equal(11, e.Series);
            Assert.Equal(code, e.Code);
            Assert.Equal(1000, e.Suffix);
            Assert.Null(e.Prefix);            // every W-2, not one instance
            Assert.True(e.NeedsState);
            Assert.Equal("amount", e.DataType);
            Assert.Equal("10 Wages, Salaries, Tips", e.Screen);
            Assert.Equal(label, e.Label);
            Assert.Equal(new[] { 2025 }, e.TaxYears);
            Assert.Equal("TY2025 on the Lacerte PC, 2026-12-11", e.VerifiedOn);
        }

        // ---- map-diff compare names the changed column ---------------------------------------------

        private static SnapshotDetailRow Row(string importSrc, string? amount = "123457")
            => new SnapshotDetailRow { Series = "11", Prefix = "1", Code = "5", Suffix = "1000", StateAbbr = "US", Source = "Source", Tsj = "Taxpayer", ImportSrc = importSrc, Amount = amount };

        [Fact]
        public void Compare_NamesTheChangedColumn_ImportSrcCleared()
        {
            var text = MapDiffCommand.DescribeColumnChanges(Row("isCalculated,,,"), Row(""));
            Assert.StartsWith("ImportSrc \"isCalculated,,,\" -> (blank) (Lacerte's calculated flag was cleared", text);
            Assert.DoesNotContain("Amount", text);
        }

        [Fact]
        public void Compare_NamesEveryChangedColumn()
        {
            var text = MapDiffCommand.DescribeColumnChanges(Row("isCalculated,,,"), Row("", "120001"));
            Assert.Equal("ImportSrc \"isCalculated,,,\" -> (blank); Amount 123457 -> 120001 (Lacerte's calculated flag was cleared: the amount is now a typed one and no longer follows what it was calculated from)", text);
            Assert.Equal("Amount 1 -> 2", MapDiffCommand.DescribeColumnChanges(Row("", "1"), Row("", "2")));
            Assert.Equal("no column differs", MapDiffCommand.DescribeColumnChanges(Row(""), Row("")));
            Assert.EndsWith("(Lacerte now calculates this amount)", MapDiffCommand.DescribeColumnChanges(Row(""), Row("isCalculated,,,")));
        }
    }
}
