using System;
using System.Collections.Generic;
using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using LacertMCP.Cli.Commands;
using LacertMCP.Server.Odbc;
using LacertMCP.Server.Schema;
using LacertMCP.Tests.Schema;
using Xunit;
using Xunit.Abstractions;

namespace LacertMCP.Tests.Cli
{
    /// <summary>
    /// Round 22 — `map-diff record-batch`. On the PC one `record` call per row reread two
    /// snapshots and rewrote an 8-12 MB dictionary: 45-170 rows an hour. A batch makes the
    /// same checks per row and writes the file once. Values are made up.
    /// </summary>
    [Collection(CliCollection.Name)]
    public sealed class Round22Tests : IDisposable
    {
        private readonly ITestOutputHelper _out;
        private readonly string _dir;
        private readonly string _dictDir;

        public Round22Tests(ITestOutputHelper output)
        {
            _out = output;
            _dir = Path.Combine(Path.GetTempPath(), "lacerte-round22-" + Guid.NewGuid().ToString("N"));
            _dictDir = NewDictDir("FieldDictionary");
        }

        public void Dispose()
        {
            FieldDictionaryStore.ReplaceFileForTests.Value = null;
            FieldDictionaryLoader.ReloadCaches();
            try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
        }

        private string NewDictDir(string name)
        {
            var dir = Directory.CreateDirectory(Path.Combine(_dir, name)).FullName;
            foreach (var m in Modules.All)
            {
                File.WriteAllText(Path.Combine(dir, m.FileBasename + ".json"), FieldDictionaryLoader.Serialize(m.Char, Array.Empty<FieldDictionaryEntry>()));
            }
            return dir;
        }

        private static string FileOf(string dictDir, char module) => Path.Combine(dictDir, Modules.GetByChar(module)!.FileBasename + ".json");

        private IReadOnlyList<FieldDictionaryEntry> Entries(char module = 'F')
        {
            var parsed = FieldDictionaryLoader.ValidateFile(FileOf(_dictDir, module), module, out var err);
            Assert.True(parsed != null, err);
            return parsed!.Entries;
        }

        private static SnapshotDetailRow Row(string series, string code, string description, string prefix = "1", string suffix = "1000", string? amount = null)
            => new SnapshotDetailRow { Series = series, Prefix = prefix, Code = code, Suffix = suffix, Amount = amount, Description = description };

        private static ClientSnapshot Snap(string module, string c2_5, params SnapshotDetailRow[] rows)
        {
            var s = new ClientSnapshot { Module = module, TaxYear = 2025, Client = "ZZTEST6", TakenAtUtc = "2026-12-23T09:00:00Z", Machine = "TEST-PC", TableForm = "ty21" };
            s.Rows.Add(new SnapshotTableRow
            {
                Table = 2,
                RowKey = "sub=1",
                SubClient = "1",
                Cells = new SortedDictionary<string, string?>(StringComparer.Ordinal) { ["C2_1"] = "1", ["C2_5"] = c2_5 },
            });
            s.DetailRows.AddRange(rows);
            return s;
        }

        private string Save(ClientSnapshot s) => Write(ClientSnapshotReader.ToJson(s));

        private string Write(string text, Encoding? encoding = null)
        {
            var p = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(p, text, encoding ?? new UTF8Encoding(false));
            return p;
        }

        /// <summary>One screen's pair: five values typed, one of them the state a changed table cell also holds.</summary>
        private (string Before, string After) Pair(string module = "F") => (
            Save(Snap(module, "")),
            Save(Snap(module, "OH",
                Row("5100", "817", "OH"),
                Row("5100", "3", "", amount: "100101"),
                Row("5100", "4", "", amount: "0.01234"),
                Row("5100", "5", "Zq typed name"),
                Row("5100", "6", "--"))));

        private static Dictionary<string, object?> R(string id, string code, object expect, string? dataType = null)
        {
            var d = new Dictionary<string, object?>
            {
                ["id"] = id, ["concept"] = "concept " + id, ["form"] = "1041", ["screen"] = "A screen", ["label"] = "Label " + id, ["code"] = code, ["expect"] = expect,
            };
            if (dataType != null) d["dataType"] = dataType;
            return d;
        }

        private static List<Dictionary<string, object?>> FiveRows() => new List<Dictionary<string, object?>>
        {
            R("1041.t.state", "5100:817", "OH"),
            R("1041.t.amount", "5100:3", "100,101"),
            R("1041.t.rate", "5100:4", 0.01234, "decimal"),
            R("1041.t.name", "5100:5", "Zq typed name"),
            R("1041.t.dashes", "5100:6", "--"),
        };

        private (int Exit, string Out, string Err) Batch(object rows, (string Before, string After)? pair, Action<MapDiffCommand.RecordBatchOptions>? with = null)
            => BatchFile(Write(JsonSerializer.Serialize(rows)), pair, with);

        private (int Exit, string Out, string Err) BatchFile(string rowsPath, (string Before, string After)? pair, Action<MapDiffCommand.RecordBatchOptions>? with = null)
        {
            var o = new MapDiffCommand.RecordBatchOptions
            {
                RowsPath = rowsPath, BeforePath = pair?.Before, AfterPath = pair?.After, SchemaDir = _dictDir,
                MachineName = "TEST-PC", Today = new DateTime(2026, 12, 23), ExeDir = _dir,
            };
            with?.Invoke(o);
            var w = new StringWriter();
            var e = new StringWriter();
            var exit = MapDiffCommand.RunRecordBatch(o, w, e);
            return (exit, w.ToString(), e.ToString());
        }

        [Fact]
        public void Batch_WritesTheSameFileAsOneRecordPerRow_InOneWrite()
        {
            var pair = Pair();
            var oneByOne = NewDictDir("OneByOne");
            foreach (var r in FiveRows())
            {
                var e = new StringWriter();
                var exit = MapDiffCommand.RunRecord(new MapDiffCommand.RecordOptions
                {
                    BeforePath = pair.Before, AfterPath = pair.After, Id = (string)r["id"]!, Concept = (string)r["concept"]!, Form = "1041",
                    Screen = "A screen", Label = (string)r["label"]!, Code = (string)r["code"]!, Expect = Convert.ToString(r["expect"], CultureInfo.InvariantCulture),
                    DataType = r.TryGetValue("dataType", out var t) ? (string?)t : null,
                    SchemaDir = oneByOne, MachineName = "TEST-PC", Today = new DateTime(2026, 12, 23), ExeDir = _dir,
                }, new StringWriter(), e);
                Assert.True(exit == 0, e.ToString());
            }

            var writes = 0;
            FieldDictionaryStore.ReplaceFileForTests.Value = (tmp, path) => { writes++; File.Replace(tmp, path, null); };
            var b = Batch(FiveRows(), pair);

            Assert.True(b.Exit == 0, b.Err);
            Assert.Equal(1, writes);
            Assert.Equal(File.ReadAllText(FileOf(oneByOne, 'F')), File.ReadAllText(FileOf(_dictDir, 'F')));
            Assert.Contains("5 added, 0 updated, 0 refused, of 5 row(s)", b.Out);
            Assert.Contains("Data types: amount 1, decimal 1, text 3 (4 inferred", b.Out);
            Assert.Equal(string.Empty, b.Err);
        }

        [Fact]
        public void Batch_RunAgain_UpdatesTheSameEntries()
        {
            var pair = Pair();
            Assert.Equal(0, Batch(FiveRows(), pair).Exit);
            var first = File.ReadAllText(FileOf(_dictDir, 'F'));
            var again = Batch(FiveRows(), pair);
            Assert.Equal(0, again.Exit);
            Assert.Contains("0 added, 5 updated", again.Out);
            Assert.Equal(first, File.ReadAllText(FileOf(_dictDir, 'F')));
        }

        [Fact]
        public void Batch_ListsEachRefusedRow_AndWritesTheRest()
        {
            var rows = FiveRows();
            rows[1]["expect"] = "999";                            // the row holds another value
            rows[3]["code"] = "5100:99";                          // nothing changed there
            rows[4]["id"] = "not a valid id!";                    // would make the whole file invalid
            rows.Add(R("1041.t.state_again", "5100:817", "OH"));  // the cell row 1 already maps
            var b = Batch(rows, Pair());

            Assert.Equal(MapDiffCommand.ExitSomeRefused, b.Exit);
            Assert.Equal(new[] { "1041.t.rate", "1041.t.state" }, Entries().Select(e => e.Id));
            Assert.Contains("Refused 4 of 6 row(s), not recorded:", b.Err);
            Assert.Contains("row 2 (1041.t.amount): Refusing: the row --code 5100:3 picked does not hold the expected value '999'", b.Err);
            Assert.Contains("row 4 (1041.t.name): Refusing: --code 5100:99 matches no added or changed detail row", b.Err);
            Assert.Contains("row 5 (not a valid id!): Refusing to write: the new entry is invalid", b.Err);
            Assert.Contains("row 6 (1041.t.state_again): Refusing: detail Series 5100 Code 817 Suffix 1000 is already mapped as '1041.t.state'", b.Err);
            Assert.DoesNotContain("# map-diff:", b.Err);          // not every change again for each refused row
            Assert.Contains("2 added, 0 updated, 4 refused, of 6 row(s)", b.Out);
        }

        [Fact]
        public void Batch_WithEveryRowRefused_LeavesTheFileAlone()
        {
            var writes = 0;
            FieldDictionaryStore.ReplaceFileForTests.Value = (tmp, path) => writes++;
            var rows = FiveRows();
            foreach (var r in rows) r["expect"] = "nothing like it";
            var b = Batch(rows, Pair());
            Assert.Equal(1, b.Exit);
            Assert.Equal(0, writes);
            Assert.Empty(Entries());
            Assert.Contains("Nothing was written.", b.Err);
            Assert.DoesNotContain("# Wrote", b.Out);
        }

        [Fact]
        public void Batch_OneIdForTwoCells_KeepsTheFirst()
        {
            var b = Batch(new[] { R("1041.t.x", "5100:3", "100101"), R("1041.t.x", "5100:5", "Zq typed name") }, Pair());
            Assert.Equal(MapDiffCommand.ExitSomeRefused, b.Exit);
            Assert.Equal(3, Assert.Single(Entries()).Code);
            Assert.Contains("row 2 (1041.t.x): Refusing: id '1041.t.x' already maps to detail Series 5100 Code 3", b.Err);
        }

        [Fact]
        public void Batch_RowsMayNameTheirOwnPair_ButOneBatchWritesOneModule()
        {
            var first = Pair();
            var second = (Before: Save(Snap("F", "")), After: Save(Snap("F", "", Row("4600", "90", "KY"))));
            var estate = Pair("T");
            var missing = Path.Combine(_dir, "no-such.json");

            Dictionary<string, object?> With(Dictionary<string, object?> r, string before, string after)
            {
                r["before"] = before;
                r["after"] = after;
                return r;
            }
            var b = Batch(new[]
            {
                R("1041.t.state", "5100:817", "OH"),
                With(R("1041.t.other", "4600:90", "KY"), second.Before, second.After),
                With(R("706.t.state", "5100:817", "OH"), estate.Before, estate.After),
                With(R("1041.t.gone1", "5100:3", "1"), first.Before, missing),
                With(R("1041.t.gone2", "5100:4", "1"), first.Before, missing),
            }, first);

            Assert.Equal(MapDiffCommand.ExitSomeRefused, b.Exit);
            Assert.Equal(new[] { "1041.t.other", "1041.t.state" }, Entries().Select(e => e.Id));
            Assert.Empty(Entries('T'));
            Assert.Contains("row 3 (706.t.state): Refusing: its snapshots are of module T", b.Err);
            Assert.Contains("rows 4-5: --after: snapshot file", b.Err);

            var none = Batch(new[] { R("1041.t.state", "5100:817", "OH") }, null);
            Assert.Equal(1, none.Exit);
            Assert.Contains("No snapshot pair", none.Err);
        }

        [Fact]
        public void Batch_ReadsWhatPowerShellWrites()
        {
            // ConvertTo-Json: one row is an object; Import-Csv makes every value text, blank when empty; Windows PowerShell saves UTF-16.
            var json = "{ \"ID\": \"1041.t.amount\", \"Concept\": \"c\", \"form\": \"1041\", \"line\": \"\", \"data-type\": \"\", \"notes\": null, \"screen\": \"5 \u2013 Income\", " +
                       "\"label\": \"Montr\u00e9al\", \"max-length\": \"\", \"expect\": \"100101\", \"code\": \"5100:3\", \"prefix\": \"1\", \"suffix\": \"1000\", \"ignore\": [\"C2_5\"] }";
            var b = BatchFile(Write(json, Encoding.Unicode), Pair());
            Assert.True(b.Exit == 0, b.Err);
            var e = Assert.Single(Entries());
            Assert.Equal(("5 \u2013 Income", "Montr\u00e9al", "amount"), (e.Screen, e.Label, e.DataType));
            Assert.Null(e.Line);
            Assert.Null(e.MaxLength);
        }

        [Theory]
        [InlineData("[{\"id\":\"a\",\"sufix\":\"1\"}]", "row 1: unknown key 'sufix'.")]
        [InlineData("[{\"id\":\"a\"},{\"suffix\":\"one\"}]", "row 2: 'suffix' must be a whole number (got 'one').")]
        [InlineData("[{\"dataType\":\"text\",\"data-type\":\"amount\"}]", "row 1: 'data-type' is given twice.")]
        [InlineData("[{\"expect\":[\"a\"]}]", "row 1: 'expect' must be a single value.")]
        [InlineData("[1]", "row 1 is not an object.")]
        [InlineData("[]", "has no rows.")]
        [InlineData("[{", "is not valid JSON")]
        public void Batch_ARowsFileWithAMistake_RecordsNothing(string json, string message)
        {
            var b = BatchFile(Write(json), Pair());
            Assert.Equal(1, b.Exit);
            Assert.Contains(message, b.Err);
            Assert.Empty(Entries());
        }

        [Fact]
        public void Batch_ARowsFileThatIsNotUtf8_OrIsMissing_IsRefused()
        {
            var ansi = Write("[{\"label\":\"5 \u2013 Income\"}]", Encoding.GetEncoding(1252));
            Assert.Contains("is not UTF-8", BatchFile(ansi, Pair()).Err);
            var gone = BatchFile(Path.Combine(_dir, "gone.json"), Pair());
            Assert.Equal(1, gone.Exit);
            Assert.Contains("--rows", gone.Err);
        }

        [Fact]
        public void Batch_FiveHundredRows_IntoThirteenThousandEntries_IsFast()
        {
            File.WriteAllText(FileOf(_dictDir, 'I'), FieldDictionaryLoader.Serialize('I', FieldDictionaryScaleTests.PhaseBSized(13_000)));
            var old = Enumerable.Range(0, 13_000).Select(i => MapDiffLargePairTests.Row(100 + i / 400, i % 400, (500_000 + i).ToString(CultureInfo.InvariantCulture))).ToList();
            var typed = Enumerable.Range(0, 500).Select(i => MapDiffLargePairTests.Row(9000, i, (100_000 + i).ToString(CultureInfo.InvariantCulture))).ToList();
            var pair = (Save(MapDiffLargePairTests.Snap("2026-12-23T09:00:00Z", old)), Save(MapDiffLargePairTests.Snap("2026-12-23T09:10:00Z", typed.Concat(old))));
            var rows = Enumerable.Range(0, 500).Select(i => R("1040.batch.c" + i, "9000:" + i, 100_000 + i)).ToList();

            var sw = Stopwatch.StartNew();
            var b = Batch(rows, pair);
            sw.Stop();
            _out.WriteLine($"record-batch of 500 rows into 13,000 entries: {sw.ElapsedMilliseconds} ms");
            Assert.True(b.Exit == 0, b.Err);
            Assert.Equal(13_500, Entries('I').Count);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"record-batch took {sw.ElapsedMilliseconds} ms.");
        }

        [Fact]
        public void Compare_RepeatedRows_AreMatchedOneForOne()
        {
            SnapshotDetailRow X() => Row("11", "3", "", amount: "5");
            var more = MapDiff.Compute(Snap("I", "", X(), X()), Snap("I", "", X(), X(), X()));
            Assert.Single(more.DetailAdded);
            Assert.Empty(more.DetailChanged);
            var fewer = MapDiff.Compute(Snap("I", "", X(), X(), X()), Snap("I", "", X()));
            Assert.Equal(2, fewer.DetailRemoved.Count);
            var changed = MapDiff.Compute(Snap("I", "", X(), X()), Snap("I", "", Row("11", "3", "", amount: "6"), X()));
            Assert.Equal("6", Assert.Single(changed.DetailChanged).After!.Amount);
        }

        [Fact]
        public void TheCommand_ParsesItsOptions()
        {
            var command = MapDiffCommand.Build();
            Assert.Empty(command.Parse(new[] { "record-batch", "--rows", "r.json", "--before", "b.json", "--after", "a.json", "--ignore", "C1_42" }).Errors);
            Assert.NotEmpty(command.Parse(new[] { "record-batch", "--before", "b.json" }).Errors);
        }

        [Theory]
        [InlineData(new[] { 1, 2, 3, 7 }, "1-3, 7")]
        [InlineData(new[] { 5 }, "5")]
        [InlineData(new[] { 9, 1, 2 }, "1-2, 9")]
        public void Ranges_AreShort(int[] numbers, string expected) => Assert.Equal(expected, MapDiffCommand.Ranges(numbers));
    }
}
