using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using LacertMCP.Cli.Commands;
using LacertMCP.Server.Odbc;
using Xunit;
using Xunit.Abstractions;

namespace LacertMCP.Tests.Cli
{
    /// <summary>
    /// Round 22 — a Phase B test client holds thousands of typed detail rows, and one
    /// pair can add hundreds. Comparing two snapshots must stay linear: `record` and
    /// `compare` do it on every call. Values are made up.
    /// </summary>
    public sealed class MapDiffLargePairTests
    {
        private readonly ITestOutputHelper _out;

        public MapDiffLargePairTests(ITestOutputHelper output) => _out = output;

        internal static SnapshotDetailRow Row(int series, int code, string? amount, string description = "", int prefix = 1, int suffix = 1000)
            => new SnapshotDetailRow
            {
                Series = series.ToString(CultureInfo.InvariantCulture),
                Prefix = prefix.ToString(CultureInfo.InvariantCulture),
                Code = code.ToString(CultureInfo.InvariantCulture),
                Suffix = suffix.ToString(CultureInfo.InvariantCulture),
                StateAbbr = "US",
                Amount = amount,
                Description = description,
            };

        internal static ClientSnapshot Snap(string at, IEnumerable<SnapshotDetailRow> rows)
        {
            var s = new ClientSnapshot { Module = "I", TaxYear = 2025, Client = "ZZTEST3", TakenAtUtc = at, Machine = "TEST-PC", TableForm = "ty21" };
            s.DetailRows.AddRange(rows);
            return s;
        }

        /// <summary><paramref name="kept"/> rows in both snapshots, sorted after <paramref name="added"/> new ones (the slow order).</summary>
        internal static (ClientSnapshot Before, ClientSnapshot After) Pair(int kept, int added)
        {
            var old = Enumerable.Range(0, kept).Select(i => Row(100 + i / 400, i % 400, (500_000 + i).ToString(CultureInfo.InvariantCulture))).ToList();
            var typed = Enumerable.Range(0, added).Select(i => Row(10 + i / 400, i % 400, (100_000 + i).ToString(CultureInfo.InvariantCulture))).ToList();
            return (Snap("2026-12-23T09:00:00Z", old), Snap("2026-12-23T09:10:00Z", typed.Concat(old)));
        }

        [Fact]
        public void Compute_ThirteenThousandRows_FiveHundredAdded_IsFast()
        {
            var (before, after) = Pair(13_000, 500);
            var sw = Stopwatch.StartNew();
            var diff = MapDiff.Compute(before, after);
            sw.Stop();
            _out.WriteLine($"compare of 13,000 rows with 500 added: {sw.ElapsedMilliseconds} ms");
            Assert.Equal(500, diff.DetailAdded.Count);
            Assert.Empty(diff.DetailChanged);
            Assert.Empty(diff.DetailRemoved);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"compare took {sw.ElapsedMilliseconds} ms.");
        }
    }
}
