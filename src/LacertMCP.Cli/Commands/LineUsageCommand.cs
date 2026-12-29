using System;
using System.Collections.Generic;
using System.CommandLine;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Odbc;
using LacertMCP.Server.Schema;
using LacertMCP.Server.Session;

namespace LacertMCP.Cli.Commands
{
    /// <summary>
    /// Phase B — <c>lacerte-mcp line-usage</c>: which input lines the firm's returns use, and
    /// which of them are mapped. The roadmap's first Phase B step is to rank the lines by
    /// how often the firm uses them and map the most used first. Its exit is that at least
    /// 90% of the input lines on last year's returns have a verified mapping. This command
    /// measures both.
    ///
    /// <para>Read-only. For each client of one module and tax year it reads the detail file
    /// (one query per client) and counts, per Series:Code, how many clients have a row there
    /// with an amount or a description, split into typed and calculated (ImportSrc). It also
    /// counts DATA1 columns with a value. Lacerte's own bookkeeping (Series 95, the save
    /// counter and checksum rows, the DATA1 columns Lacerte sets) is left out.</para>
    ///
    /// <para><b>Counts only.</b> It never prints or writes an amount, a description, a name or
    /// a client number, so its output can go into a report. Clients whose number starts with
    /// ZZTEST are left out unless <c>--include-test</c>.</para>
    /// </summary>
    public static class LineUsageCommand
    {
        public const int DefaultTop = 60;

        /// <summary>Counts for one Series:Code, or one DATA1 column.</summary>
        public sealed class LineCount
        {
            public string Line { get; set; } = string.Empty;
            public int? Series { get; set; }
            public int? Code { get; set; }
            public string? Column { get; set; }
            public int Clients { get; set; }
            public int Typed { get; set; }
            public int Calculated { get; set; }
            /// <summary>How many dictionary entries map this line. Round 25: a count, not their ids; the report covers every line in use, which would copy much of the dictionary into it.</summary>
            public int Mapped { get; set; }
        }

        public sealed class Result
        {
            public int ClientsListed { get; set; }
            public int ClientsRead { get; set; }
            public int ClientsUnreadable { get; set; }
            public int TestClientsLeftOut { get; set; }
            public List<LineCount> Detail { get; set; } = new List<LineCount>();
            public List<LineCount> Columns { get; set; } = new List<LineCount>();
            /// <summary>Typed (client, Series:Code) pairs, and those whose Series:Code is mapped.</summary>
            public int TypedPairs { get; set; }
            public int TypedPairsMapped { get; set; }
            public int ColumnPairs { get; set; }
            public int ColumnPairsMapped { get; set; }
        }

        public static Command Build()
        {
            var cmd = new Command("line-usage",
                "Read-only: which input lines the returns in one data folder use, most used first, and which are mapped in the field dictionary. " +
                "Counts only: no amounts, names or client numbers are printed. Use it to choose the next lines to map, and to measure coverage.");
            var dataPathOpt = new Option<string?>("--data-path", () => null,
                "The data folder (default: the folder Lacerte's own settings use for the module and year).");
            var moduleOpt = new Option<string>("--module", () => "I", "Return type: I, P, C, S, F, ... (default I).");
            var yearOpt = new Option<int?>("--tax-year", () => null, "Tax year (default: the sign-in tax year). Last year's returns are the ones to count.");
            var limitOpt = new Option<int?>("--limit", () => null, "Read at most this many clients (the first ones in DATA1). Use a small number first to see how long one client takes.");
            var topOpt = new Option<int>("--top", () => DefaultTop, "How many lines of each list to print (the --out file has all of them).");
            var outOpt = new Option<string?>("--out", () => null, "Also write every count to this JSON file.");
            var testOpt = new Option<bool>("--include-test", () => false, "Count clients whose number starts with ZZTEST too.");
            var schemaDirOpt = new Option<string?>("--schema-dir", () => null, "Schema directory holding the field dictionary (default: the installed one).");
            foreach (var o in new Option[] { dataPathOpt, moduleOpt, yearOpt, limitOpt, topOpt, outOpt, testOpt, schemaDirOpt }) cmd.AddOption(o);
            cmd.SetHandler(context =>
            {
                var r = context.ParseResult;
                context.ExitCode = RunFromCli(r.GetValueForOption(dataPathOpt), r.GetValueForOption(moduleOpt) ?? "I",
                    r.GetValueForOption(yearOpt), r.GetValueForOption(limitOpt), r.GetValueForOption(topOpt),
                    r.GetValueForOption(outOpt), r.GetValueForOption(testOpt), r.GetValueForOption(schemaDirOpt));
            });
            return cmd;
        }

        private static int RunFromCli(string? dataPath, string module, int? taxYear, int? limit, int top, string? outPath, bool includeTest, string? schemaDir)
        {
            var m = (module ?? string.Empty).Trim();
            if (m.Length != 1 || Modules.GetByChar(char.ToUpperInvariant(m[0])) == null)
            {
                Console.Error.WriteLine($"--module must be one of {string.Join("/", Modules.All.Select(x => x.Char))} (got '{module}').");
                return 2;
            }
            var moduleChar = char.ToUpperInvariant(m[0]);
            int year;
            try { year = taxYear ?? CliTaxYear.Resolve(null).Year; }
            catch (Exception)
            {
                Console.Error.WriteLine("Couldn't tell the tax year: pass --tax-year.");
                return 2;
            }
            var folder = string.IsNullOrWhiteSpace(dataPath) ? null : dataPath!.Trim();
            if (folder == null)
            {
                var root = DoctorCommand.ConfiguredDataRootForCli(out _) ?? Environment.GetEnvironmentVariable("LACERTE_DATA_ROOT");
                folder = LacerteDataPaths.ScanThisPc(root).InUse(year, moduleChar)?.Folder;
                if (folder == null)
                {
                    Console.Error.WriteLine($"No data folder for module {moduleChar}, TY{year} was found under the data root or in Lacerte's settings: pass --data-path.");
                    return 2;
                }
            }
            IReadOnlyList<FieldDictionaryEntry> entries;
            var schema = SchemaDirResolver.Resolve(schemaDir);
            using (FieldAccessMapLoader.ReadFrom(schema.Root))
            {
                entries = FieldDictionaryLoader.Load(moduleChar).Entries;
            }
            var info = Modules.GetByChar(moduleChar)!;
            var cs = ConnectionStringBuilder.Build(folder, info.ReturnType, year);
            using var source = OdbcReadGuard.Wrap(new DsnSnapshotSource(cs));
            return Run(source, moduleChar, year, folder, limit, top, outPath, includeTest, entries, Console.Out, Console.Error);
        }

        /// <summary>0 counted; 1 the client list couldn't be read; 2 bad input.</summary>
        public static int Run(ISnapshotQuerySource source, char module, int year, string folder, int? limit, int top, string? outPath,
            bool includeTest, IReadOnlyList<FieldDictionaryEntry> entries, TextWriter stdout, TextWriter stderr)
        {
            if (limit.HasValue && (limit.Value < 1 || limit.Value > 100_000))
            {
                stderr.WriteLine($"--limit must be 1..100000 (got {limit}).");
                return 2;
            }
            if (top < 1)
            {
                stderr.WriteLine($"--top must be at least 1 (got {top}).");
                return 2;
            }

            IReadOnlyList<IReadOnlyDictionary<string, object?>> data1;
            try
            {
                data1 = source.Query(SqlTemplates.Data1Top(100_000));
            }
            catch (Exception ex) when (ex is LacerteSDKError || ex is InvalidOperationException || ex is System.Data.Common.DbException || ex is AggregateException)
            {
                stderr.WriteLine("FAIL: the client list (DATA1) of " + folder + " could not be read: " + FirstLine(ex.Message));
                return 1;
            }

            var started = DateTime.UtcNow;
            stdout.WriteLine($"Line usage, module {module}, TY{year}, {folder}");
            stdout.WriteLine("Counts only: no amounts, descriptions, names or client numbers are printed.");
            var result = Count(data1, module, limit, includeTest, entries,
                client => source.Query(SqlTemplates.DetailAll(client)),
                (done, of) => { if (done % 25 == 0 || done == of) stdout.WriteLine($"  read {done} of {of} clients"); });
            var seconds = (DateTime.UtcNow - started).TotalSeconds;

            stdout.WriteLine();
            stdout.WriteLine($"Clients: {result.ClientsRead} read" +
                (result.ClientsUnreadable > 0 ? $", {result.ClientsUnreadable} without a readable detail file" : string.Empty) +
                (result.TestClientsLeftOut > 0 ? $", {result.TestClientsLeftOut} ZZTEST client(s) left out" : string.Empty) +
                $" ({result.ClientsListed} in DATA1; {seconds.ToString("0", CultureInfo.InvariantCulture)} s).");
            stdout.WriteLine();
            stdout.WriteLine("Detail lines with a value on returns (Series:Code), most used first. 'typed' and 'calculated' count clients by ImportSrc:");
            stdout.WriteLine("  Series:Code   clients  typed  calculated  mapped");
            foreach (var l in result.Detail.Take(top))
            {
                stdout.WriteLine($"  {l.Line,-12} {l.Clients,8} {l.Typed,6} {l.Calculated,11}  {(l.Mapped == 0 ? "-" : l.Mapped == 1 ? "yes" : "yes (" + l.Mapped + " entries)")}");
            }
            if (result.Detail.Count > top) stdout.WriteLine($"  ... {result.Detail.Count - top} more (see --out).");
            stdout.WriteLine();
            stdout.WriteLine("Client-table (DATA1) columns with a value, most used first. These can include values Lacerte fills in by itself:");
            stdout.WriteLine("  Column        clients  mapped");
            foreach (var l in result.Columns.Take(top))
            {
                stdout.WriteLine($"  {l.Line,-12} {l.Clients,8}  {(l.Mapped == 0 ? "-" : l.Mapped == 1 ? "yes" : "yes (" + l.Mapped + " entries)")}");
            }
            if (result.Columns.Count > top) stdout.WriteLine($"  ... {result.Columns.Count - top} more (see --out).");
            stdout.WriteLine();
            stdout.WriteLine("Coverage (the roadmap's Phase B exit is 90% of the input lines on last year's returns):");
            stdout.WriteLine($"  typed detail lines: {result.TypedPairsMapped} of {result.TypedPairs} ({Percent(result.TypedPairsMapped, result.TypedPairs)}) are at a mapped Series:Code;");
            stdout.WriteLine($"  DATA1 columns with a value: {result.ColumnPairsMapped} of {result.ColumnPairs} ({Percent(result.ColumnPairsMapped, result.ColumnPairs)}) are mapped.");

            if (!string.IsNullOrWhiteSpace(outPath))
            {
                var full = Path.GetFullPath(outPath);
                var dir = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var json = JsonSerializer.Serialize(new
                {
                    format = "lacerte-mcp/line-usage/2",
                    module = module.ToString(),
                    taxYear = year,
                    takenAtUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                    result,
                }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                File.WriteAllText(full, json, new UTF8Encoding(false));
                stdout.WriteLine();
                stdout.WriteLine("# Wrote " + full + " (counts only).");
            }
            return 0;
        }

        internal static string Percent(int part, int whole)
            => whole == 0 ? "n/a" : ((double)part / whole * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%";

        /// <summary>The counting, without the database (testable).</summary>
        public static Result Count(IReadOnlyList<IReadOnlyDictionary<string, object?>> data1, char module, int? limit, bool includeTest,
            IReadOnlyList<FieldDictionaryEntry> entries,
            Func<string, IReadOnlyList<IReadOnlyDictionary<string, object?>>> readDetail,
            Action<int, int>? progress = null)
        {
            var result = new Result { ClientsListed = data1.Count };
            var detailMapped = new Dictionary<(int, int), int>();
            var columnMapped = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in entries ?? Array.Empty<FieldDictionaryEntry>())
            {
                if (e.Series.HasValue && e.Code.HasValue)
                {
                    detailMapped.TryGetValue((e.Series.Value, e.Code.Value), out var n);
                    detailMapped[(e.Series.Value, e.Code.Value)] = n + 1;
                }
                else if (e.Table == 1 && !string.IsNullOrEmpty(e.Field))
                {
                    columnMapped.TryGetValue(e.Field!, out var n);
                    columnMapped[e.Field!] = n + 1;
                }
            }

            var clients = new List<(string Number, IReadOnlyDictionary<string, object?> Row)>();
            foreach (var row in data1)
            {
                var number = Text(Get(row, "C1_0")).Trim().ToUpperInvariant();
                if (number.Length == 0) continue;
                if (!includeTest && number.StartsWith("ZZTEST", StringComparison.Ordinal))
                {
                    result.TestClientsLeftOut++;
                    continue;
                }
                clients.Add((number, row));
            }
            if (limit.HasValue && clients.Count > limit.Value) clients = clients.Take(limit.Value).ToList();

            var detail = new Dictionary<(int, int), LineCount>();
            var columns = new Dictionary<string, LineCount>(StringComparer.OrdinalIgnoreCase);
            var done = 0;
            foreach (var (number, row) in clients)
            {
                foreach (var kv in row)
                {
                    if (string.Equals(kv.Key, "C1_0", StringComparison.OrdinalIgnoreCase)) continue;
                    if (MapDiff.SetByLacerte(module, 1, kv.Key) != null) continue;
                    if (IsBlank(kv.Value)) continue;
                    if (!columns.TryGetValue(kv.Key, out var c))
                    {
                        columns[kv.Key] = c = new LineCount { Line = kv.Key, Column = kv.Key };
                        if (columnMapped.TryGetValue(kv.Key, out var n)) c.Mapped = n;
                    }
                    c.Clients++;
                }

                IReadOnlyList<IReadOnlyDictionary<string, object?>>? rows = null;
                try
                {
                    rows = readDetail(number);
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    result.ClientsUnreadable++;
                }
                if (rows != null)
                {
                    result.ClientsRead++;
                    var seen = new Dictionary<(int, int), (bool Typed, bool Calculated)>();
                    foreach (var d in rows)
                    {
                        if (!int.TryParse(Text(Get(d, "Series")).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var series)) continue;
                        if (!long.TryParse(Text(Get(d, "Code")).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code64)) continue;
                        // Round 20: all of Series 95 is Lacerte's own in Individual; in another
                        // module a Series can be another form, so only the counter and checksum rows go.
                        if ((series == 95 && module == 'I') || MapDiff.BookkeepingRows.Any(b => b.Series == series && b.Code == code64)) continue;
                        if (code64 > int.MaxValue || code64 < int.MinValue) continue;
                        if (IsBlank(Get(d, "Amount")) && Text(Get(d, "Description")).Trim().Length == 0) continue;
                        var entry = DetailRowWriter.EntryOf(Text(Get(d, "ImportSrc")));
                        var key = (series, (int)code64);
                        seen.TryGetValue(key, out var s);
                        seen[key] = (s.Typed || entry == DetailRowWriter.EntryTyped, s.Calculated || entry == DetailRowWriter.EntryCalculated);
                    }
                    foreach (var kv in seen)
                    {
                        if (!detail.TryGetValue(kv.Key, out var c))
                        {
                            detail[kv.Key] = c = new LineCount
                            {
                                Line = kv.Key.Item1.ToString(CultureInfo.InvariantCulture) + ":" + kv.Key.Item2.ToString(CultureInfo.InvariantCulture),
                                Series = kv.Key.Item1,
                                Code = kv.Key.Item2,
                            };
                            if (detailMapped.TryGetValue(kv.Key, out var n)) c.Mapped = n;
                        }
                        c.Clients++;
                        if (kv.Value.Typed) c.Typed++;
                        if (kv.Value.Calculated) c.Calculated++;
                    }
                }
                done++;
                progress?.Invoke(done, clients.Count);
            }

            result.Detail = detail.Values.OrderByDescending(c => c.Clients).ThenBy(c => c.Series).ThenBy(c => c.Code).ToList();
            result.Columns = columns.Values.OrderByDescending(c => c.Clients).ThenBy(c => c.Line, StringComparer.OrdinalIgnoreCase).ToList();
            result.TypedPairs = result.Detail.Sum(c => c.Typed);
            result.TypedPairsMapped = result.Detail.Where(c => c.Mapped > 0).Sum(c => c.Typed);
            result.ColumnPairs = result.Columns.Sum(c => c.Clients);
            result.ColumnPairsMapped = result.Columns.Where(c => c.Mapped > 0).Sum(c => c.Clients);
            return result;
        }

        private static object? Get(IReadOnlyDictionary<string, object?> row, string column)
        {
            if (row.TryGetValue(column, out var v)) return v;
            foreach (var kv in row)
            {
                if (string.Equals(kv.Key, column, StringComparison.OrdinalIgnoreCase)) return kv.Value;
            }
            return null;
        }

        private static string Text(object? v) => v == null || v is DBNull ? string.Empty : Convert.ToString(v, CultureInfo.InvariantCulture) ?? string.Empty;

        /// <summary>Null, blank, or a number equal to zero.</summary>
        internal static bool IsBlank(object? v)
        {
            if (v == null || v is DBNull) return true;
            switch (v)
            {
                case decimal d: return d == 0m;
                case double x: return x == 0d;
                case float f: return f == 0f;
                case int i: return i == 0;
                case long l: return l == 0;
                case short s: return s == 0;
                case bool _: return false;
            }
            var t = Text(v).Trim();
            if (t.Length == 0) return true;
            return decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) && n == 0m;
        }

        private static string FirstLine(string s)
        {
            var i = s.IndexOfAny(new[] { '\r', '\n' });
            return i >= 0 ? s.Substring(0, i) : s;
        }
    }
}
