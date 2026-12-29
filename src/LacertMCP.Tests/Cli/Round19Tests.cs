using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using LacertMCP.Cli.Commands;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Odbc;
using LacertMCP.Server.Schema;
using LacertMCP.Server.Tools;
using LacertMCP.Tests.Schema;
using Xunit;

namespace LacertMCP.Tests.Cli
{
    /// <summary>
    /// Round 19 — the Phase B mapping run on ZZTEST3 (TY2025, v0.2.28) asked for:
    /// a <c>decimal</c> data type (six Schedule A rate rows and the Form 5471 exchange
    /// rates had none); <c>snapshot</c> to refuse while the client is open in Lacerte
    /// (a snapshot then missed 31 rows of screen 24) and to add <c>.json</c> to an
    /// <c>--out</c> without one; and a way to <c>record</c> a value with a line break
    /// (a Ctrl+E heading stored as "Invoice &amp; Letter&lt;CR&gt;Additional charges").
    /// Values here are made up.
    /// </summary>
    [Collection(CliCollection.Name)]
    public sealed class Round19CliTests : IDisposable
    {
        private readonly string _dir;
        private readonly string _dictDir;

        public Round19CliTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "lacerte-round19-" + Guid.NewGuid().ToString("N"));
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

        private static (int exit, string stdout, string stderr) Run(Func<TextWriter, TextWriter, int> f)
        {
            var o = new StringWriter();
            var e = new StringWriter();
            var exit = f(o, e);
            return (exit, o.ToString(), e.ToString());
        }

        /// <summary>A snapshot source that answers every query with no rows.</summary>
        private sealed class EmptySource : ISnapshotQuerySource
        {
            public int Queries;
            public IReadOnlyList<IReadOnlyDictionary<string, object?>> Query(string sql)
            {
                Queries++;
                if (sql.IndexOf("[DATA1-Client Info]", StringComparison.Ordinal) >= 0)
                {
                    return new[] { (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?> { ["C1_0"] = "ZZTEST3" } };
                }
                return Array.Empty<IReadOnlyDictionary<string, object?>>();
            }

            public void Dispose() { }
        }

        private const string DataPath = @"\\FileSrv\Office Files\Lacerte\25TAX\IDATA";

        // ---- snapshot: the client open in Lacerte -------------------------------------------

        [Fact]
        public void Snapshot_ClientOpenInLacerte_IsRefused_AndNothingIsRead()
        {
            var source = new EmptySource();
            var outPath = Path.Combine(_dir, "before.json");
            string? asked = null;
            var (exit, _, stderr) = Run((o, e) => MapDiffCommand.RunSnapshot("I", 2025, "zztest3", DataPath, outPath, "auto", false,
                cs => source, DateTime.UtcNow, "PC", o, e,
                fileExists: p => { asked = p; return p.EndsWith("ZZTEST3.IL5", StringComparison.Ordinal); }));

            Assert.Equal(1, exit);
            Assert.Equal(Path.Combine(DataPath, "ZZTEST3.IL5"), asked);
            Assert.Contains("ZZTEST3 is open in Lacerte", stderr);
            Assert.Contains("ZZTEST3.IL5", stderr);
            Assert.Contains("only when the client is closed", stderr);
            Assert.Contains("--allow-open", stderr);
            Assert.Contains("Never delete the lock file", stderr);
            Assert.Equal(0, source.Queries);
            Assert.False(File.Exists(outPath));
        }

        [Fact]
        public void Snapshot_AllowOpen_WarnsAndTakesIt()
        {
            var outPath = Path.Combine(_dir, "before.json");
            var (exit, stdout, stderr) = Run((o, e) => MapDiffCommand.RunSnapshot("I", 2025, "ZZTEST3", DataPath, outPath, "auto", false,
                cs => new EmptySource(), DateTime.UtcNow, "PC", o, e, allowOpen: true, fileExists: p => true));

            Assert.True(exit == 0, stderr);
            Assert.Contains("ZZTEST3.IL5 says the client is open in Lacerte", stdout);
            Assert.Contains("--allow-open", stdout);
            Assert.True(File.Exists(outPath));
        }

        [Fact]
        public void Snapshot_ClientClosed_NoWarning()
        {
            var outPath = Path.Combine(_dir, "after.json");
            var (exit, stdout, stderr) = Run((o, e) => MapDiffCommand.RunSnapshot("I", 2025, "ZZTEST3", DataPath, outPath, "auto", false,
                cs => new EmptySource(), DateTime.UtcNow, "PC", o, e, fileExists: p => false));

            Assert.True(exit == 0, stderr);
            Assert.DoesNotContain("open in Lacerte", stdout + stderr);
        }

        [Fact]
        public void Snapshot_OutWithoutExtension_GetsJson()
        {
            var bare = Path.Combine(_dir, "s68a");
            var (exit, stdout, stderr) = Run((o, e) => MapDiffCommand.RunSnapshot("I", 2025, "ZZTEST3", DataPath, bare, "auto", false,
                cs => new EmptySource(), DateTime.UtcNow, "PC", o, e, fileExists: p => false));

            Assert.True(exit == 0, stderr);
            Assert.True(File.Exists(bare + ".json"));
            Assert.False(File.Exists(bare));
            Assert.Contains("s68a.json", stdout);

            // The overwrite check looks at the .json name too.
            var again = Run((o, e) => MapDiffCommand.RunSnapshot("I", 2025, "ZZTEST3", DataPath, bare, "auto", false,
                cs => new EmptySource(), DateTime.UtcNow, "PC", o, e, fileExists: p => false));
            Assert.Equal(1, again.exit);
            Assert.Contains("Refusing to overwrite", again.stderr);

            // Another extension is kept as given.
            var other = Path.Combine(_dir, "s68b.snap");
            Assert.Equal(0, Run((o, e) => MapDiffCommand.RunSnapshot("I", 2025, "ZZTEST3", DataPath, other, "auto", false,
                cs => new EmptySource(), DateTime.UtcNow, "PC", o, e, fileExists: p => false)).exit);
            Assert.True(File.Exists(other));
        }

        // ---- record: decimal, and a value with a line break -----------------------------------

        private static SnapshotDetailRow Row(string series, string code, string? amount, string description, string prefix = "0", string suffix = "1000", string state = "US")
            => new SnapshotDetailRow { Series = series, Prefix = prefix, Code = code, Suffix = suffix, StateAbbr = state, Amount = amount, Description = description };

        private string Save(params SnapshotDetailRow[] rows)
        {
            var s = new ClientSnapshot
            {
                Module = "I",
                TaxYear = 2025,
                Client = "ZZTEST3",
                TakenAtUtc = "2026-12-16T09:00:00Z",
                Machine = "TEST-PC",
                DataPath = DataPath,
                TableForm = "ty21",
            };
            foreach (var r in rows) s.DetailRows.Add(r);
            var p = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(p, ClientSnapshotReader.ToJson(s));
            return p;
        }

        private MapDiffCommand.RecordOptions Opts(string before, string after, string id)
            => new MapDiffCommand.RecordOptions
            {
                BeforePath = before,
                AfterPath = after,
                Id = id,
                Concept = "concept " + id,
                Form = "TEST",
                SchemaDir = _dictDir,
                MachineName = "TEST-PC",
                Today = new DateTime(2026, 12, 16),
                ExeDir = _dir,
                Screen = "25 - Itemized Deductions",
                Label = "A label",
            };

        private FieldDictionaryEntry Recorded(string id)
        {
            var parsed = FieldDictionaryLoader.ValidateFile(Path.Combine(_dictDir, "individual.json"), 'I', out var error);
            Assert.True(parsed != null, error);
            return parsed!.Entries.Single(e => e.Id == id);
        }

        [Fact]
        public void Record_DataTypeDecimal_IsAccepted()
        {
            var o = Opts(Save(), Save(Row("400", "501", "0.01234", "", state: "KY")), "1040.sch_a.rate_test");
            o.Expect = "0.01234";
            o.DataType = "decimal";
            o.Notes = "Stored as a fraction: 0.01234 = 1.234%.";
            var (exit, stdout, stderr) = Run((so, se) => MapDiffCommand.RunRecord(o, so, se));

            Assert.True(exit == 0, stderr);
            Assert.Contains("dataType decimal", stdout);
            Assert.Equal("decimal", Recorded("1040.sch_a.rate_test").DataType);
        }

        [Fact]
        public void Record_RecordedAsPercent_ThenAgainAsDecimal_ChangesTheType()
        {
            var before = Save();
            var after = Save(Row("400", "503", "0.05", "", state: "KY"));
            var first = Opts(before, after, "1040.sch_a.rate_again");
            first.Expect = "0.05";
            first.DataType = "percent";
            Assert.Equal(0, Run((so, se) => MapDiffCommand.RunRecord(first, so, se)).exit);

            var second = Opts(before, after, "1040.sch_a.rate_again");
            second.Expect = "0.05";
            second.DataType = "decimal";
            var (exit, stdout, stderr) = Run((so, se) => MapDiffCommand.RunRecord(second, so, se));

            Assert.True(exit == 0, stderr);
            Assert.Contains("updated '1040.sch_a.rate_again'", stdout);
            Assert.Equal("decimal", Recorded("1040.sch_a.rate_again").DataType);
        }

        [Fact]
        public void Record_UnknownDataType_StillRefused_AndListsDecimal()
        {
            var o = Opts(Save(), Save(Row("400", "501", "0.01234", "")), "1040.sch_a.rate_bad");
            o.Expect = "0.01234";
            o.DataType = "rate";
            var (exit, _, stderr) = Run((so, se) => MapDiffCommand.RunRecord(o, so, se));

            Assert.Equal(1, exit);
            Assert.Contains("decimal", stderr);
        }

        /// <summary>5200:504:0 as the PC saw it: the heading's line break stored as a lone CR.</summary>
        private (string before, string after) HeadingPair()
            => (Save(), Save(Row("5200", "504", null, "Invoice & Letter\rAdditional charges", suffix: "0")));

        [Fact]
        public void Record_ExpectFile_WithALineBreak_MatchesALoneCR()
        {
            var (before, after) = HeadingPair();
            var file = Path.Combine(_dir, "expect.txt");
            File.WriteAllText(file, "Invoice & Letter\r\nAdditional charges\r\n");
            var o = Opts(before, after, "1040.invoice.heading_test");
            o.ExpectFile = file;
            o.DataType = "text";
            var (exit, stdout, stderr) = Run((so, se) => MapDiffCommand.RunRecord(o, so, se));

            Assert.True(exit == 0, stderr);
            Assert.Contains("added '1040.invoice.heading_test'", stdout);
            var e = Recorded("1040.invoice.heading_test");
            Assert.Equal(5200, e.Series);
            Assert.Equal(504, e.Code);
            Assert.Equal(0, e.Suffix);
        }

        [Fact]
        public void Record_ExpectFile_WrongText_IsRefused()
        {
            var (before, after) = HeadingPair();
            var file = Path.Combine(_dir, "expect.txt");
            File.WriteAllText(file, "Invoice & Letter\nOther charges");
            var o = Opts(before, after, "1040.invoice.heading_wrong");
            o.ExpectFile = file;
            var (exit, _, stderr) = Run((so, se) => MapDiffCommand.RunRecord(o, so, se));

            Assert.Equal(1, exit);
            Assert.Contains("does not hold the expected value", stderr);
        }

        [Fact]
        public void Record_ExpectAndExpectFile_Together_AreRefused()
        {
            var (before, after) = HeadingPair();
            var file = Path.Combine(_dir, "expect.txt");
            File.WriteAllText(file, "x");
            var o = Opts(before, after, "1040.invoice.both");
            o.Expect = "x";
            o.ExpectFile = file;
            var (exit, _, stderr) = Run((so, se) => MapDiffCommand.RunRecord(o, so, se));

            Assert.Equal(1, exit);
            Assert.Contains("--expect or --expect-file, not both", stderr);
        }

        [Fact]
        public void Record_ExpectFile_MissingOrEmpty_IsRefused()
        {
            var (before, after) = HeadingPair();
            var missing = Opts(before, after, "1040.invoice.missing");
            missing.ExpectFile = Path.Combine(_dir, "nope.txt");
            var m = Run((so, se) => MapDiffCommand.RunRecord(missing, so, se));
            Assert.Equal(1, m.exit);
            Assert.Contains("--expect-file", m.stderr);

            var empty = Path.Combine(_dir, "empty.txt");
            File.WriteAllText(empty, "  \r\n");
            var o = Opts(before, after, "1040.invoice.empty");
            o.ExpectFile = empty;
            var r = Run((so, se) => MapDiffCommand.RunRecord(o, so, se));
            Assert.Equal(1, r.exit);
            Assert.Contains("is empty", r.stderr);
        }

        [Theory]
        [InlineData("A\rB", "A\nB", true)]
        [InlineData("A\rB", "A\r\nB", true)]
        [InlineData("A\r\nB", "a\nb", true)]
        [InlineData("A\rB", "A B", false)]
        [InlineData("AB", "A\nB", false)]
        public void ValueMatches_LineBreaks(string stored, string expected, bool match)
            => Assert.Equal(match, MapDiff.ValueMatches(stored, expected));
    }

    /// <summary>Round 19 — the dictionary at Phase B's size: the decimal type, and the tool's paging and search.</summary>
    [Collection(LacertMCP.Tests.AccessMapMutationCollection.Name)]
    public sealed class Round19DictionaryTests
    {
        private static JsonElement Result(string json)
        {
            var root = JsonDocument.Parse(json).RootElement;
            Assert.True(root.GetProperty("success").GetBoolean(), json);
            return root.GetProperty("result");
        }

        private static FieldDictionaryEntry Entry(int i, string form, string label, string dataType = "amount")
            => new FieldDictionaryEntry("1040.t.e" + i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture), "Concept " + i, form, null,
                FieldDictionaryLoader.KindDetail, null, null, 500 + i / 100, i % 100, null, 1000, false, true, dataType, null,
                new[] { 2025 }, "TY2025 on the Lacerte PC, 2026-12-16", FieldDictionaryLoader.SourceMapDiff, "Screen " + form, label, null);

        [Fact]
        public void Loader_AcceptsDecimal()
        {
            var text = FieldDictionaryLoader.Serialize('I', new[] { Entry(1, "5471", "Exchange rate", "decimal") });
            Assert.Equal("decimal", FieldDictionaryLoader.Parse(text, 'I').Entries.Single().DataType);
            Assert.Contains("decimal", FieldDictionaryLoader.DataTypes);
            Assert.True(FieldDictionaryLoader.IsNumeric("decimal"));
            Assert.True(FieldDictionaryLoader.IsNumeric("percent"));
            Assert.False(FieldDictionaryLoader.IsNumeric("text"));
            Assert.False(FieldDictionaryLoader.IsNumeric(null));
        }

        [Fact]
        public void FieldWrite_DecimalField_MustBeANumber()
        {
            var label = new FieldLabel("68 - Form 5471", "Exchange rate", null, "decimal", FieldLabels.SourceDictionary, "1040.form5471.rate");
            FieldLabels.AssertFits(label, "C1_900", "1.23456");
            var ex = Assert.Throws<LacerteSDKError>(() => FieldLabels.AssertFits(label, "C1_900", "1.2%"));
            Assert.Equal(SyntheticStatusCodes.ValueTooLong, ex.StatusCode);
            Assert.Contains("a number", (string)ex.Context!["reason"]!);
        }

        private static FieldDictionaryEntry[] ManyEntries()
        {
            var list = new List<FieldDictionaryEntry>();
            for (var i = 0; i < 150; i++) list.Add(Entry(i, "W-2", "Box " + i));
            for (var i = 150; i < 250; i++) list.Add(Entry(i, "1099-INT", i == 200 ? "(1) Interest income" : "Line " + i));
            return list.ToArray();
        }

        [Fact]
        public async Task Tool_PagesALargeDictionary_AndNamesTheForms()
        {
            using (var dict = new TempFieldDictionary())
            {
                dict.Write('I', ManyEntries());
                // Round 25: a search is answered a page at a time; the dictionary isn't listed.
                var first = Result(await new FieldDictionaryTools().LacerteFieldDictionary("I", search: "w-2", limit: 500));

                Assert.Equal(150, first.GetProperty("count").GetInt32());
                Assert.Equal(250, first.GetProperty("totalEntries").GetInt32());
                Assert.Equal(100, first.GetProperty("returnedCount").GetInt32());
                Assert.Equal(100, first.GetProperty("entries").GetArrayLength());
                Assert.True(first.GetProperty("hasMore").GetBoolean());
                Assert.Equal(100, first.GetProperty("nextOffset").GetInt32());
                Assert.Equal(150, first.GetProperty("byForm").GetProperty("W-2").GetInt32());

                var last = Result(await new FieldDictionaryTools().LacerteFieldDictionary("I", search: "w-2", offset: 100));
                Assert.Equal(50, last.GetProperty("returnedCount").GetInt32());
                Assert.False(last.GetProperty("hasMore").GetBoolean());
                Assert.False(last.TryGetProperty("byForm", out _));

                foreach (var (search, offset) in new (string?, int?)[] { (null, null), (null, 100), ("e", null), ("e", 200) })
                {
                    var listing = Result(await new FieldDictionaryTools().LacerteFieldDictionary("I", search: search, offset: offset));
                    Assert.Equal(250, listing.GetProperty("count").GetInt32());
                    Assert.Equal(0, listing.GetProperty("entries").GetArrayLength());
                    Assert.False(listing.GetProperty("hasMore").GetBoolean());
                    Assert.Equal(100, listing.GetProperty("byForm").GetProperty("1099-INT").GetInt32());
                    Assert.Contains("Only the counts", listing.GetProperty("note").GetString());
                    Assert.Equal(search != null, listing.TryGetProperty("byScreen", out _));
                }

                var counts = Result(await new FieldDictionaryTools().LacerteFieldDictionary("I", limit: 0));
                Assert.Equal(250, counts.GetProperty("count").GetInt32());
                Assert.Equal(0, counts.GetProperty("entries").GetArrayLength());
                Assert.Equal(150, counts.GetProperty("byForm").GetProperty("W-2").GetInt32());
            }
        }

        [Fact]
        public async Task Tool_SearchMatchesEveryWord_InTheLabelAndScreenToo()
        {
            using (var dict = new TempFieldDictionary())
            {
                dict.Write('I', ManyEntries());
                var r = Result(await new FieldDictionaryTools().LacerteFieldDictionary("I", search: "1099-INT interest income"));

                Assert.Equal(1, r.GetProperty("count").GetInt32());
                Assert.Equal("1040.t.e0200", r.GetProperty("entries")[0].GetProperty("id").GetString());
                Assert.False(r.GetProperty("hasMore").GetBoolean());

                var screen = Result(await new FieldDictionaryTools().LacerteFieldDictionary("I", search: "screen w-2", limit: 0));
                Assert.Equal(150, screen.GetProperty("count").GetInt32());
            }
        }

        [Theory]
        [InlineData(-1, null, "limit")]
        [InlineData(null, -5, "offset")]
        public async Task Tool_NegativePaging_IsInvalidArgument(int? limit, int? offset, string argument)
        {
            var root = JsonDocument.Parse(await new FieldDictionaryTools().LacerteFieldDictionary("I", limit: limit, offset: offset)).RootElement;
            Assert.False(root.GetProperty("success").GetBoolean());
            Assert.Equal(SyntheticStatusCodes.InvalidArgument, root.GetProperty("statusCode").GetInt32());
            Assert.Equal(argument, root.GetProperty("context").GetProperty("argument").GetString());
        }
    }
}
