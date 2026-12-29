using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LacertMCP.Cli.Commands;
using LacertMCP.Cli.Update;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Odbc;
using LacertMCP.Server.Schema;
using LacertMCP.Server.Session;
using LacertMCP.Server.Startup;
using LacertMCP.Server.Web;
using LacertMCP.Tests.Session;
using Xunit;
using static LacertMCP.Tests.Session.LiveDetailWriteHarness;

namespace LacertMCP.Tests.Cli
{
    /// <summary>
    /// Round 9 — the v0.2.18 run recorded the W-2 wages (`record --code 11:3`), but
    /// the entry kept Prefix 1, the W-2 typed. Stage 5.7 then wrote a second W-2
    /// (Prefix 2) and the server refused it with 9012, whose message sent people to
    /// `field-access set`. In Lacerte the Prefix is the form's instance number.
    /// Values here are made up.
    /// </summary>
    [Collection(CliCollection.Name)]
    public sealed class MapDiffRound9Tests : IDisposable
    {
        private readonly string _dir;
        private readonly string _dictDir;

        public MapDiffRound9Tests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "lacerte-mapdiff9-" + Guid.NewGuid().ToString("N"));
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

        private static ClientSnapshot Snap(string counter, bool typed)
        {
            var s = new ClientSnapshot
            {
                Module = "I",
                TaxYear = 2025,
                Client = "ZZTEST3",
                TakenAtUtc = typed ? "2026-12-11T09:10:00Z" : "2026-12-11T09:00:00Z",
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
                    ["C1_0"] = "ZZTEST3", ["C1_2"] = "Zqpat", ["C1_G84"] = counter,
                },
            });
            s.DetailRows.Add(Row("95", "798", null, counter));
            s.DetailRows.Add(Row("1", "1000110084", counter, ""));
            if (typed)
            {
                s.DetailRows.Add(Row("11", "3", "123457", "", "1", "1000"));
                s.DetailRows.Add(Row("11", "5", "123457", "", "1", "1000"));
            }
            return s;
        }

        private string Save(ClientSnapshot s)
        {
            var p = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(p, ClientSnapshotReader.ToJson(s));
            return p;
        }

        private MapDiffCommand.RecordOptions Opts()
            => new MapDiffCommand.RecordOptions
            {
                BeforePath = Save(Snap("43", typed: false)),
                AfterPath = Save(Snap("48", typed: true)),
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
                Code = "11:3",
            };

        private string IndividualPath => Path.Combine(_dictDir, Modules.GetByChar('I')!.FileBasename + ".json");

        private IReadOnlyList<FieldDictionaryEntry> Individual()
        {
            var parsed = FieldDictionaryLoader.ValidateFile(IndividualPath, 'I', out var err);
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
        public void Record_LeavesThePrefixOut_SoTheEntryCoversEveryW2()
        {
            var r = Run((w, e) => MapDiffCommand.RunRecord(Opts(), w, e));
            Assert.True(r.exit == 0, r.stderr);
            var entry = Assert.Single(Individual());
            Assert.Null(entry.Prefix);
            Assert.Equal(11, entry.Series);
            Assert.Equal(3, entry.Code);
            Assert.Equal(1000, entry.Suffix);
            Assert.Contains("added '1040.w2.wages' -> detail Series 11 Code 3 Suffix 1000", r.stdout);
            Assert.Contains("Prefix 1 is the form's instance number (W-2 #1); it is not recorded, so the entry applies to every instance", r.stdout);
            Assert.Contains("2 for a second one", r.stdout);
        }

        [Fact]
        public void Record_TheSaveCounterCell_C1_G84_IsLeftOut_NotAlsoChanged()
        {
            Assert.Equal(MapDiff.SaveCounterReason, MapDiff.SetByLacerte('I', 1, "C1_G84"));
            Assert.Equal(MapDiff.SaveCounterReason, MapDiff.SetByLacerte('I', 1, "c1_g84"));
            Assert.Null(MapDiff.SetByLacerte('C', 1, "C1_G84"));
            Assert.Null(MapDiff.SetByLacerte('I', 2, "C2_G84"));

            var diff = MapDiff.Compute(Snap("43", typed: false), Snap("48", typed: true));
            Assert.Empty(diff.CellChanges);
            Assert.Contains(diff.Dropped, d => d.Cell != null && d.Cell.Field == "C1_G84" && d.Reason == MapDiff.SaveCounterReason);

            var r = Run((w, e) => MapDiffCommand.RunRecord(Opts(), w, e));
            Assert.True(r.exit == 0, r.stderr);
            var also = r.stdout.Split('\n').Single(l => l.Contains("Also changed by this entry"));
            Assert.DoesNotContain("C1_G84", also);
            var left = r.stdout.Split('\n').Single(l => l.Contains("Left out:"));
            Assert.Contains("C1_G84", left);
            Assert.Contains("a save counter", left);
        }

        [Fact]
        public void Record_Again_OverAnEntryLimitedToPrefix1_UpdatesItToEveryInstance()
        {
            var pinned = new FieldDictionaryEntry("1040.w2.wages", "W-2 box 1 wages", "W-2", "1", FieldDictionaryLoader.KindDetail,
                null, null, 11, 3, 1, 1000, false, false, "amount", null, new[] { 2025 }, "TY2025 on TEST-PC, 2026-12-11",
                FieldDictionaryLoader.SourceMapDiff, "10 - Wages, Salaries, Tips", "Wages, tips, other compensation");
            File.WriteAllText(IndividualPath, FieldDictionaryLoader.Serialize('I', new[] { pinned }));

            var r = Run((w, e) => MapDiffCommand.RunRecord(Opts(), w, e));
            Assert.True(r.exit == 0, r.stderr);
            Assert.Contains("updated '1040.w2.wages'", r.stdout);
            // Round 10 — the loader reads the recorded Prefix as unset; record says
            // the file is written without it.
            Assert.Contains("Written for every instance of the form: 1040.w2.wages (was Prefix 1).", r.stdout);
            var entry = Assert.Single(Individual());
            Assert.Null(entry.Prefix);
            Assert.True(entry.IsUnpinnedFormOf(pinned));
            Assert.False(pinned.IsUnpinnedFormOf(entry));
        }

        [Fact]
        public void Round10_Record_WhenTheDictionaryStaysLocked_SaysSoPlainly_AndChangesNothing()
        {
            var before = File.ReadAllText(IndividualPath);
            FieldDictionaryStore.PauseForTests.Value = _ => { };
            FieldDictionaryStore.ReplaceFileForTests.Value = (_, __) => throw new IOException("Unable to remove the file to be replaced.");
            try
            {
                var r = Run((w, e) => MapDiffCommand.RunRecord(Opts(), w, e));
                Assert.Equal(1, r.exit);
                Assert.Contains("Could not write " + IndividualPath + ": Unable to remove the file to be replaced.", r.stderr);
                Assert.Contains("still in use after 5 tries", r.stderr);
                Assert.Contains("Nothing was changed: run the same command again.", r.stderr);
                Assert.DoesNotContain("   at ", r.stderr);
                Assert.Equal(string.Empty, r.stdout);
                Assert.Equal(before, File.ReadAllText(IndividualPath));
                Assert.Equal(Modules.All.Count(), Directory.GetFiles(_dictDir).Length);
            }
            finally
            {
                FieldDictionaryStore.ReplaceFileForTests.Value = null;
                FieldDictionaryStore.PauseForTests.Value = null;
            }
        }
    }

    /// <summary>Round 9 — `update` drops the Prefix record kept before v0.2.19.</summary>
    public sealed class FieldDictionaryMergeRound9Tests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "lacerte-merge9-" + Guid.NewGuid().ToString("N"));
        private string Installed => Path.Combine(_root, "installed");
        private string Release => Path.Combine(_root, "release");

        public FieldDictionaryMergeRound9Tests()
        {
            Directory.CreateDirectory(Installed);
            Directory.CreateDirectory(Release);
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
        }

        private static FieldDictionaryEntry Detail(string id, int code, int? prefix, string source, int suffix = 1000)
            => new FieldDictionaryEntry(id, "concept " + id, "W-2", "1", FieldDictionaryLoader.KindDetail,
                null, null, 11, code, prefix, suffix, false, false, "amount", null, new[] { 2025 },
                "TY2025 on TEST-PC, 2026-12-11", source, "10 - Wages, Salaries, Tips", "label " + id);

        private void Write(string dir, params FieldDictionaryEntry[] entries)
            => File.WriteAllText(Path.Combine(dir, "individual.json"), FieldDictionaryLoader.Serialize('I', entries));

        private IReadOnlyList<FieldDictionaryEntry> Merged()
        {
            var parsed = FieldDictionaryLoader.ValidateFile(Path.Combine(Release, "individual.json"), 'I', out var err);
            Assert.True(parsed != null, err);
            return parsed!.Entries;
        }

        [Fact]
        public void RecordedDetailEntry_LosesItsPrefix_HandWrittenOneKeepsIt()
        {
            Write(Installed, Detail("1040.w2.wages", 3, 1, FieldDictionaryLoader.SourceMapDiff),
                             Detail("1040.w2.medicare", 7, 2, FieldDictionaryLoader.SourceManual));
            Write(Release);

            var result = FieldDictionaryMerge.Merge(Installed, Release);

            Assert.Equal(2, result.Kept);
            Assert.Equal(new[] { "1040.w2.wages (was Prefix 1)" }, result.Unpinned);
            Assert.Contains(result.Describe(), l => l.StartsWith("Now for every instance of the form: 1040.w2.wages (was Prefix 1).", StringComparison.Ordinal));
            var merged = Merged();
            Assert.Null(merged.Single(e => e.Id == "1040.w2.wages").Prefix);
            Assert.Equal(2, merged.Single(e => e.Id == "1040.w2.medicare").Prefix);
        }

        [Fact]
        public void PrefixIsKept_WhenAnotherEntryAlreadyCoversEveryInstance()
        {
            Write(Installed, Detail("1040.w2.wages.first", 3, 1, FieldDictionaryLoader.SourceMapDiff));
            Write(Release, Detail("1040.w2.wages", 3, null, FieldDictionaryLoader.SourceMapDiff));

            var result = FieldDictionaryMerge.Merge(Installed, Release);

            Assert.Empty(result.Unpinned);
            var merged = Merged();
            Assert.Null(merged.Single(e => e.Id == "1040.w2.wages").Prefix);
            Assert.Equal(1, merged.Single(e => e.Id == "1040.w2.wages.first").Prefix);
        }

        [Fact]
        public void NothingToUnpin_SaysNothing()
        {
            Write(Installed, Detail("1040.w2.wages", 3, null, FieldDictionaryLoader.SourceMapDiff));
            Write(Release);
            var result = FieldDictionaryMerge.Merge(Installed, Release);
            Assert.Empty(result.Unpinned);
            Assert.DoesNotContain(result.Describe(), l => l.StartsWith("Now for every instance", StringComparison.Ordinal));
        }
    }

    /// <summary>Round 9 — the live detail gate and its 9012 (dry runs; nothing is written).</summary>
    [Collection(LacertMCP.Tests.AccessMapMutationCollection.Name)]
    public sealed class LiveDetailPrefixRound9Tests : IDisposable
    {
        private readonly string _dir = NewTempDir();

        public void Dispose()
        {
            FieldDictionaryLoader.RootOverrideForTests.Value = null;
            FieldDictionaryLoader.ReloadCaches();
            TryDelete(_dir);
        }

        private static DetailRow SecondW2(string prefix = "2")
            => new DetailRow("11", prefix, "3", "1000", "US", "", "Source", "Taxpayer", "", 2345.67, "ZZ second W-2");

        private void Map(params FieldDictionaryEntry[] entries)
        {
            File.WriteAllText(Path.Combine(FieldDictionaryLoader.RootOverrideForTests.Value!, "individual.json"),
                FieldDictionaryLoader.Serialize('I', entries));
            FieldDictionaryLoader.ReloadCaches();
        }

        private static FieldDictionaryEntry Wages(int? prefix, string source = FieldDictionaryLoader.SourceMapDiff)
            => new FieldDictionaryEntry("1040.w2.wages", "W-2 box 1 wages", "W-2", "1", FieldDictionaryLoader.KindDetail,
                null, null, 11, 3, prefix, 1000, false, true, "amount", null, null, "TY2025 on TEST-PC, 2026-12-11",
                source, "10 - Wages, Salaries, Tips", "Wages, tips, other compensation");

        [Fact]
        public async Task EntryWithoutPrefix_AcceptsASecondW2()
        {
            var db = new FakeDetailDb();
            db.For("ZZTEST3");
            var runner = new FakeDetailWriteRunner();
            using var mgr = NewEnabled(db, runner, _dir);
            Map(Wages(null));

            Assert.Equal(StatusCodes.Success, await mgr.WriteDetail("ZZTEST3", SecondW2(), dryRun: true));
            Assert.Equal(StatusCodes.Success, await mgr.WriteDetail("ZZTEST3", SecondW2("1"), dryRun: true));
            Assert.Empty(runner.Calls);
        }

        [Fact]
        public async Task HandWrittenEntryLimitedToPrefix1_RefusesPrefix2_WithOneStoryInAllThreeTexts()
        {
            var db = new FakeDetailDb();
            db.For("ZZTEST3");
            var runner = new FakeDetailWriteRunner();
            using var mgr = NewEnabled(db, runner, _dir);
            // Round 10 — only a hand-written entry keeps its Prefix on load.
            Map(Wages(1, FieldDictionaryLoader.SourceManual));

            var ex = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.WriteDetail("ZZTEST3", SecondW2(), dryRun: true));
            Assert.Equal(SyntheticStatusCodes.UnknownFieldAccess, ex.StatusCode);
            Assert.Equal("UnknownFieldAccess", ex.StatusName);
            Assert.StartsWith("Detail row Series 11 Code 3 Prefix 2 Suffix 1000 is not in the verified field dictionary for module I, TY2024", ex.UserMessage);
            Assert.Contains("that entry is limited to Prefix 1", ex.UserMessage);
            Assert.Contains("written by hand or shares its row with another entry", ex.UserMessage);
            Assert.Contains("'1040.w2.wages'", ex.UserMessage);
            Assert.StartsWith("Call lacerte_field_dictionary(module, taxYear)", ex.Remediation);
            Assert.Contains("lacerte-mcp map-diff record", ex.Remediation);
            Assert.Contains("`lacerte-mcp field-access set` is for fields and does not apply to detail rows", ex.Remediation);
            var reason = (string)ex.Context["reason"]!;
            Assert.StartsWith(ex.UserMessage, reason);
            Assert.EndsWith(ex.Remediation!, reason);
            Assert.Equal("1040.w2.wages", ex.Context["dictionaryEntry"]);
            Assert.Equal("2", ex.Context["prefix"]);
            Assert.Empty(runner.Calls);
        }

        [Fact]
        public void UnmappedCode_HasNoNearMiss_AndTheSameFix()
        {
            var e = LacerteSessionManager.DetailNotInDictionary('I', 2025,
                new DetailRow("12", "", "7", "1000", "", "", "Source", "Taxpayer", "", 100, "interest"),
                new[] { Wages(null) });
            Assert.Equal("Detail row Series 12 Code 7 Suffix 1000 is not in the verified field dictionary for module I, TY2025, so it is not written to a real return.", e.UserMessage);
            Assert.False(e.Context.ContainsKey("dictionaryEntry"));
            Assert.Equal(e.UserMessage + " " + e.Remediation, e.Context["reason"]);
            Assert.Equal("[UnknownFieldAccess] " + e.UserMessage, e.Message);
        }
    }

    /// <summary>Round 9 — /healthz counts detail codes; the startup settings are kept.</summary>
    public sealed class HealthAndStartupRound9Tests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "lacerte-r9-" + Guid.NewGuid().ToString("N"));

        public HealthAndStartupRound9Tests() => Directory.CreateDirectory(_dir);

        public void Dispose()
        {
            try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
        }

        [Fact]
        public void WritableFields_CountsDetailCodes_AndSaysWhetherLiveDetailWritesAreOn()
        {
            var on = HttpServer.WritableFieldCheck(_dir, 1, 1, true);
            Assert.Equal("ok", on.Status);
            Assert.StartsWith("1 field(s) can be written", on.Summary);
            Assert.Contains("1 detail code(s) can be written (live detail writes are on); other detail codes are refused.", on.Summary);

            var off = HttpServer.WritableFieldCheck(_dir, 1, 1, false);
            Assert.Equal("ok", off.Status);
            Assert.Contains("1 detail code(s) are mapped, but live detail writes are off (LACERTE_LIVE_DETAIL_WRITES=1 turns them on)", off.Summary);

            var detailOnly = HttpServer.WritableFieldCheck(_dir, 0, 2, true);
            Assert.Equal("ok", detailOnly.Status);
            Assert.Contains("2 detail code(s) can be written", detailOnly.Summary);

            Assert.Equal("warn", HttpServer.WritableFieldCheck(_dir, 0, 2, false).Status);
            Assert.Contains("No detail code", HttpServer.WritableFieldCheck(_dir, 1, 0, true).Summary);
            // Simulation (null): no on/off wording.
            Assert.Contains("1 detail code(s) can be written; other", HttpServer.WritableFieldCheck(_dir, 1, 1, null).Summary);
        }

        [Fact]
        public void StartupSettings_HoldTheBannerFlags_AndTheRunFileKeepsThem()
        {
            var err = new StringWriter();
            EnvValidator.Validate(err, new Dictionary<string, string?>
            {
                ["LACERTE_LIVE_DETAIL_WRITES"] = "1",
                ["LACERTE_REQUIRE_APPROVAL"] = "0",
            });
            var settings = EnvValidator.StartupSettings!;
            Assert.Contains("liveDetailWrites=on", settings);
            Assert.Contains("requireApproval=off", settings);
            Assert.Contains("sdkCreate=off", settings);
            Assert.Contains("[startup] " + settings, err.ToString());

            var run = new ServerRunRecord(_dir);
            run.Begin(42, "0.2.19", new DateTime(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc), settings);
            var json = File.ReadAllText(Path.Combine(_dir, ServerRunRecord.RunFileName));
            Assert.Contains("\"settings\":", json);
            Assert.Contains("liveDetailWrites=on", json);
        }
    }
}
