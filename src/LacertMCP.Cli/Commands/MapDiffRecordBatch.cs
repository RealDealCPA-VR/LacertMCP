using System;
using System.Collections.Generic;
using System.CommandLine;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using LacertMCP.Server.Schema;

namespace LacertMCP.Cli.Commands
{
    /// <summary>
    /// Round 22 — <c>map-diff record-batch</c>: records many mappings in one call and writes
    /// the dictionary once. On the office PC one <c>record</c> call per row reread both
    /// snapshots and rewrote an 8-12 MB file each time: 45-170 rows an hour.
    /// Every row passes exactly the checks <c>record</c> makes (<see cref="BuildEntry"/>,
    /// <see cref="DictionaryEdit.Upsert"/>); a refused row is reported and the others are written.
    /// </summary>
    public static partial class MapDiffCommand
    {
        /// <summary>Some rows were written and some refused.</summary>
        internal const int ExitSomeRefused = 2;

        private static Command BuildRecordBatchCommand()
        {
            var c = new Command("record-batch",
                "Record many mappings in one call: each row is checked as `record` checks it, and the dictionary is read and written once. " +
                "Refused rows are listed and the rest are written; running the same file again is safe. " +
                "Exit code 0: every row recorded; 2: some rows refused; 1: nothing written.");
            var rowsOpt = new Option<string>("--rows",
                "A JSON file (UTF-8): an array of objects, one per mapping, with the names of `record`'s options as keys: id, concept, form, line, dataType, " +
                "notes, screen, label, maxLength, expect, expectFile, code, prefix, suffix, ignore, before, after. Numbers may be text; blank means not given.") { IsRequired = true };
            var beforeOpt = new Option<string?>("--before", () => null, "Snapshot taken before entering the values, for every row that doesn't name its own.");
            var afterOpt = new Option<string?>("--after", () => null, "Snapshot taken after entering the values, for every row that doesn't name its own.");
            var allYearsOpt = new Option<bool>("--all-years", () => false, "Record the mappings for every tax year (default: only the snapshots' year).");
            var replaceOpt = new Option<bool>("--replace", () => false, "Replace existing entries with the same ids even when they point at different targets.");
            var allowErrOpt = new Option<bool>("--allow-read-errors", () => false, "Record even though a table could not be read in a snapshot.");
            var ignoreOpt = BuildIgnoreOption();
            var schemaDirOpt = new Option<string?>("--schema-dir", () => null, "Field-dictionary folder to write; same as `record`.");
            foreach (var o in new Option[] { rowsOpt, beforeOpt, afterOpt, allYearsOpt, replaceOpt, allowErrOpt, ignoreOpt, schemaDirOpt }) c.AddOption(o);
            c.SetHandler(context =>
            {
                var r = context.ParseResult;
                context.ExitCode = RunRecordBatch(new RecordBatchOptions
                {
                    RowsPath = r.GetValueForOption(rowsOpt) ?? string.Empty,
                    BeforePath = r.GetValueForOption(beforeOpt),
                    AfterPath = r.GetValueForOption(afterOpt),
                    AllYears = r.GetValueForOption(allYearsOpt),
                    Replace = r.GetValueForOption(replaceOpt),
                    AllowReadErrors = r.GetValueForOption(allowErrOpt),
                    Ignore = r.GetValueForOption(ignoreOpt) ?? Array.Empty<string>(),
                    SchemaDir = r.GetValueForOption(schemaDirOpt),
                }, Console.Out, Console.Error);
            });
            return c;
        }

        /// <summary>Inputs of <c>record-batch</c> (also the test seam).</summary>
        public sealed class RecordBatchOptions
        {
            public string RowsPath { get; set; } = string.Empty;
            public string? BeforePath { get; set; }
            public string? AfterPath { get; set; }
            public bool AllYears { get; set; }
            public bool Replace { get; set; }
            public bool AllowReadErrors { get; set; }
            public IReadOnlyCollection<string> Ignore { get; set; } = Array.Empty<string>();
            public string? SchemaDir { get; set; }
            public string MachineName { get; set; } = Environment.MachineName;
            public DateTime Today { get; set; } = DateTime.Now;
            public string ExeDir { get; set; } = SchemaDirResolver.CliExeDir();
        }

        public static int RunRecordBatch(RecordBatchOptions o, TextWriter stdout, TextWriter stderr)
        {
            var rows = ReadRows(o, stderr);
            if (rows == null) return 1;

            var refused = new List<(int Row, string Id, string Reason)>();
            var built = new List<(int Row, FieldDictionaryEntry Entry, bool Inferred)>();
            char? module = null;
            var taxYears = new Dictionary<int, int>();

            // The rows of one pair usually come together: keep the last pair only.
            (string Before, string After)? loadedKey = null;
            SnapshotPair? pair = null;
            var pairError = string.Empty;
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var number = i + 1;
                var err = new StringWriter();
                if (BadIgnoreToken(row.Ignore) is string bad)
                {
                    WriteBadIgnore(bad, err);
                    refused.Add((number, row.Id, OneLine(err)));
                    continue;
                }
                var key = (row.BeforePath, row.AfterPath);
                if (loadedKey == null || !loadedKey.Value.Equals(key))
                {
                    loadedKey = key;
                    var loadErr = new StringWriter();
                    pair = key.BeforePath.Length == 0 || key.AfterPath.Length == 0 ? null : SnapshotPair.Load(key.BeforePath, key.AfterPath, loadErr);
                    pairError = key.BeforePath.Length == 0 || key.AfterPath.Length == 0
                        ? "No snapshot pair: pass --before and --after, or name them in the row."
                        : OneLine(loadErr);
                    var unread = pair == null ? new List<string>()
                        : pair.Before.ReadErrors.Keys.Union(pair.After.ReadErrors.Keys).OrderBy(k => k, StringComparer.Ordinal).ToList();
                    if (unread.Count > 0 && o.AllowReadErrors)
                    {
                        stdout.WriteLine($"Warning: {key.AfterPath}: recording despite unreadable table(s): " + string.Join(", ", unread) + ".");
                    }
                }
                if (pair == null)
                {
                    refused.Add((number, row.Id, pairError));
                    continue;
                }
                if (module != null && pair.Module != module.Value)
                {
                    refused.Add((number, row.Id, $"Refusing: its snapshots are of module {pair.Module}, and this batch writes module {module.Value}'s dictionary. Put them in a batch of their own."));
                    continue;
                }
                var b = BuildEntry(row, pair, TextWriter.Null, err, brief: true);
                if (b == null)
                {
                    refused.Add((number, row.Id, OneLine(err)));
                    continue;
                }
                try
                {
                    // One bad id or text must not make the whole file unwritable.
                    FieldDictionaryLoader.Parse(FieldDictionaryLoader.Serialize(pair.Module, new[] { b.Entry }), pair.Module);
                }
                catch (JsonException ex)
                {
                    refused.Add((number, row.Id, $"Refusing to write: the new entry is invalid ({ex.Message})."));
                    continue;
                }
                module ??= pair.Module;
                taxYears[number] = pair.TaxYear;
                built.Add((number, b.Entry, b.InferredNote.Length > 0));
            }

            int added = 0, updated = 0, inferred = 0;
            DictionaryEdit? edit = null;
            var types = new SortedDictionary<string, int>(StringComparer.Ordinal);
            if (built.Count > 0)
            {
                // Read last, so the file is held in memory for the shortest time.
                edit = DictionaryEdit.Open(module!.Value, o.SchemaDir, o.ExeDir, stderr);
                if (edit == null) return 1;
                foreach (var (number, entry, wasInferred) in built)
                {
                    var err = new StringWriter();
                    var up = edit.Upsert(entry, o.Replace, taxYears[number], err);
                    if (up == null)
                    {
                        refused.Add((number, entry.Id, OneLine(err)));
                        continue;
                    }
                    if (up.Value.Prior == null) added++;
                    else updated++;
                    if (wasInferred) inferred++;
                    types[entry.DataType] = types.TryGetValue(entry.DataType, out var n) ? n + 1 : 1;
                }
                if (added + updated > 0 && !edit.Save(stderr))
                {
                    stderr.WriteLine("Nothing was written: no row of this batch is recorded.");
                    return 1;
                }
            }

            if (refused.Count > 0)
            {
                stderr.WriteLine($"Refused {refused.Count} of {rows.Count} row(s), not recorded:");
                foreach (var g in refused.OrderBy(x => x.Row).GroupBy(x => x.Reason, StringComparer.Ordinal))
                {
                    var same = g.ToList();
                    stderr.WriteLine((same.Count == 1 ? $"  row {same[0].Row} ({same[0].Id}): " : $"  rows {Ranges(same.Select(x => x.Row))}: ") + g.Key);
                }
            }
            if (added + updated == 0)
            {
                stderr.WriteLine("Nothing was written.");
                return 1;
            }
            stdout.WriteLine($"# Dictionary dir: {edit!.Describe}");
            stdout.WriteLine($"# Wrote {edit.Path} once: {edit.Count} entries");
            stdout.WriteLine($"  {added} added, {updated} updated, {refused.Count} refused, of {rows.Count} row(s)");
            stdout.WriteLine("  Data types: " + string.Join(", ", types.Select(t => t.Key + " " + t.Value.ToString(CultureInfo.InvariantCulture))) +
                             (inferred > 0 ? $" ({inferred} inferred from the stored value; give dataType to set it)" : string.Empty));
            foreach (var u in edit.UnpinnedOnLoad) stdout.WriteLine($"  Written for every instance of the form: {u}.");
            stdout.WriteLine("  A running MCP server caches the dictionary - call the lacerte_reload_schema tool to pick this up without a restart.");
            WriteWhereKept(edit, stdout);
            return refused.Count > 0 ? ExitSomeRefused : 0;
        }

        /// <summary>The rows file as one <see cref="RecordOptions"/> per row; null (every problem on <paramref name="stderr"/>) when it isn't usable.</summary>
        private static List<RecordOptions>? ReadRows(RecordBatchOptions o, TextWriter stderr)
        {
            string text;
            try
            {
                // Strict: Windows PowerShell's Set-Content writes ANSI, and a label's dash or
                // accent read as UTF-8 would be recorded as garbage. A UTF-16 file has a BOM.
                using var reader = new StreamReader(o.RowsPath, new UTF8Encoding(false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: true);
                text = reader.ReadToEnd();
            }
            catch (DecoderFallbackException)
            {
                stderr.WriteLine($"--rows {o.RowsPath} is not UTF-8. In PowerShell, write it with -Encoding utf8.");
                return null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                stderr.WriteLine($"--rows {o.RowsPath}: {ex.Message.Trim()}");
                return null;
            }

            var rows = new List<RecordOptions>();
            var problems = new List<string>();
            try
            {
                using var doc = JsonDocument.Parse(text);
                // ConvertTo-Json writes a single row as an object, not an array.
                var elements = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new List<JsonElement> { doc.RootElement };
                for (var i = 0; i < elements.Count; i++)
                {
                    if (elements[i].ValueKind != JsonValueKind.Object)
                    {
                        problems.Add($"row {i + 1} is not an object.");
                        continue;
                    }
                    rows.Add(ReadRow(elements[i], o, p => problems.Add($"row {i + 1}: {p}")));
                }
            }
            catch (JsonException ex)
            {
                stderr.WriteLine($"--rows {o.RowsPath} is not valid JSON ({ex.Message}).");
                return null;
            }
            if (problems.Count > 0)
            {
                stderr.WriteLine($"--rows {o.RowsPath} can't be used; nothing was recorded:");
                foreach (var p in problems.Take(20)) stderr.WriteLine("  " + p);
                if (problems.Count > 20) stderr.WriteLine($"  and {problems.Count - 20} more.");
                return null;
            }
            if (rows.Count == 0)
            {
                stderr.WriteLine($"--rows {o.RowsPath} has no rows.");
                return null;
            }
            return rows;
        }

        private static RecordOptions ReadRow(JsonElement el, RecordBatchOptions o, Action<string> problem)
        {
            var row = new RecordOptions
            {
                BeforePath = o.BeforePath ?? string.Empty,
                AfterPath = o.AfterPath ?? string.Empty,
                AllYears = o.AllYears,
                Replace = o.Replace,
                AllowReadErrors = o.AllowReadErrors,
                Ignore = o.Ignore,
                MachineName = o.MachineName,
                Today = o.Today,
                ExeDir = o.ExeDir,
            };
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var prop in el.EnumerateObject())
            {
                // dataType, data-type and DataType are the same key.
                var key = prop.Name.Replace("-", string.Empty).Replace("_", string.Empty).Trim().ToLowerInvariant();
                if (!seen.Add(key))
                {
                    problem($"'{prop.Name}' is given twice.");
                    continue;
                }
                string? text = null;
                switch (prop.Value.ValueKind)
                {
                    case JsonValueKind.Null: break;
                    case JsonValueKind.String: text = prop.Value.GetString(); break;
                    case JsonValueKind.Array when key == "ignore" && prop.Value.EnumerateArray().All(x => x.ValueKind == JsonValueKind.String):
                        text = string.Join(" ", prop.Value.EnumerateArray().Select(x => x.GetString()));
                        break;
                    case JsonValueKind.Array:
                    case JsonValueKind.Object:
                        problem($"'{prop.Name}' must be a single value.");
                        continue;
                    default: text = prop.Value.GetRawText(); break;
                }
                int? number = null;
                if ((key == "maxlength" || key == "prefix" || key == "suffix") && !string.IsNullOrWhiteSpace(text))
                {
                    if (!int.TryParse(text!.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                    {
                        problem($"'{prop.Name}' must be a whole number (got '{text}').");
                        continue;
                    }
                    number = n;
                }
                var given = !string.IsNullOrWhiteSpace(text);
                switch (key)
                {
                    case "id": row.Id = text ?? string.Empty; break;
                    case "concept": row.Concept = text ?? string.Empty; break;
                    case "form": row.Form = text ?? string.Empty; break;
                    case "line": row.Line = text; break;
                    case "datatype": row.DataType = text; break;
                    case "notes": row.Notes = text; break;
                    case "screen": row.Screen = text; break;
                    case "label": row.Label = text; break;
                    case "maxlength": row.MaxLength = number; break;
                    case "expect": row.Expect = text; break;
                    case "expectfile": row.ExpectFile = text; break;
                    case "code": row.Code = text; break;
                    case "prefix": row.Prefix = number; break;
                    case "suffix": row.Suffix = number; break;
                    case "before": if (given) row.BeforePath = text!.Trim(); break;
                    case "after": if (given) row.AfterPath = text!.Trim(); break;
                    case "ignore":
                        if (given) row.Ignore = o.Ignore.Concat(text!.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries)).ToList();
                        break;
                    default:
                        // A misspelled "suffix" left out silently could pick another row.
                        problem($"unknown key '{prop.Name}'.");
                        break;
                }
            }
            return row;
        }

        private static string OneLine(StringWriter w)
            => string.Join(" ", w.ToString().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));

        /// <summary>1, 2, 3, 7 → "1-3, 7".</summary>
        internal static string Ranges(IEnumerable<int> numbers)
        {
            var parts = new List<string>();
            int? start = null;
            var last = 0;
            void Close() => parts.Add(start == last ? last.ToString(CultureInfo.InvariantCulture) : start + "-" + last);
            foreach (var n in numbers.OrderBy(x => x))
            {
                if (start != null && n == last + 1) { last = n; continue; }
                if (start != null) Close();
                start = last = n;
            }
            if (start != null) Close();
            return string.Join(", ", parts);
        }
    }
}
