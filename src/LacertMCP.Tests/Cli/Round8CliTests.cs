using System;
using System.IO;
using LacertMCP.Cli.Commands;
using LacertMCP.Server.Schema;
using LacertMCP.Server.Web;
using Xunit;

namespace LacertMCP.Tests.Cli
{
    /// <summary>
    /// Round 8 — fixes from the v0.2.17 run: `field-access list` agrees with the
    /// server about what can be written; a closed MCP session says why and what to
    /// do; `update` says when the data root leaves out folders Lacerte uses.
    /// </summary>
    [Collection(CliCollection.Name)]
    public sealed class Round8CliTests : IDisposable
    {
        private readonly string _top = Path.Combine(Path.GetTempPath(), "lacerte-r8-" + Guid.NewGuid().ToString("N"));
        private readonly string _mapRoot;
        private readonly string _dictDir;

        public Round8CliTests()
        {
            _mapRoot = Path.Combine(_top, "Schema", "FieldAccessMap");
            _dictDir = Path.Combine(_top, "Schema", FieldDictionaryLoader.FolderName);
            Directory.CreateDirectory(Path.Combine(_mapRoot, "base"));
            Directory.CreateDirectory(Path.Combine(_mapRoot, "overlays"));
            Directory.CreateDirectory(_dictDir);
        }

        public void Dispose()
        {
            FieldAccessMapLoader.ReloadCaches();
            try { Directory.Delete(_top, recursive: true); } catch { /* best effort */ }
        }

        private void WriteFirstNameEntry()
        {
            var entry = new FieldDictionaryEntry("1040.taxpayer_first_name", "Taxpayer first name", "1040", null, FieldDictionaryLoader.KindField,
                1, "C1_2", null, null, null, null, needsSubclient: false, needsState: false, "text", null, new[] { 2025 },
                "TY2025 on the Lacerte PC, 2026-12-11", FieldDictionaryLoader.SourceMapDiff, "1 - Client Information", "Taxpayer first name", 15);
            File.WriteAllText(Path.Combine(_dictDir, "individual.json"), FieldDictionaryLoader.Serialize('I', new[] { entry }));
        }

        [Fact]
        public void FieldAccessList_ShowsAFieldRecordedWithMapDiff_AsWritable_LikeTheServer()
        {
            File.WriteAllText(Path.Combine(_mapRoot, "base", "individual.json"),
                "{ \"I|1|C1_G4\": { \"access\": \"ReadWrite\", \"source\": \"sdk-pdf\" } }");
            WriteFirstNameEntry();
            var rootBefore = FieldAccessMapLoader.GetSchemaRoot();

            var o = new StringWriter();
            var e = new StringWriter();
            var exit = FieldAccessCommand.RunList('I', 1, 2025, _mapRoot, o, e);

            Assert.True(exit == 0, e.ToString());
            var text = o.ToString();
            Assert.Contains("# Field dictionary: " + _dictDir, text);
            Assert.Contains("C1_2         base=(none)       effective=ReadWrite    src=field-dictionary (SDK range rule)  writable", text);
            // Round 25: what the dictionary says about a field is shown for the field named, not for all of them.
            Assert.DoesNotContain("Taxpayer first name", text);
            var named = new StringWriter();
            Assert.Equal(0, FieldAccessCommand.RunList('I', 1, 2025, _mapRoot, named, e, new[] { "c1_2" }));
            Assert.Contains("C1_2         base=(none)       effective=ReadWrite    src=field-dictionary 1040.taxpayer_first_name (SDK range rule)", named.ToString());
            Assert.Contains("writable: screen \"1 - Client Information\", label \"Taxpayer first name\", 15 characters", named.ToString());
            Assert.Contains("C1_G4", text);
            Assert.Contains("not writable: no recorded Lacerte screen and label (9026)", text);
            Assert.Contains("# 1 field(s) can be written here: C1_2.", text);
            // Another year: the entry covers 2025 only.
            var o24 = new StringWriter();
            FieldAccessCommand.RunList('I', 1, 2024, _mapRoot, o24, new StringWriter());
            Assert.DoesNotContain("C1_2 ", o24.ToString());
            // The scope ends with the call: the process's own tree is back.
            Assert.Equal(rootBefore, FieldAccessMapLoader.GetSchemaRoot());
        }

        [Fact]
        public void FieldAccessList_OnlyADictionaryEntry_StillListsIt()
        {
            WriteFirstNameEntry();
            var o = new StringWriter();
            Assert.Equal(0, FieldAccessCommand.RunList('I', 1, 2025, _mapRoot, o, new StringWriter()));
            Assert.Contains("# 1 field(s) can be written here: C1_2.", o.ToString());
            Assert.DoesNotContain("(no entries in base map", o.ToString());
        }

        [Fact]
        public void SessionNotFound_SaysWhyAndHowToStartAgain()
        {
            var ended = new McpHttpSessions.EndedSession("idle for more than 24 hours", new DateTime(2026, 12, 11, 17, 0, 0, DateTimeKind.Utc), "dev");
            var closed = HttpServer.SessionNotFoundMessage(ended, null);
            Assert.StartsWith("Session not found: this connection was closed at ", closed);
            Assert.Contains("(idle for more than 24 hours)", closed);
            Assert.Contains("send initialize again without the Mcp-Session-Id header", closed);

            var unknown = HttpServer.SessionNotFoundMessage(null, new DateTime(2026, 12, 11, 12, 2, 0));
            Assert.Contains("keeps none across a restart (it started at 2026-12-11 12:02)", unknown);
        }

        [Theory]
        [InlineData(null, 24)]
        [InlineData("", 24)]
        [InlineData("0", 24)]
        [InlineData("x", 24)]
        [InlineData("8", 8)]
        [InlineData("100000", 720)]
        public void SessionIdle_FromEnv(string? raw, int hours)
        {
            Assert.Equal(TimeSpan.FromHours(hours), McpHttpSessions.IdleFromEnv(raw));
            Assert.Equal("24 hours", McpHttpSessions.Describe(TimeSpan.FromHours(24)));
            Assert.Equal("1 hour", McpHttpSessions.Describe(TimeSpan.FromHours(1)));
        }

        [Fact]
        public void UpdateNote_OnlyWhenTheDataPathRowIsNotGreen()
        {
            Assert.Null(UpdateCommand.DataPathNoteFrom(null));
            Assert.Null(UpdateCommand.DataPathNoteFrom(new DoctorCommand.ProbeResult("Lacerte data path", DoctorCommand.ProbeStatus.Pass, "matches")));
            var note = UpdateCommand.DataPathNoteFrom(new DoctorCommand.ProbeResult("Lacerte data path", DoctorCommand.ProbeStatus.Warn,
                "Lacerte keeps Partnership, Corporate under C:\\LACERTE, outside the data root.", "Run `lacerte-mcp data-root --from-lacerte`."));
            Assert.Equal("Note, data root: Lacerte keeps Partnership, Corporate under C:\\LACERTE, outside the data root. Run `lacerte-mcp data-root --from-lacerte`.", note);
        }
    }
}
