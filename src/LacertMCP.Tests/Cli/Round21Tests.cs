using System;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Parsing;
using System.IO;
using System.Linq;
using CliProgram = LacertMCP.Cli.Program;
using LacertMCP.Cli.Commands;
using LacertMCP.Server.Odbc;
using LacertMCP.Server.Schema;
using Xunit;

namespace LacertMCP.Tests.Cli
{
    /// <summary>
    /// Round 21 — `map-diff record` refused typed detail rows as "a row Lacerte changes by
    /// itself (Lacerte's copy of ...)" whenever a changed table cell held the same text.
    /// Seen on Estate, Exempt and Fiduciary returns: DATA2 C2_5 = "OH" claimed the typed
    /// state fields 5100:817 and 4600:90 (suffix 1000) that also held "OH". A row is a copy
    /// only in Lacerte's copy range (Series 1 or 2, Code 1000000000 or more). Also: an
    /// `--expect` value of `--` was read as the end-of-options marker. Values are made up.
    /// </summary>
    [Collection(CliCollection.Name)]
    public sealed class Round21Tests : IDisposable
    {
        private readonly string _dir;
        private readonly string _dictDir;

        public Round21Tests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "lacerte-round21-" + Guid.NewGuid().ToString("N"));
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

        private static SnapshotDetailRow Row(string series, string code, string description, string prefix = "0", string suffix = "0", string? amount = null)
            => new SnapshotDetailRow { Series = series, Prefix = prefix, Code = code, Suffix = suffix, Amount = amount, Description = description };

        /// <summary>A Fiduciary test client with one DATA2 row; <paramref name="c2_5"/> is the cell that held "OH" on the PC.</summary>
        private static ClientSnapshot Snap(string c2_5, params SnapshotDetailRow[] rows)
        {
            var s = new ClientSnapshot
            {
                Module = "F",
                TaxYear = 2025,
                Client = "ZZTEST6",
                TakenAtUtc = "2026-12-18T09:00:00Z",
                Machine = "TEST-PC",
                TableForm = "ty21",
            };
            s.Rows.Add(new SnapshotTableRow
            {
                Table = 1,
                RowKey = "client",
                Cells = new SortedDictionary<string, string?>(StringComparer.Ordinal) { ["C1_0"] = "ZZTEST6", ["C1_1"] = "Zq Test Trust" },
            });
            s.Rows.Add(new SnapshotTableRow
            {
                Table = 2,
                RowKey = "sub=1",
                SubClient = "1",
                Cells = new SortedDictionary<string, string?>(StringComparer.Ordinal) { ["C2_1"] = "1", ["C2_5"] = c2_5 },
            });
            foreach (var r in rows) s.DetailRows.Add(r);
            return s;
        }

        /// <summary>One screen's pair: the state typed in two detail fields, and DATA2 C2_5 now "OH" as well.</summary>
        private (string before, string after) StatePair(params SnapshotDetailRow[] extraAfter)
        {
            var after = new List<SnapshotDetailRow>
            {
                Row("5100", "817", "OH", prefix: "1"),
                Row("4600", "90", "OH", suffix: "1000"),
            };
            after.AddRange(extraAfter);
            return (Save(Snap("")), Save(Snap("OH", after.ToArray())));
        }

        private string Save(ClientSnapshot s)
        {
            var p = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(p, ClientSnapshotReader.ToJson(s));
            return p;
        }

        private MapDiffCommand.RecordOptions Opts(string before, string after, string id, string? code = null)
            => new MapDiffCommand.RecordOptions
            {
                BeforePath = before,
                AfterPath = after,
                Id = id,
                Concept = "concept " + id,
                Form = "1041",
                SchemaDir = _dictDir,
                MachineName = "TEST-PC",
                Today = new DateTime(2026, 12, 18),
                ExeDir = _dir,
                Expect = "OH",
                Screen = "A screen",
                Label = "State",
                Code = code,
            };

        private IReadOnlyList<FieldDictionaryEntry> Fiduciary()
        {
            var parsed = FieldDictionaryLoader.ValidateFile(Path.Combine(_dictDir, Modules.GetByChar('F')!.FileBasename + ".json"), 'F', out var err);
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
        public void Compute_ATypedRowHoldingACellsText_IsNotThatCellsCopy()
        {
            var (before, after) = StatePair();
            var diff = MapDiff.Compute(ClientSnapshotReader.FromJson(File.ReadAllText(before)), ClientSnapshotReader.FromJson(File.ReadAllText(after)));

            var cell = Assert.Single(diff.CellChanges);
            Assert.Equal("C2_5", cell.Field);
            Assert.Null(cell.DetailCopies);
            Assert.Equal(new[] { "4600:90", "5100:817" },
                diff.DetailAdded.Select(d => d.After!.Series + ":" + d.After.Code).OrderBy(x => x, StringComparer.Ordinal));
            Assert.Empty(diff.Dropped);
        }

        [Theory]
        [InlineData("5100:817", 5100, 817)]
        [InlineData("4600:90", 4600, 90)]
        public void Record_TheTypedRow_WithCode_IsRecorded_AndTheCellIsListed(string code, int series, int rowCode)
        {
            var (before, after) = StatePair();
            var r = Run((w, e) => MapDiffCommand.RunRecord(Opts(before, after, "1041.test.state", code), w, e));
            Assert.True(r.exit == 0, r.stderr);

            var entry = Assert.Single(Fiduciary());
            Assert.Equal(FieldDictionaryLoader.KindDetail, entry.Kind);
            Assert.Equal(series, entry.Series);
            Assert.Equal(rowCode, entry.Code);
            Assert.Equal("text", entry.DataType);
            Assert.DoesNotContain("Lacerte's copy", r.stdout);
            Assert.Contains("Also changed by this entry (--code " + code + "; not recorded):", r.stdout);
            Assert.Contains("C2_5: (blank) -> OH", r.stdout);
        }

        [Fact]
        public void Record_WithoutCode_NamesTheRowsAndTheCell()
        {
            var (before, after) = StatePair();
            var r = Run((w, e) => MapDiffCommand.RunRecord(Opts(before, after, "1041.test.state"), w, e));

            Assert.Equal(1, r.exit);
            Assert.Contains("These detail rows hold 'OH': --code 4600:90, --code 5100:817.", r.stderr);
            Assert.Contains("A table cell holds it too (DATA2 C2_5).", r.stderr);
            Assert.Contains("--ignore 4600:90 --ignore 5100:817", r.stderr);
            Assert.Empty(Fiduciary());
        }

        [Fact]
        public void Record_TheCellWasTheEntry_IgnoringTheRowsRecordsTheCell()
        {
            var (before, after) = StatePair();
            var o = Opts(before, after, "1041.test.cell_state");
            o.Ignore = new[] { "5100:817", "4600:90" };
            var r = Run((w, e) => MapDiffCommand.RunRecord(o, w, e));
            Assert.True(r.exit == 0, r.stderr);

            var entry = Assert.Single(Fiduciary());
            Assert.Equal(FieldDictionaryLoader.KindField, entry.Kind);
            Assert.Equal(2, entry.Table);
            Assert.Equal("C2_5", entry.Field);
        }

        [Theory]
        [InlineData("1", "1000200005")]
        [InlineData("2", "1000200005")]
        public void ARowInTheCopyRange_WithTheCellsText_IsStillItsCopy(string series, string code)
        {
            var (before, after) = StatePair(Row(series, code, "OH"));
            var diff = MapDiff.Compute(ClientSnapshotReader.FromJson(File.ReadAllText(before)), ClientSnapshotReader.FromJson(File.ReadAllText(after)));

            var copy = Assert.Single(Assert.Single(diff.CellChanges).DetailCopies!);
            Assert.Equal(code, copy.Code);
            var dropped = Assert.Single(diff.Dropped);
            Assert.Contains("Lacerte's copy of DATA2 C2_5", dropped.Reason);
            Assert.Equal(2, diff.DetailAdded.Count);

            // Picking the copy is still refused; the typed rows are not.
            var refused = Run((w, e) => MapDiffCommand.RunRecord(Opts(before, after, "1041.test.copy", series + ":" + code), w, e));
            Assert.Equal(1, refused.exit);
            Assert.Contains("a row Lacerte changes by itself (Lacerte's copy of DATA2 C2_5", refused.stderr);
            var typed = Run((w, e) => MapDiffCommand.RunRecord(Opts(before, after, "1041.test.typed", "5100:817"), w, e));
            Assert.True(typed.exit == 0, typed.stderr);
        }

        [Theory]
        [InlineData("1", "1000100002", true)]
        [InlineData("2", "1000000000", true)]
        [InlineData("2.0", "1000200005.0", true)]
        [InlineData("1", "999999999", false)]
        [InlineData("3", "1000100002", false)]
        [InlineData("5100", "817", false)]
        [InlineData("4600", "90", false)]
        [InlineData("x", "1000100002", false)]
        public void IsCopyRow_IsSeries1Or2_WithACodeOfABillionOrMore(string series, string code, bool expected)
            => Assert.Equal(expected, MapDiff.IsCopyRow(Row(series, code, "OH")));

        // ---- an --expect value of "--" -------------------------------------------------------

        [Fact]
        public void KeepDoubleDashValues_JoinsADoubleDashToTheTextOptionBeforeIt()
        {
            Assert.Equal(new[] { "map-diff", "record", "--expect=--", "--screen", "s" },
                CliProgram.KeepDoubleDashValues(new[] { "map-diff", "record", "--expect", "--", "--screen", "s" }));
            Assert.Equal(new[] { "--label=--", "--notes=--" }, CliProgram.KeepDoubleDashValues(new[] { "--label", "--", "--notes", "--" }));

            // Elsewhere "--" keeps its meaning, and other values are untouched.
            var plain = new[] { "tools", "--", "x" };
            Assert.Equal(plain, CliProgram.KeepDoubleDashValues(plain));
            Assert.Equal(new[] { "--", "--expect", "-5" }, CliProgram.KeepDoubleDashValues(new[] { "--", "--expect", "-5" }));
            Assert.Equal(new[] { "--expect=--", "--" }, CliProgram.KeepDoubleDashValues(new[] { "--expect", "--", "--" }));
            Assert.Empty(CliProgram.KeepDoubleDashValues(Array.Empty<string>()));
        }

        [Fact]
        public void Record_ExpectOfDoubleDash_ReachesTheCommandAsTheValue()
        {
            var args = new[]
            {
                "record", "--before", "b.json", "--after", "a.json", "--id", "x", "--concept", "c", "--form", "f",
                "--expect", "--", "--screen", "A screen", "--label", "A label",
            };
            var command = MapDiffCommand.Build();
            string? Expect(ParseResult parsed)
            {
                var option = parsed.CommandResult.Command.Options.Single(o => o.Name == "expect");
                return parsed.GetValueForOption(option) as string;
            }

            // As typed, the parser takes "--" for the end of the options.
            Assert.NotEmpty(command.Parse(args).Errors);

            var fixedUp = command.Parse(CliProgram.KeepDoubleDashValues(args));
            Assert.Empty(fixedUp.Errors);
            Assert.Equal("--", Expect(fixedUp));
            var screen = fixedUp.CommandResult.Command.Options.Single(o => o.Name == "screen");
            Assert.Equal("A screen", fixedUp.GetValueForOption(screen) as string);
        }

        [Fact]
        public void Record_ADescriptionOfDoubleDash_IsRecorded()
        {
            var before = Save(Snap(""));
            var after = Save(Snap("", Row("5100", "820", "--", prefix: "1")));
            var o = Opts(before, after, "1041.test.dashes");
            o.Expect = "--";
            var r = Run((w, e) => MapDiffCommand.RunRecord(o, w, e));

            Assert.True(r.exit == 0, r.stderr);
            Assert.Equal(820, Assert.Single(Fiduciary()).Code);
        }
    }
}
