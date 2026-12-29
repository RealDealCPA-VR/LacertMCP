using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LacertMCP.Cli.Commands;
using LacertMCP.Server.Odbc;
using LacertMCP.Server.Schema;
using Xunit;

namespace LacertMCP.Tests.Cli
{
    /// <summary>
    /// Phase B — <c>lacerte-mcp line-usage</c>: which input lines the returns use, most used first,
    /// which are mapped, and the coverage the roadmap's Phase B exit is measured by. Counts only.
    /// </summary>
    public sealed class LineUsageCommandTests
    {
        private static IReadOnlyDictionary<string, object?> Row(params (string Key, object? Value)[] cells)
            => cells.ToDictionary(c => c.Key, c => c.Value);

        private static IReadOnlyDictionary<string, object?> Detail(int series, long code, object? amount, string importSrc = "", string description = "")
            => Row(("Series", series), ("Prefix", 1), ("Code", code), ("Suffix", 1000), ("ImportSrc", importSrc), ("Amount", amount), ("Description", description));

        private static FieldDictionaryEntry DetailEntry(string id, int series, int code)
            => new FieldDictionaryEntry(id, id, "W-2", null, "detail", null, null, series, code, null, 1000, false, false, "amount", null, null, "test", "map-diff", "10", "x");

        private static FieldDictionaryEntry ColumnEntry(string id, string field)
            => new FieldDictionaryEntry(id, id, "1040", null, "field", 1, field, null, null, null, null, false, false, "text", null, null, "test", "map-diff", "1", "x");

        private static readonly IReadOnlyList<IReadOnlyDictionary<string, object?>> Data1 = new[]
        {
            Row(("C1_0", "SMITH01"), ("C1_2", "ANNA"), ("C1_22", "SMITH ANNA"), ("C1_42", 1), ("C1_9", 0m), ("C1_50", "")),
            Row(("C1_0", "JONES02"), ("C1_2", "BEN"), ("C1_9", 3m)),
            Row(("C1_0", "BROWN03"), ("C1_2", "CARL")),
            Row(("C1_0", "ZZTEST3"), ("C1_2", "TEST")),
        };

        private static readonly Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, object?>>> Details = new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, object?>>>
        {
            ["SMITH01"] = new[]
            {
                Detail(11, 3, 50000m), Detail(11, 5, 50000m, "isCalculated,,,"), Detail(11, 6, 3100m, "isCalculated,,,"),
                Detail(11, 3, 20000m),                        // a second W-2: the client still counts once
                Detail(12, 1, 0m),                            // zero, no description: not used
                Detail(14, 2, null, "", "dependent name"),    // a description counts
                Detail(95, 799, 1m), Detail(1, 1_000_110_084L, 43m),  // Lacerte's bookkeeping
            },
            ["JONES02"] = new[] { Detail(11, 3, 80000m), Detail(11, 5, 80000m) },
            ["ZZTEST3"] = new[] { Detail(11, 3, 1m) },
        };

        private static LineUsageCommand.Result Count(bool includeTest = false, int? limit = null)
            => LineUsageCommand.Count(Data1, 'I', limit, includeTest,
                new[] { DetailEntry("1040.w2.wages", 11, 3), ColumnEntry("1040.taxpayer_first_name", "C1_2") },
                client => Details.TryGetValue(client, out var rows) ? rows : throw new InvalidOperationException("no detail table"));

        [Fact]
        public void Counts_ClientsPerSeriesCode_TypedAndCalculated_LeavingOutBookkeepingAndBlanks()
        {
            var r = Count();
            Assert.Equal(4, r.ClientsListed);
            Assert.Equal(1, r.TestClientsLeftOut);
            Assert.Equal(2, r.ClientsRead);
            Assert.Equal(1, r.ClientsUnreadable);   // BROWN03 has no detail table

            var byLine = r.Detail.ToDictionary(l => l.Line);
            Assert.Equal(new[] { "11:3", "11:5", "11:6", "14:2" }, r.Detail.Select(l => l.Line));
            Assert.Equal((2, 2, 0), (byLine["11:3"].Clients, byLine["11:3"].Typed, byLine["11:3"].Calculated));
            Assert.Equal((2, 1, 1), (byLine["11:5"].Clients, byLine["11:5"].Typed, byLine["11:5"].Calculated));
            Assert.Equal(1, byLine["11:3"].Mapped);
            Assert.Equal(0, byLine["11:5"].Mapped);

            // Typed pairs: 11:3 x2, 11:5 x1, 14:2 x1 = 4; mapped: 11:3 x2.
            Assert.Equal(4, r.TypedPairs);
            Assert.Equal(2, r.TypedPairsMapped);
        }

        [Fact]
        public void Columns_CountValues_LeavingOutTheKeyBlanksZerosAndWhatLacerteSets()
        {
            var r = Count();
            var cols = r.Columns.ToDictionary(c => c.Line);
            Assert.Equal(3, cols["C1_2"].Clients);
            Assert.Equal(1, cols["C1_2"].Mapped);
            Assert.Equal(1, cols["C1_9"].Clients);
            Assert.False(cols.ContainsKey("C1_0"));
            Assert.False(cols.ContainsKey("C1_22"));
            Assert.False(cols.ContainsKey("C1_42"));
            Assert.False(cols.ContainsKey("C1_50"));
            Assert.Equal(4, r.ColumnPairs);
            Assert.Equal(3, r.ColumnPairsMapped);
        }

        [Fact]
        public void TestClients_AndLimit()
        {
            var withTest = Count(includeTest: true);
            Assert.Equal(0, withTest.TestClientsLeftOut);
            Assert.Equal(3, withTest.Detail.Single(l => l.Line == "11:3").Clients);

            var first = Count(limit: 1);
            Assert.Equal(1, first.ClientsRead);
            Assert.Equal(1, first.Detail.Single(l => l.Line == "11:3").Clients);
        }

        private sealed class FakeSource : ISnapshotQuerySource
        {
            public readonly List<string> Sql = new List<string>();
            public IReadOnlyList<IReadOnlyDictionary<string, object?>> Query(string sql)
            {
                Sql.Add(sql);
                if (sql.IndexOf("[DATA1-Client Info]", StringComparison.OrdinalIgnoreCase) >= 0) return Data1;
                var client = sql.Substring(sql.IndexOf("from [", StringComparison.Ordinal) + 6).Split('-')[0];
                return Details.TryGetValue(client, out var rows) ? rows : throw new InvalidOperationException("no detail table");
            }
            public void Dispose() { }
        }

        [Fact]
        public void Run_PrintsCountsOnly_NoClientNumbersNamesOrAmounts_AndWritesTheJson()
        {
            var dir = Path.Combine(Path.GetTempPath(), "lineusage-" + Guid.NewGuid().ToString("N"));
            var outFile = Path.Combine(dir, "usage.json");
            try
            {
                var stdout = new StringWriter();
                var stderr = new StringWriter();
                var source = new FakeSource();
                var exit = LineUsageCommand.Run(source, 'I', 2024, @"\\server\share\24tax\IDATA", null, 60, outFile, false,
                    new[] { DetailEntry("1040.w2.wages", 11, 3) }, stdout, stderr);

                Assert.Equal(0, exit);
                var text = stdout.ToString();
                Assert.Contains("Counts only", text);
                Assert.Contains("11:3", text);
                // Round 25: whether a line is mapped, not by which entry (the report lists every line in use).
                Assert.DoesNotContain("1040.w2.wages", text);
                Assert.Matches(@"(?m)^.*\b11:3\b.*\byes\b", text);
                Assert.Contains("typed detail lines: 2 of 4 (50.0%) are at a mapped Series:Code", text);
                Assert.Contains("1 ZZTEST client(s) left out", text);
                var json = File.ReadAllText(outFile);
                foreach (var secret in new[] { "SMITH01", "JONES02", "BROWN03", "ANNA", "BEN", "50000", "80000", "dependent name" })
                {
                    Assert.DoesNotContain(secret, text);
                    Assert.DoesNotContain(secret, json);
                }
                Assert.Contains("\"format\": \"lacerte-mcp/line-usage/2\"", json);
                Assert.DoesNotContain("1040.w2.wages", json);
                Assert.DoesNotContain(source.Sql, s => s.Contains("ZZTEST3-Detail"));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Theory]
        [InlineData(null, true)]
        [InlineData("", true)]
        [InlineData("  ", true)]
        [InlineData("0", true)]
        [InlineData("0.00", true)]
        [InlineData("12", false)]
        [InlineData("N", false)]
        public void IsBlank(string? value, bool blank) => Assert.Equal(blank, LineUsageCommand.IsBlank(value));

        [Fact]
        public void Run_BadLimit_Exit2()
            => Assert.Equal(2, LineUsageCommand.Run(new FakeSource(), 'I', 2024, "x", 0, 60, null, false,
                Array.Empty<FieldDictionaryEntry>(), new StringWriter(), new StringWriter()));
    }
}
