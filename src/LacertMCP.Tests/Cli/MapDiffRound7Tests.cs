using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using LacertMCP.Cli.Commands;
using LacertMCP.Server.Odbc;
using LacertMCP.Server.Schema;
using Xunit;

namespace LacertMCP.Tests.Cli
{
    /// <summary>
    /// Round 7 — map-diff record on a real Lacerte entry. The v0.2.16 run typed a
    /// first name on ZZTEST3 ("1 - Client Information", "Taxpayer first name"):
    /// DATA1 C1_2 changed, Lacerte filled in C1_22 / C1_37, set C1_42 0 -> 1,
    /// added detail Series 1 Code 1000100002 with the same text, changed Series 1
    /// Code 1000100042 (0 -> 1) and Series 95 Code 799 ("1026" -> "1106").
    /// record refused even with --ignore C1_22 C1_37 C1_42. Names here are made up.
    /// </summary>
    [Collection(CliCollection.Name)]
    public sealed class MapDiffRound7Tests : IDisposable
    {
        private readonly string _dir;
        private readonly string _dictDir;

        public MapDiffRound7Tests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "lacerte-mapdiff7-" + Guid.NewGuid().ToString("N"));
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

        private static SnapshotDetailRow Detail(string series, string code, string? amount, string description)
            => new SnapshotDetailRow { Series = series, Prefix = "0", Code = code, Suffix = "0", Amount = amount, Description = description };

        /// <summary>The blank client before anything was typed.</summary>
        private static ClientSnapshot Blank()
        {
            var s = new ClientSnapshot
            {
                Module = "I",
                TaxYear = 2025,
                Client = "ZZTEST3",
                TakenAtUtc = "2026-12-10T10:20:00Z",
                Machine = "TEST-PC",
                DataPath = @"\\FileSrv\Office Files\Lacerte\25TAX\IDATA",
                TableForm = "ty21",
            };
            s.Rows.Add(new SnapshotTableRow
            {
                Table = 1,
                RowKey = "client",
                Cells = new SortedDictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["C1_0"] = "ZZTEST3", ["C1_2"] = "", ["C1_4"] = "McpClient", ["C1_22"] = "McpClient", ["C1_37"] = "McpClient",
                    ["C1_42"] = "0", ["C1_G13"] = "MCP",
                },
            });
            s.DetailRows.Add(Detail("1", "1000100042", "0", ""));
            s.DetailRows.Add(Detail("95", "799", null, "1026"));
            s.ColumnWidths = new SortedDictionary<string, int>(StringComparer.Ordinal) { ["1|C1_2"] = 15, ["1|C1_22"] = 40 };
            return s;
        }

        /// <summary>What the one entry (first name "Zqpat") changed.</summary>
        private static ClientSnapshot Typed(Action<ClientSnapshot>? more = null)
        {
            var s = Blank();
            s.TakenAtUtc = "2026-12-10T11:06:30Z";
            var row = s.Rows[0].Cells;
            row["C1_2"] = "Zqpat";
            row["C1_22"] = "Zqpat McpClient";
            row["C1_37"] = "McpClient, Zqpat";
            row["C1_42"] = "1";
            s.DetailRows.Clear();
            s.DetailRows.Add(Detail("1", "1000100042", "1", ""));
            s.DetailRows.Add(Detail("95", "799", null, "1106"));
            s.DetailRows.Add(Detail("1", "1000100002", null, "Zqpat"));
            more?.Invoke(s);
            return s;
        }

        private string Save(ClientSnapshot s)
        {
            var p = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(p, ClientSnapshotReader.ToJson(s));
            return p;
        }

        private MapDiffCommand.RecordOptions Opts(string before, string after, params string[] ignore)
            => new MapDiffCommand.RecordOptions
            {
                BeforePath = before,
                AfterPath = after,
                Id = "1040.taxpayer_first_name",
                Concept = "Taxpayer first name",
                Form = "1040",
                SchemaDir = _dictDir,
                MachineName = "TEST-PC",
                Today = new DateTime(2026, 12, 10),
                ExeDir = _dir,
                Expect = "Zqpat",
                Screen = "1 - Client Information",
                Label = "Taxpayer first name",
                Ignore = ignore,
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
        public void Compute_LeavesOutLacertesOwnChanges_AndKeepsTheEntryWithItsCopy()
        {
            var diff = MapDiff.Compute(Blank(), Typed(), new[] { "C1_42" });

            var cell = Assert.Single(diff.CellChanges);
            Assert.Equal("C1_2", cell.Field);
            var copy = Assert.Single(cell.DetailCopies!);
            Assert.Equal("1000100002", copy.Code);
            Assert.Empty(diff.DetailAdded);
            Assert.Empty(diff.DetailChanged);
            Assert.Empty(diff.DetailRemoved);

            var reasons = diff.Dropped.Select(d => (d.Cell?.Field ?? d.Detail!.After!.Series + ":" + d.Detail.After.Code, d.Reason)).ToList();
            Assert.Contains(("C1_22", MapDiff.FilledInReason), reasons);
            Assert.Contains(("C1_37", MapDiff.FilledInReason), reasons);
            Assert.Contains(("C1_42", "--ignore C1_42"), reasons);
            Assert.Contains(("95:799", MapDiff.BookkeepingReason), reasons);
            Assert.Contains(reasons, r => r.Item1 == "1:1000100042" && r.Reason.Contains("C1_42") && r.Reason.Contains("left out with it"));
            Assert.Contains(reasons, r => r.Item1 == "1:1000100002" && r.Reason.Contains("C1_2") && r.Reason.Contains("part of that change"));
        }

        [Fact]
        public void Record_TheFirstNameEntry_WithIgnoreC1_42_WritesOneEntryWithScreenLabelAndWidth()
        {
            var r = Run((w, e) => MapDiffCommand.RunRecord(Opts(Save(Blank()), Save(Typed()), "C1_42"), w, e));
            Assert.True(r.exit == 0, r.stderr);

            var entry = Assert.Single(Individual());
            Assert.Equal(FieldDictionaryLoader.KindField, entry.Kind);
            Assert.Equal(1, entry.Table);
            Assert.Equal("C1_2", entry.Field);
            Assert.Equal("1 - Client Information", entry.Screen);
            Assert.Equal("Taxpayer first name", entry.Label);
            Assert.Equal(15, entry.MaxLength);
            Assert.Contains("Lacerte also keeps it as detail row", r.stdout);
            Assert.Contains("1000100002", r.stdout);
            Assert.Contains("Left out:", r.stdout);
            Assert.Contains("holds 15 characters", r.stdout);
        }

        [Fact]
        public void Record_WithoutIgnoringTheFlag_RefusesAndNamesTheIgnoreToAdd()
        {
            var r = Run((w, e) => MapDiffCommand.RunRecord(Opts(Save(Blank()), Save(Typed())), w, e));
            Assert.Equal(1, r.exit);
            Assert.Contains("C1_42: 0 -> 1", r.stderr);
            Assert.Contains("--ignore C1_42", r.stderr);
            // The entry itself and Lacerte's own changes are never suggested.
            Assert.DoesNotContain("--ignore C1_2 ", r.stderr + " ");
            Assert.DoesNotContain("--ignore 95:799", r.stderr);
            Assert.Empty(Individual());
        }

        [Fact]
        public void Record_IgnoresDetailRowsBySeriesAndCode()
        {
            // Another detail row that changed by itself: series 7 code 12.
            Func<ClientSnapshot> typed = () => Typed(s => s.DetailRows.Add(Detail("7", "12", "3", "")));
            var refused = Run((w, e) => MapDiffCommand.RunRecord(Opts(Save(Blank()), Save(typed()), "C1_42"), w, e));
            Assert.Equal(1, refused.exit);
            Assert.Contains("--ignore 7:12", refused.stderr);

            var byCode = Run((w, e) => MapDiffCommand.RunRecord(Opts(Save(Blank()), Save(typed()), "C1_42", "7:12"), w, e));
            Assert.True(byCode.exit == 0, byCode.stderr);
            Assert.Contains("--ignore 7:12", byCode.stdout);

            File.WriteAllText(Path.Combine(_dictDir, Modules.GetByChar('I')!.FileBasename + ".json"), FieldDictionaryLoader.Serialize('I', Array.Empty<FieldDictionaryEntry>()));
            var bySeries = Run((w, e) => MapDiffCommand.RunRecord(Opts(Save(Blank()), Save(typed()), "C1_42", "7:*"), w, e));
            Assert.True(bySeries.exit == 0, bySeries.stderr);
        }

        [Theory]
        [InlineData("95:")]
        [InlineData("x:1")]
        [InlineData("1:2:3")]
        [InlineData("C1 42")]
        public void Ignore_AMalformedValue_IsRefused(string token)
        {
            var r = Run((w, e) => MapDiffCommand.RunRecord(Opts(Save(Blank()), Save(Typed()), token), w, e));
            Assert.Equal(1, r.exit);
            Assert.Contains("is neither a column", r.stderr);
            var c = Run((w, e) => MapDiffCommand.RunCompare(Save(Blank()), Save(Typed()), false, new[] { token }, w, e));
            Assert.Equal(1, c.exit);
        }

        [Fact]
        public void Compare_ShowsWhatWasLeftOutAndWhy()
        {
            var r = Run((w, e) => MapDiffCommand.RunCompare(Save(Blank()), Save(Typed()), false, Array.Empty<string>(), w, e));
            Assert.Equal(0, r.exit);
            Assert.Contains("DATA1 [client] C1_2: (blank) -> Zqpat", r.stdout);
            Assert.Contains("(Lacerte's copy as a detail row: Series 1", r.stdout);
            Assert.Contains("Left out (", r.stdout);
            Assert.Contains(MapDiff.BookkeepingReason, r.stdout);
            Assert.Contains(MapDiff.FilledInReason, r.stdout);
            // C1_42 is not ignored here, so it is a change of its own, and its copy goes with it.
            Assert.Contains("DATA1 [client] C1_42: 0 -> 1", r.stdout);
            Assert.Contains("left out.", r.stdout);

            var json = Run((w, e) => MapDiffCommand.RunCompare(Save(Blank()), Save(Typed()), true, new[] { "C1_42" }, w, e));
            using var doc = JsonDocument.Parse(json.stdout);
            Assert.True(doc.RootElement.GetProperty("dropped").GetArrayLength() >= 5);
            var cell = Assert.Single(doc.RootElement.GetProperty("cellChanges").EnumerateArray());
            Assert.Equal("1000100002", cell.GetProperty("detailCopies")[0].GetProperty("code").GetString());
        }

        [Fact]
        public void Copy_BySameText_InAnotherSeries_IsPartOfTheCellChange()
        {
            // A G column has no code rule; the same text still ties the row to it.
            var before = Blank();
            var after = Blank();
            after.TakenAtUtc = "2026-12-10T11:06:30Z";
            after.Rows[0].Cells["C1_G13"] = "Zqnote";
            after.DetailRows.Add(Detail("3", "41", null, "Zqnote"));
            var diff = MapDiff.Compute(before, after);
            var cell = Assert.Single(diff.CellChanges);
            Assert.Equal("C1_G13", cell.Field);
            Assert.Single(cell.DetailCopies!);
            Assert.Empty(diff.DetailAdded);
        }

        [Fact]
        public void Copy_ByText_NeedsTextNotANumber_AndOneCell()
        {
            var before = Blank();
            var after = Blank();
            after.Rows[0].Cells["C1_G13"] = "12";
            after.DetailRows.Add(Detail("3", "41", null, "12"));
            var diff = MapDiff.Compute(before, after);
            Assert.Single(diff.DetailAdded);
            Assert.Null(diff.CellChanges.Single().DetailCopies);
        }

        [Fact]
        public void OnlyLacertesOwnChanges_RecordSaysNothingToRecord()
        {
            var after = Blank();
            after.DetailRows[1].Description = "1106";
            var r = Run((w, e) => MapDiffCommand.RunRecord(Opts(Save(Blank()), Save(after)), w, e));
            Assert.Equal(1, r.exit);
            Assert.Contains("only changes Lacerte makes by itself", r.stderr);
        }

        [Fact]
        public void NameColumns_AreLeftOutOnlyForIndividual()
        {
            Assert.True(MapDiff.IsFilledInByLacerte('I', 1, "C1_22"));
            Assert.True(MapDiff.IsFilledInByLacerte('I', 1, "c1_37"));
            Assert.False(MapDiff.IsFilledInByLacerte('C', 1, "C1_37"));
            Assert.False(MapDiff.IsFilledInByLacerte('I', 2, "C1_22"));
            Assert.Equal(1000100002L, MapDiff.CopyCode(1, "C1_2"));
            Assert.Equal(1000100042L, MapDiff.CopyCode(1, "c1_42"));
            Assert.Null(MapDiff.CopyCode(1, "C1_G13"));
            Assert.Null(MapDiff.CopyCode(2, "C2_5"));
        }

        [Fact]
        public void A_DetailEntry_StillRecords_WithTheBookkeepingRowLeftOut()
        {
            var before = Blank();
            before.DetailRows.Add(Detail("10", "55", "0", ""));
            var after = Blank();
            after.DetailRows[1].Description = "1106";
            after.DetailRows.Add(Detail("10", "55", "2500", ""));
            after.DetailRows.RemoveAll(d => d.Series == "10" && d.Amount == "0");
            var o = Opts(Save(before), Save(after));
            o.Expect = "2500";
            o.Id = "1040.some_amount";
            var r = Run((w, e) => MapDiffCommand.RunRecord(o, w, e));
            Assert.True(r.exit == 0, r.stderr);
            var entry = Assert.Single(Individual());
            Assert.Equal(FieldDictionaryLoader.KindDetail, entry.Kind);
            Assert.Equal(10, entry.Series);
            Assert.Equal(55, entry.Code);
        }
    }
}
