using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using LacertMCP.Cli.Commands;
using LacertMCP.Cli.Storage;
using LacertMCP.Cli.Update;
using LacertMCP.Server.Schema;
using LacertMCP.Server.Tools;
using Xunit;

namespace LacertMCP.Tests.Cli
{
    /// <summary>
    /// Round 25 — the field dictionary at rest: encrypted with Windows DPAPI on an install,
    /// kept where the operator says, optionally fingerprinted, and never listed.
    /// </summary>
    [Collection(ConsoleInputHooksCollection.Name)]
    public sealed class DictionaryAtRestTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "lacerte-rest25-" + Guid.NewGuid().ToString("N"));
        private readonly StringWriter _out = new StringWriter();
        private readonly StringWriter _err = new StringWriter();
        private readonly Queue<string?> _typed = new Queue<string?>();

        private string Install => Path.Combine(_root, "install");
        private string Shipped => Path.Combine(Install, "server", "Schema", "FieldDictionary");
        private string AppData => Path.Combine(_root, "appdata");
        private string Settings => Path.Combine(Install, "install.json");

        public DictionaryAtRestTests()
        {
            Directory.CreateDirectory(Shipped);
            Directory.CreateDirectory(Path.Combine(Install, "server", "Schema", "FieldAccessMap", "base"));
            Directory.CreateDirectory(Path.Combine(Install, "cli"));
            File.WriteAllText(Settings, "{ \"dataRoot\": \"C:\\\\Lacerte\", \"port\": 8767 }");
            ConsoleInput.InputRedirectedForTests = () => false;
            ConsoleInput.PinReaderForTests = _ => _typed.Count > 0 ? _typed.Dequeue() : null;
        }

        public void Dispose()
        {
            ConsoleInput.InputRedirectedForTests = null;
            ConsoleInput.PinReaderForTests = null;
            FieldDictionaryStore.ReplaceFileForTests.Value = null;
            try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
        }

        private DictionaryCommand.Place Place() => new DictionaryCommand.Place
        {
            ExeDir = Path.Combine(Install, "cli"),
            AppDataDir = AppData,
            Service = new DataRootCommand.Deps { FindService = _ => null },
        };

        private static FieldDictionaryEntry Detail(string id, int code, string label = "Secret label", int series = 400, string date = "2026-12-20")
            => new FieldDictionaryEntry(id, "concept " + id, "Sch A", null, FieldDictionaryLoader.KindDetail,
                null, null, series, code, null, 1000, false, false, "amount", null, new[] { 2025 },
                "TY2025 on TEST-PC, " + date, FieldDictionaryLoader.SourceMapDiff, "25 - Itemized Deductions", label);

        private static FieldDictionaryEntry[] Many(int n, string date = "2026-12-20")
            => Enumerable.Range(1, n).Select(i => Detail("1040.scha.f" + i, i, "Line " + i, date: date)).ToArray();

        private static string Json(params FieldDictionaryEntry[] entries) => FieldDictionaryLoader.Serialize('I', entries);

        private static string FileIn(string dir) => Path.Combine(dir, "individual.json");

        private static FieldDictionaryFile Read(string dir)
        {
            var file = FieldDictionaryLoader.ValidateFile(FileIn(dir), 'I', out var error);
            Assert.True(file != null, error);
            return file!;
        }

        private void WriteEncrypted(string dir, params FieldDictionaryEntry[] entries)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(FileIn(dir), FieldDictionaryLoader.ToFile('I', entries, Array.Empty<FieldDictionaryEntry>(), DictionaryProtection.User));
        }

        /// <summary>A file no account on this PC can decrypt: what another PC's looks like here.</summary>
        private static byte[] FromAnotherPc()
        {
            var text = Encoding.UTF8.GetString(FieldDictionaryStore.Protect(Encoding.UTF8.GetBytes(Json(Detail("1040.theirs", 7))), DictionaryProtection.User));
            using var doc = JsonDocument.Parse(text);
            var data = doc.RootElement.GetProperty("data").GetString()!;
            var bytes = Convert.FromBase64String(data);
            bytes[bytes.Length / 2] ^= 0x40;
            return Encoding.UTF8.GetBytes(text.Replace(data, Convert.ToBase64String(bytes)));
        }

        private static void AssertUnreadable(string path, params string[] words)
        {
            var bytes = File.ReadAllBytes(path);
            foreach (var text in new[] { Encoding.UTF8.GetString(bytes), Encoding.Unicode.GetString(bytes) })
            {
                foreach (var w in words) Assert.DoesNotContain(w, text);
            }
        }

        private static readonly string[] Secrets = { "Secret label", "1040.", "Itemized", "\"series\"" };

        // ---- encrypted at rest -----------------------------------------------------------

        [Theory]
        [InlineData(DictionaryProtection.User)]
        [InlineData(DictionaryProtection.Machine)]
        public void EncryptedFile_SaysNothing_AndLoadsLikeThePlainOne(DictionaryProtection scope)
        {
            File.WriteAllText(FileIn(Shipped), Json(Detail("1040.a", 1), Detail("1040.b", 2)));

            Assert.True(FieldDictionaryStore.ProtectFile(FileIn(Shipped), scope));

            AssertUnreadable(FileIn(Shipped), Secrets);
            var file = Read(Shipped);
            Assert.Equal(scope, file.Protection);
            Assert.Equal(new[] { "1040.a", "1040.b" }, file.Entries.Select(e => e.Id).ToArray());
            Assert.Equal("Secret label", file.Entries[0].Label);
            Assert.False(FieldDictionaryStore.ProtectFile(FileIn(Shipped), scope));   // already is
            Assert.Empty(Directory.GetFiles(Shipped, "*.tmp-*"));
        }

        [Fact]
        public void FileFromAnotherPc_GrantsNothing_AndAnOlderServerRefusesAnyEncryptedOne()
        {
            File.WriteAllBytes(FileIn(Shipped), FromAnotherPc());
            Assert.Null(FieldDictionaryLoader.ValidateFile(FileIn(Shipped), 'I', out var error, out var locked));
            Assert.True(locked);
            Assert.Contains("another Windows account or another PC", error);

            using (FieldAccessMapLoader.ReadFrom(Path.Combine(Install, "server", "Schema", "FieldAccessMap")))
            {
                var loaded = FieldDictionaryLoader.Load('I');
                Assert.Empty(loaded.Entries);
                Assert.NotNull(loaded.Error);
            }

            // What a server without this round does with it: the strict parse of the file's text.
            WriteEncrypted(Shipped, Detail("1040.a", 1));
            var ex = Assert.ThrowsAny<JsonException>(() => FieldDictionaryLoader.Parse(File.ReadAllText(FileIn(Shipped)), 'I'));
            Assert.Contains("unknown property 'format'", ex.Message);
        }

        [Fact]
        public void ServerStart_EncryptsTheInstall_ItsBackupsAndSideFiles_ButNotAFreshBackup()
        {
            string Dict(string root) => Directory.CreateDirectory(Path.Combine(root, "server", "Schema", "FieldDictionary")).FullName;
            var old = Path.Combine(Install, "backups", "v0.2.30-20261201-010000");
            var fresh = Path.Combine(Install, "backups", "v0.2.31-20261229-010000");
            var unmerged = Directory.CreateDirectory(Path.Combine(Install, "backups", "fielddictionary-unmerged-20261220-010000")).FullName;
            var uninstalled = Directory.CreateDirectory(Path.Combine(AppData, "fielddictionary-backup-20261201-010000")).FullName;
            var cli = Directory.CreateDirectory(Path.Combine(Install, "cli", "Schema", "FieldDictionary")).FullName;
            var all = new[] { Shipped, Dict(old), Dict(fresh), unmerged, uninstalled, cli };
            foreach (var d in all) File.WriteAllText(FileIn(d), Json(Detail("1040.a", 1)));
            var side = Path.Combine(Shipped, "individual.this-pc-unreadable.json.txt");
            File.WriteAllText(side, "{ \"module\": \"I\", Secret label");
            Directory.SetCreationTimeUtc(old, DateTime.UtcNow.AddDays(-20));

            var report = FieldDictionaryGuard.ProtectInstall(Shipped, Install, AppData, DateTime.UtcNow);

            Assert.Empty(report.Failed);
            foreach (var d in all) Assert.Equal(d != Dict(fresh), FieldDictionaryStore.IsProtected(FileIn(d)));
            AssertUnreadable(side, "Secret label");
            Assert.Equal("{ \"module\": \"I\", Secret label", FieldDictionaryStore.ReadText(side, out _));
            var health = FieldDictionaryHealth.Check(Shipped, Install, AppData);
            Assert.Equal("warn", health.Status);
            Assert.Contains("1 older copies are in plain text", health.Summary);

            // The running server comes back for it when the hour is over; nothing waits after that.
            var due = Directory.GetCreationTimeUtc(fresh) + FieldDictionaryGuard.BackupGrace;
            Assert.Equal(due, report.NextPassUtc);
            var now = DateTime.UtcNow;
            var waits = new List<TimeSpan>();
            var log = new StringWriter();
            FieldDictionaryGuard.RunPasses(t => FieldDictionaryGuard.ProtectInstall(Shipped, Install, AppData, t), () => now,
                w => { Assert.False(FieldDictionaryStore.IsProtected(FileIn(Dict(fresh)))); waits.Add(w); now += w; }, log);
            Assert.InRange(Assert.Single(waits), TimeSpan.FromMinutes(59), TimeSpan.FromHours(1));
            Assert.True(FieldDictionaryStore.IsProtected(FileIn(Dict(fresh))));
            Assert.Contains("Encrypted 1 field-dictionary file(s)", log.ToString());

            // `dictionary protect` doesn't wait.
            File.WriteAllText(FileIn(Dict(fresh)), Json(Detail("1040.a", 1)));
            Assert.Equal(0, DictionaryCommand.Protect(Place(), null, _out, _err));
            Assert.True(FieldDictionaryStore.IsProtected(FileIn(Dict(fresh))));
            Assert.Equal("ok", FieldDictionaryHealth.Check(Shipped, Install, AppData).Status);
        }

        [Fact]
        public void FileBeingReplaced_IsNeverReadAsAMissingOrBrokenDictionary()
        {
            // While Windows swaps a file for its new version, its name is gone for an instant.
            File.WriteAllText(FileIn(Shipped), Json(Many(20)));
            var bytes = new[] { File.ReadAllBytes(FileIn(Shipped)), FieldDictionaryStore.Protect(File.ReadAllBytes(FileIn(Shipped)), DictionaryProtection.User) };
            var stop = false;
            Exception? failed = null;
            var writer = new System.Threading.Thread(() =>
            {
                try
                {
                    for (var i = 0; !stop; i++)
                    {
                        using (FieldDictionaryStore.LockFile(FileIn(Shipped))) FieldDictionaryStore.WriteAtomically(FileIn(Shipped), bytes[i % 2]);
                    }
                }
                catch (Exception ex) { failed = ex; }
            });
            writer.Start();
            var wrong = new List<string>();
            int reads = 0;
            try
            {
                for (var until = DateTime.UtcNow.AddSeconds(3); DateTime.UtcNow < until; reads++)
                {
                    var loaded = FieldDictionaryLoader.LoadFromDisk('I', Shipped);
                    if (loaded.Entries.Count != 20) wrong.Add(loaded.Error ?? "no file");
                    if (!FieldDictionaryStore.IsProtected(FileIn(Shipped)) && !FieldDictionaryStore.Exists(FileIn(Shipped))) wrong.Add("missing");
                }
            }
            finally
            {
                stop = true;
                writer.Join();
            }
            Assert.Null(failed);
            Assert.True(wrong.Count == 0, wrong.Count + " of " + reads + " loads: " + string.Join(" | ", wrong.Distinct().Take(3)));
        }

        [Fact]
        public void ServerStart_AFileAnotherProgramHolds_IsEncryptedLater()
        {
            File.WriteAllText(FileIn(Shipped), Json(Detail("1040.a", 1)));
            FieldDictionaryStore.PauseForTests.Value = _ => { };
            var held = new FileStream(FileIn(Shipped), FileMode.Open, FileAccess.Read, FileShare.Read);
            var log = new StringWriter();
            var waits = 0;
            try
            {
                FieldDictionaryGuard.RunPasses(t => FieldDictionaryGuard.ProtectInstall(Shipped, Install, AppData, t), () => DateTime.UtcNow,
                    w => { Assert.Equal(FieldDictionaryGuard.RetryBusyAfter, w); if (++waits == 2) held.Dispose(); }, log);
            }
            finally
            {
                held.Dispose();
                FieldDictionaryStore.PauseForTests.Value = null;
            }
            Assert.Equal(2, waits);
            Assert.True(FieldDictionaryStore.IsProtected(FileIn(Shipped)));
            Assert.Single(log.ToString().Split(new[] { "WARNING" }, StringSplitOptions.None).Skip(1));   // said once
        }

        [Fact]
        public void SwapThatFailsAfterRemovingTheOldFile_KeepsTheNewOne()
        {
            File.WriteAllText(FileIn(Shipped), Json(Detail("1040.a", 1)));
            FieldDictionaryStore.PauseForTests.Value = _ => { };
            FileStream? held = null;
            FieldDictionaryStore.ReplaceFileForTests.Value = (tmp, path) =>
            {
                File.Delete(path);
                held = new FileStream(tmp, FileMode.Open, FileAccess.Read, FileShare.Read);   // a virus scanner, say
                throw new IOException("the replacement file could not be renamed");
            };
            try
            {
                Assert.Throws<IOException>(() => FieldDictionaryStore.ProtectFile(FileIn(Shipped), DictionaryProtection.User));
            }
            finally
            {
                held?.Dispose();
                FieldDictionaryStore.PauseForTests.Value = null;
            }
            var left = Assert.Single(Directory.GetFiles(Shipped, "individual.json.tmp-*"));
            Assert.Equal("1040.a", Assert.Single(FieldDictionaryLoader.ValidateFile(left, 'I', out _)!.Entries).Id);
        }

        [Fact]
        public void FileHeldByAnotherProgram_IsReadAgainNextTime()
        {
            WriteEncrypted(Shipped, Detail("1040.a", 1));
            using (FieldAccessMapLoader.ReadFrom(Path.Combine(Install, "server", "Schema", "FieldAccessMap")))
            {
                using (new FileStream(FileIn(Shipped), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Assert.NotNull(FieldDictionaryLoader.Load('I').Error);
                }
                Assert.Single(FieldDictionaryLoader.Load('I').Entries);
            }
        }

        [Fact]
        public void SourceCheckout_StaysPlain()
        {
            var repo = Directory.CreateDirectory(Path.Combine(_root, "src", "LacertMCP.Server", "Schema", "FieldDictionary")).FullName;
            File.WriteAllText(FileIn(repo), Json(Detail("1040.a", 1)));

            Assert.Empty(FieldDictionaryGuard.ProtectInstall(repo, null, null, DateTime.UtcNow).Encrypted);
            Assert.False(FieldDictionaryStore.IsProtected(FileIn(repo)));
            Assert.Equal(DictionaryProtection.None, FieldDictionaryStore.ProtectionFor(repo));
        }

        [Fact]
        public void Protect_ScopeMachine_EncryptsAgain_AndLaterWritesFollow()
        {
            WriteEncrypted(Shipped, Detail("1040.a", 1));
            Assert.Equal(0, DictionaryCommand.Protect(Place(), "machine", _out, _err));
            Assert.Equal(DictionaryProtection.Machine, Read(Shipped).Protection);

            var edit = MapDiffCommand.DictionaryEdit.Open('I', Shipped, Place().ExeDir, _err)!;
            edit.Upsert(Detail("1040.b", 2), false, 2025, _err);
            Assert.True(edit.Save(_err), _err.ToString());
            Assert.Equal(DictionaryProtection.Machine, Read(Shipped).Protection);
        }

        // ---- record ----------------------------------------------------------------------

        [Fact]
        public void Record_WritesEncrypted_AlsoTheTemporaryFile_AndAFirstFileToo()
        {
            var plainSeen = 0;
            FieldDictionaryStore.ReplaceFileForTests.Value = (tmp, path) =>
            {
                if (!FieldDictionaryStore.IsProtected(tmp)) plainSeen++;
                File.Replace(tmp, path, null);
            };
            for (var i = 1; i <= 2; i++)
            {
                var edit = MapDiffCommand.DictionaryEdit.Open('I', null, Place().ExeDir, _err)!;
                Assert.NotNull(edit.Upsert(Detail("1040.r" + i, i), false, 2025, _err));
                Assert.True(edit.Save(_err), _err.ToString());
                AssertUnreadable(FileIn(Shipped), Secrets);
            }
            Assert.Equal(0, plainSeen);
            Assert.Equal(2, Read(Shipped).Entries.Count);
        }

        [Fact]
        public void Record_DoesNotUndoAnotherProgramsChange()
        {
            File.WriteAllText(FileIn(Shipped), Json(Detail("1040.a", 1)));
            var first = MapDiffCommand.DictionaryEdit.Open('I', null, Place().ExeDir, _err)!;
            var second = MapDiffCommand.DictionaryEdit.Open('I', null, Place().ExeDir, _err)!;
            // The server encrypting the file meanwhile changes nothing it holds.
            FieldDictionaryStore.ProtectFile(FileIn(Shipped), DictionaryProtection.User);

            first.Upsert(Detail("1040.b", 2), false, 2025, _err);
            Assert.True(first.Save(_err), _err.ToString());
            second.Upsert(Detail("1040.c", 3), false, 2025, _err);
            Assert.False(second.Save(_err));

            Assert.Contains("another program changed", _err.ToString());
            Assert.Equal(new[] { "1040.a", "1040.b" }, Read(Shipped).Entries.Select(e => e.Id).ToArray());
        }

        [Fact]
        public void Record_IntoAFileThisAccountCantOpen_IsRefused()
        {
            var bytes = FromAnotherPc();
            File.WriteAllBytes(FileIn(Shipped), bytes);
            Assert.Null(MapDiffCommand.DictionaryEdit.Open('I', null, Place().ExeDir, _err));
            Assert.Contains("can't be opened", _err.ToString());
            Assert.Equal(bytes, File.ReadAllBytes(FileIn(Shipped)));
        }

        // ---- updates ---------------------------------------------------------------------

        private string Release(params FieldDictionaryEntry[] entries)
        {
            var staged = Path.Combine(_root, "staged");
            var dir = Directory.CreateDirectory(Path.Combine(staged, "server", "Schema", "FieldDictionary")).FullName;
            Directory.CreateDirectory(Path.Combine(staged, "server", "Schema", "FieldAccessMap", "base"));
            Directory.CreateDirectory(Path.Combine(staged, "cli"));
            File.WriteAllText(Path.Combine(staged, "server", "LacertMCP.Server.exe"), "new");
            File.WriteAllText(FileIn(dir), Json(entries));
            return staged;
        }

        [Fact]
        public void Update_MergesIntoTheEncryptedFile_AndKeepsItEncrypted()
        {
            WriteEncrypted(Shipped, Many(30, "2026-12-28"));
            var result = ReleaseInstaller.Apply(Release(Detail("1040.scha.f1", 1), Detail("1040.new", 900)), Install, "0.2.32", _out);

            Assert.Equal(31, Read(Shipped).Entries.Count);
            Assert.Equal(DictionaryProtection.User, Read(Shipped).Protection);
            Assert.Equal(31, result.Dictionary.EntriesAfter);
            AssertUnreadable(FileIn(Shipped), Secrets);
            AssertUnreadable(FileIn(Path.Combine(result.BackupDir, "server", "Schema", "FieldDictionary")), Secrets);
        }

        [Fact]
        public void Update_ReleaseHasEverything_TheFileIsStillEncrypted()
        {
            WriteEncrypted(Shipped, Many(3));
            ReleaseInstaller.Apply(Release(Many(5)), Install, "0.2.32", _out);
            Assert.Equal(5, Read(Shipped).Entries.Count);
            Assert.Equal(DictionaryProtection.User, Read(Shipped).Protection);
        }

        [Fact]
        public void Update_AFileOfAnotherAccount_StaysInUse_ByteForByte()
        {
            var bytes = FromAnotherPc();
            File.WriteAllBytes(FileIn(Shipped), bytes);

            var result = ReleaseInstaller.Apply(Release(Many(5)), Install, "0.2.32", _out);

            Assert.Equal(bytes, File.ReadAllBytes(FileIn(Shipped)));
            Assert.Contains(result.Dictionary.Describe(), l => l.StartsWith("WARNING", StringComparison.Ordinal) && l.Contains("was not merged"));
            Assert.Empty(result.Dictionary.Unreadable);
        }

        [Fact]
        public void Update_EntriesSetAside_AreEncryptedToo()
        {
            WriteEncrypted(Shipped, Detail("1040.a", 1, date: "2026-12-01"));
            ReleaseInstaller.Apply(Release(Detail("1040.a", 2, "Other")), Install, "0.2.32", _out);
            var side = Assert.Single(FieldDictionaryStore.SideFiles(Shipped));
            AssertUnreadable(side, Secrets);
            Assert.Contains("Secret label", FieldDictionaryStore.ReadText(side, out _));

            // And can be looked at.
            var copy = Path.Combine(_root, "look");
            Assert.Equal(0, DictionaryCommand.Export(Place(), copy, true, DateTime.UtcNow, _out, _err));
            Assert.Contains("Secret label", File.ReadAllText(Path.Combine(copy, Path.GetFileName(side))));
            Assert.Contains("NOT encrypted", _out.ToString());
        }

        // ---- where it is kept ------------------------------------------------------------

        [Fact]
        public void Location_Set_MovesTheDictionary_AndServerRecordAndUpdateAllUseIt()
        {
            File.WriteAllText(FileIn(Shipped), Json(Many(30, "2026-12-28")));
            var mine = Path.Combine(_root, "My Dictionary");

            Assert.True(DictionaryCommand.Location(Place(), mine, false, true, _out, _err) == 0, _err.ToString());

            Assert.False(File.Exists(FileIn(Shipped)));   // moved, not copied
            AssertUnreadable(FileIn(mine), Secrets);
            using (var doc = JsonDocument.Parse(File.ReadAllText(Settings)))
            {
                Assert.Equal(mine, doc.RootElement.GetProperty("dictionaryDir").GetString());
                Assert.Equal(8767, doc.RootElement.GetProperty("port").GetInt32());   // the other settings stay
            }
            // The server's rule, for the tree in this install.
            Assert.Equal(mine, FieldDictionaryLocation.For(Path.Combine(Install, "server", "Schema", "FieldAccessMap"), _ => null));
            using (FieldAccessMapLoader.ReadFrom(Path.Combine(Install, "server", "Schema", "FieldAccessMap")))
            {
                Assert.Equal(30, FieldDictionaryLoader.Load('I').Entries.Count);
            }
            // `record`, by itself and with the install named.
            Assert.Equal(mine, MapDiffCommand.ResolveDictionaryDir(null, Place().ExeDir).Dir);
            Assert.Equal(mine, MapDiffCommand.ResolveDictionaryDir(Path.Combine(Install, "server"), _root).Dir);

            // An update adds the release's entries there; what it ships stays in the install, unread.
            var result = ReleaseInstaller.Apply(Release(Detail("1040.new", 900), Detail("1040.scha.f1", 1)), Install, "0.2.32", _out);
            Assert.Equal(31, Read(mine).Entries.Count);
            Assert.Equal(DictionaryProtection.User, Read(mine).Protection);
            Assert.Equal(31, result.Dictionary.EntriesAfter);

            // And back.
            Assert.True(DictionaryCommand.Location(Place(), null, true, true, _out, _err) == 0, _err.ToString());
            Assert.Equal(31, Read(Shipped).Entries.Count);
            Assert.False(File.Exists(FileIn(mine)));
            Assert.DoesNotContain("dictionaryDir", File.ReadAllText(Settings));
            Assert.Equal(DictionaryProtection.User, Read(Shipped).Protection);
        }

        [Fact]
        public void Location_Set_AFolderWithPlainFiles_MergesAndEncryptsThem()
        {
            WriteEncrypted(Shipped, Detail("1040.a", 1));
            var mine = Directory.CreateDirectory(Path.Combine(_root, "mine")).FullName;
            File.WriteAllText(FileIn(mine), Json(Detail("1040.b", 2)));
            File.WriteAllText(Path.Combine(mine, "corporate.json"), FieldDictionaryLoader.Serialize('C', new[] { Detail("1120.a", 5) }));
            File.WriteAllText(Path.Combine(mine, "notes.txt"), "my own file");

            Assert.True(DictionaryCommand.Location(Place(), mine, false, true, _out, _err) == 0, _err.ToString());

            Assert.Equal(new[] { "1040.a", "1040.b" }, Read(mine).Entries.Select(e => e.Id).ToArray());
            Assert.True(FieldDictionaryStore.IsProtected(FileIn(mine)));
            Assert.True(FieldDictionaryStore.IsProtected(Path.Combine(mine, "corporate.json")));
            Assert.Equal("my own file", File.ReadAllText(Path.Combine(mine, "notes.txt")));
        }

        [Theory]
        [InlineData("dictionary")]                       // not a full path
        [InlineData("D:")]
        [InlineData("<install>\\server\\dictionary")]    // updates replace it
        [InlineData("<install>")]
        public void Location_BadFolder_ChangesNothing(string folder)
        {
            WriteEncrypted(Shipped, Detail("1040.a", 1));
            var before = File.ReadAllText(Settings);
            Assert.Equal(2, DictionaryCommand.Location(Place(), folder.Replace("<install>", Install), false, true, _out, _err));
            Assert.Contains("Nothing was changed", _err.ToString());
            Assert.Equal(before, File.ReadAllText(Settings));
            Assert.Single(Read(Shipped).Entries);
        }

        [Fact]
        public void Location_FolderThatCantBeReached_GrantsNothing_AndSaysSo()
        {
            File.WriteAllText(FileIn(Shipped), Json(Detail("1040.old", 1)));
            var gone = Path.Combine(_root, "unplugged");
            FieldDictionaryLocation.WriteInstallJson(Settings, gone);

            using (FieldAccessMapLoader.ReadFrom(Path.Combine(Install, "server", "Schema", "FieldAccessMap")))
            {
                var loaded = FieldDictionaryLoader.Load('I');
                Assert.Empty(loaded.Entries);   // not the install's older copy
                Assert.Contains(gone, loaded.Error);
                Assert.Contains("can't be reached", loaded.Error);
            }
            Assert.Equal("bad", FieldDictionaryHealth.Check(gone, Install, AppData).Status);

            // An update goes on without it.
            ReleaseInstaller.Apply(Release(Detail("1040.new", 9)), Install, "0.2.32", _out);
            Assert.Contains("were not added to " + gone, _out.ToString());
            Assert.False(Directory.Exists(gone));
        }

        [Fact]
        public void Location_EnvironmentVariable_ComesFirst()
        {
            FieldDictionaryLocation.WriteInstallJson(Settings, @"C:\from-settings");
            var map = Path.Combine(Install, "server", "Schema", "FieldAccessMap");
            Assert.Equal(@"C:\from-env", FieldDictionaryLocation.For(map, n => n == FieldDictionaryLocation.EnvVar ? @"C:\from-env" : null));
            Assert.Equal(@"C:\from-settings", FieldDictionaryLocation.For(map, _ => null));
            // A source checkout has no install.json; its server follows the variable only.
            var dev = Path.Combine(_root, "bin", "x64", "Debug", "Schema", "FieldAccessMap");
            Assert.Equal(Path.Combine(_root, "bin", "x64", "Debug", "Schema", "FieldDictionary"), FieldDictionaryLocation.For(dev, _ => null));
        }

        // ---- fingerprint -----------------------------------------------------------------

        private List<FieldDictionaryEntry> AddFingerprint(int entries = 60)
        {
            WriteEncrypted(Shipped, Many(entries));
            Assert.True(DictionaryCommand.Fingerprint(Place(), true, false, null, 8, _out, _err) == 0, _err.ToString() + _out);
            return Read(Shipped).Markers.ToList();
        }

        [Fact]
        public async Task Fingerprint_IsInTheFile_ButNoLookupSeesIt()
        {
            var markers = AddFingerprint();
            Assert.Equal(8, markers.Count);
            Assert.Equal(60, Read(Shipped).Entries.Count);
            // They look like their neighbours, and sit on no mapped cell.
            var entries = Read(Shipped).Entries;
            Assert.All(markers, m => Assert.Equal(("Sch A", "25 - Itemized Deductions", 400, "TY2025 on TEST-PC, 2026-12-20"), (m.Form, m.Screen, m.Series!.Value, m.VerifiedOn)));
            Assert.Empty(markers.Select(m => m.TargetKey).Intersect(entries.Select(e => e.TargetKey)));

            using (FieldAccessMapLoader.ReadFrom(Path.Combine(Install, "server", "Schema", "FieldAccessMap")))
            {
                Assert.Equal(60, FieldDictionaryLoader.Load('I').Entries.Count);
                foreach (var m in markers)
                {
                    foreach (var search in new[] { m.Id, m.Label! })
                    {
                        var r = JsonDocument.Parse(await new FieldDictionaryTools().LacerteFieldDictionary("I", search)).RootElement.GetProperty("result");
                        Assert.Equal(0, r.GetProperty("count").GetInt32());
                        Assert.Equal(60, r.GetProperty("totalEntries").GetInt32());
                    }
                    Assert.DoesNotContain(FieldDictionaryLoader.GetEntries('I'), e => e.Series == m.Series && e.Code == m.Code);
                    Assert.Equal(1, DictionaryCommand.Show(Place(), 'I', m.Id, null, null, _out, _err));
                }
            }
        }

        [Fact]
        public void Fingerprint_SurvivesRecordAndUpdate_AndARealMappingTakesItsPlace()
        {
            var markers = AddFingerprint();
            var edit = MapDiffCommand.DictionaryEdit.Open('I', null, Place().ExeDir, _err)!;
            Assert.NotNull(edit.Upsert(Detail("1040.real", markers[0].Code!.Value), false, 2025, _err));
            Assert.True(edit.Save(_err), _err.ToString());
            Assert.Equal(7, Read(Shipped).Markers.Count);

            ReleaseInstaller.Apply(Release(Detail("1040.new", markers[1].Code!.Value)), Install, "0.2.32", _out);
            Assert.Equal(6, Read(Shipped).Markers.Count);
            Assert.Equal(62, Read(Shipped).Entries.Count);
        }

        [Fact]
        public void Fingerprint_PlainCopy_DoesNotSayWhichTheyAre_IsRecognized_AndIsRefusedElsewhere()
        {
            var markers = AddFingerprint();
            var copy = Path.Combine(_root, "leaked");
            Assert.Equal(0, DictionaryCommand.Export(Place(), copy, true, DateTime.UtcNow, _out, _err));
            var text = File.ReadAllText(FileIn(copy));
            Assert.All(markers, m => Assert.Contains("\"" + m.Id + "\"", text));
            Assert.DoesNotContain("\"markers\"", text);
            Assert.Contains("\"markersIncluded\": 8", text);

            // Recognized: as it is, with the note and the ids taken out, and as a list.
            using var doc = JsonDocument.Parse(text);
            var renamed = Path.Combine(_root, "renamed.json");
            File.WriteAllText(renamed, JsonSerializer.Serialize(new
            {
                entries = doc.RootElement.GetProperty("entries").EnumerateArray()
                    .Select((e, i) => new { id = "x" + i, series = e.GetProperty("series").GetInt32(), code = e.GetProperty("code").GetInt32(), label = e.GetProperty("label").GetString() }),
            }));
            var list = Path.Combine(_root, "list.csv");
            File.WriteAllLines(list, doc.RootElement.GetProperty("entries").EnumerateArray().Take(40).Concat(doc.RootElement.GetProperty("entries").EnumerateArray().Skip(40))
                .Select(e => e.GetProperty("code").GetInt32() + ";" + e.GetProperty("label").GetString()!.ToUpperInvariant()));
            foreach (var suspect in new[] { FileIn(copy), renamed, list })
            {
                var o = new StringWriter();
                Assert.Equal(0, DictionaryCommand.Fingerprint(Place(), false, false, suspect, 8, o, _err));
                Assert.Contains("8 of this dictionary's 8 fingerprint entries", o.ToString());
            }
            var other = Path.Combine(_root, "other.json");
            File.WriteAllText(other, Json(Many(60)));
            Assert.Equal(1, DictionaryCommand.Fingerprint(Place(), false, false, other, 8, _out, _err));

            // Another PC can't tell them from mappings, so it doesn't take the copy at all.
            Assert.Null(FieldDictionaryLoader.ValidateFile(FileIn(copy), 'I', out var error));
            Assert.Contains("8 made-up fingerprint entries", error);

            // This PC can: a corrected copy comes back without turning them into mappings.
            File.WriteAllText(FileIn(copy), text.Replace("\"Line 3\"", "\"Line 3 corrected\""));
            Assert.True(DictionaryCommand.Import(Place(), copy, _out, _err) == 0, _err.ToString());
            Assert.Equal(60, Read(Shipped).Entries.Count);
            Assert.Equal(8, Read(Shipped).Markers.Count);
            Assert.Equal("Line 3 corrected", Read(Shipped).Entries.Single(e => e.Id == "1040.scha.f3").Label);
        }

        [Fact]
        public void Fingerprint_Remove_AndTooSmallADictionary()
        {
            AddFingerprint();
            Assert.Equal(0, DictionaryCommand.Fingerprint(Place(), false, true, null, 8, _out, _err));
            Assert.Empty(Read(Shipped).Markers);
            Assert.Equal(60, Read(Shipped).Entries.Count);

            WriteEncrypted(Shipped, Many(5));
            Assert.Equal(1, DictionaryCommand.Fingerprint(Place(), true, false, null, 8, _out, _err));
            Assert.Contains("too few detail entries", _out.ToString());
            Assert.Empty(Read(Shipped).Markers);
        }

        // ---- the password-protected copy -------------------------------------------------

        [Fact]
        public void Export_CanBeReadOnAnotherPc_WithThePasswordOnly_AndCarriesTheFingerprint()
        {
            AddFingerprint();
            Assert.Equal("warn", FieldDictionaryHealth.Check(Shipped, Install, AppData).Status);   // 60 entries and no copy
            var file = Path.Combine(_root, "out", "copy");
            _typed.Enqueue("four words and more");
            _typed.Enqueue("four words and more");
            Assert.True(DictionaryCommand.Export(Place(), file, false, DateTime.UtcNow, _out, _err) == 0, _err.ToString());
            file += DictionaryBackup.Extension;
            AssertUnreadable(file, Secrets);
            Assert.Equal("ok", FieldDictionaryHealth.Check(Shipped, Install, AppData).Status);
            Assert.DoesNotContain("four words", _out.ToString() + _err);

            // Another PC: this account can't open the old files at all.
            File.WriteAllBytes(FileIn(Shipped), FromAnotherPc());
            File.Delete(FileIn(Shipped));
            _typed.Enqueue("four words and less");
            Assert.Equal(1, DictionaryCommand.Import(Place(), file, _out, _err));
            Assert.Contains("Wrong password", _err.ToString());
            Assert.False(File.Exists(FileIn(Shipped)));

            _typed.Enqueue("four words and more");
            Assert.True(DictionaryCommand.Import(Place(), file, _out, _err) == 0, _err.ToString());
            Assert.Equal(60, Read(Shipped).Entries.Count);
            Assert.Equal(8, Read(Shipped).Markers.Count);
            Assert.Equal(DictionaryProtection.User, Read(Shipped).Protection);

            var changed = File.ReadAllText(file).Replace("\"iterations\": 600000", "\"iterations\": 1");
            File.WriteAllText(file, changed);
            _typed.Enqueue("four words and more");
            Assert.Equal(1, DictionaryCommand.Import(Place(), file, _out, _err));
        }

        [Fact]
        public void Export_RefusesAShortPassword_TwoDifferentOnes_AndPipedInput()
        {
            WriteEncrypted(Shipped, Many(3));
            var file = Path.Combine(_root, "copy.lacerte-dictionary");
            _typed.Enqueue("short");
            Assert.Equal(1, DictionaryCommand.Export(Place(), file, false, DateTime.UtcNow, _out, _err));
            _typed.Enqueue("four words and more");
            _typed.Enqueue("four words and mode");
            Assert.Equal(1, DictionaryCommand.Export(Place(), file, false, DateTime.UtcNow, _out, _err));
            ConsoleInput.InputRedirectedForTests = () => true;
            Assert.Equal(1, DictionaryCommand.Export(Place(), file, false, DateTime.UtcNow, _out, _err));
            Assert.False(File.Exists(file));
        }

        [Fact]
        public void Import_TheVersionRecordedLastIsUsed_AndNothingIsDeleted()
        {
            WriteEncrypted(Shipped, Detail("1040.a", 1, "newer here", date: "2026-12-28"), Detail("1040.b", 2, "older here", date: "2026-12-01"), Detail("1040.only_here", 3));
            var folder = Directory.CreateDirectory(Path.Combine(_root, "in")).FullName;
            File.WriteAllText(FileIn(folder), Json(Detail("1040.a", 1, "older", date: "2026-12-20"), Detail("1040.b", 2, "newer", date: "2026-12-20"), Detail("1040.c", 4)));

            Assert.True(DictionaryCommand.Import(Place(), folder, _out, _err) == 0, _err.ToString());

            var now = Read(Shipped).Entries.ToDictionary(e => e.Id);
            Assert.Equal(new[] { "1040.a", "1040.b", "1040.c", "1040.only_here" }, now.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            Assert.Equal("newer here", now["1040.a"].Label);
            Assert.Equal("newer", now["1040.b"].Label);
            Assert.Contains("1 added, 1 replaced by the copy's version, 0 already there, 1 not used", _out.ToString());
        }

        // ---- only what is asked for ------------------------------------------------------

        [Fact]
        public void Show_NamesOneEntryOrAFew_NeverTheDictionary()
        {
            WriteEncrypted(Shipped, Many(250));
            Assert.Equal(1, DictionaryCommand.Show(Place(), 'I', null, "1040", null, _out, _err));
            Assert.Contains("250 entries match, more than 200", _out.ToString());
            Assert.DoesNotContain("1040.scha.f", _out.ToString());

            var o = new StringWriter();
            Assert.Equal(0, DictionaryCommand.Show(Place(), 'I', null, "line f17", null, o, _err));
            Assert.Contains("1040.scha.f17  ->  detail Series 400 Code 17", o.ToString());
            Assert.Contains("11 entries", o.ToString());   // f17 and f170 to f179
            Assert.Equal(0, DictionaryCommand.Show(Place(), 'I', "1040.scha.f9", null, null, o, _err));
            Assert.Equal(2, DictionaryCommand.Show(Place(), 'I', null, null, null, o, _err));
        }

        [Fact]
        public void Remove_TakesOneMappingOut()
        {
            WriteEncrypted(Shipped, Many(3));
            Assert.Equal(1, DictionaryCommand.Remove(Place(), 'I', "1040.scha.f9", _out, _err));
            Assert.Equal(0, DictionaryCommand.Remove(Place(), 'I', "1040.SCHA.f2", _out, _err));
            Assert.Equal(new[] { "1040.scha.f1", "1040.scha.f3" }, Read(Shipped).Entries.Select(e => e.Id).ToArray());
            Assert.Equal(DictionaryProtection.User, Read(Shipped).Protection);
        }

        [Fact]
        public async Task AccessMap_DescribesTheDictionaryFieldsNamed_AndCountsTheRest()
        {
            FieldDictionaryEntry Field(int n) => new FieldDictionaryEntry("1040.f" + n, "concept", "1040", null, FieldDictionaryLoader.KindField, 1, "C1_" + n, null, null, null, null,
                false, false, "text", null, new[] { 2025 }, "TY2025 on TEST-PC, 2026-12-20", FieldDictionaryLoader.SourceMapDiff, "Screen", "Secret label " + n);
            WriteEncrypted(Shipped, Field(9001), Field(9002), Field(9003));
            using (FieldAccessMapLoader.ReadFrom(Path.Combine(Install, "server", "Schema", "FieldAccessMap")))
            {
                async Task<JsonElement> Map(string? labelsFor) => JsonDocument.Parse(await new MetadataTools().LacerteFieldAccessMap("I", 1, 2025, labelsFor)).RootElement;
                var r = (await Map(null)).GetProperty("result");
                Assert.DoesNotContain("Secret label", r.ToString());
                Assert.Equal(3, r.GetProperty("labelsNotShown").GetInt32());
                Assert.Equal(3, r.GetProperty("writable").GetArrayLength());

                r = (await Map("c1_9002")).GetProperty("result");
                Assert.Equal("Secret label 9002", Assert.Single(r.GetProperty("lacerteFields").EnumerateArray()).GetProperty("label").GetString());
                Assert.Equal(2, r.GetProperty("labelsNotShown").GetInt32());

                Assert.False((await Map(string.Join(",", Enumerable.Range(1, 26).Select(i => "C1_" + i)))).GetProperty("success").GetBoolean());
            }
        }

        [Fact]
        public void StatusAndDoctor_PrintCountsOnly()
        {
            AddFingerprint();
            Assert.Equal(0, DictionaryCommand.Status(Place(), _out));
            var text = _out.ToString();
            Assert.Contains("60 entries  encrypted for this Windows account, 8 fingerprint entries", text);
            var row = DoctorCommand.ProbeFieldDictionary(Place());
            Assert.Equal(DoctorCommand.ProbeStatus.Warn, row.Status);
            Assert.Contains("dictionary export", row.Remediation);
            Assert.DoesNotContain("1040.scha", text + row.Detail);
        }

        // ---- install-http.ps1 ------------------------------------------------------------

        [Fact]
        public void Installer_DictionaryDir_MovesIt_AndALaterRunAddsTheReleasesEntries()
        {
            foreach (var f in Directory.GetFiles(AppContext.BaseDirectory).Where(f => f.EndsWith(".dll") || f.EndsWith(".exe") || f.EndsWith(".exe.config")))
                File.Copy(f, Path.Combine(Install, "cli", Path.GetFileName(f)));
            WriteEncrypted(Shipped, Many(5));
            var mine = Path.Combine(_root, "My Dictionary");

            RunInstallerFunction("Set-DictionaryFolder $cli '" + mine + "' $false");
            Assert.Equal(5, Read(mine).Entries.Count);
            Assert.False(File.Exists(FileIn(Shipped)));

            // The next version's installer has just copied its own files.
            File.WriteAllText(FileIn(Shipped), Json(Detail("1040.new", 900)));
            var output = RunInstallerFunction("Set-DictionaryFolder $cli '' $true");
            Assert.Equal(6, Read(mine).Entries.Count);
            Assert.Contains("6 now", output);

            RunInstallerFunction("Set-DictionaryFolder $cli 'default' $true");
            Assert.Equal(6, Read(Shipped).Entries.Count);
        }

        private string RunInstallerFunction(string call)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "scripts", "install-http.ps1"))) dir = dir.Parent;
            var harness = Path.Combine(_root, "harness.ps1");
            File.WriteAllText(harness,
                "$ErrorActionPreference = 'Stop'\r\n" +
                "$ast = [System.Management.Automation.Language.Parser]::ParseFile('" + Path.Combine(dir!.FullName, "scripts", "install-http.ps1") + "', [ref]$null, [ref]$null)\r\n" +
                "foreach ($f in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)) { . ([scriptblock]::Create($f.Extent.Text)) }\r\n" +
                "$cli = '" + Path.Combine(Install, "cli", "lacerte-mcp.exe") + "'\r\n" + call + "\r\n");
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + harness + "\"")
            { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEndAsync();
            var output = p.StandardOutput.ReadToEnd();
            Assert.True(p.WaitForExit(60_000), "PowerShell did not finish");
            Assert.True(p.ExitCode == 0 && !output.Contains("was not changed"), output + err.Result);
            return output;
        }
    }
}
