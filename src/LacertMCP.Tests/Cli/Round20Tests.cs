using System;
using System.Collections.Generic;
using System.Linq;
using LacertMCP.Cli.Commands;
using LacertMCP.Server.Odbc;
using LacertMCP.Server.Schema;
using Xunit;

namespace LacertMCP.Tests.Cli
{
    /// <summary>
    /// Round 20 — the PC's second B2 note. A Series can be another form in another module
    /// (Series 71 is 1040-NR in Individual but Schedule K-2 in 1120-S; 2300, 2600, 6900 and
    /// 7900 differ too), so rules learned on Individual returns must not silently apply
    /// elsewhere. And signing in inside Lacerte didn't clear the CLI's "not signed in" stop;
    /// only `lacerte-mcp login` did. Values here are made up.
    /// </summary>
    public sealed class Round20Tests
    {
        private static SnapshotDetailRow Row(string series, string code, string? amount, string description = "")
            => new SnapshotDetailRow { Series = series, Prefix = "0", Code = code, Suffix = "1000", StateAbbr = "US", Amount = amount, Description = description };

        private static ClientSnapshot Snap(string module, params SnapshotDetailRow[] rows)
        {
            var s = new ClientSnapshot { Module = module, TaxYear = 2025, Client = "ZZTEST5", TakenAtUtc = "2026-12-17T09:00:00Z", TableForm = "ty21" };
            foreach (var r in rows) s.DetailRows.Add(r);
            return s;
        }

        [Fact]
        public void Bookkeeping_InIndividual_KeepsItsReason()
        {
            var diff = MapDiff.Compute(Snap("I", Row("95", "799", null, "1026")), Snap("I", Row("95", "799", null, "1106")));

            Assert.True(diff.IsEmpty);
            var dropped = Assert.Single(diff.Dropped);
            Assert.Equal(MapDiff.BookkeepingReason, dropped.Reason);
        }

        [Fact]
        public void Bookkeeping_InAnotherModule_IsStillLeftOut_ButSaysItIsAnIndividualRule()
        {
            var diff = MapDiff.Compute(Snap("S", Row("95", "799", null, "1026")), Snap("S", Row("95", "799", null, "1106")));

            var dropped = Assert.Single(diff.Dropped);
            Assert.StartsWith(MapDiff.BookkeepingReason, dropped.Reason);
            Assert.Contains("seen on Individual returns; not checked for module S", dropped.Reason);
            Assert.Contains("report it", dropped.Reason);
            Assert.Equal(MapDiff.BookkeepingReason + MapDiff.NotSeenInModuleNote('S'), MapDiff.BookkeepingReasonOf(Row("95", "799", null), 'S'));
            Assert.Null(MapDiff.BookkeepingReasonOf(Row("71", "799", null), 'S'));
        }

        private static IReadOnlyDictionary<string, object?> Detail(int series, long code, object? amount)
            => new Dictionary<string, object?>
            {
                ["Series"] = series, ["Prefix"] = 1, ["Code"] = code, ["Suffix"] = 1000, ["ImportSrc"] = "", ["Amount"] = amount, ["Description"] = "",
            };

        private static LineUsageCommand.Result Count(char module)
            => LineUsageCommand.Count(
                new[] { (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?> { ["C1_0"] = "CORP01" } },
                module, null, false, Array.Empty<FieldDictionaryEntry>(),
                _ => new[] { Detail(95, 100, 5m), Detail(95, 799, 1m), Detail(1, 1_000_110_084L, 43m), Detail(71, 3, 7m) });

        [Fact]
        public void LineUsage_SkipsAllOfSeries95_OnlyInIndividual()
        {
            Assert.Equal(new[] { "71:3" }, Count('I').Detail.Select(l => l.Line).OrderBy(x => x, StringComparer.Ordinal).ToArray());

            // In 1120-S, Series 95 code 100 is counted; the counter and checksum rows are still left out.
            Assert.Equal(new[] { "71:3", "95:100" }, Count('S').Detail.Select(l => l.Line).OrderBy(x => x, StringComparer.Ordinal).ToArray());
        }

        [Fact]
        public void NotSignedIn_SaysLacertesOwnSignInDoesNotCount_AndRecordNeedsNone()
        {
            var text = OdbcReadGuard.NotSignedInMessage("Sign In (AccountServer)", null);
            Assert.Contains("lacerte-mcp login", text);
            Assert.Contains("neither does signing in inside Lacerte", text);
            Assert.Contains("`lacerte-mcp map-diff record` and `compare` read only snapshot files and need no sign-in", text);
            Assert.Contains("neither does signing in inside Lacerte", OdbcReadGuard.AlreadyOpenMessage("Sign In (AccountServer)"));
        }
    }
}
