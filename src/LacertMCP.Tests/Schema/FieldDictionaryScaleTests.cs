using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using LacertMCP.Server.Schema;
using Xunit;
using Xunit.Abstractions;

namespace LacertMCP.Tests.Schema
{
    /// <summary>
    /// Round 19 — the Phase B mapping run's individual.json reached 6,630 entries with
    /// about 6,300 more queued (12,900 or so when done). Every <c>map-diff record</c>
    /// parses the file twice and the server parses it on load, so parsing must stay
    /// linear in the number of entries.
    /// </summary>
    [Collection(LacertMCP.Tests.AccessMapMutationCollection.Name)]
    public class FieldDictionaryScaleTests
    {
        private readonly ITestOutputHelper _out;

        public FieldDictionaryScaleTests(ITestOutputHelper output) => _out = output;

        /// <summary>Detail entries spread over many series, as the PC records them (Prefix included on some).</summary>
        internal static List<FieldDictionaryEntry> PhaseBSized(int count)
        {
            var list = new List<FieldDictionaryEntry>(count);
            for (var i = 0; i < count; i++)
            {
                var series = 10 + (i / 400);
                var code = i % 400;
                // Every fifth entry was recorded with --prefix (Form 8997 / 5471 style rows).
                int? prefix = i % 5 == 0 ? (i % 3) + 1 : (int?)null;
                var suffix = i % 7 == 0 ? 1 : 1000;
                list.Add(new FieldDictionaryEntry(
                    "1040.scale.s" + series.ToString(CultureInfo.InvariantCulture) + "_c" + code.ToString(CultureInfo.InvariantCulture),
                    "Scale test field " + i.ToString(CultureInfo.InvariantCulture), "TEST", null, FieldDictionaryLoader.KindDetail,
                    null, null, series, code, prefix, suffix, false, true, "amount",
                    "Notes the PC writes on each entry, about this long, to keep the file a realistic size.",
                    new[] { 2025 }, "TY2025 on the Lacerte PC, 2026-12-16", FieldDictionaryLoader.SourceMapDiff,
                    "53 - Rental and Royalty Income", "Label " + i.ToString(CultureInfo.InvariantCulture), null));
            }
            return list;
        }

        [Fact]
        public void Parse_ThirteenThousandEntries_IsFast()
        {
            var text = FieldDictionaryLoader.Serialize('I', PhaseBSized(13_000));
            var sw = Stopwatch.StartNew();
            var parsed = FieldDictionaryLoader.Parse(text, 'I');
            sw.Stop();
            _out.WriteLine($"Parse of 13,000 entries: {sw.ElapsedMilliseconds} ms");
            Assert.Equal(13_000, parsed.Entries.Count);
            // Quadratic duplicate checks took tens of seconds at this size.
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Parse took {sw.ElapsedMilliseconds} ms.");
        }

        [Fact]
        public void UpdateMerge_ThirteenThousandRecordedEntries_IsFast()
        {
            var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lacerte-mcp-dictscale-" + Guid.NewGuid().ToString("N"));
            try
            {
                var installed = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(root, "installed")).FullName;
                var release = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(root, "release")).FullName;
                var recorded = PhaseBSized(13_000);
                // The release ships the first 6,000 of them (as reviewed copies) plus nothing else.
                System.IO.File.WriteAllText(System.IO.Path.Combine(installed, "individual.json"), FieldDictionaryLoader.Serialize('I', recorded));
                System.IO.File.WriteAllText(System.IO.Path.Combine(release, "individual.json"), FieldDictionaryLoader.Serialize('I', recorded.Take(6_000)));

                var sw = Stopwatch.StartNew();
                var result = LacertMCP.Cli.Update.FieldDictionaryMerge.Merge(installed, release);
                sw.Stop();
                _out.WriteLine($"Merge of 13,000 into 6,000: {sw.ElapsedMilliseconds} ms");

                Assert.Equal(7_000, result.Kept);
                Assert.Equal(6_000, result.Superseded);
                var merged = FieldDictionaryLoader.ValidateFile(System.IO.Path.Combine(release, "individual.json"), 'I', out var error);
                Assert.True(merged != null, error);
                Assert.Equal(13_000, merged!.Entries.Count);
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"Merge took {sw.ElapsedMilliseconds} ms.");
            }
            finally
            {
                try { System.IO.Directory.Delete(root, recursive: true); } catch { /* best-effort */ }
            }
        }

        [Fact]
        public void Record_IntoAThirteenThousandEntryDictionary_IsFast()
        {
            var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lacerte-mcp-recscale-" + Guid.NewGuid().ToString("N"));
            try
            {
                var dictDir = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(root, "FieldDictionary")).FullName;
                System.IO.File.WriteAllText(System.IO.Path.Combine(dictDir, "individual.json"), FieldDictionaryLoader.Serialize('I', PhaseBSized(13_000)));

                LacertMCP.Server.Odbc.ClientSnapshot Snap(bool typed)
                {
                    var s = new LacertMCP.Server.Odbc.ClientSnapshot
                    {
                        Module = "I", TaxYear = 2025, Client = "ZZTEST3", TakenAtUtc = typed ? "2026-12-16T09:10:00Z" : "2026-12-16T09:00:00Z",
                        Machine = "TEST-PC", DataPath = @"C:\data", TableForm = "ty21",
                    };
                    if (typed)
                    {
                        s.DetailRows.Add(new LacertMCP.Server.Odbc.SnapshotDetailRow { Series = "9", Prefix = "1", Code = "3", Suffix = "1000", StateAbbr = "US", Amount = "100101" });
                    }
                    return s;
                }
                string Save(LacertMCP.Server.Odbc.ClientSnapshot s)
                {
                    var p = System.IO.Path.Combine(root, Guid.NewGuid().ToString("N") + ".json");
                    System.IO.File.WriteAllText(p, LacertMCP.Server.Odbc.ClientSnapshotReader.ToJson(s));
                    return p;
                }

                var opts = new LacertMCP.Cli.Commands.MapDiffCommand.RecordOptions
                {
                    BeforePath = Save(Snap(false)),
                    AfterPath = Save(Snap(true)),
                    Id = "1040.scale.new_one",
                    Concept = "A new field",
                    Form = "TEST",
                    SchemaDir = dictDir,
                    MachineName = "TEST-PC",
                    Today = new DateTime(2026, 12, 16),
                    ExeDir = root,
                    Expect = "100101",
                    Screen = "9 - Scale",
                    Label = "New field",
                };
                var stdout = new System.IO.StringWriter();
                var stderr = new System.IO.StringWriter();
                var sw = Stopwatch.StartNew();
                var exit = LacertMCP.Cli.Commands.MapDiffCommand.RunRecord(opts, stdout, stderr);
                sw.Stop();
                _out.WriteLine($"record into 13,000 entries: {sw.ElapsedMilliseconds} ms");

                Assert.True(exit == 0, stderr.ToString());
                var after = FieldDictionaryLoader.ValidateFile(System.IO.Path.Combine(dictDir, "individual.json"), 'I', out var error);
                Assert.True(after != null, error);
                Assert.Equal(13_001, after!.Entries.Count);
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"record took {sw.ElapsedMilliseconds} ms.");
            }
            finally
            {
                FieldDictionaryLoader.ReloadCaches();
                try { System.IO.Directory.Delete(root, recursive: true); } catch { /* best-effort */ }
            }
        }

        [Fact]
        public void Parse_StillRejectsTwoEntriesOnOneTarget_InALargeFile()
        {
            var entries = PhaseBSized(5_000);
            var first = entries[123];
            entries.Add(new FieldDictionaryEntry("1040.scale.duplicate_target", "Same cell", "TEST", null, FieldDictionaryLoader.KindDetail,
                null, null, first.Series, first.Code, first.Prefix, first.Suffix, false, true, "amount", null,
                new[] { 2025 }, "TY2025 on the Lacerte PC, 2026-12-16", FieldDictionaryLoader.SourceManual, null, null, null));
            var text = FieldDictionaryLoader.Serialize('I', entries);
            var ex = Assert.Throws<System.Text.Json.JsonException>(() => FieldDictionaryLoader.Parse(text, 'I'));
            Assert.Contains("same target", ex.Message);
            Assert.Contains(first.Id, ex.Message);
        }
    }
}
