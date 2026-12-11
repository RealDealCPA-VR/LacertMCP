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
    /// Round 8 — the v0.2.17 run entered one W-2 on ZZTEST3 (wages 123457). Lacerte
    /// put the wages in Series 11 Prefix 1 Suffix 1000 codes 3, 5 and 7, set code 6
    /// to 7654 and code 8 to 1790, added description rows 800, 810 and 850, and
    /// moved its save counter (Series 95 Code 798 and Series 1 Code 1000110084,
    /// 43 -> 48), a checksum (Series 1 Code 1000110082) and Series 95 Code 799.
    /// record refused with no way to say which row was meant. Lacerte's F1 Help
    /// on the Wages field says "Screen 10; Code 3". Values here are made up.
    /// </summary>
    [Collection(CliCollection.Name)]
    public sealed class MapDiffRound8Tests : IDisposable
    {
        private readonly string _dir;
        private readonly string _dictDir;

        public MapDiffRound8Tests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "lacerte-mapdiff8-" + Guid.NewGuid().ToString("N"));
            _dictDir = Path.Combine(_dir, "FieldDictionary");
            Directory.CreateDirectory(_dictDir);
            foreach (var m in Modules.All)
            {
                File.WriteAllText(Path.Combine(_dictDir, m.FileBasename + ".json"), FieldDictionaryLoader.Serialize(m.Char, Array.Empty<FieldDictionaryEntry>()));
            }
        }

        public void Dispose()
        {
            FieldDictionaryLoader.ReloadCaches();
            try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
        }

        private static SnapshotDetailRow Row(string series, string code, string? amount, string description, string prefix = "0", string suffix = "0")
            => new SnapshotDetailRow { Series = series, Prefix = prefix, Code = code, Suffix = suffix, Amount = amount, Description = description };

        private static SnapshotDetailRow W2(string code, string? amount, string description = "", string prefix = "1")
            => Row("11", code, amount, description, prefix, "1000");

        private static ClientSnapshot Before()
        {
            var s = new ClientSnapshot
            {
                Module = "I",
                TaxYear = 2025,
                Client = "ZZTEST3",
                TakenAtUtc = "2026-12-11T09:00:00Z",
                Machine = "TEST-PC",
                DataPath = @"\\FileSrv\Office Files\Lacerte\25TAX\IDATA",
                TableForm = "ty21",
            };
            s.Rows.Add(new SnapshotTableRow
            {
                Table = 1,
                RowKey = "client",
                Cells = new SortedDictionary<string, string?>(StringComparer.Ordinal) { ["C1_0"] = "ZZTEST3", ["C1_2"] = "Zqpat" },
            });
            s.DetailRows.Add(Row("95", "798", null, "43"));
            s.DetailRows.Add(Row("95", "799", null, "1026"));
            s.DetailRows.Add(Row("1", "1000110084", "43", ""));
            s.DetailRows.Add(Row("1", "1000110082", null, "A1B2C3"));
            return s;
        }

        /// <summary>One W-2 typed in Lacerte: employer MAPTEST, wages 123457.</summary>
        private static ClientSnapshot Typed(Action<ClientSnapshot>? more = null)
        {
            var s = Before();
            s.TakenAtUtc = "2026-12-11T09:10:00Z";
            s.DetailRows.Clear();
            s.DetailRows.Add(Row("95", "798", null, "48"));
            s.DetailRows.Add(Row("95", "799", null, "1106"));
            s.DetailRows.Add(Row("1", "1000110084", "48", ""));
            s.DetailRows.Add(Row("1", "1000110082", null, "D4E5F6"));
            s.DetailRows.Add(W2("3", "123457"));
            s.DetailRows.Add(W2("5", "123457"));
            s.DetailRows.Add(W2("6", "7654"));
            s.DetailRows.Add(W2("7", "123457"));
            s.DetailRows.Add(W2("8", "1790"));
            s.DetailRows.Add(W2("800", null, "MAPTEST"));
            s.DetailRows.Add(W2("810", null, "1 Test Way"));
            s.DetailRows.Add(W2("850", null, "Testville"));
            more?.Invoke(s);
            return s;
        }

        private string Save(ClientSnapshot s)
        {
            var p = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(p, ClientSnapshotReader.ToJson(s));
            return p;
        }

        private MapDiffCommand.RecordOptions Opts(string before, string after, string? code = null, int? prefix = null)
            => new MapDiffCommand.RecordOptions
            {
                BeforePath = before,
                AfterPath = after,
                Id = "1040.w2.wages",
                Concept = "W-2 box 1 wages",
                Form = "W-2",
                Line = "1",
                SchemaDir = _dictDir,
                MachineName = "TEST-PC",
                Today = new DateTime(2026, 12, 11),
                ExeDir = _dir,
                Expect = "123457",
                Screen = "10 - Wages, Salaries, Tips",
                Label = "Wages, tips, other compensation",
                Code = code,
                Prefix = prefix,
            };

        private IReadOnlyList<FieldDictionaryEntry> Individual()
        {
            var parsed = FieldDictionaryLoader.ValidateFile(Path.Combine(_dictDir, Modules.GetByChar('I')!.FileBasename + ".json"), 'I', out var err);
            Assert.True(parsed != null, err);
            return parsed!.Entries;
        }

        private static (int exit, string stdout, string stderr) Run(Func<TextWriter, TextWriter, int> f)
        {
            var o = new StringWriter();
            var e = new StringWriter();
            var exit = f(o, e);
            return (exit, o.ToString(), e.ToString());
        }

        [Fact]
        public void Compute_LeavesOutTheCounterChecksumAndSaveRows()
        {
            var diff = MapDiff.Compute(Before(), Typed());
            var left = diff.Dropped.Select(d => d.Detail!.After!.Series + ":" + d.Detail.After.Code).ToList();
            Assert.Equal(new[] { "1:1000110082", "1:1000110084", "95:798", "95:799" }, left.OrderBy(x => x, StringComparer.Ordinal));
            Assert.All(diff.Dropped, d => Assert.StartsWith("Lacerte's own bookkeeping: series ", d.Reason));
            Assert.Contains(diff.Dropped, d => d.Reason.Contains("code 798 is a save counter"));
            Assert.Contains(diff.Dropped, d => d.Reason.Contains("code 1000110082 is a checksum"));
            Assert.Equal(8, diff.DetailAdded.Count);
            Assert.Equal(MapDiff.BookkeepingReason, MapDiff.BookkeepingReasonOf(Row("95", "799", null, "1")));
            Assert.Null(MapDiff.BookkeepingReasonOf(Row("95", "797", null, "1")));
        }

        [Fact]
        public void Record_TheW2_WithoutCode_RefusesAndNamesTheRowsHoldingTheValue()
        {
            var r = Run((w, e) => MapDiffCommand.RunRecord(Opts(Save(Before()), Save(Typed())), w, e));
            Assert.Equal(1, r.exit);
            Assert.Contains("These detail rows hold '123457': --code 11:3, --code 11:5, --code 11:7.", r.stderr);
            Assert.Contains("Help (F1)", r.stderr);
            Assert.DoesNotContain("--ignore", r.stderr.Replace("--ignore series", string.Empty));
            Assert.DoesNotContain("95:798", r.stderr.Split(new[] { "Left out" }, StringSplitOptions.None)[0]);
            Assert.Empty(Individual());
        }

        [Theory]
        [InlineData("11:3")]
        [InlineData("3")]
        public void Record_TheW2_WithCode_RecordsThatRow_AndListsTheRest(string code)
        {
            var r = Run((w, e) => MapDiffCommand.RunRecord(Opts(Save(Before()), Save(Typed()), code), w, e));
            Assert.True(r.exit == 0, r.stderr);

            var entry = Assert.Single(Individual());
            Assert.Equal(FieldDictionaryLoader.KindDetail, entry.Kind);
            Assert.Equal(11, entry.Series);
            Assert.Equal(3, entry.Code);
            Assert.Null(entry.Prefix); // round 9: every W-2, not only W-2 #1
            Assert.Equal(1000, entry.Suffix);
            Assert.Equal("amount", entry.DataType);
            Assert.Equal("10 - Wages, Salaries, Tips", entry.Screen);

            Assert.Contains("Also changed by this entry (--code " + code + "; not recorded):", r.stdout);
            Assert.Contains("Code 5 Suffix 1000", r.stdout);
            Assert.Contains("Code 850 Suffix 1000", r.stdout);
            Assert.Contains("Left out:", r.stdout);
            Assert.Contains("save counter", r.stdout);
        }

        [Fact]
        public void Record_CodeOfARowNotHoldingTheValue_IsRefused()
        {
            var r = Run((w, e) => MapDiffCommand.RunRecord(Opts(Save(Before()), Save(Typed()), "11:6"), w, e));
            Assert.Equal(1, r.exit);
            Assert.Contains("does not hold the expected value '123457'", r.stderr);
            Assert.Empty(Individual());
        }

        [Fact]
        public void Record_CodeOfABookkeepingRow_OrNoRow_IsRefused()
        {
            var bookkeeping = Run((w, e) => MapDiffCommand.RunRecord(Opts(Save(Before()), Save(Typed()), "95:798"), w, e));
            Assert.Equal(1, bookkeeping.exit);
            Assert.Contains("a row Lacerte changes by itself", bookkeeping.stderr);

            var none = Run((w, e) => MapDiffCommand.RunRecord(Opts(Save(Before()), Save(Typed()), "11:99"), w, e));
            Assert.Equal(1, none.exit);
            Assert.Contains("matches no added or changed detail row", none.stderr);
        }

        [Fact]
        public void Record_CodeSharedByTwoRows_NeedsPrefix()
        {
            // A second W-2 typed at the same time: prefix 2.
            Func<ClientSnapshot> twice = () => Typed(s => s.DetailRows.Add(W2("3", "123457", prefix: "2")));
            var ambiguous = Run((w, e) => MapDiffCommand.RunRecord(Opts(Save(Before()), Save(twice()), "11:3"), w, e));
            Assert.Equal(1, ambiguous.exit);
            Assert.Contains("matches 2 changed detail rows", ambiguous.stderr);

            var named = Run((w, e) => MapDiffCommand.RunRecord(Opts(Save(Before()), Save(twice()), "11:3", prefix: 1), w, e));
            Assert.True(named.exit == 0, named.stderr);
            // --prefix picks the row to record; the entry still applies to every W-2 (round 9).
            Assert.Null(Assert.Single(Individual()).Prefix);
            Assert.Contains("Prefix 1 is the form's instance number", named.stdout);
        }

        [Theory]
        [InlineData("x:3")]
        [InlineData("1:2:3")]
        [InlineData("11:")]
        public void Record_MalformedCode_IsRefused(string code)
        {
            var r = Run((w, e) => MapDiffCommand.RunRecord(Opts(Save(Before()), Save(Typed()), code), w, e));
            Assert.Equal(1, r.exit);
            Assert.Contains("is not series:code", r.stderr);
        }

        [Fact]
        public void Record_PrefixWithoutCode_IsRefused()
        {
            var r = Run((w, e) => MapDiffCommand.RunRecord(Opts(Save(Before()), Save(Typed()), code: null, prefix: 1), w, e));
            Assert.Equal(1, r.exit);
            Assert.Contains("only narrow --code", r.stderr);
        }

        [Fact]
        public void Record_OneRowHoldingTheValue_SuggestsCodeNotIgnore()
        {
            // Only the wages row and the employer name: one holder.
            var after = Before();
            after.DetailRows.Add(W2("3", "123457"));
            after.DetailRows.Add(W2("800", null, "MAPTEST"));
            var r = Run((w, e) => MapDiffCommand.RunRecord(Opts(Save(Before()), Save(after)), w, e));
            Assert.Equal(1, r.exit);
            Assert.Contains("This detail row holds '123457': --code 11:3.", r.stderr);
        }

        [Fact]
        public void SetByLacerte_CoversTheNameColumnsAndTheFlag_ForIndividualOnly()
        {
            Assert.Equal(MapDiff.FilledInReason, MapDiff.SetByLacerte('I', 1, "C1_22"));
            Assert.Equal(MapDiff.FlagReason, MapDiff.SetByLacerte('I', 1, "c1_42"));
            Assert.Null(MapDiff.SetByLacerte('P', 1, "C1_42"));
            Assert.Null(MapDiff.SetByLacerte('I', 1, "C1_2"));
        }
    }
}
