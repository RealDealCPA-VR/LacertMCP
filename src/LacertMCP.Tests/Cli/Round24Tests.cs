using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using LacertMCP.Cli.Update;
using LacertMCP.Server.Schema;
using Xunit;

namespace LacertMCP.Tests.Cli
{
    /// <summary>
    /// Round 24 — before the PC's dictionaries (58,665 entries) ship in a release: neither
    /// `update` nor install-http.ps1 may lose an entry recorded on the PC, or put an older
    /// shipped version over one recorded later.
    /// </summary>
    public sealed class DictionaryMergeRound24Tests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "lacerte-merge24-" + Guid.NewGuid().ToString("N"));
        private string Installed => Path.Combine(_root, "installed");
        private string Release => Path.Combine(_root, "release");

        public DictionaryMergeRound24Tests()
        {
            Directory.CreateDirectory(Installed);
            Directory.CreateDirectory(Release);
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
        }

        private static FieldDictionaryEntry Detail(string id, int code, string date, string dataType = "amount", string? notes = null, params int[] years)
            => new FieldDictionaryEntry(id, "concept " + id, "Sch A", null, FieldDictionaryLoader.KindDetail,
                null, null, 400, code, null, 1000, false, false, dataType, notes, years.Length == 0 ? new[] { 2025 } : years,
                ("TY2025 on TEST-PC, " + date).TrimEnd(' ', ','), FieldDictionaryLoader.SourceMapDiff, "25 - Itemized Deductions", "label " + id);

        private static void Write(string dir, params FieldDictionaryEntry[] entries)
            => File.WriteAllText(Path.Combine(dir, "individual.json"), FieldDictionaryLoader.Serialize('I', entries));

        private Dictionary<string, FieldDictionaryEntry> Merged(string name = "individual", char module = 'I')
        {
            var parsed = FieldDictionaryLoader.ValidateFile(Path.Combine(Release, name + ".json"), module, out var err);
            Assert.True(parsed != null, err);
            return parsed!.Entries.ToDictionary(e => e.Id);
        }

        [Theory]
        [InlineData("2026-12-28", true)]    // recorded again after the file was copied for shipping
        [InlineData("2026-12-20", true)]    // the same day: this PC's
        [InlineData("2026-12-19", false)]   // the release's is the later one
        [InlineData("", false)]             // which is newer isn't known
        public void SameId_OtherValues_TheCopyRecordedLastIsUsed(string recordedHere, bool mineIsUsed)
        {
            Write(Installed, Detail("1040.scha.rate", 501, recordedHere, "decimal", "a fraction"));
            Write(Release, Detail("1040.scha.rate", 501, "2026-12-20"));

            var result = FieldDictionaryMerge.Merge(Installed, Release);

            Assert.Equal(mineIsUsed ? "decimal" : "amount", Assert.Single(Merged()).Value.DataType);
            Assert.Equal(mineIsUsed ? new[] { "1040.scha.rate" } : Array.Empty<string>(), result.NewerHere);
            if (mineIsUsed)
            {
                Assert.Empty(result.Conflicts);
                Assert.Contains(result.Describe(), l => l.Contains("Kept this PC's copy of 1 entry") && l.Contains("1040.scha.rate"));
            }
            else
            {
                // Not used, and not dropped silently either.
                Assert.Contains("dataType, notes differ from the release's", Assert.Single(result.Conflicts));
                Assert.Contains("\"decimal\"", File.ReadAllText(Assert.Single(result.SideFiles)));
            }
        }

        [Fact]
        public void ReleaseAddsNotesOrYears_ItsCopyIsUsed_WithoutAConflict()
        {
            Write(Installed, Detail("1040.a", 501, "2026-12-28"));
            Write(Release, Detail("1040.a", 501, "2026-12-20", "amount", "added in review", 2025, 2026));

            var result = FieldDictionaryMerge.Merge(Installed, Release);

            Assert.Equal(1, result.Superseded);
            Assert.Empty(result.Conflicts);
            Assert.Empty(result.NewerHere);
            Assert.Equal("added in review", Merged()["1040.a"].Notes);
        }

        [Fact]
        public void YearRecordedHere_IsNotTakenAwayByAReleaseWithoutIt()
        {
            Write(Installed, Detail("1040.a", 501, "2027-01-15", "amount", null, 2025, 2026));
            Write(Release, Detail("1040.a", 501, "2026-12-20"));

            FieldDictionaryMerge.Merge(Installed, Release);

            Assert.Equal(new[] { 2025, 2026 }, Merged()["1040.a"].TaxYears.OrderBy(y => y).ToArray());
        }

        [Fact]
        public void TwoEntriesThatSwappedCellsHere_BothKeepThisPcsCells()
        {
            Write(Installed, Detail("1040.a", 502, "2026-12-28"), Detail("1040.b", 501, "2026-12-28"));
            Write(Release, Detail("1040.a", 501, "2026-12-20"), Detail("1040.b", 502, "2026-12-20"));

            var result = FieldDictionaryMerge.Merge(Installed, Release);

            Assert.Empty(result.Conflicts);
            Assert.Equal(502, Merged()["1040.a"].Code);
            Assert.Equal(501, Merged()["1040.b"].Code);
        }

        [Fact]
        public void NewerCopyHere_OnACellAnotherShippedEntryMaps_IsSetAside_AndSoIsOneThatDependedOnIt()
        {
            // a moved to c's cell, which the release ships: a can't be used. So a's shipped cell
            // is in use again, and b, which moved there, can't be used either.
            Write(Installed, Detail("1040.a", 503, "2026-12-28"), Detail("1040.b", 501, "2026-12-28"), Detail("1040.new", 504, "2026-12-28"));
            Write(Release, Detail("1040.a", 501, "2026-12-20"), Detail("1040.b", 502, "2026-12-20"), Detail("1040.c", 503, "2026-12-20"));

            var result = FieldDictionaryMerge.Merge(Installed, Release);

            var merged = Merged();
            Assert.Equal(new[] { 501, 502, 503, 504 }, new[] { "1040.a", "1040.b", "1040.c", "1040.new" }.Select(id => merged[id].Code!.Value).ToArray());
            Assert.Equal(2, result.Conflicts.Count);
            Assert.Empty(result.NewerHere);
            Assert.Equal(1, result.Kept);
        }

        [Fact]
        public void UnreadableLocalFile_IsKeptUnchanged_AndSaysSo()
        {
            Write(Installed, Detail("1040.a", 501, "2026-12-28"));
            var path = Path.Combine(Installed, "individual.json");
            File.WriteAllText(path, File.ReadAllText(path).Replace("\"amount\"", "\"ammount\""));
            Write(Release, Detail("1040.b", 502, "2026-12-20"));

            var result = FieldDictionaryMerge.Merge(Installed, Release);

            Assert.Equal("1040.b", Assert.Single(Merged()).Key);
            Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(Path.Combine(Release, "individual.this-pc-unreadable.json.txt")));
            var line = Assert.Single(result.Describe(), l => l.StartsWith("WARNING: this PC's individual.json", StringComparison.Ordinal));
            Assert.Contains("ammount", line);
            Assert.Contains("individual.this-pc-unreadable.json.txt", line);

            // The way back the message gives: fixed, in a folder of its own, merged in.
            var fix = Directory.CreateDirectory(Path.Combine(_root, "fix")).FullName;
            Write(fix, Detail("1040.a", 501, "2026-12-28"));
            FieldDictionaryMerge.Merge(fix, Release);
            Assert.Equal(new[] { "1040.a", "1040.b" }, Merged().Keys.OrderBy(k => k).ToArray());
        }

        [Fact]
        public void SideFiles_SurviveTheNextUpdate_AndANewConflictGetsItsOwn()
        {
            File.WriteAllText(Path.Combine(Installed, "individual.this-pc-conflicts.json.txt"), "from an earlier update");
            Write(Installed, Detail("1040.a", 501, "2026-12-19", "decimal"));
            Write(Release, Detail("1040.a", 501, "2026-12-20"));

            var result = FieldDictionaryMerge.Merge(Installed, Release);

            Assert.Equal("from an earlier update", File.ReadAllText(Path.Combine(Release, "individual.this-pc-conflicts.json.txt")));
            Assert.Equal("individual.2.this-pc-conflicts.json.txt", Path.GetFileName(Assert.Single(result.SideFiles)));
        }

        [Fact]
        public void Totals_CountEveryModule_AndLongConflictListsAreCut()
        {
            Write(Installed, Enumerable.Range(1, 15).Select(i => Detail("1040.x" + i, i, "2026-12-19", "decimal")).ToArray());
            Write(Release, Enumerable.Range(1, 20).Select(i => Detail("1040.x" + i, i, "2026-12-20")).ToArray());
            File.WriteAllText(Path.Combine(Release, "gift.json"), FieldDictionaryLoader.Serialize(GiftModule, new[] { Detail("709.a", 1, "2026-12-20") }));

            var result = FieldDictionaryMerge.Merge(Installed, Release);
            var lines = result.Describe();

            Assert.Contains("Field dictionary: 15 entries on this PC before, 21 now.", lines);
            Assert.Equal(10, lines.Count(l => l.StartsWith("Conflict,", StringComparison.Ordinal)));
            Assert.Contains("... and 5 more conflicts.", lines);
        }

        private static char GiftModule => Modules.All.Single(m => Modules.FileBasenameFor(m.Char) == "gift").Char;

        [Fact]
        public void Pruning_NeverTakesMappingsTheInstallerSaved()
        {
            var backups = Directory.CreateDirectory(Path.Combine(_root, "backups")).FullName;
            foreach (var n in new[] { "v0.2.1-20260101-030000", "v0.2.2-20260201-030000", "v0.2.3-20260301-030000", "fielddictionary-unmerged-20250101-030000", "fieldmap-20250101-030000" })
                Directory.CreateDirectory(Path.Combine(backups, n));

            ReleaseInstaller.PruneBackups(backups, 2);

            Assert.Equal(new[] { "fielddictionary-unmerged-20250101-030000", "fieldmap-20250101-030000", "v0.2.2-20260201-030000", "v0.2.3-20260301-030000" },
                Directory.GetDirectories(backups).Select(d => Path.GetFileName(d)).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        }

        // ---- install-http.ps1: its own functions, in Windows PowerShell, with the built CLI ----

        /// <summary>Loads the script's functions without running the script, then runs <paramref name="body"/>.</summary>
        private string RunInstallerFunctions(string body)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "scripts", "install-http.ps1"))) dir = dir.Parent;
            Assert.True(dir != null, "scripts/install-http.ps1 not found");
            var harness = Path.Combine(_root, "harness.ps1");
            File.WriteAllText(harness,
                "$ErrorActionPreference = 'Stop'\r\n" +
                "$ast = [System.Management.Automation.Language.Parser]::ParseFile('" + Path.Combine(dir!.FullName, "scripts", "install-http.ps1") + "', [ref]$null, [ref]$null)\r\n" +
                "foreach ($f in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)) { . ([scriptblock]::Create($f.Extent.Text)) }\r\n" +
                "$installDir = '" + _root + "'\r\n$dict = '" + Path.Combine(_root, "server", "Schema", "FieldDictionary") + "'\r\n" +
                "$backups = Join-Path $installDir 'backups'\r\n$cli = '" + Path.Combine(AppContext.BaseDirectory, "lacerte-mcp.exe") + "'\r\n" + body);
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + harness + "\"")
            { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEndAsync();
            var output = p.StandardOutput.ReadToEnd();
            Assert.True(p.WaitForExit(60_000), "PowerShell did not finish");
            Assert.True(p.ExitCode == 0, output + err.Result);
            return output;
        }

        private string InstallWith(params FieldDictionaryEntry[] entries)
        {
            var dict = Directory.CreateDirectory(Path.Combine(_root, "server", "Schema", "FieldDictionary")).FullName;
            Write(dict, entries);
            Write(Release, Detail("1040.a", 501, "2026-12-20"));
            return dict;
        }

        private static string[] Ids(string dict)
            => FieldDictionaryLoader.ValidateFile(Path.Combine(dict, "individual.json"), 'I', out _)!.Entries.Select(e => e.Id).OrderBy(i => i, StringComparer.Ordinal).ToArray();

        private const string ReplaceServer = "Remove-Item -LiteralPath $dict -Recurse -Force; Copy-Item -LiteralPath (Join-Path $installDir 'release') -Destination $dict -Recurse\r\n";

        [Fact]
        public void Installer_StoppedHalfWay_TheNextRunStillMergesThisPcsEntries()
        {
            var dict = InstallWith(Detail("1040.a", 501, "2026-12-20", "decimal"), Detail("1040.mine", 502, "2026-12-28"));

            // First run: saved, replaced by the release's, then it stops before the merge.
            RunInstallerFunctions("Save-FieldDictionary $dict $backups\r\n" + ReplaceServer);
            Assert.Equal(new[] { "1040.a" }, Ids(dict));
            System.Threading.Thread.Sleep(1100);   // the saved folders are named to the second

            // Second run, from the start.
            var output = RunInstallerFunctions("Save-FieldDictionary $dict $backups\r\n" + ReplaceServer + "Merge-SavedFieldDictionaries $cli $dict $backups\r\n");

            Assert.Equal(new[] { "1040.a", "1040.mine" }, Ids(dict));
            Assert.Equal("decimal", FieldDictionaryLoader.ValidateFile(Path.Combine(dict, "individual.json"), 'I', out _)!.Entries.Single(e => e.Id == "1040.a").DataType);
            Assert.Contains("Kept 1 field-dictionary entry", output);
            Assert.Empty(Directory.GetDirectories(Path.Combine(_root, "backups")));
        }

        [Fact]
        public void Installer_FailedMerge_KeepsTheSavedCopy()
        {
            var dict = InstallWith(Detail("1040.mine", 502, "2026-12-28"));
            File.WriteAllText(Path.Combine(Release, "individual.json"), "{ not json");

            var output = RunInstallerFunctions("Save-FieldDictionary $dict $backups\r\n" + ReplaceServer + "Merge-SavedFieldDictionaries $cli $dict $backups\r\n");

            Assert.Contains("your recorded entries are saved in", output.Replace("\r\n", " "));
            Assert.Equal(new[] { "1040.mine" }, Ids(Assert.Single(Directory.GetDirectories(Path.Combine(_root, "backups")))));
        }

        [Fact]
        public void Uninstall_SavesTheRecordedDictionaryFirst()
        {
            InstallWith(Detail("1040.mine", 502, "2026-12-28"));
            var saveTo = Path.Combine(_root, "appdata", "fielddictionary-backup-x");

            RunInstallerFunctions("Save-FieldDictionary $dict $backups\r\nBackup-FieldDictionary $dict $backups '" + saveTo + "'\r\n");

            Assert.Equal(new[] { "1040.mine" }, Ids(saveTo));
            Assert.Equal(2, Directory.GetDirectories(Path.Combine(_root, "appdata")).Length);   // the installed one and the unmerged one
        }

        [Fact]
        public void Uninstall_CallsTheBackup_BeforeTheInstallIsRemoved()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "scripts", "install-http.ps1"))) dir = dir.Parent;
            var script = File.ReadAllText(Path.Combine(dir!.FullName, "scripts", "install-http.ps1"));
            var main = script.Substring(script.IndexOf("if ($Uninstall) {", StringComparison.Ordinal));
            Assert.InRange(main.IndexOf("Backup-FieldDictionary (", StringComparison.Ordinal), 1, main.IndexOf("Remove-WithRetry $installDir", StringComparison.Ordinal));
            var save = main.IndexOf("Save-FieldDictionary $dictDir $backupsDir", StringComparison.Ordinal);
            var replace = main.IndexOf("foreach ($part in 'server', 'cli', 'dumper')", StringComparison.Ordinal);
            Assert.InRange(save, 1, replace);
            Assert.True(main.IndexOf("Merge-SavedFieldDictionaries $cliExe $dictDir $backupsDir", StringComparison.Ordinal) > replace);
        }
    }
}
