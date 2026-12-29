using System;
using System.Collections.Generic;
using System.CommandLine;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using LacertMCP.Cli.Storage;
using LacertMCP.Cli.Update;
using LacertMCP.Server.Schema;

namespace LacertMCP.Cli.Commands
{
    /// <summary>
    /// Round 25 — <c>lacerte-mcp dictionary</c>: the field dictionary is encrypted at rest, so
    /// what used to be done in an editor or in Explorer (looking at an entry, taking a wrong one
    /// out, copying the files to another PC) is done here. Nothing prints the whole dictionary;
    /// <c>show</c> follows the tool's rule (<see cref="FieldDictionarySearch"/>).
    /// </summary>
    public static class DictionaryCommand
    {
        public const string PlainWarning = "These files are NOT encrypted: anyone who gets them can use them. Delete them when you are done.";

        /// <summary>Where things are; the tests point it at temp folders.</summary>
        public sealed class Place
        {
            public string? SchemaDir { get; set; }
            public string ExeDir { get; set; } = SchemaDirResolver.CliExeDir();
            public string? AppDataDir { get; set; } = FieldDictionaryGuard.AppDataDir();
            public DataRootCommand.Deps Service { get; set; } = new DataRootCommand.Deps();

            public (string Dir, string Describe) Dictionary() => MapDiffCommand.ResolveDictionaryDir(SchemaDir, ExeDir);

            /// <summary>The install lacerte-mcp runs from, or whose folder --schema-dir names.</summary>
            public string? InstallRoot()
            {
                var beside = Path.GetFullPath(Path.Combine(ExeDir, "..", "server", "Schema", FieldDictionaryLoader.FolderName));
                if (string.IsNullOrWhiteSpace(SchemaDir)) return FieldDictionaryLocation.InstallRootOf(beside);
                var full = Path.GetFullPath(SchemaDir!.Trim());
                return new[] { full, Path.Combine(full, "Schema", FieldDictionaryLoader.FolderName), Path.Combine(full, FieldDictionaryLoader.FolderName) }
                    .Select(FieldDictionaryLocation.InstallRootOf).FirstOrDefault(r => r != null);
            }
        }

        public static Command Build()
        {
            var cmd = new Command("dictionary",
                "The field dictionary (which Lacerte field or detail code holds what): where it is kept, encryption, copies, fingerprint, single entries.");
            cmd.AddCommand(Sub("status", "Where the dictionary is, how many entries each module has, whether every copy is encrypted and when it was last exported.", (r, p) => Status(p, Console.Out)));
            cmd.AddCommand(BuildShow());
            cmd.AddCommand(BuildRemove());
            cmd.AddCommand(BuildProtect());
            cmd.AddCommand(BuildLocation());
            cmd.AddCommand(BuildFingerprint());
            cmd.AddCommand(BuildExport());
            cmd.AddCommand(BuildImport());
            var mergeRelease = Sub("merge-release", "Add this release's entries to the dictionary folder set for the install (used by install-http.ps1).", (r, p) => MergeRelease(p, Console.Out, Console.Error));
            mergeRelease.IsHidden = true;
            cmd.AddCommand(mergeRelease);
            return cmd;
        }

        public static int MergeRelease(Place place, TextWriter stdout, TextWriter stderr)
        {
            var installRoot = place.InstallRoot();
            var named = installRoot == null ? null : FieldDictionaryLocation.Named(installRoot);
            if (named == null)
            {
                stdout.WriteLine("The dictionary is kept in the install; there is nothing to add elsewhere.");
                return 0;
            }
            var result = ReleaseInstaller.MergeReleaseIntoNamed(installRoot!, named, stderr);
            if (result == null) return 1;
            stdout.WriteLine("Field dictionary in " + named + ":");
            foreach (var line in result.Describe()) stdout.WriteLine("  " + line);
            return 0;
        }

        private static Command Sub(string name, string description, Func<System.CommandLine.Parsing.ParseResult, Place, int> run, params Option[] options)
        {
            var c = new Command(name, description);
            var schemaDir = new Option<string?>("--schema-dir", () => null, "Another install's or checkout's dictionary folder. Default: the one the installed server reads.");
            foreach (var o in options) c.AddOption(o);
            c.AddOption(schemaDir);
            c.SetHandler(ctx =>
            {
                try
                {
                    ctx.ExitCode = run(ctx.ParseResult, new Place { SchemaDir = ctx.ParseResult.GetValueForOption(schemaDir) });
                }
                catch (Exception ex) when (IsExpected(ex))
                {
                    Console.Error.WriteLine(ex.Message.Trim());
                    ctx.ExitCode = 1;
                }
            });
            return c;
        }

        private static bool IsExpected(Exception ex)
            => ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is CryptographicException || ex is UpdateException
               || ex is ArgumentException || ex is NotSupportedException || ex is InvalidDataException;

        private static string N(int n) => n.ToString("N0", CultureInfo.InvariantCulture);

        private static string Entries(int n) => N(n) + (n == 1 ? " entry" : " entries");

        private const string ReloadHint = "A running server uses this after the lacerte_reload_schema tool is called, or when it next starts.";

        /// <summary>Every module's file, read. Prints the reason and returns null when one can't be.</summary>
        private static List<(ModuleInfo Module, string Path, FieldDictionaryFile File)>? ReadAll(string dir, TextWriter stderr)
        {
            var result = new List<(ModuleInfo, string, FieldDictionaryFile)>();
            foreach (var m in Modules.All)
            {
                var path = FieldDictionaryLoader.FilePathFor(m.Char, dir);
                if (path == null || !FieldDictionaryStore.Exists(path)) continue;
                var file = FieldDictionaryLoader.ValidateFile(path, m.Char, out var error);
                if (file == null)
                {
                    stderr.WriteLine(path + " can't be read: " + error!.TrimEnd('.') + ". Nothing was changed.");
                    return null;
                }
                result.Add((m, path, file));
            }
            return result;
        }

        // ---- status ----------------------------------------------------------------------

        public static int Status(Place place, TextWriter stdout)
        {
            var (dir, describe) = place.Dictionary();
            stdout.WriteLine("Dictionary folder: " + describe);
            var total = 0;
            if (Directory.Exists(dir))
            {
                foreach (var m in Modules.All)
                {
                    var path = FieldDictionaryLoader.FilePathFor(m.Char, dir);
                    if (path == null || !FieldDictionaryStore.Exists(path)) continue;
                    var file = FieldDictionaryLoader.ValidateFile(path, m.Char, out var error);
                    total += file?.Entries.Count ?? 0;
                    stdout.WriteLine($"  {m.Char}  {Path.GetFileName(path),-20} " + (file == null
                        ? "NOT IN USE: " + error
                        : $"{Entries(file.Entries.Count),16}  " + Kept(file.Protection) + (file.Markers.Count > 0 ? $", {file.Markers.Count} fingerprint entries" : string.Empty)));
                }
                foreach (var f in FieldDictionaryStore.SideFiles(dir)) stdout.WriteLine("  set aside for review: " + Path.GetFileName(f));
            }
            stdout.WriteLine("  In all: " + Entries(total) + ".");
            var installRoot = place.InstallRoot();
            if (installRoot != null)
            {
                foreach (var f in FieldDictionaryGuard.PlainFiles(FieldDictionaryGuard.OtherCopies(installRoot, place.AppDataDir, null).Where(d => !FieldDictionaryLocation.Same(d, dir))))
                {
                    stdout.WriteLine("  Plain copy: " + f);
                }
            }
            var health = FieldDictionaryHealth.Check(dir, installRoot, place.AppDataDir);
            stdout.WriteLine($"[{health.Status}] {health.Summary}");
            if (health.Fix != null) stdout.WriteLine("  -> " + health.Fix);
            return health.Status == "bad" ? 1 : 0;
        }

        private static string Kept(DictionaryProtection p)
            => p == DictionaryProtection.None ? "plain text" : p == DictionaryProtection.Machine ? "encrypted for this PC" : "encrypted for this Windows account";

        // ---- show / remove ---------------------------------------------------------------

        private static Option<string> ModuleOption() => new Option<string>("--module", "Module character: I, C, P, S, F, R, T, N or B.") { IsRequired = true };

        private static bool TryModule(string? value, TextWriter stderr, out char module)
        {
            var m = (value ?? string.Empty).Trim();
            module = m.Length == 1 ? char.ToUpperInvariant(m[0]) : ' ';
            if (Modules.GetByChar(module) != null) return true;
            stderr.WriteLine($"--module must be one of {string.Join("/", Modules.All.Select(x => x.Char))} (got '{value}').");
            return false;
        }

        private static Command BuildShow()
        {
            var module = ModuleOption();
            var id = new Option<string?>("--id", () => null, "One entry, by its id.");
            var search = new Option<string?>("--search", () => null, "Entries whose id, concept, form, line, screen, label or notes hold every one of these words.");
            var year = new Option<int?>("--tax-year", () => null, "Only entries for this year.");
            return Sub("show", "Show the entries you name, by id or by a search. A search that matches too many shows counts by form and screen, to narrow it.",
                (r, p) => TryModule(r.GetValueForOption(module), Console.Error, out var m)
                    ? Show(p, m, r.GetValueForOption(id), r.GetValueForOption(search), r.GetValueForOption(year), Console.Out, Console.Error) : 2,
                module, id, search, year);
        }

        public static int Show(Place place, char module, string? id, string? search, int? taxYear, TextWriter stdout, TextWriter stderr)
        {
            if (string.IsNullOrWhiteSpace(id) == string.IsNullOrWhiteSpace(search))
            {
                stderr.WriteLine("Give either --id or --search.");
                return 2;
            }
            var file = ReadOne(place, module, stderr);
            if (file == null) return 1;
            if (!string.IsNullOrWhiteSpace(id))
            {
                var e = file.Entries.FirstOrDefault(x => string.Equals(x.Id, id!.Trim(), StringComparison.OrdinalIgnoreCase));
                if (e == null)
                {
                    stderr.WriteLine($"No entry '{id!.Trim()}' in module {module}.");
                    return 1;
                }
                foreach (var kv in e.ToOrderedProperties()) stdout.WriteLine($"  {kv.Key,-15} {Text(kv.Value)}");
                return 0;
            }
            var found = FieldDictionarySearch.Run(file.Entries, search, taxYear);
            if (found.Count == 0)
            {
                stdout.WriteLine("No entry matches.");
                return 1;
            }
            if (found.TooBroad)
            {
                stdout.WriteLine($"{N(found.Count)} entries match, more than {FieldDictionarySearch.MaxMatches}: add a word. By {(found.ByScreen() == null ? "form" : "screen")}:");
                foreach (var kv in (found.ByScreen() ?? found.ByForm()).OrderByDescending(k => k.Value).Take(40)) stdout.WriteLine($"  {N(kv.Value),7}  {kv.Key}");
                return 1;
            }
            foreach (var e in found.Found)
            {
                stdout.WriteLine($"  {e.Id}  ->  {e.DescribeTarget()}, {e.DataType}" + (e.Label != null ? $"  [{e.Screen}: {e.Label}]" : string.Empty));
            }
            stdout.WriteLine($"{Entries(found.Count)}. One in full: --id <id>.");
            return 0;
        }

        private static string Text(object? value) => value is int[] years ? string.Join(", ", years) : Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;

        private static FieldDictionaryFile? ReadOne(Place place, char module, TextWriter stderr)
        {
            var path = FieldDictionaryLoader.FilePathFor(module, place.Dictionary().Dir)!;
            if (!FieldDictionaryStore.Exists(path))
            {
                stderr.WriteLine($"No dictionary for module {module}: {path} doesn't exist.");
                return null;
            }
            var file = FieldDictionaryLoader.ValidateFile(path, module, out var error);
            if (file == null) stderr.WriteLine(path + " can't be read: " + error);
            return file;
        }

        private static Command BuildRemove()
        {
            var module = ModuleOption();
            var id = new Option<string>("--id", "The entry's id.") { IsRequired = true };
            return Sub("remove", "Take one wrong mapping out. A mapping whose target moved is recorded again instead (`map-diff record --replace`).",
                (r, p) => TryModule(r.GetValueForOption(module), Console.Error, out var m) ? Remove(p, m, r.GetValueForOption(id)!, Console.Out, Console.Error) : 2,
                module, id);
        }

        public static int Remove(Place place, char module, string id, TextWriter stdout, TextWriter stderr)
        {
            var edit = MapDiffCommand.DictionaryEdit.Open(module, place.SchemaDir, place.ExeDir, stderr);
            if (edit == null) return 1;
            var gone = edit.Remove(id.Trim());
            if (gone == null)
            {
                stderr.WriteLine($"No entry '{id.Trim()}' in module {module}. Nothing was changed.");
                return 1;
            }
            if (!edit.Save(stderr)) return 1;
            stdout.WriteLine($"Removed '{gone.Id}' ({gone.DescribeTarget()}). {Entries(edit.Count)} left in {edit.Path}.");
            stdout.WriteLine("If a release ships this entry, the next update brings it back: record the right mapping under the same id instead.");
            stdout.WriteLine(ReloadHint);
            return 0;
        }

        // ---- protect ---------------------------------------------------------------------

        private static Command BuildProtect()
        {
            var scope = new Option<string>("--scope", () => "",
                "user: only this Windows account can read the files (default). machine: every account on this PC can; for a server that runs under another account.");
            return Sub("protect", "Encrypt the dictionary and every plain copy of it in the install (update backups, files set aside) with Windows DPAPI. The server does this by itself when it starts.",
                (r, p) => Protect(p, r.GetValueForOption(scope), Console.Out, Console.Error), scope);
        }

        public static int Protect(Place place, string? scope, TextWriter stdout, TextWriter stderr)
        {
            var s = (scope ?? string.Empty).Trim().ToLowerInvariant();
            if (s.Length > 0 && s != "user" && s != "machine")
            {
                stderr.WriteLine($"--scope must be user or machine (got '{scope}').");
                return 2;
            }
            var (dir, describe) = place.Dictionary();
            if (!Directory.Exists(dir))
            {
                stderr.WriteLine($"The dictionary folder {dir} can't be reached.");
                return 1;
            }
            var protection = FieldDictionaryStore.ProtectionFor(dir);
            if (s.Length > 0) protection = s == "machine" ? DictionaryProtection.Machine : DictionaryProtection.User;
            if (protection == DictionaryProtection.None)
            {
                stderr.WriteLine($"{describe} is a source checkout or build output, which stays in plain text. Nothing was changed. (--scope user encrypts it anyway.)");
                return 1;
            }
            var report = FieldDictionaryGuard.Protect(dir, protection);
            var changed = 0;
            foreach (var f in FieldDictionaryStore.ModuleFiles(dir).Concat(FieldDictionaryStore.SideFiles(dir)).ToList())
            {
                using (FieldDictionaryStore.LockFile(f))
                {
                    var content = FieldDictionaryStore.Read(f, out var now);
                    if (now == protection || now == DictionaryProtection.None) continue;
                    FieldDictionaryStore.WriteAtomically(f, FieldDictionaryStore.Protect(content, protection));
                    changed++;
                }
            }
            var installRoot = place.InstallRoot();
            if (installRoot != null)
            {
                foreach (var d in FieldDictionaryGuard.OtherCopies(installRoot, place.AppDataDir, null)) FieldDictionaryGuard.Protect(d, protection, report);
            }
            foreach (var f in report.Encrypted) stdout.WriteLine("  encrypted " + f);
            foreach (var f in report.Failed) stderr.WriteLine("  STILL PLAIN " + f);
            stdout.WriteLine(report.Encrypted.Count == 0 && changed == 0 && report.Failed.Count == 0
                ? "Every file was already encrypted."
                : $"{report.Encrypted.Count} file(s) encrypted" + (changed > 0 ? $", {changed} encrypted again" : string.Empty) + $": now {Kept(protection).Replace("encrypted ", "readable only ")}.");
            stdout.WriteLine("If this PC or its Windows profile is lost, nobody can read them. Keep a copy with a password: `lacerte-mcp dictionary export --out <file>`.");
            return report.Failed.Count == 0 ? 0 : 1;
        }

        // ---- location --------------------------------------------------------------------

        private static Command BuildLocation()
        {
            var set = new Option<string?>("--set", () => null, "Keep the dictionary in this folder from now on (outside the install). Files already there are merged by id.");
            var back = new Option<bool>("--default", () => false, "Go back to the install's own folder.");
            var noRestart = new Option<bool>("--no-restart", () => false, "Don't restart the always-on server; it goes on with the old folder's entries until it next starts.");
            return Sub("location", "Show or change the folder the server and lacerte-mcp read the dictionary from. The files are moved, not copied, and stay encrypted for this Windows account.",
                (r, p) => Location(p, r.GetValueForOption(set), r.GetValueForOption(back), !r.GetValueForOption(noRestart), Console.Out, Console.Error), set, back, noRestart);
        }

        public static int Location(Place place, string? set, bool back, bool restart, TextWriter stdout, TextWriter stderr)
        {
            var (from, describe) = place.Dictionary();
            if (string.IsNullOrWhiteSpace(set) && !back)
            {
                stdout.WriteLine("Dictionary folder: " + describe);
                return Directory.Exists(from) ? 0 : 1;
            }
            if (!string.IsNullOrWhiteSpace(set) && back)
            {
                stderr.WriteLine("Give either --set or --default.");
                return 2;
            }
            var installRoot = place.InstallRoot();
            var installJson = installRoot == null ? null : Path.Combine(installRoot, "install.json");
            if (installJson == null || !File.Exists(installJson))
            {
                stderr.WriteLine($"This lacerte-mcp isn't part of an always-on install (no install.json), so there is no setting to change. For a server an MCP host starts itself, set {FieldDictionaryLocation.EnvVar} to the folder, in its config and for this console. Nothing was changed.");
                return 1;
            }
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(FieldDictionaryLocation.EnvVar)))
            {
                stderr.WriteLine($"{FieldDictionaryLocation.EnvVar} is set and comes before install.json. Remove it first. Nothing was changed.");
                return 1;
            }
            var shipped = FieldDictionaryLocation.Shipped(installRoot!);
            string to;
            if (back) to = shipped;
            else
            {
                var typed = Environment.ExpandEnvironmentVariables(set!.Trim().Trim('"'));
                if (!Path.IsPathRooted(typed) || Path.GetPathRoot(typed)!.Length < 3)
                {
                    stderr.WriteLine($"--set needs a full path such as D:\\LacerteDictionary (got '{set}'). Nothing was changed.");
                    return 2;
                }
                to = Path.GetFullPath(typed).TrimEnd('\\', '/');
                if ((to + "\\").StartsWith(Path.GetFullPath(installRoot!).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    stderr.WriteLine($"{to} is inside the install, which updates replace and -Uninstall deletes. Name a folder outside {installRoot}. Nothing was changed.");
                    return 2;
                }
            }
            if (FieldDictionaryLocation.Same(from, to))
            {
                stdout.WriteLine($"The dictionary is already kept in {to}.");
                return 0;
            }
            if (!Directory.Exists(from))
            {
                stderr.WriteLine($"The folder in use, {from}, can't be reached, so its entries can't be moved. Connect it and try again. Nothing was changed.");
                return 1;
            }
            if (ReadAll(from, stderr) == null) return 1;
            if (Directory.Exists(to) && ReadAll(to, stderr) == null) return 1;

            var own = FieldDictionaryStore.ProtectionFor(from);
            if (own == DictionaryProtection.None) own = DictionaryProtection.User;
            var had = Directory.Exists(to) ? ReadAll(to, stderr)!.Sum(f => f.File.Entries.Count) : 0;
            var result = FieldDictionaryMerge.MergeIntoLive(from, to, own, "the folder used until now", "the new folder");
            FieldDictionaryGuard.Report report = FieldDictionaryGuard.Protect(to, own);
            if (report.Failed.Count > 0)
            {
                foreach (var f in report.Failed) stderr.WriteLine("  " + f);
                stderr.WriteLine($"{to} can't hold encrypted files; the dictionary stays in {from}.");
                return 1;
            }
            var now = ReadAll(to, stderr);
            if (now == null) return 1;

            FieldDictionaryLocation.WriteInstallJson(installJson, back ? null : to);
            // Only now, with every entry in the new folder and the setting changed.
            var left = new List<string>();
            foreach (var f in FieldDictionaryStore.ModuleFiles(from).Concat(FieldDictionaryStore.SideFiles(from)).ToList())
            {
                try { File.Delete(f); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { left.Add(f); }
            }
            FieldDictionaryLoader.ReloadCaches();

            stdout.WriteLine($"The dictionary is now kept in {to}: {Entries(now.Sum(f => f.File.Entries.Count))}" + (had > 0 ? $" ({N(had)} were there before)" : string.Empty) +
                             ", encrypted for this Windows account on this PC (another PC can't read the folder's files).");
            if (result.Conflicts.Count > 0) stdout.WriteLine($"  {result.Conflicts.Count} entries disagreed with the new folder's and are set aside there: `lacerte-mcp dictionary export --plain` shows them.");
            foreach (var f in left) stderr.WriteLine("  Couldn't delete the old file " + f + ": delete it by hand.");
            stdout.WriteLine(back
                ? installJson + " no longer names a folder: the install's own is used again."
                : installJson + " names the folder; the server and lacerte-mcp both read it there, and updates add new entries to it.");
            return RestartServer(place, installRoot!, restart, stdout, stderr);
        }

        private static int RestartServer(Place place, string installRoot, bool restart, TextWriter stdout, TextWriter stderr)
        {
            var install = new InstallInfo(InstallLayout.Release, installRoot);
            ServiceInfo? service = null;
            try { service = place.Service.FindService(install.ServerDir); }
            catch (Exception) { service = null; }
            if (service == null) return 0;
            if (!restart)
            {
                stdout.WriteLine(ReloadHint);
                return 0;
            }
            stdout.WriteLine("Restarting the server so it reads the new folder.");
            try
            {
                place.Service.StopService(service, install.ServerDir);
                place.Service.StartService(service);
            }
            catch (Exception ex)
            {
                stderr.WriteLine("Couldn't restart the server: " + ex.Message + " Sign out of Windows and back in, or run `lacerte-mcp doctor`.");
                return 1;
            }
            if (place.Service.WaitAnswering(service)) return 0;
            stderr.WriteLine("The server did not answer within 60 s. Run `lacerte-mcp doctor`.");
            return 1;
        }

        // ---- fingerprint -----------------------------------------------------------------

        private static Command BuildFingerprint()
        {
            var add = new Option<bool>("--add", () => false, "Mix in made-up entries (a new set; an earlier one is replaced).");
            var remove = new Option<bool>("--remove", () => false, "Take them out.");
            var check = new Option<string?>("--check", () => null, "Look for this dictionary's fingerprint in a file: a dictionary, a list, a program's source.");
            var count = new Option<int>("--count", () => DictionaryFingerprint.DefaultPerModule, $"With --add: how many in each module's file (1 to {DictionaryFingerprint.MaxPerModule}).");
            return Sub("fingerprint", "Optional: a few made-up entries that show a copy found elsewhere came from this dictionary. The server never uses, counts or shows them. Without an option: says whether there are any.",
                (r, p) => Fingerprint(p, r.GetValueForOption(add), r.GetValueForOption(remove), r.GetValueForOption(check), r.GetValueForOption(count), Console.Out, Console.Error),
                add, remove, check, count);
        }

        public static int Fingerprint(Place place, bool add, bool remove, string? check, int count, TextWriter stdout, TextWriter stderr)
        {
            if ((add ? 1 : 0) + (remove ? 1 : 0) + (string.IsNullOrWhiteSpace(check) ? 0 : 1) > 1)
            {
                stderr.WriteLine("Give one of --add, --remove or --check.");
                return 2;
            }
            if (add && (count < 1 || count > DictionaryFingerprint.MaxPerModule))
            {
                stderr.WriteLine($"--count must be 1 to {DictionaryFingerprint.MaxPerModule} (got {count}).");
                return 2;
            }
            var dir = place.Dictionary().Dir;
            var files = ReadAll(dir, stderr);
            if (files == null) return 1;
            var markers = files.SelectMany(f => f.File.Markers).ToList();

            if (!string.IsNullOrWhiteSpace(check))
            {
                if (markers.Count == 0)
                {
                    stderr.WriteLine("This dictionary has no fingerprint, so a copy of it can't be recognized. Add one with --add; copies made from then on carry it.");
                    return 1;
                }
                var found = DictionaryFingerprint.FindIn(FieldDictionaryStore.ReadText(Path.GetFullPath(check!.Trim()), out _), markers);
                stdout.WriteLine($"{found.Count} of this dictionary's {markers.Count} fingerprint entries are in {check.Trim()}.");
                if (found.Count == 0)
                {
                    stdout.WriteLine("Nothing says it was copied from this dictionary since the fingerprint was added.");
                    return 1;
                }
                foreach (var m in found.Take(10)) stdout.WriteLine($"  {m.Id}  ({m.DescribeTarget()}, \"{m.Label}\")");
                if (found.Count > 10) stdout.WriteLine($"  and {found.Count - 10} more");
                stdout.WriteLine("They were made up at random for this dictionary: whoever made that file had a copy of it.");
                return 0;
            }
            if (!add && !remove)
            {
                stdout.WriteLine(markers.Count == 0
                    ? "No fingerprint. --add mixes one in."
                    : $"{markers.Count} fingerprint entries in {files.Count(f => f.File.Markers.Count > 0)} module file(s). The server doesn't use them; exported copies carry them.");
                return 0;
            }
            if (add && FieldDictionaryStore.ProtectionFor(dir) == DictionaryProtection.None)
            {
                stderr.WriteLine($"{dir} is kept in plain text (a source checkout or build output): the list of made-up entries would be there for anyone to read. Nothing was changed.");
                return 1;
            }
            int done = 0, modules = 0;
            foreach (var (module, path, file) in files)
            {
                var fresh = add ? DictionaryFingerprint.Create(file.Entries, count) : Array.Empty<FieldDictionaryEntry>();
                if (add && fresh.Count == 0)
                {
                    stdout.WriteLine($"  {module.Char}  {Path.GetFileName(path)}: too few detail entries to hide any among ({N(file.Entries.Count)}); none added.");
                    continue;
                }
                if (fresh.Count == 0 && file.Markers.Count == 0) continue;
                var edit = MapDiffCommand.DictionaryEdit.Open(module.Char, dir, place.ExeDir, stderr);
                if (edit == null) return 1;
                edit.SetMarkers(fresh);
                if (!edit.Save(stderr)) return 1;
                done += add ? fresh.Count : file.Markers.Count;
                modules++;
            }
            stdout.WriteLine(done == 0 ? "Nothing was changed." : $"{done} fingerprint entries {(add ? "added to" : "taken out of")} {modules} module file(s).");
            if (add && done > 0)
            {
                stdout.WriteLine("Which entries they are is written only inside the encrypted files. Make a new password-protected copy now (`lacerte-mcp dictionary export`): it carries the list, and without it a copy found later can't be checked.");
            }
            return done > 0 ? 0 : 1;
        }

        // ---- export ----------------------------------------------------------------------

        private static Command BuildExport()
        {
            var output = new Option<string>("--out", "The file to write, or with --plain a new folder.") { IsRequired = true };
            var plain = new Option<bool>("--plain", () => false, "Write the files in plain text, to look at or correct them in an editor. Anyone who gets them can use them.");
            return Sub("export", "Make a copy that can be read on another PC, protected with a password you type. Do this after recording: the installed files can only be read by this Windows account on this PC.",
                (r, p) => Export(p, r.GetValueForOption(output)!, r.GetValueForOption(plain), DateTime.UtcNow, Console.Out, Console.Error), output, plain);
        }

        public static int Export(Place place, string output, bool plain, DateTime nowUtc, TextWriter stdout, TextWriter stderr)
        {
            var dir = place.Dictionary().Dir;
            if (!Directory.Exists(dir))
            {
                stderr.WriteLine($"The dictionary folder {dir} can't be reached.");
                return 1;
            }
            var full = Path.GetFullPath(output.Trim().Trim('"'));
            if (plain) return ExportPlain(dir, full, stdout, stderr);

            var files = ReadAll(dir, stderr);
            if (files == null) return 1;
            var total = files.Sum(f => f.File.Entries.Count);
            if (total == 0)
            {
                stderr.WriteLine($"There is nothing to copy: {dir} holds no entries.");
                return 1;
            }
            if (Directory.Exists(full)) full = Path.Combine(full, "dictionary-" + nowUtc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + DictionaryBackup.Extension);
            else if (string.IsNullOrEmpty(Path.GetExtension(full))) full += DictionaryBackup.Extension;
            if (File.Exists(full))
            {
                stderr.WriteLine($"{full} exists; name another file. Nothing was changed.");
                return 1;
            }
            if (ConsoleInput.IsInputRedirected)
            {
                stderr.WriteLine(ConsoleInput.RedirectedMessage);
                return 1;
            }
            stdout.WriteLine($"The password is needed to read the copy, and nobody can recover it. At least {DictionaryBackup.MinPasswordLength} characters; several words are good.");
            var password = ConsoleInput.ReadSecret("Password for the copy: ", stdout);
            if (password == null) return Cancelled(stderr);
            if (password.Length < DictionaryBackup.MinPasswordLength)
            {
                stderr.WriteLine($"It needs at least {DictionaryBackup.MinPasswordLength} characters. Nothing was written.");
                return 1;
            }
            var again = ConsoleInput.ReadSecret("Type it again: ", stdout);
            if (again == null) return Cancelled(stderr);
            if (!string.Equals(password, again, StringComparison.Ordinal))
            {
                stderr.WriteLine("The two are different. Nothing was written.");
                return 1;
            }
            var content = files.ToDictionary(f => Path.GetFileName(f.Path), f => FieldDictionaryStore.Read(f.Path, out _), StringComparer.OrdinalIgnoreCase);
            var bytes = DictionaryBackup.Create(content, password);
            // A copy that can't be opened again is worse than none.
            var back = DictionaryBackup.Open(bytes, password);
            if (back == null || back.Count != content.Count || back.Any(b => !content[b.Key].SequenceEqual(b.Value)))
            {
                stderr.WriteLine("The copy did not read back the same. Nothing was written.");
                return 1;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, bytes);
            if (place.AppDataDir != null) FieldDictionaryHealth.RecordExport(place.AppDataDir, nowUtc, total);
            stdout.WriteLine($"Wrote {full}: {Entries(total)}, {files.Count} module file(s). Keep it, and its password, away from this PC.");
            stdout.WriteLine("Bring it back, here or on another PC, with `lacerte-mcp dictionary import --from <file>`.");
            return 0;
        }

        private static int ExportPlain(string dir, string output, TextWriter stdout, TextWriter stderr)
        {
            if (File.Exists(output) || (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any()))
            {
                stderr.WriteLine($"{output} exists and isn't empty; name a new folder. Nothing was written.");
                return 1;
            }
            Directory.CreateDirectory(output);
            int total = 0, markers = 0, written = 0;
            foreach (var m in Modules.All)
            {
                var path = FieldDictionaryLoader.FilePathFor(m.Char, dir);
                if (path == null || !FieldDictionaryStore.Exists(path)) continue;
                var file = FieldDictionaryLoader.ValidateFile(path, m.Char, out var error);
                if (file == null)
                {
                    stderr.WriteLine($"  {Path.GetFileName(path)} was left out: {error}");
                    continue;
                }
                // The fingerprint entries go along, counted but not named: see FieldDictionaryLoader.
                File.WriteAllText(Path.Combine(output, Path.GetFileName(path)), FieldDictionaryLoader.Serialize(m.Char, file.Entries, file.Markers, false), new System.Text.UTF8Encoding(false));
                total += file.Entries.Count;
                markers += file.Markers.Count;
                written++;
            }
            foreach (var f in FieldDictionaryStore.SideFiles(dir))
            {
                File.WriteAllBytes(Path.Combine(output, Path.GetFileName(f)), FieldDictionaryStore.Read(f, out _));
                written++;
            }
            if (written == 0)
            {
                try { Directory.Delete(output); } catch (IOException) { /* empty; harmless */ }
                stderr.WriteLine($"Nothing was written: {dir} holds no file that can be read.");
                return 1;
            }
            stdout.WriteLine($"Wrote {written} file(s) to {output}: {Entries(total)}" + (markers > 0 ? $", with the {markers} fingerprint entries mixed in" : string.Empty) + ".");
            stdout.WriteLine(PlainWarning);
            stdout.WriteLine("After correcting an entry, bring it back with `lacerte-mcp dictionary import --from <folder>`.");
            return 0;
        }

        private static int Cancelled(TextWriter stderr)
        {
            stderr.WriteLine("Cancelled. Nothing was changed.");
            return 1;
        }

        // ---- import ----------------------------------------------------------------------

        private static Command BuildImport()
        {
            var from = new Option<string>("--from", "A password-protected copy, a dictionary file, or a folder of them.") { IsRequired = true };
            return Sub("import", "Merge a copy into the dictionary in use, by entry id: new entries are added, and of two versions the one recorded last is used (the copy's, when both are from the same day). Nothing is deleted.",
                (r, p) => Import(p, r.GetValueForOption(from)!, Console.Out, Console.Error), from);
        }

        public static int Import(Place place, string from, TextWriter stdout, TextWriter stderr)
        {
            var (live, describe) = place.Dictionary();
            var full = Path.GetFullPath(from.Trim().Trim('"'));
            if (FieldDictionaryLocation.Same(full, live))
            {
                stderr.WriteLine($"{full} is the dictionary in use. Nothing was changed.");
                return 1;
            }
            var sources = new List<(string Name, byte[] Content, bool FromBackup)>();
            if (DictionaryBackup.IsBackup(full))
            {
                if (ConsoleInput.IsInputRedirected)
                {
                    stderr.WriteLine(ConsoleInput.RedirectedMessage);
                    return 1;
                }
                var password = ConsoleInput.ReadSecret("Password of the copy: ", stdout);
                if (password == null) return Cancelled(stderr);
                var files = DictionaryBackup.Open(File.ReadAllBytes(full), password);
                if (files == null)
                {
                    stderr.WriteLine("Wrong password, or the file was changed. Nothing was imported.");
                    return 1;
                }
                sources.AddRange(files.Select(f => (f.Key, f.Value, true)));
            }
            else if (Directory.Exists(full))
            {
                foreach (var f in FieldDictionaryStore.ModuleFiles(full)) sources.Add((Path.GetFileName(f), FieldDictionaryStore.Read(f, out var p), p != DictionaryProtection.None));
            }
            else if (File.Exists(full))
            {
                sources.Add((Path.GetFileName(full), FieldDictionaryStore.Read(full, out var p), p != DictionaryProtection.None));
            }
            if (sources.Count == 0)
            {
                stderr.WriteLine($"{full} isn't a dictionary copy and holds none (individual.json, corporate.json, ...). Nothing was changed.");
                return 1;
            }

            var protection = FieldDictionaryStore.ProtectionFor(live);
            var temp = Path.Combine(Path.GetTempPath(), "lacerte-mcp-import-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                foreach (var (name, content, trusted) in sources)
                {
                    FieldDictionaryFile file;
                    try
                    {
                        var text = new StreamReader(new MemoryStream(content), System.Text.Encoding.UTF8, true).ReadToEnd();
                        file = FieldDictionaryLoader.Parse(text, null, trusted, trusted ? null : KnownMarkers(live));
                    }
                    catch (JsonException ex)
                    {
                        stderr.WriteLine($"{name} can't be used: {ex.Message.TrimEnd('.')}. Nothing was changed.");
                        return 1;
                    }
                    if (protection == DictionaryProtection.None && file.Markers.Count > 0)
                    {
                        stderr.WriteLine($"{name} has fingerprint entries, and {describe} is kept in plain text, which would give them away. Nothing was changed.");
                        return 1;
                    }
                    // Kept in %TEMP% for a moment the way it will be kept in the end.
                    File.WriteAllBytes(Path.Combine(temp, Path.GetFileName(FieldDictionaryLoader.FilePathFor(file.Module, temp)!)),
                        FieldDictionaryLoader.ToFile(file.Module, file.AsWritten, file.Markers, protection));
                }
                var result = FieldDictionaryMerge.MergeIntoLive(temp, live, protection, "the copy", "the dictionary in use");
                FieldDictionaryLoader.ReloadCaches();
                stdout.WriteLine($"Into {describe}:");
                stdout.WriteLine($"  {N(result.Kept)} added, {N(result.NewerHere.Count)} replaced by the copy's version, {N(result.Superseded)} already there, {N(result.Conflicts.Count)} not used; {Entries(result.EntriesAfter)} now in the modules it holds.");
                foreach (var c in result.Conflicts.Take(FieldDictionaryMergeResult.MaxListed)) stdout.WriteLine("  Not used: " + c + ".");
                if (result.Conflicts.Count > FieldDictionaryMergeResult.MaxListed) stdout.WriteLine($"  and {N(result.Conflicts.Count - FieldDictionaryMergeResult.MaxListed)} more.");
                foreach (var f in result.SideFiles) stdout.WriteLine("  The copy's versions of those are set aside beside the dictionary as " + Path.GetFileName(f) + ".");
                stdout.WriteLine(ReloadHint);
                return 0;
            }
            finally
            {
                try { Directory.Delete(temp, recursive: true); } catch (Exception) { /* kept as the dictionary in use is */ }
            }
        }

        /// <summary>The ids of the fingerprint entries here, so that a plain copy made here can come back.</summary>
        private static ISet<string> KnownMarkers(string live)
        {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in Modules.All)
            {
                var path = FieldDictionaryLoader.FilePathFor(m.Char, live);
                if (path == null || !FieldDictionaryStore.Exists(path)) continue;
                var file = FieldDictionaryLoader.ValidateFile(path, m.Char, out _);
                if (file != null) foreach (var x in file.Markers) ids.Add(x.Id);
            }
            return ids;
        }
    }
}
