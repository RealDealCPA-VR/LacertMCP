using System;
using System.Collections.Generic;
using System.CommandLine;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Odbc;
using LacertMCP.Server.Schema;

namespace LacertMCP.Cli.Commands
{
    /// <summary>
    /// <c>lacerte-mcp map-diff {snapshot | compare | record | record-batch}</c> — FP-3 tooling for
    /// building the field dictionary (<c>Schema/FieldDictionary/&lt;module&gt;.json</c>)
    /// on the Lacerte PC.
    ///
    /// <para>
    /// Workflow: <c>snapshot</c> a TEST client over the Lacerte ODBC driver, enter ONE
    /// known value on ONE Lacerte input screen, <c>snapshot</c> again, then
    /// <c>compare</c> to see what changed and <c>record</c> to write the mapping. Record
    /// refuses unless the diff is exactly one changed field cell or one added/changed
    /// detail row, so a mapping is never ambiguous.
    /// </para>
    /// </summary>
    public static partial class MapDiffCommand
    {
        public static Command Build()
        {
            var cmd = new Command("map-diff",
                "Build the field dictionary on the Lacerte PC: snapshot a test client, enter ONE known value " +
                "on ONE Lacerte input screen, snapshot again, compare, record.");
            cmd.AddCommand(BuildSnapshotCommand());
            cmd.AddCommand(BuildCompareCommand());
            cmd.AddCommand(BuildRecordCommand());
            cmd.AddCommand(BuildRecordBatchCommand());
            return cmd;
        }

        // ---- snapshot -----------------------------------------------------------------------

        private static Command BuildSnapshotCommand()
        {
            var c = new Command("snapshot",
                "Read one client's DATA1-DATA4 rows and detail rows over the Lacerte ODBC driver and write them to a JSON file. " +
                "The file holds the client's return data - use a test client and delete snapshots when done.");
            var dataPathOpt = new Option<string>("--data-path", "Lacerte data directory for the module and year (e.g. C:\\Lacerte\\24tax\\CData).") { IsRequired = true };
            var yearOpt = new Option<int>("--year", "Tax year (four digits, e.g. 2024).") { IsRequired = true };
            var moduleOpt = new Option<string>("--module", "Module character (I/C/P/S/F/R/T/N/B).") { IsRequired = true };
            var clientOpt = new Option<string>("--client", "Client number (1-8 letters/digits).") { IsRequired = true };
            var outOpt = new Option<string>("--out", "Snapshot file to write (.json).") { IsRequired = true };
            var formOpt = new Option<string>("--table-form", () => "auto",
                "DATA2-DATA4 table form: auto (TY2021+ per-client tables, else the global pre-TY21 tables), ty21, or pre-ty21.");
            var overwriteOpt = new Option<bool>("--overwrite", () => false, "Replace --out if it already exists.");
            var allowOpenOpt = new Option<bool>("--allow-open", () => false,
                "Take the snapshot even though the client's lock file says it is open in Lacerte. Only for a lock file left over " +
                "after Lacerte closed: Lacerte saves some rows only when the client is closed, so a snapshot of an open client misses them.");
            foreach (var o in new Option[] { dataPathOpt, yearOpt, moduleOpt, clientOpt, outOpt, formOpt, overwriteOpt, allowOpenOpt }) c.AddOption(o);

            c.SetHandler(context =>
            {
                var r = context.ParseResult;
                context.ExitCode = RunSnapshot(
                    r.GetValueForOption(moduleOpt) ?? string.Empty,
                    r.GetValueForOption(yearOpt),
                    r.GetValueForOption(clientOpt) ?? string.Empty,
                    r.GetValueForOption(dataPathOpt) ?? string.Empty,
                    r.GetValueForOption(outOpt) ?? string.Empty,
                    r.GetValueForOption(formOpt) ?? "auto",
                    r.GetValueForOption(overwriteOpt),
                    cs => OdbcReadGuard.Wrap(new DsnSnapshotSource(cs)),
                    DateTime.UtcNow,
                    Environment.MachineName,
                    Console.Out,
                    Console.Error,
                    r.GetValueForOption(allowOpenOpt));
            });
            return c;
        }

        /// <summary>
        /// Testable core of <c>snapshot</c>. <paramref name="sourceFactory"/> receives the
        /// ODBC connection string (production: <see cref="DsnSnapshotSource"/>).
        /// Round 19: refuses while the client's lock file says it is open in Lacerte
        /// (<paramref name="allowOpen"/> overrides; <paramref name="fileExists"/> is the
        /// test seam), and adds <c>.json</c> to an <paramref name="outPath"/> without an extension.
        /// </summary>
        public static int RunSnapshot(string module, int year, string client, string dataPath, string outPath,
            string tableForm, bool overwrite, Func<string, ISnapshotQuerySource> sourceFactory,
            DateTime nowUtc, string machine, TextWriter stdout, TextWriter stderr,
            bool allowOpen = false, Func<string, bool>? fileExists = null)
        {
            if (!TryParseModule(module, stderr, out var moduleChar)) return 1;
            var info = Modules.GetByChar(moduleChar)!;
            if (string.IsNullOrWhiteSpace(outPath))
            {
                stderr.WriteLine("--out is required.");
                return 1;
            }
            // Round 19 — `-Out s68a` made a file with no extension.
            if (string.IsNullOrEmpty(Path.GetExtension(outPath.TrimEnd())))
            {
                outPath = outPath.TrimEnd() + ".json";
            }

            // Round 19 — a snapshot taken while the client was open in Lacerte missed
            // 31 rows Lacerte saves only on close (screen 24).
            var lockFile = Server.Session.LacerteLock.Find(dataPath, client, moduleChar, year, fileExists ?? File.Exists);
            if (lockFile != null)
            {
                if (!allowOpen)
                {
                    stderr.WriteLine($"Refusing: {client.Trim().ToUpperInvariant()} is open in Lacerte (its lock file {Path.GetFileName(lockFile)} is in the data folder). " +
                                     "Lacerte saves some rows only when the client is closed, so a snapshot now would miss them. " +
                                     "Close the client in Lacerte (or close Lacerte) and run snapshot again.");
                    stderr.WriteLine("If Lacerte is closed and the lock file was left behind, pass --allow-open. Never delete the lock file.");
                    return 1;
                }
                stdout.WriteLine($"Warning: {Path.GetFileName(lockFile)} says the client is open in Lacerte; taking the snapshot anyway (--allow-open). Rows Lacerte saves on close may be missing.");
            }
            string form;
            switch ((tableForm ?? "auto").Trim().ToLowerInvariant())
            {
                case "auto": form = ClientSnapshotReader.DefaultTableForm(year); break;
                case ClientSnapshotReader.TableFormTy21: form = ClientSnapshotReader.TableFormTy21; break;
                case ClientSnapshotReader.TableFormPreTy21: form = ClientSnapshotReader.TableFormPreTy21; break;
                default:
                    stderr.WriteLine($"--table-form must be auto, {ClientSnapshotReader.TableFormTy21} or {ClientSnapshotReader.TableFormPreTy21} (got '{tableForm}').");
                    return 1;
            }
            var fullOut = Path.GetFullPath(outPath);
            if (File.Exists(fullOut) && !overwrite)
            {
                stderr.WriteLine($"Refusing to overwrite {fullOut} (it would destroy an earlier snapshot). Pass --overwrite or choose another --out.");
                return 1;
            }

            ClientSnapshot snap;
            try
            {
                var cs = ConnectionStringBuilder.Build(dataPath, info.ReturnType, year);
                using (var source = sourceFactory(cs))
                {
                    snap = ClientSnapshotReader.Read(source, moduleChar, year, client, form, dataPath, machine, nowUtc);
                }
            }
            catch (LacerteSDKError ex)
            {
                stderr.WriteLine($"Snapshot failed: {ex.StatusCode} {ex.StatusName} - {ex.UserMessage}");
                if (!string.IsNullOrEmpty(ex.Remediation)) stderr.WriteLine("  " + ex.Remediation);
                return 1;
            }
            catch (ArgumentException ex)
            {
                stderr.WriteLine("Snapshot failed: " + FirstLine(ex.Message));
                return 1;
            }
            catch (InvalidOperationException ex)
            {
                stderr.WriteLine("Snapshot failed: " + ex.Message);
                return 1;
            }

            var dir = Path.GetDirectoryName(fullOut);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(fullOut, ClientSnapshotReader.ToJson(snap), new UTF8Encoding(false));

            stdout.WriteLine($"# Wrote {fullOut}");
            stdout.WriteLine($"  module {snap.Module} ({info.Name}), TY{snap.TaxYear}, client {snap.Client}, tables {snap.TableForm}, taken {snap.TakenAtUtc}");
            foreach (var t in Enumerable.Range(1, 4))
            {
                var n = snap.Rows.Count(r => r.Table == t);
                stdout.WriteLine(snap.ReadErrors.TryGetValue("DATA" + t, out var err)
                    ? $"  DATA{t}: NOT READ ({err})"
                    : $"  DATA{t}: {n} row(s)");
            }
            stdout.WriteLine(snap.ReadErrors.TryGetValue("detail", out var derr)
                ? $"  detail: NOT READ ({derr})"
                : $"  detail: {snap.DetailRows.Count} row(s)");
            if (snap.ReadErrors.Count > 0)
            {
                stdout.WriteLine("  Warning: a table that could not be read is unknown, not empty - `map-diff record` refuses to map across it unless --allow-read-errors is passed.");
            }
            stdout.WriteLine("  This file contains the client's return data. Use a test client and delete snapshots when done.");
            return 0;
        }

        // ---- compare ------------------------------------------------------------------------

        private static Command BuildCompareCommand()
        {
            var c = new Command("compare", "Print every changed cell and detail row between two snapshots.");
            var beforeOpt = new Option<string>("--before", "Snapshot taken before entering the value.") { IsRequired = true };
            var afterOpt = new Option<string>("--after", "Snapshot taken after entering the value.") { IsRequired = true };
            var jsonOpt = new Option<bool>("--json", () => false, "Print the diff as JSON.");
            var ignoreOpt = BuildIgnoreOption();
            foreach (var o in new Option[] { beforeOpt, afterOpt, jsonOpt, ignoreOpt }) c.AddOption(o);
            c.SetHandler(context =>
            {
                var r = context.ParseResult;
                context.ExitCode = RunCompare(
                    r.GetValueForOption(beforeOpt) ?? string.Empty,
                    r.GetValueForOption(afterOpt) ?? string.Empty,
                    r.GetValueForOption(jsonOpt),
                    r.GetValueForOption(ignoreOpt) ?? Array.Empty<string>(),
                    Console.Out, Console.Error);
            });
            return c;
        }

        private static Option<string[]> BuildIgnoreOption()
            => new Option<string[]>("--ignore", () => Array.Empty<string>(),
                "Leave a change out of the diff (repeatable): a column (e.g. C1_42; its detail-row copy is left out with it) " +
                "or a detail row as series:code (e.g. 95:799, or 95:* for a whole series). Lacerte's own bookkeeping " +
                "(series 95 codes 798 and 799, series 1 codes 1000110082 and 1000110084), detail-row copies of a changed cell " +
                "(only rows in series 1 or 2 with a code of 1000000000 or more) " +
                "and the Individual columns Lacerte sets itself (C1_22, C1_37, C1_42, the save counter C1_G84) are left out without it.");

        /// <summary>Round 7 — an <c>--ignore</c> value that is neither a column nor <c>series:code</c>, or null.</summary>
        private static string? BadIgnoreToken(IEnumerable<string> ignore)
        {
            foreach (var raw in ignore)
            {
                var t = (raw ?? string.Empty).Trim();
                if (t.Length == 0) continue;
                if (t.IndexOf(':') >= 0 ? !MapDiff.TryParseDetailToken(t, out _, out _) : !MapDiff.LooksLikeColumn(t)) return t;
            }
            return null;
        }

        private static void WriteBadIgnore(string token, TextWriter stderr)
            => stderr.WriteLine($"--ignore '{token}' is neither a column (e.g. C1_42) nor a detail row as series:code (e.g. 95:799 or 95:*).");

        public static int RunCompare(string beforePath, string afterPath, bool json, IReadOnlyCollection<string> ignore,
            TextWriter stdout, TextWriter stderr)
        {
            if (BadIgnoreToken(ignore) is string bad)
            {
                WriteBadIgnore(bad, stderr);
                return 1;
            }
            if (!TryLoadPair(beforePath, afterPath, stderr, out var before, out var after)) return 1;
            var diff = MapDiff.Compute(before!, after!, ignore);
            if (json)
            {
                stdout.WriteLine(JsonSerializer.Serialize(diff, DiffJsonOptions));
            }
            else
            {
                WriteDiff(diff, stdout);
            }
            return 0;
        }

        // ---- record -------------------------------------------------------------------------

        private static Command BuildRecordCommand()
        {
            var c = new Command("record",
                "Record the single change between two snapshots as a field-dictionary entry. Refuses unless, after leaving out " +
                "what Lacerte changes by itself, the diff is exactly one changed field cell or one added/changed detail row, " +
                "or --code picks the detail row you typed the value in. For many values typed between the two snapshots, use record-batch.");
            var beforeOpt = new Option<string>("--before", "Snapshot taken before entering the value.") { IsRequired = true };
            var afterOpt = new Option<string>("--after", "Snapshot taken after entering the value.") { IsRequired = true };
            var idOpt = new Option<string>("--id", "Stable entry id, e.g. 1120.gross_receipts.") { IsRequired = true };
            var conceptOpt = new Option<string>("--concept", "Plain-English concept, e.g. \"Gross receipts or sales\".") { IsRequired = true };
            var formOpt = new Option<string>("--form", "Form, e.g. 1120.") { IsRequired = true };
            var lineOpt = new Option<string?>("--line", () => null, "Form line or box, e.g. 1a.");
            var dataTypeOpt = new Option<string?>("--data-type", () => null,
                "amount | text | date | bool | integer | percent | decimal. Default: inferred from the new value. " +
                "percent: the percentage points Lacerte stores (23 for 23%). decimal: a number with decimals that is not money, " +
                "stored as typed (an exchange rate, or a rate Lacerte stores as a fraction such as 0.01234; say which in --notes).");
            var notesOpt = new Option<string?>("--notes", () => null, "Optional notes.");
            var screenOpt = new Option<string?>("--screen", () => null,
                "REQUIRED: the Lacerte input screen you entered the value on, as Lacerte names it (e.g. \"1 - Client Information\"). " +
                "The MCP writes only fields whose screen and label are recorded.");
            var labelOpt = new Option<string?>("--label", () => null,
                "REQUIRED: the field's label on that screen, as Lacerte shows it (e.g. \"Taxpayer first name\").");
            var maxLengthOpt = new Option<int?>("--max-length", () => null,
                "The most characters the field holds. Default: the column width the snapshots recorded (text columns).");
            var expectOpt = new Option<string?>("--expect", () => null,
                "REQUIRED: the value you entered in Lacerte. record checks that the one changed cell (or the detail row's changed amount/description) holds it, so a coincidental change can't be recorded. " +
                "For a value that looks like an option, join it with '=' (--expect=--label).");
            var expectFileOpt = new Option<string?>("--expect-file", () => null,
                "Instead of --expect: a file whose text is the value you entered. For a value with a line break, such as a Ctrl+E " +
                "heading; line breaks match whether Lacerte stored CR, LF or CRLF.");
            var allYearsOpt = new Option<bool>("--all-years", () => false,
                "Record the mapping for every tax year (default: only the snapshots' year).");
            var replaceOpt = new Option<bool>("--replace", () => false,
                "Replace an existing entry with the same id even when it points at a different target.");
            var allowErrOpt = new Option<bool>("--allow-read-errors", () => false,
                "Record even though a table could not be read in a snapshot (the change might really be in that table). Requires --expect.");
            var ignoreOpt = BuildIgnoreOption();
            var codeOpt = new Option<string?>("--code", () => null,
                "When one entry changed several detail rows, the row to record: series:code (e.g. 11:3 for W-2 wages), or just the code " +
                "when only one changed row has it. Lacerte's Help (F1) on the field shows its code (\"Code 3\"); its screen number is not the series. " +
                "The row must hold --expect; the other changes are listed and not recorded.");
            var prefixOpt = new Option<int?>("--prefix", () => null, "With --code: the row's Prefix, when several changed rows share the series and code.");
            var suffixOpt = new Option<int?>("--suffix", () => null, "With --code: the row's Suffix, when several changed rows share the series and code.");
            var schemaDirOpt = new Option<string?>("--schema-dir", () => null,
                "Field-dictionary folder to write (the folder holding <module>.json, a Schema folder containing FieldDictionary, " +
                "or an install folder containing Schema\\FieldDictionary). Default: the tree the MCP server reads - the release " +
                "layout's ..\\server\\Schema\\FieldDictionary, or in a dev checkout the server's build output.");
            foreach (var o in new Option[] { beforeOpt, afterOpt, idOpt, conceptOpt, formOpt, lineOpt, dataTypeOpt, notesOpt,
                         screenOpt, labelOpt, maxLengthOpt, expectOpt, expectFileOpt, allYearsOpt, replaceOpt, allowErrOpt, ignoreOpt, codeOpt, prefixOpt, suffixOpt,
                         schemaDirOpt })
            {
                c.AddOption(o);
            }
            c.SetHandler(context =>
            {
                var r = context.ParseResult;
                var opts = new RecordOptions
                {
                    BeforePath = r.GetValueForOption(beforeOpt) ?? string.Empty,
                    AfterPath = r.GetValueForOption(afterOpt) ?? string.Empty,
                    Id = r.GetValueForOption(idOpt) ?? string.Empty,
                    Concept = r.GetValueForOption(conceptOpt) ?? string.Empty,
                    Form = r.GetValueForOption(formOpt) ?? string.Empty,
                    Line = r.GetValueForOption(lineOpt),
                    DataType = r.GetValueForOption(dataTypeOpt),
                    Notes = r.GetValueForOption(notesOpt),
                    Screen = r.GetValueForOption(screenOpt),
                    Label = r.GetValueForOption(labelOpt),
                    MaxLength = r.GetValueForOption(maxLengthOpt),
                    Expect = r.GetValueForOption(expectOpt),
                    ExpectFile = r.GetValueForOption(expectFileOpt),
                    AllYears = r.GetValueForOption(allYearsOpt),
                    Replace = r.GetValueForOption(replaceOpt),
                    AllowReadErrors = r.GetValueForOption(allowErrOpt),
                    Ignore = r.GetValueForOption(ignoreOpt) ?? Array.Empty<string>(),
                    Code = r.GetValueForOption(codeOpt),
                    Prefix = r.GetValueForOption(prefixOpt),
                    Suffix = r.GetValueForOption(suffixOpt),
                    SchemaDir = r.GetValueForOption(schemaDirOpt),
                    MachineName = Environment.MachineName,
                    Today = DateTime.Now,
                    ExeDir = SchemaDirResolver.CliExeDir(),
                };
                context.ExitCode = RunRecord(opts, Console.Out, Console.Error);
            });
            return c;
        }

        /// <summary>Inputs of <c>record</c> (also the test seam).</summary>
        public sealed class RecordOptions
        {
            public string BeforePath { get; set; } = string.Empty;
            public string AfterPath { get; set; } = string.Empty;
            public string Id { get; set; } = string.Empty;
            public string Concept { get; set; } = string.Empty;
            public string Form { get; set; } = string.Empty;
            public string? Line { get; set; }
            public string? DataType { get; set; }
            public string? Notes { get; set; }
            /// <summary>Round 6 — the Lacerte screen the value was entered on.</summary>
            public string? Screen { get; set; }
            /// <summary>Round 6 — the field's label on that screen.</summary>
            public string? Label { get; set; }
            /// <summary>Round 6 — the field's width; default from the snapshots.</summary>
            public int? MaxLength { get; set; }
            public string? Expect { get; set; }
            /// <summary>Round 19 — <c>--expect-file</c>: a file whose text is the value entered (for a value with a line break).</summary>
            public string? ExpectFile { get; set; }
            public bool AllYears { get; set; }
            public bool Replace { get; set; }
            public bool AllowReadErrors { get; set; }
            public IReadOnlyCollection<string> Ignore { get; set; } = Array.Empty<string>();
            /// <summary>Round 8 — <c>--code series:code</c> (or a bare code): the detail row to record when one entry changed several.</summary>
            public string? Code { get; set; }
            /// <summary>Round 8 — with <see cref="Code"/>: the row's Prefix.</summary>
            public int? Prefix { get; set; }
            /// <summary>Round 8 — with <see cref="Code"/>: the row's Suffix.</summary>
            public int? Suffix { get; set; }
            public string? SchemaDir { get; set; }
            public string MachineName { get; set; } = Environment.MachineName;
            public DateTime Today { get; set; } = DateTime.Now;
            public string ExeDir { get; set; } = SchemaDirResolver.CliExeDir();
        }

        public static int RunRecord(RecordOptions o, TextWriter stdout, TextWriter stderr)
        {
            if (BadIgnoreToken(o.Ignore) is string bad)
            {
                WriteBadIgnore(bad, stderr);
                return 1;
            }
            var pair = SnapshotPair.Load(o.BeforePath, o.AfterPath, stderr);
            if (pair == null) return 1;
            var built = BuildEntry(o, pair, stdout, stderr, brief: false);
            if (built == null) return 1;

            var edit = DictionaryEdit.Open(pair.Module, o.SchemaDir, o.ExeDir, stderr);
            if (edit == null) return 1;
            var up = edit.Upsert(built.Entry, o.Replace, pair.TaxYear, stderr);
            if (up == null || !edit.Save(stderr)) return 1;
            WriteRecorded(built, up.Value.Entry, up.Value.Prior, edit, stdout);
            return 0;
        }

        /// <summary>Round 22 — two snapshots of one client, loaded and checked once; the compare is kept per <c>--ignore</c> set.</summary>
        internal sealed class SnapshotPair
        {
            private readonly Dictionary<string, SnapshotDiff> _diffs = new Dictionary<string, SnapshotDiff>(StringComparer.Ordinal);

            private SnapshotPair(ClientSnapshot before, ClientSnapshot after)
            {
                Before = before;
                After = after;
            }

            public ClientSnapshot Before { get; }
            public ClientSnapshot After { get; }
            public char Module => Before.Module[0];
            public int TaxYear => Before.TaxYear;

            public SnapshotDiff Diff(IReadOnlyCollection<string> ignore)
            {
                var key = string.Join("\n", ignore.Select(t => (t ?? string.Empty).Trim().ToUpperInvariant()));
                if (!_diffs.TryGetValue(key, out var diff)) _diffs[key] = diff = MapDiff.Compute(Before, After, ignore);
                return diff;
            }

            /// <summary>Null (the reason on <paramref name="stderr"/>) when a file can't be read or the two aren't of the same client.</summary>
            public static SnapshotPair? Load(string beforePath, string afterPath, TextWriter stderr)
            {
                if (!TryLoadPair(beforePath, afterPath, stderr, out var before, out var after)) return null;
                var b = before!;
                var a = after!;
                // Both snapshots must describe the same client the same way.
                if (b.Module != a.Module || b.TaxYear != a.TaxYear
                    || !string.Equals(b.Client, a.Client, StringComparison.OrdinalIgnoreCase)
                    || b.TableForm != a.TableForm)
                {
                    stderr.WriteLine("Refusing: the snapshots are not of the same client/module/year/table form " +
                                     $"(before: {Describe(b)}; after: {Describe(a)}).");
                    return null;
                }
                return new SnapshotPair(b, a);
            }
        }

        /// <summary>A mapping that passed every check of <c>record</c>, not written yet.</summary>
        internal sealed class BuiltEntry
        {
            public BuiltEntry(FieldDictionaryEntry entry, SnapshotDiff diff) { Entry = entry; Diff = diff; }
            public FieldDictionaryEntry Entry { get; }
            public SnapshotDiff Diff { get; }
            public CellChange? Cell { get; set; }
            public DetailChange? Detail { get; set; }
            public DetailPick? Pick { get; set; }
            public int? InstancePrefix { get; set; }
            public string InferredNote { get; set; } = string.Empty;
        }

        /// <summary>
        /// Every check of <c>record</c> on one mapping: the texts, then that the pair holds
        /// one unambiguous change (or the one <c>--code</c> picks) with the expected value.
        /// Null when refused, with the reason on <paramref name="stderr"/>. Round 22:
        /// <c>record</c> and <c>record-batch</c> both go through here. <paramref name="brief"/>
        /// leaves out the list of every change (a batch would repeat it for each refused row).
        /// </summary>
        internal static BuiltEntry? BuildEntry(RecordOptions o, SnapshotPair pair, TextWriter stdout, TextWriter stderr, bool brief)
        {
            var b = pair.Before;
            var a = pair.After;
            void ShowDiff(SnapshotDiff d)
            {
                if (brief) stderr.WriteLine("(`lacerte-mcp map-diff compare` on this pair lists every change.)");
                else WriteDiff(d, stderr);
            }

            // Round 19 — a value with a line break (a Ctrl+E heading) can't be passed
            // on one line of the PC's recording table: it comes from a file.
            if (!string.IsNullOrWhiteSpace(o.ExpectFile))
            {
                if (!string.IsNullOrWhiteSpace(o.Expect))
                {
                    stderr.WriteLine("Pass --expect or --expect-file, not both.");
                    return null;
                }
                try
                {
                    o.Expect = File.ReadAllText(o.ExpectFile!.Trim(), Encoding.UTF8);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
                {
                    stderr.WriteLine($"--expect-file {o.ExpectFile}: {ex.Message.Trim()}");
                    return null;
                }
                if (string.IsNullOrWhiteSpace(o.Expect))
                {
                    stderr.WriteLine($"--expect-file {o.ExpectFile} is empty: it must hold the value you entered in Lacerte.");
                    return null;
                }
            }

            // A recorded field entry grants write access (range rules), so the
            // change must be proven to be the value the operator typed.
            if (string.IsNullOrWhiteSpace(o.Expect))
            {
                stderr.WriteLine("--expect <the value you entered in Lacerte> is required, so a coincidental change can't be recorded as this mapping.");
                return null;
            }

            // Validate the entry text up front so a typo never costs a re-snapshot.
            var id = (o.Id ?? string.Empty).Trim();
            var concept = (o.Concept ?? string.Empty).Trim();
            var form = (o.Form ?? string.Empty).Trim();
            if (id.Length == 0 || concept.Length == 0 || form.Length == 0)
            {
                stderr.WriteLine("--id, --concept and --form must not be blank.");
                return null;
            }
            // Round 6 — where the value shows in Lacerte. A field is written only
            // when this is known, so the operator (and the agent) can find it.
            var screen = (o.Screen ?? string.Empty).Trim();
            var label = (o.Label ?? string.Empty).Trim();
            if (screen.Length == 0 || label.Length == 0)
            {
                stderr.WriteLine("--screen \"<the Lacerte screen you entered the value on>\" and --label \"<the field's label on that screen>\" are required: " +
                                 "the MCP writes only fields whose Lacerte screen and label are recorded.");
                return null;
            }
            if (o.MaxLength.HasValue && (o.MaxLength.Value < 1 || o.MaxLength.Value > 4000))
            {
                stderr.WriteLine($"--max-length must be 1..4000 (got {o.MaxLength}).");
                return null;
            }
            // Round 8 — which detail row, when one entry changed several (a W-2's
            // wages are copied into its Social Security and Medicare wages).
            DetailPick? pick = null;
            if (!string.IsNullOrWhiteSpace(o.Code))
            {
                if (!DetailPick.TryParse(o.Code!, o.Prefix, o.Suffix, out pick))
                {
                    stderr.WriteLine($"--code '{o.Code}' is not series:code (e.g. 11:3) or a code (e.g. 3).");
                    return null;
                }
            }
            else if (o.Prefix.HasValue || o.Suffix.HasValue)
            {
                stderr.WriteLine("--prefix and --suffix only narrow --code; pass --code series:code as well.");
                return null;
            }
            string? dataType = string.IsNullOrWhiteSpace(o.DataType) ? null : o.DataType!.Trim().ToLowerInvariant();
            if (dataType != null && !FieldDictionaryLoader.DataTypes.Contains(dataType))
            {
                stderr.WriteLine($"--data-type must be one of {string.Join(" | ", FieldDictionaryLoader.DataTypes)} (got '{o.DataType}').");
                return null;
            }

            var readErrors = b.ReadErrors.Keys.Union(a.ReadErrors.Keys).OrderBy(k => k, StringComparer.Ordinal).ToList();
            if (readErrors.Count > 0)
            {
                if (!o.AllowReadErrors)
                {
                    stderr.WriteLine("Refusing: these reads failed in at least one snapshot, so a change there would be invisible " +
                                     "and a coincidental change elsewhere could be recorded instead: " + string.Join(", ", readErrors) + ".");
                    foreach (var k in readErrors)
                    {
                        if (b.ReadErrors.TryGetValue(k, out var e1)) stderr.WriteLine($"  before {k}: {e1}");
                        if (a.ReadErrors.TryGetValue(k, out var e2)) stderr.WriteLine($"  after  {k}: {e2}");
                    }
                    stderr.WriteLine("Make sure the test client has those tables (e.g. a state / subclient row), re-snapshot, or pass --allow-read-errors with --expect.");
                    return null;
                }
                if (string.IsNullOrWhiteSpace(o.Expect))
                {
                    stderr.WriteLine("--allow-read-errors requires --expect <the value you entered>.");
                    return null;
                }
                stdout.WriteLine("Warning: recording despite unreadable table(s): " + string.Join(", ", readErrors) + ".");
            }

            var diff = pair.Diff(o.Ignore);
            CellChange? cell = null;
            DetailChange? detail = null;
            if (pick != null)
            {
                var candidates = diff.DetailAdded.Concat(diff.DetailChanged).Where(d => pick.Matches(d.After!)).ToList();
                if (candidates.Count != 1)
                {
                    var leftOut = diff.Dropped.FirstOrDefault(x => x.Detail?.After != null && pick.Matches(x.Detail.After));
                    if (candidates.Count == 0 && leftOut != null)
                    {
                        stderr.WriteLine($"Refusing: --code {pick} is a row Lacerte changes by itself ({leftOut.Reason}), so it can't be the value you entered:");
                    }
                    else if (candidates.Count == 0)
                    {
                        stderr.WriteLine($"Refusing: --code {pick} matches no added or changed detail row. What changed:");
                    }
                    else
                    {
                        stderr.WriteLine($"Refusing: --code {pick} matches {candidates.Count} changed detail rows; name one (--code series:code, and --prefix / --suffix):");
                        foreach (var c in candidates) stderr.WriteLine("  " + DescribeDetail(c.After!));
                    }
                    ShowDiff(diff);
                    return null;
                }
                detail = candidates[0];
            }
            else
            {
                var valueCells = diff.CellChanges.Where(c => !c.InRemovedRow).ToList();
                var single = diff.CellChanges.Count + diff.DetailAdded.Count + diff.DetailChanged.Count + diff.DetailRemoved.Count == 1
                             && diff.RowsRemoved.Count == 0
                             // An added DATA2-4 row is part of the change: allowed only
                             // when the one changed cell is inside that same new row.
                             && (diff.RowsAdded.Count == 0
                                 || (diff.RowsAdded.Count == 1 && valueCells.Count == 1 && valueCells[0].InAddedRow
                                     && valueCells[0].Table == diff.RowsAdded[0].Table && valueCells[0].RowKey == diff.RowsAdded[0].RowKey));
                if (single)
                {
                    if (valueCells.Count == 1 && !MapDiff.IsBlank(valueCells[0].New)) cell = valueCells[0];
                    else if (diff.DetailAdded.Count == 1) detail = diff.DetailAdded[0];
                    else if (diff.DetailChanged.Count == 1) detail = diff.DetailChanged[0];
                }
            }
            if (cell == null && detail == null)
            {
                if (diff.IsEmpty)
                {
                    stderr.WriteLine(diff.Dropped.Count == 0
                        ? "Refusing: nothing changed between the snapshots. Enter ONE known value on ONE Lacerte input screen, close the client so Lacerte saves it, and snapshot again."
                        : "Refusing: only changes Lacerte makes by itself (or ones you left out) are in the diff, so there is nothing to record. Enter ONE known value on ONE Lacerte input screen, close the client so Lacerte saves it, and snapshot again.");
                    if (diff.Dropped.Count > 0) ShowDiff(diff);
                    return null;
                }
                stderr.WriteLine("Refusing: after leaving out Lacerte's own changes, the diff must contain exactly ONE changed field cell (with a non-blank new value) or ONE added/changed detail row, so the mapping is unambiguous. It contains:");
                ShowDiff(diff);
                // Round 8 — one W-2 entry put the wages in codes 3, 5 and 7 and
                // filled in others: the operator names the row with --code.
                var picks = MapDiff.PickHints(diff, o.Expect!);
                var holders = MapDiff.ChangesHolding(diff, o.Expect!);
                var hints = MapDiff.IgnoreHints(diff, o.Expect!);
                if (picks.Count > 0)
                {
                    stderr.WriteLine((picks.Count == 1 ? "This detail row holds '" : "These detail rows hold '") + o.Expect + "': " + string.Join(", ", picks.Select(x => "--code " + x)) + ".");
                    stderr.WriteLine("If you typed the value once and Lacerte changed the rest itself, run record again with --code for the row you typed it in. " +
                                     "Lacerte's Help (F1) on that field shows its code (e.g. \"Code 3\"; its screen number is not the series). The other changes are listed and not recorded.");
                    // Round 21 — a table cell with the same value is no longer taken
                    // for the row's owner, so say what to do when the cell was the entry.
                    var cellsHolding = diff.CellChanges.Where(c => !c.InRemovedRow && MapDiff.ValueMatches(c.New, o.Expect!))
                        .Select(c => $"DATA{c.Table} {c.Field}").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (cellsHolding.Count > 0)
                    {
                        stderr.WriteLine("A table cell holds it too (" + string.Join(", ", cellsHolding) + "). If that cell's field is where you typed it, " +
                                         "leave the detail row(s) out instead: " + string.Join(" ", picks.Select(x => "--ignore " + x)) + ".");
                    }
                }
                if (hints.Count > 0 && holders == 1 && picks.Count == 0 && !(brief && hints.Count > 10))
                {
                    stderr.WriteLine("If Lacerte changed the others by itself when you entered the value, run record again with: " + string.Join(" ", hints.Select(h => "--ignore " + h)));
                }
                else if (picks.Count == 0)
                {
                    stderr.WriteLine("Re-take the snapshots with only one value entered.");
                }
                return null;
            }

            // Proof that the change IS the value the operator typed. For a detail
            // row the value must be in a column that actually changed (a row
            // whose only change is Source/TSJ must not pass on its old amount).
            {
                bool ok;
                if (cell != null)
                {
                    ok = MapDiff.ValueMatches(cell.New, o.Expect!);
                }
                else
                {
                    var afterRow = detail!.After!;
                    var beforeRow = detail.Before;
                    bool amountChanged = beforeRow == null || !Equals(beforeRow.Amount, afterRow.Amount);
                    bool descriptionChanged = beforeRow == null
                        || !string.Equals((beforeRow.Description ?? string.Empty).Trim(), (afterRow.Description ?? string.Empty).Trim(), StringComparison.Ordinal);
                    if (!amountChanged && !descriptionChanged)
                    {
                        stderr.WriteLine("Refusing: the changed detail row's amount and description are unchanged (only a column such as Source/TSJ changed), so it can't be the value you entered:");
                        ShowDiff(diff);
                        return null;
                    }
                    ok = (amountChanged && MapDiff.ValueMatches(afterRow.Amount, o.Expect!))
                         || (descriptionChanged && MapDiff.ValueMatches(afterRow.Description, o.Expect!));
                }
                if (!ok)
                {
                    stderr.WriteLine(pick != null
                        ? $"Refusing: the row --code {pick} picked does not hold the expected value '{o.Expect}' in a column that changed:"
                        : $"Refusing: the only change does not hold the expected value '{o.Expect}':");
                    ShowDiff(diff);
                    return null;
                }
            }

            FieldDictionaryEntry entry;
            string inferredNote = string.Empty;
            int? instancePrefix = null;
            var years = o.AllYears ? Array.Empty<int>() : new[] { b.TaxYear };
            var verifiedOn = $"TY{b.TaxYear} on {o.MachineName}, {o.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
            var line = string.IsNullOrWhiteSpace(o.Line) ? null : o.Line!.Trim();
            var notes = string.IsNullOrWhiteSpace(o.Notes) ? null : o.Notes!.Trim();
            if (cell != null)
            {
                var field = cell.Field.ToUpperInvariant();
                if (cell.Table < 1 || cell.Table > 4)
                {
                    stderr.WriteLine($"Refusing: DATA{cell.Table} is not an input table.");
                    return null;
                }
                if (dataType == null)
                {
                    dataType = MapDiff.InferDataType(cell.New);
                    inferredNote = $" (inferred from the new value; pass --data-type to override)";
                }
                // Round 6 — the field's width: --max-length, else the column
                // width the after snapshot recorded (text columns only).
                int? width = o.MaxLength;
                if (width == null && a.ColumnWidths != null
                    && a.ColumnWidths.TryGetValue(cell.Table.ToString(CultureInfo.InvariantCulture) + "|" + field, out var w))
                {
                    width = w;
                }
                if (width.HasValue && cell.New != null && cell.New.Length > width.Value)
                {
                    stderr.WriteLine($"Refusing: the stored value '{cell.New}' is longer than the width {width} (check --max-length).");
                    return null;
                }
                entry = new FieldDictionaryEntry(id, concept, form, line, FieldDictionaryLoader.KindField,
                    cell.Table, field, null, null, null, null,
                    needsSubclient: cell.Table == 2 || cell.Table == 4,
                    needsState: cell.Table == 3 || cell.Table == 4,
                    dataType, notes, years, verifiedOn, FieldDictionaryLoader.SourceMapDiff,
                    screen, label, width);
            }
            else
            {
                var row = detail!.After!;
                if (!TryInt(row.Series, out var series) || !TryInt(row.Code, out var code))
                {
                    stderr.WriteLine($"Refusing: the detail row's Series '{row.Series}' / Code '{row.Code}' are not integers.");
                    return null;
                }
                // Round 9 — the Prefix is the form's instance number (W-2 #1 is
                // Prefix 1, a second W-2 Prefix 2). Pinning the one typed made the
                // server refuse every other instance (9012), so it isn't recorded.
                instancePrefix = TryInt(row.Prefix, out var p) ? p : (int?)null;
                int? suffix = TryInt(row.Suffix, out var s) ? s : (int?)null;
                if (dataType == null)
                {
                    dataType = row.Amount != null ? "amount" : "text";
                    inferredNote = " (inferred: the row has an amount → amount, else text; pass --data-type to override)";
                }
                entry = new FieldDictionaryEntry(id, concept, form, line, FieldDictionaryLoader.KindDetail,
                    null, null, series, code, null, suffix,
                    needsSubclient: false,
                    needsState: !string.IsNullOrEmpty(row.StateAbbr),
                    dataType, notes, years, verifiedOn, FieldDictionaryLoader.SourceMapDiff,
                    screen, label, o.MaxLength);
            }

            return new BuiltEntry(entry, diff)
            {
                Cell = cell,
                Detail = detail,
                Pick = pick,
                InstancePrefix = instancePrefix,
                InferredNote = inferredNote,
            };
        }

        /// <summary>
        /// Round 22 — one module's dictionary file: read once, any number of entries added or
        /// updated, written once. Indexed by id and by target, so a batch stays linear.
        /// </summary>
        internal sealed class DictionaryEdit
        {
            private readonly List<FieldDictionaryEntry> _entries = new List<FieldDictionaryEntry>();
            private readonly Dictionary<string, FieldDictionaryEntry> _byId = new Dictionary<string, FieldDictionaryEntry>(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, List<FieldDictionaryEntry>> _byTarget = new Dictionary<string, List<FieldDictionaryEntry>>(StringComparer.Ordinal);
            // Round 25: the fingerprint entries are carried along, apart from the mappings.
            private List<FieldDictionaryEntry> _markers = new List<FieldDictionaryEntry>();
            private string? _openedAs;

            private DictionaryEdit(char module, string path, string describe)
            {
                Module = module;
                Path = path;
                Describe = describe;
            }

            public char Module { get; }
            public string Path { get; }
            /// <summary>The folder, and why it was picked.</summary>
            public string Describe { get; }
            public int Count => _entries.Count;
            public IReadOnlyList<string> UnpinnedOnLoad { get; private set; } = Array.Empty<string>();
            /// <summary>Round 25 — how the file was written.</summary>
            public DictionaryProtection Protection { get; private set; }

            public static DictionaryEdit? Open(char module, string? schemaDir, string exeDir, TextWriter stderr)
            {
                var (dir, describe) = ResolveDictionaryDir(schemaDir, exeDir);
                if (!Directory.Exists(dir))
                {
                    stderr.WriteLine($"Refusing: field-dictionary folder {dir} does not exist. Pass --schema-dir (e.g. the install's server folder, or src\\LacertMCP.Server\\Schema\\FieldDictionary).");
                    return null;
                }
                var edit = new DictionaryEdit(module, FieldDictionaryLoader.FilePathFor(module, dir)!, describe);
                if (FieldDictionaryStore.Exists(edit.Path))
                {
                    edit._openedAs = ContentMark(edit.Path);
                    var parsed = FieldDictionaryLoader.ValidateFile(edit.Path, module, out var error, out var locked);
                    if (parsed == null)
                    {
                        stderr.WriteLine(locked
                            ? $"Refusing to write: {edit.Path} can't be opened: {error} Nothing was changed."
                            : $"Refusing to write: {edit.Path} is invalid ({error}). Fix or restore it first (the server treats it as empty).");
                        return null;
                    }
                    foreach (var e in parsed.Entries) edit.Add(e);
                    edit.UnpinnedOnLoad = parsed.UnpinnedOnLoad;
                    edit._markers = parsed.Markers.ToList();
                }
                return edit;
            }

            /// <summary>What the file holds, whichever way it is kept (encrypting it again gives other bytes). Null when it can't be read.</summary>
            private static string? ContentMark(string path)
            {
                try
                {
                    using var sha = System.Security.Cryptography.SHA256.Create();
                    return Convert.ToBase64String(sha.ComputeHash(FieldDictionaryStore.Read(path, out _)));
                }
                catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException) { return null; }
            }

            /// <summary>Takes one mapping out. Null when there is none with this id.</summary>
            public FieldDictionaryEntry? Remove(string id)
            {
                if (!_byId.TryGetValue(id, out var e)) return null;
                _entries.Remove(e);
                _byId.Remove(e.Id);
                _byTarget[e.TargetKey].Remove(e);
                return e;
            }

            public IReadOnlyList<FieldDictionaryEntry> Entries => _entries;
            public IReadOnlyList<FieldDictionaryEntry> Markers => _markers;
            public void SetMarkers(IEnumerable<FieldDictionaryEntry> markers) => _markers = markers.ToList();

            private void Add(FieldDictionaryEntry e)
            {
                _entries.Add(e);
                _byId[e.Id] = e;
                if (!_byTarget.TryGetValue(e.TargetKey, out var same)) _byTarget[e.TargetKey] = same = new List<FieldDictionaryEntry>(1);
                same.Add(e);
            }

            /// <summary>
            /// Adds <paramref name="entry"/>, or updates the one with its id. Null when refused
            /// (the reason on <paramref name="stderr"/>), and then nothing here has changed.
            /// </summary>
            public (FieldDictionaryEntry Entry, FieldDictionaryEntry? Prior)? Upsert(FieldDictionaryEntry entry, bool replace, int taxYear, TextWriter stderr)
            {
                if (_byId.TryGetValue(entry.Id, out var prior))
                {
                    if ((prior.TargetKey == entry.TargetKey || entry.IsUnpinnedFormOf(prior)) && !replace)
                    {
                        // Same mapping re-verified (e.g. for another year): widen the years.
                        // Round 9: an entry recorded before v0.2.19 kept the Prefix of the
                        // instance typed; recording it again drops it (same mapping).
                        var merged = prior.TaxYears.Count == 0 || entry.TaxYears.Count == 0
                            ? Array.Empty<int>()
                            : prior.TaxYears.Union(entry.TaxYears).OrderBy(y => y).ToArray();
                        entry = new FieldDictionaryEntry(entry.Id, entry.Concept, entry.Form, entry.Line, entry.Kind,
                            entry.Table, entry.Field, entry.Series, entry.Code, entry.Prefix, entry.Suffix,
                            entry.NeedsSubclient, entry.NeedsState, entry.DataType, entry.Notes ?? prior.Notes,
                            merged, entry.VerifiedOn, entry.Source, entry.Screen, entry.Label, entry.MaxLength ?? prior.MaxLength);
                    }
                    else if (prior.TargetKey != entry.TargetKey && !replace)
                    {
                        stderr.WriteLine($"Refusing: id '{prior.Id}' already maps to {prior.DescribeTarget()}" +
                                         (prior.TaxYears.Count > 0 ? $" for TY{string.Join(",", prior.TaxYears)}" : " for every year") +
                                         $", but this diff points at {entry.DescribeTarget()}. If Lacerte moved it for this year, use a year-specific id " +
                                         $"(e.g. {prior.Id}.ty{taxYear}); pass --replace only if the old mapping was wrong.");
                        return null;
                    }
                }

                var clash = _byTarget.TryGetValue(entry.TargetKey, out var same)
                    ? same.FirstOrDefault(e => !ReferenceEquals(e, prior) && FieldDictionaryLoader.YearsOverlap(e, entry))
                    : null;
                if (clash != null)
                {
                    stderr.WriteLine($"Refusing: {entry.DescribeTarget()} is already mapped as '{clash.Id}' ({clash.Concept}) for overlapping years. " +
                                     "One Lacerte cell cannot mean two concepts - check which mapping is right; `lacerte-mcp dictionary remove --id <id>` takes a wrong one out.");
                    return null;
                }

                if (prior != null)
                {
                    _entries.Remove(prior);
                    _byTarget[prior.TargetKey].Remove(prior);
                }
                Add(entry);
                // A real mapping always wins over a made-up fingerprint entry.
                _markers.RemoveAll(m => string.Equals(m.Id, entry.Id, StringComparison.OrdinalIgnoreCase) || m.TargetKey == entry.TargetKey);
                return (entry, prior);
            }

            /// <summary>Writes the file. False (the reason on <paramref name="stderr"/>) when it wasn't written; the file is then as it was.</summary>
            public bool Save(TextWriter stderr)
            {
                try
                {
                    using (FieldDictionaryStore.LockFile(Path))
                    {
                        var now = File.Exists(Path) ? ContentMark(Path) : null;
                        if (now != _openedAs)
                        {
                            stderr.WriteLine($"Not written: another program changed {Path} meanwhile. Run the same command again.");
                            return false;
                        }
                        var protection = FieldDictionaryStore.ProtectionFor(System.IO.Path.GetDirectoryName(Path)!);
                        // Same parse path as the server: never write a file it would reject.
                        var bytes = FieldDictionaryLoader.ToFile(Module, _entries, _markers, protection);
                        FieldDictionaryStore.WriteAtomically(Path, bytes);
                        Protection = protection;
                    }
                }
                catch (JsonException ex)
                {
                    stderr.WriteLine($"Refusing to write: the new entry is invalid ({ex.Message}).");
                    return false;
                }
                catch (System.Security.Cryptography.CryptographicException ex)
                {
                    stderr.WriteLine($"Could not encrypt {Path}: {ex.Message.Trim()} Nothing was changed.");
                    return false;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    stderr.WriteLine($"Could not write {Path}: {ex.Message.Trim()} The file was still in use after {FieldDictionaryStore.WriteAttempts} tries over about 3 seconds " +
                                     "(the server reloading it, or an antivirus scan, can hold it for a moment). Nothing was changed: run the same command again.");
                    return false;
                }
                FieldDictionaryLoader.ReloadCaches();
                return true;
            }
        }

        /// <summary>Round 25 — whether the file is encrypted, and what keeps the entry.</summary>
        internal static void WriteWhereKept(DictionaryEdit edit, TextWriter stdout)
        {
            if (edit.Protection == DictionaryProtection.None)
            {
                stdout.WriteLine("  This is a build-output or source copy, kept in plain text. A dev rebuild of the server output replaces it from src\\LacertMCP.Server\\Schema\\FieldDictionary; " +
                                 "that folder is in a public repository, so put only mappings there that anyone may have.");
                return;
            }
            stdout.WriteLine("  The file is encrypted for " + (edit.Protection == DictionaryProtection.Machine ? "this PC" : "this Windows account on this PC") +
                             "; `lacerte-mcp update` and installer re-runs keep the entry. Keep a copy that survives this PC with `lacerte-mcp dictionary export`.");
        }

        /// <summary>What <c>record</c> prints after it wrote one entry.</summary>
        private static void WriteRecorded(BuiltEntry built, FieldDictionaryEntry entry, FieldDictionaryEntry? prior, DictionaryEdit edit, TextWriter stdout)
        {
            var cell = built.Cell;
            var detail = built.Detail;
            var diff = built.Diff;
            var pick = built.Pick;
            var instancePrefix = built.InstancePrefix;
            var alsoChanged = pick != null ? DescribeOtherChanges(diff, detail!) : null;

            var change = cell != null
                ? $"DATA{cell.Table} [{cell.RowKey}] {cell.Field}: {Show(cell.Old)} -> {Show(cell.New)}"
                : $"detail {(detail!.Kind == "added" ? "row added" : "row changed")}: {DescribeDetail(detail.After!)}";
            stdout.WriteLine($"# Dictionary dir: {edit.Describe}");
            stdout.WriteLine($"# Wrote {edit.Path}");
            stdout.WriteLine($"  change: {change}");
            stdout.WriteLine($"  {(prior != null ? "updated" : "added")} '{entry.Id}' -> {entry.DescribeTarget()}, dataType {entry.DataType}{built.InferredNote}, " +
                             (entry.TaxYears.Count == 0 ? "every tax year" : "TY" + string.Join(",", entry.TaxYears)));
            if (cell?.DetailCopies != null)
            {
                foreach (var copy in cell.DetailCopies)
                {
                    stdout.WriteLine("  Lacerte also keeps it as detail row " + DescribeDetail(copy) + " (the same entry; not recorded separately).");
                }
            }
            if (instancePrefix.HasValue)
            {
                stdout.WriteLine($"  Prefix {instancePrefix} is the form's instance number ({entry.Form} #{instancePrefix}); it is not recorded, so the entry applies to every instance " +
                                 $"(write Prefix 1 for the first {entry.Form}, 2 for a second one).");
            }
            if (prior != null && entry.IsUnpinnedFormOf(prior))
            {
                stdout.WriteLine($"  The earlier entry was limited to Prefix {prior.Prefix}; it now applies to every instance.");
            }
            foreach (var u in edit.UnpinnedOnLoad)
            {
                // Round 10 — entries recorded before v0.2.19 kept a Prefix; the file
                // is written without it now.
                stdout.WriteLine($"  Written for every instance of the form: {u}.");
            }
            if (alsoChanged != null && alsoChanged.Count > 0)
            {
                stdout.WriteLine($"  Also changed by this entry (--code {pick}; not recorded): " + string.Join("; ", alsoChanged));
            }
            if (diff.Dropped.Count > 0)
            {
                stdout.WriteLine("  Left out: " + string.Join("; ", diff.Dropped.Select(x => DescribeDropped(x) + " [" + x.Reason + "]")));
            }
            stdout.WriteLine($"  Lacerte: screen \"{entry.Screen}\", label \"{entry.Label}\"" +
                             (entry.MaxLength.HasValue ? $", holds {entry.MaxLength} characters" : ", width unknown (no length check; pass --max-length to add one)"));
            stdout.WriteLine("  A running MCP server caches the dictionary - call the lacerte_reload_schema tool to pick this up without a restart.");
            WriteWhereKept(edit, stdout);
        }

        /// <summary>
        /// Resolves the field-dictionary folder: explicit <c>--schema-dir</c> (the folder
        /// itself, a Schema folder, or an install folder), else the sibling of the
        /// FieldAccessMap root <see cref="SchemaDirResolver"/> picks (release layout's
        /// server tree, the dev server's build output, or next to lacerte-mcp.exe).
        /// </summary>
        public static (string Dir, string Describe) ResolveDictionaryDir(string? explicitDir, string exeDir)
        {
            if (!string.IsNullOrWhiteSpace(explicitDir))
            {
                var full = Path.GetFullPath(explicitDir!.Trim());
                var nestedInstall = Path.Combine(full, "Schema", FieldDictionaryLoader.FolderName);
                var nestedSchema = Path.Combine(full, FieldDictionaryLoader.FolderName);
                if (Directory.Exists(nestedInstall)) full = nestedInstall;
                else if (Directory.Exists(nestedSchema)) full = nestedSchema;
                // Round 25: naming an install means the dictionary its server reads.
                var installRoot = FieldDictionaryLocation.InstallRootOf(full);
                var named = installRoot == null ? null : FieldDictionaryLocation.Named(installRoot);
                return named != null ? (named, $"{named} (the folder set for the install in {installRoot})") : (full, $"{full} (from --schema-dir)");
            }
            var map = SchemaDirResolver.Resolve(null, exeDir);
            var schemaDir = Path.GetDirectoryName(map.Root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? exeDir;
            var beside = Path.Combine(schemaDir, FieldDictionaryLoader.FolderName);
            var dir = FieldDictionaryLocation.For(map.Root);
            if (!FieldDictionaryLocation.Same(dir, beside)) return (dir, $"{dir} (the dictionary folder set for this install)");
            string why;
            switch (map.Source)
            {
                case SchemaDirResolver.SchemaDirSource.ReleaseServerSibling: why = "release layout: the server's schema tree"; break;
                case SchemaDirResolver.SchemaDirSource.DevServerBuild: why = "dev checkout: the server's build output, which the dev server reads - rebuilds overwrite it"; break;
                default: why = "next to lacerte-mcp.exe"; break;
            }
            return (dir, $"{dir} ({why})");
        }

        // ---- shared helpers -----------------------------------------------------------------

        private static readonly JsonSerializerOptions DiffJsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        private static bool TryLoadPair(string beforePath, string afterPath, TextWriter stderr,
            out ClientSnapshot? before, out ClientSnapshot? after)
        {
            before = TryLoad(beforePath, "--before", stderr);
            after = before == null ? null : TryLoad(afterPath, "--after", stderr);
            return before != null && after != null;
        }

        private static ClientSnapshot? TryLoad(string path, string option, TextWriter stderr)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                stderr.WriteLine($"{option}: snapshot file '{path}' not found.");
                return null;
            }
            try
            {
                return ClientSnapshotReader.FromJson(File.ReadAllText(path));
            }
            catch (JsonException ex)
            {
                stderr.WriteLine($"{option}: {path} is not a valid map-diff snapshot ({ex.Message}).");
                return null;
            }
        }

        private static void WriteDiff(SnapshotDiff diff, TextWriter w)
        {
            w.WriteLine($"# map-diff: {diff.Before} -> {diff.After}");
            foreach (var warning in diff.Warnings) w.WriteLine("  Warning: " + warning);
            foreach (var r in diff.RowsAdded) w.WriteLine($"  DATA{r.Table} [{r.RowKey}] row added");
            foreach (var r in diff.RowsRemoved) w.WriteLine($"  DATA{r.Table} [{r.RowKey}] row removed");
            foreach (var c in diff.CellChanges)
            {
                w.WriteLine($"  DATA{c.Table} [{c.RowKey}] {c.Field}: {Show(c.Old)} -> {Show(c.New)}");
                foreach (var copy in c.DetailCopies ?? new List<SnapshotDetailRow>())
                {
                    w.WriteLine("      (Lacerte's copy as a detail row: " + DescribeDetail(copy) + ")");
                }
            }
            foreach (var d in diff.DetailAdded) w.WriteLine($"  detail added:   {DescribeDetail(d.After!)}");
            foreach (var d in diff.DetailRemoved) w.WriteLine($"  detail removed: {DescribeDetail(d.Before!)}");
            foreach (var d in diff.DetailChanged)
            {
                w.WriteLine($"  detail changed: {DescribeDetail(d.Before!)}");
                w.WriteLine($"              ->  {DescribeDetail(d.After!)}");
                w.WriteLine($"              changed: {DescribeColumnChanges(d.Before!, d.After!)}");
            }
            if (diff.Dropped.Count > 0)
            {
                w.WriteLine($"  Left out ({diff.Dropped.Count}):");
                foreach (var x in diff.Dropped) w.WriteLine("    " + DescribeDropped(x) + "  [" + x.Reason + "]");
            }
            if (diff.IgnoredFields.Count > 0) w.WriteLine("  (ignored columns: " + string.Join(", ", diff.IgnoredFields) + ")");
            if (diff.IgnoredDetailRows.Count > 0) w.WriteLine("  (ignored detail rows: " + string.Join(", ", diff.IgnoredDetailRows) + ")");
            w.WriteLine($"Summary: {diff.CellChanges.Count} field cell change(s), {diff.RowsAdded.Count} row(s) added, {diff.RowsRemoved.Count} row(s) removed, " +
                        $"{diff.DetailAdded.Count} detail row(s) added, {diff.DetailChanged.Count} changed, {diff.DetailRemoved.Count} removed" +
                        (diff.Dropped.Count > 0 ? $", {diff.Dropped.Count} left out." : "."));
        }

        private static string DescribeDropped(DroppedChange x)
        {
            if (x.Cell != null) return $"DATA{x.Cell.Table} [{x.Cell.RowKey}] {x.Cell.Field}: {Show(x.Cell.Old)} -> {Show(x.Cell.New)}";
            var d = x.Detail!;
            if (d.Before != null && d.After != null)
            {
                return "detail changed: " + DescribeDetail(d.Before) + "; changed: " + DescribeColumnChanges(d.Before, d.After);
            }
            return d.After != null ? "detail added: " + DescribeDetail(d.After) : "detail removed: " + DescribeDetail(d.Before!);
        }

        /// <summary>Round 8 — every change in the diff except the picked row, one line each.</summary>
        private static List<string> DescribeOtherChanges(SnapshotDiff diff, DetailChange picked)
        {
            var lines = new List<string>();
            foreach (var r in diff.RowsAdded) lines.Add($"DATA{r.Table} [{r.RowKey}] row added");
            foreach (var r in diff.RowsRemoved) lines.Add($"DATA{r.Table} [{r.RowKey}] row removed");
            foreach (var c in diff.CellChanges) lines.Add($"DATA{c.Table} [{c.RowKey}] {c.Field}: {Show(c.Old)} -> {Show(c.New)}");
            foreach (var d in diff.DetailAdded.Concat(diff.DetailChanged).Concat(diff.DetailRemoved))
            {
                if (ReferenceEquals(d, picked)) continue;
                lines.Add(DescribeDropped(new DroppedChange { Detail = d }));
            }
            return lines;
        }

        /// <summary>Round 8 — <c>--code</c>: the detail row to record (series optional; prefix / suffix narrow it).</summary>
        internal sealed class DetailPick
        {
            public long? Series { get; private set; }
            public long Code { get; private set; }
            public int? Prefix { get; private set; }
            public int? Suffix { get; private set; }

            public static bool TryParse(string text, int? prefix, int? suffix, out DetailPick? pick)
            {
                pick = null;
                var t = (text ?? string.Empty).Trim();
                var parts = t.Split(':');
                long series = 0;
                if (parts.Length > 2 || (parts.Length == 2 && !long.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out series))) return false;
                if (!long.TryParse(parts[parts.Length - 1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code)) return false;
                pick = new DetailPick { Series = parts.Length == 2 ? series : (long?)null, Code = code, Prefix = prefix, Suffix = suffix };
                return true;
            }

            public bool Matches(SnapshotDetailRow row)
                => MapDiff.TryLong(row.Code, out var c) && c == Code
                   && (Series == null || (MapDiff.TryLong(row.Series, out var s) && s == Series.Value))
                   && (Prefix == null || (MapDiff.TryLong(row.Prefix, out var p) && p == Prefix.Value))
                   && (Suffix == null || (MapDiff.TryLong(row.Suffix, out var x) && x == Suffix.Value));

            public override string ToString()
                => (Series.HasValue ? Series.Value.ToString(CultureInfo.InvariantCulture) + ":" : string.Empty) + Code.ToString(CultureInfo.InvariantCulture)
                   + (Prefix.HasValue ? " --prefix " + Prefix.Value.ToString(CultureInfo.InvariantCulture) : string.Empty)
                   + (Suffix.HasValue ? " --suffix " + Suffix.Value.ToString(CultureInfo.InvariantCulture) : string.Empty);
        }

        private static string DescribeDetail(SnapshotDetailRow d)
        {
            var sb = new StringBuilder();
            sb.Append($"Series {Show(d.Series)} Prefix {Show(d.Prefix)} Code {Show(d.Code)} Suffix {Show(d.Suffix)}");
            if (d.StateAbbr.Length > 0) sb.Append($" State {d.StateAbbr}");
            if (d.CityAbbr.Length > 0) sb.Append($" City {d.CityAbbr}");
            if (d.Tsj.Length > 0) sb.Append($" TSJ {d.Tsj}");
            if (d.Source.Length > 0) sb.Append($" Source {d.Source}");
            if (d.ImportSrc.Length > 0) sb.Append($" ImportSrc \"{d.ImportSrc}\"");
            sb.Append($" Amount {Show(d.Amount)}");
            sb.Append($" Description {(d.Description.Length == 0 ? "(blank)" : "\"" + d.Description + "\"")}");
            return sb.ToString();
        }

        private static string Show(string? v) => v == null ? "(null)" : v.Length == 0 ? "(blank)" : v;

        /// <summary>
        /// Round 13 — which columns of a changed detail row changed, by name. On the
        /// office PC compare printed "Amount 123457 -> 123457" for a row whose only
        /// change was ImportSrc ("isCalculated,,," -> blank: Lacerte's calculated
        /// value became a typed one), so the change looked like nothing.
        /// </summary>
        internal static string DescribeColumnChanges(SnapshotDetailRow before, SnapshotDetailRow after)
        {
            static string Q(string? v) => v == null ? "(null)" : v.Length == 0 ? "(blank)" : "\"" + v + "\"";
            var parts = new List<string>();
            void Col(string name, string? b, string? a, bool quote = true)
            {
                if (string.Equals(b, a, StringComparison.Ordinal)) return;
                parts.Add(name + " " + (quote ? Q(b) : Show(b)) + " -> " + (quote ? Q(a) : Show(a)));
            }
            Col("StateAbbr", before.StateAbbr, after.StateAbbr);
            Col("CityAbbr", before.CityAbbr, after.CityAbbr);
            Col("Source", before.Source, after.Source);
            Col("TSJ", before.Tsj, after.Tsj);
            Col("ImportSrc", before.ImportSrc, after.ImportSrc);
            Col("Amount", before.Amount, after.Amount, quote: false);
            Col("Description", before.Description, after.Description);
            if (parts.Count == 0) return "no column differs";
            var text = string.Join("; ", parts);
            var wasCalculated = DetailRowWriter.IsCalculated(before.ImportSrc);
            var isCalculated = DetailRowWriter.IsCalculated(after.ImportSrc);
            var wasDeleted = DetailRowWriter.IsDeleted(before.ImportSrc);
            var isDeleted = DetailRowWriter.IsDeleted(after.ImportSrc);
            // Round 15 — the third state (office PC, Run 19): a typed amount deleted on screen.
            if (isDeleted && !wasDeleted)
                text += " (deleted on Lacerte's screen: the row stays, with amount 0, and Lacerte does not calculate it again)";
            else if (wasDeleted && !isDeleted && !isCalculated)
                text += " (no longer marked deleted: typed again)";
            else if (wasCalculated && !isCalculated)
                text += " (Lacerte's calculated flag was cleared: the amount is now a typed one and no longer follows what it was calculated from)";
            else if (!wasCalculated && isCalculated)
                text += " (Lacerte now calculates this amount)";
            return text;
        }

        private static string Describe(ClientSnapshot s) => $"module {s.Module}, TY{s.TaxYear}, client {s.Client}, tables {s.TableForm}";

        /// <summary>Integer detail column (the driver may hand back "11" or "11.0").</summary>
        private static bool TryInt(string? s, out int value)
        {
            var t = (s ?? string.Empty).Trim();
            if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) return true;
            if (decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var d)
                && d == decimal.Truncate(d) && d >= int.MinValue && d <= int.MaxValue)
            {
                value = (int)d;
                return true;
            }
            value = 0;
            return false;
        }

        private static bool TryParseModule(string module, TextWriter stderr, out char moduleChar)
        {
            moduleChar = '\0';
            var m = (module ?? string.Empty).Trim();
            if (m.Length != 1 || Modules.GetByChar(char.ToUpperInvariant(m[0])) == null)
            {
                stderr.WriteLine($"--module must be one of {string.Join("/", Modules.All.Select(x => x.Char))} (got '{module}').");
                return false;
            }
            moduleChar = char.ToUpperInvariant(m[0]);
            return true;
        }

        private static string FirstLine(string s)
        {
            var i = s.IndexOfAny(new[] { '\r', '\n' });
            return i >= 0 ? s.Substring(0, i) : s;
        }
    }

    // ---- diff model + engine --------------------------------------------------------------------

    /// <summary>A changed DATA1–DATA4 cell.</summary>
    public sealed class CellChange
    {
        [JsonPropertyName("table")] public int Table { get; set; }
        [JsonPropertyName("rowKey")] public string RowKey { get; set; } = string.Empty;
        [JsonPropertyName("subClient")] public string? SubClient { get; set; }
        [JsonPropertyName("state")] public string? State { get; set; }
        [JsonPropertyName("field")] public string Field { get; set; } = string.Empty;
        [JsonPropertyName("old")] public string? Old { get; set; }
        [JsonPropertyName("new")] public string? New { get; set; }
        /// <summary>The cell belongs to a row that only exists in the after snapshot.</summary>
        [JsonPropertyName("inAddedRow")] public bool InAddedRow { get; set; }
        /// <summary>The cell belongs to a row that only exists in the before snapshot.</summary>
        [JsonPropertyName("inRemovedRow")] public bool InRemovedRow { get; set; }
        /// <summary>
        /// Round 7 — detail rows that are Lacerte's copy of this same entry (TY2025:
        /// typing a first name changed DATA1 C1_2 and added Series 1 Code 1000100002
        /// with the same text). Part of this change, not a change of their own.
        /// </summary>
        [JsonPropertyName("detailCopies")] public List<SnapshotDetailRow>? DetailCopies { get; set; }
    }

    /// <summary>Round 7 — a change left out of the diff, and why.</summary>
    public sealed class DroppedChange
    {
        [JsonPropertyName("reason")] public string Reason { get; set; } = string.Empty;
        [JsonPropertyName("cell")] public CellChange? Cell { get; set; }
        [JsonPropertyName("detail")] public DetailChange? Detail { get; set; }
    }

    /// <summary>A DATA2–DATA4 row that appeared or disappeared.</summary>
    public sealed class RowChange
    {
        [JsonPropertyName("table")] public int Table { get; set; }
        [JsonPropertyName("rowKey")] public string RowKey { get; set; } = string.Empty;
    }

    /// <summary>A detail row added, removed or changed (same Series/Prefix/Code/Suffix/State/City).</summary>
    public sealed class DetailChange
    {
        [JsonPropertyName("kind")] public string Kind { get; set; } = string.Empty;
        [JsonPropertyName("before")] public SnapshotDetailRow? Before { get; set; }
        [JsonPropertyName("after")] public SnapshotDetailRow? After { get; set; }
    }

    /// <summary>Everything that differs between two snapshots.</summary>
    public sealed class SnapshotDiff
    {
        [JsonPropertyName("before")] public string Before { get; set; } = string.Empty;
        [JsonPropertyName("after")] public string After { get; set; } = string.Empty;
        [JsonPropertyName("warnings")] public List<string> Warnings { get; set; } = new List<string>();
        [JsonPropertyName("rowsAdded")] public List<RowChange> RowsAdded { get; set; } = new List<RowChange>();
        [JsonPropertyName("rowsRemoved")] public List<RowChange> RowsRemoved { get; set; } = new List<RowChange>();
        [JsonPropertyName("cellChanges")] public List<CellChange> CellChanges { get; set; } = new List<CellChange>();
        [JsonPropertyName("detailAdded")] public List<DetailChange> DetailAdded { get; set; } = new List<DetailChange>();
        [JsonPropertyName("detailRemoved")] public List<DetailChange> DetailRemoved { get; set; } = new List<DetailChange>();
        [JsonPropertyName("detailChanged")] public List<DetailChange> DetailChanged { get; set; } = new List<DetailChange>();
        [JsonPropertyName("ignoredFields")] public List<string> IgnoredFields { get; set; } = new List<string>();
        /// <summary>Round 7 — <c>--ignore series:code</c> values.</summary>
        [JsonPropertyName("ignoredDetailRows")] public List<string> IgnoredDetailRows { get; set; } = new List<string>();
        /// <summary>
        /// Round 7 — changes left out: Lacerte's bookkeeping, detail-row copies of a
        /// changed cell, name columns Lacerte fills in, and <c>--ignore</c>d ones.
        /// Not in the lists above, so they never count against <c>record</c>.
        /// </summary>
        [JsonPropertyName("dropped")] public List<DroppedChange> Dropped { get; set; } = new List<DroppedChange>();

        [JsonIgnore]
        public bool IsEmpty => RowsAdded.Count == 0 && RowsRemoved.Count == 0 && CellChanges.Count == 0
                               && DetailAdded.Count == 0 && DetailRemoved.Count == 0 && DetailChanged.Count == 0;
    }

    /// <summary>Pure diff engine for <see cref="ClientSnapshot"/>s.</summary>
    public static class MapDiff
    {
        public static SnapshotDiff Compute(ClientSnapshot before, ClientSnapshot after, IEnumerable<string>? ignoreFields = null)
        {
            var tokens = (ignoreFields ?? Array.Empty<string>())
                .Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim().ToUpperInvariant()).ToList();
            // A column is C1_42; a detail row is series:code (round 7).
            var ignore = new HashSet<string>(tokens.Where(t => t.IndexOf(':') < 0), StringComparer.Ordinal);
            var ignoreDetail = tokens.Where(t => t.IndexOf(':') >= 0).Distinct(StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal).ToList();
            var module = string.IsNullOrEmpty(after.Module) ? '\0' : char.ToUpperInvariant(after.Module[0]);
            var diff = new SnapshotDiff
            {
                Before = Label(before),
                After = Label(after),
                IgnoredFields = ignore.OrderBy(f => f, StringComparer.Ordinal).ToList(),
                IgnoredDetailRows = ignoreDetail,
            };
            if (before.Module != after.Module || before.TaxYear != after.TaxYear
                || !string.Equals(before.Client, after.Client, StringComparison.OrdinalIgnoreCase))
            {
                diff.Warnings.Add("the snapshots are of different clients / modules / years.");
            }
            if (before.TableForm != after.TableForm)
            {
                diff.Warnings.Add($"the snapshots use different table forms ({before.TableForm} vs {after.TableForm}).");
            }
            foreach (var k in before.ReadErrors.Keys.Union(after.ReadErrors.Keys).OrderBy(k => k, StringComparer.Ordinal))
            {
                diff.Warnings.Add($"{k} could not be read in {(before.ReadErrors.ContainsKey(k) && after.ReadErrors.ContainsKey(k) ? "either snapshot" : before.ReadErrors.ContainsKey(k) ? "the before snapshot" : "the after snapshot")} - changes there are not shown.");
            }

            foreach (var table in Enumerable.Range(1, 4))
            {
                if (before.ReadErrors.ContainsKey("DATA" + table) || after.ReadErrors.ContainsKey("DATA" + table)) continue;
                var b = before.Rows.Where(r => r.Table == table).GroupBy(r => r.RowKey, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                var a = after.Rows.Where(r => r.Table == table).GroupBy(r => r.RowKey, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                foreach (var key in b.Keys.Union(a.Keys).OrderBy(k => k, StringComparer.Ordinal))
                {
                    b.TryGetValue(key, out var br);
                    a.TryGetValue(key, out var ar);
                    var row = ar ?? br!;
                    if (br == null) diff.RowsAdded.Add(new RowChange { Table = table, RowKey = key });
                    if (ar == null) diff.RowsRemoved.Add(new RowChange { Table = table, RowKey = key });
                    var columns = (br?.Cells.Keys ?? Enumerable.Empty<string>()).Union(ar?.Cells.Keys ?? Enumerable.Empty<string>())
                        .OrderBy(c => c, StringComparer.Ordinal);
                    foreach (var col in columns)
                    {
                        string? ov = null, nv = null;
                        br?.Cells.TryGetValue(col, out ov);
                        ar?.Cells.TryGetValue(col, out nv);
                        if (br != null && ar != null)
                        {
                            if (string.Equals(ov, nv, StringComparison.Ordinal)) continue;
                        }
                        else
                        {
                            // A row that appeared / disappeared: its key columns and
                            // blank / zero defaults are structure, not entered values.
                            if (IsKeyColumn(table, col) || IsBlank(br == null ? nv : ov)) continue;
                        }
                        var change = new CellChange
                        {
                            Table = table,
                            RowKey = key,
                            SubClient = row.SubClient,
                            State = row.State,
                            Field = col,
                            Old = ov,
                            New = nv,
                            InAddedRow = br == null,
                            InRemovedRow = ar == null,
                        };
                        // Kept aside (not dropped silently) so a detail-row copy of it
                        // can be left out with it.
                        if (ignore.Contains(col)) diff.Dropped.Add(new DroppedChange { Reason = "--ignore " + col, Cell = change });
                        else if (SetByLacerte(module, table, col) is string why) diff.Dropped.Add(new DroppedChange { Reason = why, Cell = change });
                        else diff.CellChanges.Add(change);
                    }
                }
            }

            if (!before.ReadErrors.ContainsKey("detail") && !after.ReadErrors.ContainsKey("detail"))
            {
                CompareDetails(before.DetailRows, after.DetailRows, diff);
                SettleDetails(diff, ignoreDetail, module);
            }
            return diff;
        }

        // ---- round 7: what one Lacerte entry changes besides the field --------------------
        //
        // The v0.2.16 run typed a first name on ZZTEST3 ("1 - Client Information",
        // "Taxpayer first name"). One entry changed DATA1 C1_2, the name columns
        // Lacerte builds from it (C1_22, C1_37), a flag (C1_42 0 -> 1), a detail row
        // with the same text (Series 1 Code 1000100002), the flag's detail row
        // (Series 1 Code 1000100042) and Series 95 Code 799 ("1026" -> "1106",
        // which changes on every save). Observed on TY2025 Individual only.

        // Round 8 (v0.2.17 run, a W-2 entry on ZZTEST3): every save also moves a
        // counter, Series 1 Code 1000110084 and its mirror Series 95 Code 798
        // (43 -> 48 over the test), and a checksum in Series 1 Code 1000110082.
        // The first-name entry set C1_42 0 -> 1; the operator asked for it to be
        // left out like C1_22 / C1_37.

        internal const string BookkeepingReason = "Lacerte's own bookkeeping: series 95 code 799 changes on every save";
        internal const string FilledInReason = "Lacerte fills it in from the name fields";
        internal const string FlagReason = "a flag Lacerte sets by itself when the name is entered (0 -> 1)";
        // Round 9 — the W-2 run's record listed DATA1 C1_G84 43 -> 48 as "also
        // changed": the same save counter as Series 1 Code 1000110084 (its detail-row copy).
        internal const string SaveCounterReason = "Lacerte's own bookkeeping: a save counter (the same count as series 1 code 1000110084 and series 95 code 798)";

        /// <summary>Lacerte's bookkeeping detail rows: they change on every save (observed on TY2025 Individual).</summary>
        internal static readonly IReadOnlyList<(long Series, long Code, string What)> BookkeepingRows = new[]
        {
            (95L, 799L, "changes on every save"),
            (95L, 798L, "is a save counter"),
            (1L, 1_000_110_084L, "is a save counter (the same count as series 95 code 798)"),
            (1L, 1_000_110_082L, "is a checksum that changes on every save"),
        };

        /// <summary>Why a bookkeeping row is left out, e.g. "Lacerte's own bookkeeping: series 95 code 798 is a save counter".</summary>
        internal static string BookkeepingReasonFor(long series, long code, string what)
            => "Lacerte's own bookkeeping: series " + series.ToString(CultureInfo.InvariantCulture) + " code " + code.ToString(CultureInfo.InvariantCulture) + " " + what;

        /// <summary>
        /// Why a column is left out as set by Lacerte itself, or null: the Individual
        /// full and sort names (<c>C1_22</c>, <c>C1_37</c>), the <c>C1_42</c> flag and
        /// the save counter <c>C1_G84</c>.
        /// </summary>
        internal static string? SetByLacerte(char module, int table, string column)
        {
            if (IsFilledInByLacerte(module, table, column)) return FilledInReason;
            if (module == 'I' && table == 1 && string.Equals(column, "C1_42", StringComparison.OrdinalIgnoreCase)) return FlagReason;
            if (module == 'I' && table == 1 && string.Equals(column, "C1_G84", StringComparison.OrdinalIgnoreCase)) return SaveCounterReason;
            return null;
        }

        /// <summary>
        /// Columns Lacerte fills in from other entries, never typed: the Individual
        /// full name (<c>C1_22</c>) and sort name (<c>C1_37</c>), built from the first
        /// and last name (<see cref="ClientColumns.Individual"/>).
        /// </summary>
        internal static bool IsFilledInByLacerte(char module, int table, string column)
            => module == 'I' && table == 1
               && (string.Equals(column, ClientColumns.Individual.FullName, StringComparison.OrdinalIgnoreCase)
                   || string.Equals(column, ClientColumns.Individual.SortName, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The detail-row code Lacerte uses for its copy of a DATA1 cell: C1_n is
        /// Series 1 Code 1000100000 + n (C1_2 → 1000100002, C1_42 → 1000100042;
        /// observed for DATA1 only). Null for other tables and for C1_G columns.
        /// </summary>
        internal static long? CopyCode(int table, string field)
        {
            if (table != 1) return null;
            var m = Regex.Match(field ?? string.Empty, @"^C1_(\d{1,5})$", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            return 1_000_100_000L + long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        }

        internal static bool LooksLikeColumn(string token)
            => Regex.IsMatch(token ?? string.Empty, @"^[A-Za-z][A-Za-z0-9_]*$");

        /// <summary><c>series:code</c> or <c>series:*</c> (code null = the whole series).</summary>
        internal static bool TryParseDetailToken(string token, out long series, out long? code)
        {
            series = 0;
            code = null;
            var parts = (token ?? string.Empty).Trim().Split(':');
            if (parts.Length != 2 || !long.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out series)) return false;
            var c = parts[1].Trim();
            if (c == "*") return true;
            if (!long.TryParse(c, NumberStyles.Integer, CultureInfo.InvariantCulture, out var cv)) return false;
            code = cv;
            return true;
        }

        /// <summary>Integer detail column (the driver may hand back "11" or "11.0").</summary>
        internal static bool TryLong(string? s, out long value)
        {
            var t = (s ?? string.Empty).Trim();
            if (long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) return true;
            if (decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && d == decimal.Truncate(d)
                && d >= long.MinValue && d <= long.MaxValue)
            {
                value = (long)d;
                return true;
            }
            value = 0;
            return false;
        }

        private static bool RowIs(SnapshotDetailRow row, long series, long? code)
            => TryLong(row.Series, out var s) && s == series
               && (code == null || (TryLong(row.Code, out var c) && c == code.Value));

        internal static bool IsBookkeeping(SnapshotDetailRow row) => BookkeepingReasonOf(row) != null;

        /// <summary>The bookkeeping reason for <paramref name="row"/>, or null when it is not one of Lacerte's bookkeeping rows.</summary>
        internal static string? BookkeepingReasonOf(SnapshotDetailRow row)
        {
            foreach (var b in BookkeepingRows)
            {
                if (RowIs(row, b.Series, b.Code)) return BookkeepingReasonFor(b.Series, b.Code, b.What);
            }
            return null;
        }

        /// <summary>
        /// Round 20 — the bookkeeping rows were seen on Individual returns only, and a Series
        /// can be another form in another module (Series 71 is 1040-NR in Individual but
        /// Schedule K-2 in 1120-S). They are still left out in every module (a wrong guess
        /// makes `record` refuse, never map the wrong cell), but outside Individual the
        /// reason says it is an Individual observation.
        /// </summary>
        internal static string? BookkeepingReasonOf(SnapshotDetailRow row, char module)
        {
            var reason = BookkeepingReasonOf(row);
            if (reason == null || module == 'I' || module == '\0') return reason;
            return reason + NotSeenInModuleNote(module);
        }

        /// <summary>Round 20 — appended to an Individual-only rule applied in another module.</summary>
        internal static string NotSeenInModuleNote(char module)
            => " (seen on Individual returns; not checked for module " + module
               + ": if you typed into this row, it is a field here, so report it rather than record around it)";

        /// <summary>
        /// Moves detail changes that are not entries of their own to
        /// <see cref="SnapshotDiff.Dropped"/>: <c>--ignore series:code</c>,
        /// Lacerte's bookkeeping, and Lacerte's copy of a changed cell (a row in
        /// the copy range, <see cref="IsCopyRow"/>: Series 1 with the cell's code,
        /// or an added/changed row whose description is the cell's new text).
        /// </summary>
        private static void SettleDetails(SnapshotDiff diff, IReadOnlyList<string> ignoreDetail, char module)
        {
            var cells = diff.CellChanges.Select(c => (Cell: c, Reason: (string?)null))
                .Concat(diff.Dropped.Where(x => x.Cell != null).Select(x => (Cell: x.Cell!, Reason: (string?)x.Reason)))
                .ToList();
            foreach (var list in new[] { diff.DetailAdded, diff.DetailChanged, diff.DetailRemoved })
            {
                var keep = new List<DetailChange>();
                foreach (var d in list)
                {
                    var row = d.After ?? d.Before!;
                    string? reason = null;
                    foreach (var t in ignoreDetail)
                    {
                        if (TryParseDetailToken(t, out var series, out var code) && RowIs(row, series, code))
                        {
                            reason = "--ignore " + t;
                            break;
                        }
                    }
                    if (reason == null) reason = BookkeepingReasonOf(row, module);
                    if (reason == null)
                    {
                        var owner = CopyOwner(d, row, cells);
                        if (owner != null)
                        {
                            var c = owner.Value.Cell;
                            (c.DetailCopies ??= new List<SnapshotDetailRow>()).Add(row);
                            reason = $"Lacerte's copy of DATA{c.Table} {c.Field} as a detail row" +
                                     (owner.Value.Reason != null ? " (left out with it)" : " (part of that change)");
                        }
                    }
                    if (reason == null) keep.Add(d);
                    else diff.Dropped.Add(new DroppedChange { Reason = reason, Detail = d });
                }
                list.Clear();
                list.AddRange(keep);
            }
        }

        /// <summary>Round 21 — the lowest Code of Lacerte's detail-row copies of table cells (C1_2 is 1000100002).</summary>
        internal const long CopyCodeFloor = 1_000_000_000L;

        /// <summary>
        /// Round 21 — where Lacerte keeps its detail-row copies of table cells:
        /// Series 1 or 2 with a Code of <see cref="CopyCodeFloor"/> or more. A row
        /// anywhere else is a field of its own, whatever it holds.
        /// </summary>
        internal static bool IsCopyRow(SnapshotDetailRow row)
            => TryLong(row.Series, out var series) && (series == 1 || series == 2)
               && TryLong(row.Code, out var code) && code >= CopyCodeFloor;

        private static (CellChange Cell, string? Reason)? CopyOwner(DetailChange d, SnapshotDetailRow row, List<(CellChange Cell, string? Reason)> cells)
        {
            // Round 21 — the same text alone made every typed state field a "copy":
            // on Estate, Exempt and Fiduciary returns a changed DATA2 C2_5 = "OH"
            // claimed the typed rows 5100:817 and 4600:90 that also held "OH", and
            // record refused them. Only a row in Lacerte's copy range can be a copy.
            if (!IsCopyRow(row)) return null;
            // Series 1 with the cell's code.
            if (TryLong(row.Series, out var series) && series == 1 && TryLong(row.Code, out var code))
            {
                foreach (var c in cells)
                {
                    if (CopyCode(c.Cell.Table, c.Cell.Field) == code) return c;
                }
            }
            // Same text: an added / changed row in the copy range whose description is now
            // exactly one changed cell's new text (not a number: "1" or "5" could be anything).
            if (d.After == null) return null;
            var text = (d.After.Description ?? string.Empty).Trim();
            if (text.Length < 2 || decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) return null;
            if (d.Before != null && string.Equals((d.Before.Description ?? string.Empty).Trim(), text, StringComparison.Ordinal)) return null;
            var same = cells.Where(c => string.Equals((c.Cell.New ?? string.Empty).Trim(), text, StringComparison.OrdinalIgnoreCase)).ToList();
            return same.Count == 1 ? same[0] : ((CellChange, string?)?)null;
        }

        /// <summary>
        /// Round 7 — <c>--ignore</c> values for every change still in the diff that
        /// does not hold the expected value (rows added or removed can't be ignored).
        /// </summary>
        internal static List<string> IgnoreHints(SnapshotDiff diff, string expected)
        {
            var hints = new List<string>();
            foreach (var c in diff.CellChanges)
            {
                if (!ValueMatches(c.New, expected) && !hints.Contains(c.Field, StringComparer.OrdinalIgnoreCase)) hints.Add(c.Field);
            }
            foreach (var d in diff.DetailAdded.Concat(diff.DetailChanged).Concat(diff.DetailRemoved))
            {
                var row = d.After ?? d.Before!;
                if (d.After != null && (ValueMatches(d.After.Amount, expected) || ValueMatches(d.After.Description, expected))) continue;
                if (!TryLong(row.Series, out var s) || !TryLong(row.Code, out var c)) continue;
                var token = s.ToString(CultureInfo.InvariantCulture) + ":" + c.ToString(CultureInfo.InvariantCulture);
                if (!hints.Contains(token)) hints.Add(token);
            }
            return hints;
        }

        /// <summary>
        /// Round 8 — <c>--code series:code</c> for every added / changed detail row
        /// still in the diff whose changed amount or description holds the expected value.
        /// </summary>
        internal static List<string> PickHints(SnapshotDiff diff, string expected)
        {
            var picks = new List<string>();
            foreach (var d in diff.DetailAdded.Concat(diff.DetailChanged))
            {
                if (!HoldsInChangedColumn(d, expected)) continue;
                var row = d.After!;
                if (!TryLong(row.Series, out var s) || !TryLong(row.Code, out var c)) continue;
                var token = s.ToString(CultureInfo.InvariantCulture) + ":" + c.ToString(CultureInfo.InvariantCulture);
                if (!picks.Contains(token)) picks.Add(token);
            }
            return picks;
        }

        /// <summary>Round 8 — how many changes still in the diff hold the expected value.</summary>
        internal static int ChangesHolding(SnapshotDiff diff, string expected)
            => diff.CellChanges.Count(c => ValueMatches(c.New, expected))
               + diff.DetailAdded.Concat(diff.DetailChanged).Count(d => HoldsInChangedColumn(d, expected));

        private static bool HoldsInChangedColumn(DetailChange d, string expected)
        {
            var a = d.After;
            if (a == null) return false;
            var b = d.Before;
            bool amountChanged = b == null || !Equals(b.Amount, a.Amount);
            bool descriptionChanged = b == null
                || !string.Equals((b.Description ?? string.Empty).Trim(), (a.Description ?? string.Empty).Trim(), StringComparison.Ordinal);
            return (amountChanged && ValueMatches(a.Amount, expected)) || (descriptionChanged && ValueMatches(a.Description, expected));
        }

        private static void CompareDetails(List<SnapshotDetailRow> before, List<SnapshotDetailRow> after, SnapshotDiff diff)
        {
            // Drop exact matches pairwise (a multiset compare), then pair the
            // rest by identity: one-for-one = changed, otherwise added / removed.
            // Round 22: counted by key instead of searched row by row, which took
            // about 2 s per `record` on a client with 13,000 rows and 500 new ones.
            var beforeKeys = before.Select(r => r.ContentKey).ToList();
            var afterKeys = after.Select(r => r.ContentKey).ToList();
            var remainingBefore = Unmatched(before, beforeKeys, afterKeys);
            var remainingAfter = Unmatched(after, afterKeys, beforeKeys);
            var beforeById = remainingBefore.ToLookup(r => r.IdentityKey, StringComparer.Ordinal);
            var afterById = remainingAfter.ToLookup(r => r.IdentityKey, StringComparer.Ordinal);
            var identities = beforeById.Select(g => g.Key).Union(afterById.Select(g => g.Key), StringComparer.Ordinal)
                .OrderBy(k => k, StringComparer.Ordinal);
            foreach (var id in identities)
            {
                var bs = beforeById[id].ToList();
                var ats = afterById[id].ToList();
                if (bs.Count == 1 && ats.Count == 1)
                {
                    diff.DetailChanged.Add(new DetailChange { Kind = "changed", Before = bs[0], After = ats[0] });
                    continue;
                }
                diff.DetailRemoved.AddRange(bs.Select(r => new DetailChange { Kind = "removed", Before = r }));
                diff.DetailAdded.AddRange(ats.Select(r => new DetailChange { Kind = "added", After = r }));
            }
        }

        /// <summary>The rows with no equal row left on the other side, in order (the first equal ones are matched first).</summary>
        private static List<SnapshotDetailRow> Unmatched(List<SnapshotDetailRow> rows, List<string> keys, List<string> otherKeys)
        {
            var left = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var k in otherKeys) left[k] = left.TryGetValue(k, out var n) ? n + 1 : 1;
            var unmatched = new List<SnapshotDetailRow>();
            for (var i = 0; i < rows.Count; i++)
            {
                if (left.TryGetValue(keys[i], out var n) && n > 0) left[keys[i]] = n - 1;
                else unmatched.Add(rows[i]);
            }
            return unmatched;
        }

        /// <summary>Identity columns of a DATA row (client number, subclient number, state).</summary>
        public static bool IsKeyColumn(int table, string column)
        {
            var c = column.ToUpperInvariant();
            if (c == "C" + table + "_0" || c == "SUBCLIENTID" || c == "SUBCLIENTNUMBER") return true;
            switch (table)
            {
                case 2: return c == "C2_1";
                case 3: return c == "C3_G1";
                case 4: return c == "C4_1" || c == "C4_G1";
                default: return false;
            }
        }

        /// <summary>Null, whitespace, or a number equal to zero (DBF numeric default).</summary>
        public static bool IsBlank(string? v)
            => string.IsNullOrWhiteSpace(v)
               || (decimal.TryParse(v!.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d == 0m);

        /// <summary>Best-effort data type from a canonical value: date, bool, amount (numeric) or text.</summary>
        public static string InferDataType(string? v)
        {
            var s = (v ?? string.Empty).Trim();
            if (DateTime.TryParseExact(s, new[] { "yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return "date";
            if (s == "true" || s == "false") return "bool";
            if (decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) return "amount";
            return "text";
        }

        /// <summary>
        /// True when a stored value equals what the operator typed: numerically for
        /// numbers (so 125000 matches 125000.00 and 125,000), as a date for dates,
        /// else trimmed and case-insensitive.
        /// </summary>
        public static bool ValueMatches(string? stored, string expected)
        {
            if (stored == null) return false;
            var s = stored.Trim();
            var e = (expected ?? string.Empty).Trim();
            var numberStyles = NumberStyles.Number | NumberStyles.AllowCurrencySymbol | NumberStyles.AllowExponent;
            var en = CultureInfo.GetCultureInfo("en-US");
            if (decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var sd)
                && decimal.TryParse(e, numberStyles, en, out var ed))
            {
                return sd == ed;
            }
            if (DateTime.TryParseExact(s, new[] { "yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var sdt)
                && DateTime.TryParse(e, en, DateTimeStyles.None, out var edt))
            {
                return sdt == edt;
            }
            // Round 19 — Lacerte stored a Ctrl+E heading's line break as a lone CR;
            // the value typed may carry LF or CRLF.
            return string.Equals(OneLineBreak(s), OneLineBreak(e), StringComparison.OrdinalIgnoreCase);
        }

        private static string OneLineBreak(string s)
            => s.IndexOf('\r') < 0 ? s : s.Replace("\r\n", "\n").Replace('\r', '\n');

        private static string Label(ClientSnapshot s) => $"{s.Module}/TY{s.TaxYear}/{s.Client} @ {s.TakenAtUtc}";
    }
}
