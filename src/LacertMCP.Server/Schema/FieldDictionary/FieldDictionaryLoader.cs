using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace LacertMCP.Server.Schema
{
    /// <summary>
    /// FP-3 — one verified mapping from a tax concept (e.g. "1120 gross
    /// receipts") to where Lacerte stores it: a DATA1–DATA4 column
    /// (<c>kind = "field"</c>) or a detail-file Series/Code
    /// (<c>kind = "detail"</c>). Entries are only ever added after the mapping
    /// was observed on a real Lacerte install (<c>lacerte-mcp map-diff</c>);
    /// see <c>Schema/FieldDictionary/README.md</c>.
    /// </summary>
    public sealed class FieldDictionaryEntry
    {
        public FieldDictionaryEntry(
            string id, string concept, string form, string? line, string kind,
            int? table, string? field, int? series, int? code, int? prefix, int? suffix,
            bool needsSubclient, bool needsState, string dataType, string? notes,
            IReadOnlyList<int>? taxYears, string verifiedOn, string source,
            string? screen = null, string? label = null, int? maxLength = null)
        {
            Id = id;
            Concept = concept;
            Form = form;
            Line = line;
            Kind = kind;
            Table = table;
            Field = field;
            Series = series;
            Code = code;
            Prefix = prefix;
            Suffix = suffix;
            NeedsSubclient = needsSubclient;
            NeedsState = needsState;
            DataType = dataType;
            Notes = notes;
            TaxYears = taxYears ?? Array.Empty<int>();
            VerifiedOn = verifiedOn;
            Source = source;
            Screen = screen;
            Label = label;
            MaxLength = maxLength;
            // Round 19: computed once. Parse, record and the update merge compare
            // it for every entry, and a Phase B file holds about 13,000 of them.
            TargetKey = BuildTargetKey();
        }

        /// <summary>Stable identifier, e.g. <c>1120.gross_receipts</c>.</summary>
        public string Id { get; }
        /// <summary>Plain-English concept.</summary>
        public string Concept { get; }
        /// <summary>IRS / state form, e.g. <c>1120</c>.</summary>
        public string Form { get; }
        /// <summary>Form line or box (optional).</summary>
        public string? Line { get; }
        /// <summary><c>field</c> or <c>detail</c>.</summary>
        public string Kind { get; }
        /// <summary>kind=field: DATA table 1..4.</summary>
        public int? Table { get; }
        /// <summary>kind=field: column name, upper case (e.g. <c>C1_37</c>).</summary>
        public string? Field { get; }
        /// <summary>kind=detail: Series (Lacerte input screen).</summary>
        public int? Series { get; }
        /// <summary>kind=detail: Code (input field on the screen).</summary>
        public int? Code { get; }
        /// <summary>
        /// kind=detail: the Prefix the entry is limited to (optional). In Lacerte the
        /// Prefix is the form's instance number (W-2 #1 is Prefix 1, a second W-2 is
        /// Prefix 2), so an entry without one applies to every instance; round 9:
        /// <c>map-diff record</c> no longer stores it.
        /// </summary>
        public int? Prefix { get; }
        /// <summary>kind=detail: observed Suffix (optional).</summary>
        public int? Suffix { get; }
        public bool NeedsSubclient { get; }
        public bool NeedsState { get; }
        /// <summary>One of <see cref="FieldDictionaryLoader.DataTypes"/>.</summary>
        public string DataType { get; }
        public string? Notes { get; }
        /// <summary>Tax years the mapping was verified for; empty = every year.</summary>
        public IReadOnlyList<int> TaxYears { get; }
        /// <summary>e.g. <c>TY2024 on LACERTE-PC, 2026-11-20</c>.</summary>
        public string VerifiedOn { get; }
        /// <summary><c>map-diff</c> or <c>manual</c>.</summary>
        public string Source { get; }
        /// <summary>Round 6 — the Lacerte input screen the value was entered on (e.g. <c>1 - Client Information</c>).</summary>
        public string? Screen { get; }
        /// <summary>Round 6 — the field's label on that screen, as Lacerte shows it.</summary>
        public string? Label { get; }
        /// <summary>Round 6 — the most characters the field holds (its width from the data driver), when known.</summary>
        public int? MaxLength { get; }
        /// <summary>Round 6 — both <see cref="Screen"/> and <see cref="Label"/> are recorded.</summary>
        public bool HasLabel => !string.IsNullOrWhiteSpace(Screen) && !string.IsNullOrWhiteSpace(Label);

        public bool IsField => string.Equals(Kind, FieldDictionaryLoader.KindField, StringComparison.Ordinal);

        /// <summary>True when the entry applies to <paramref name="taxYear"/> (null = any year).</summary>
        public bool AppliesToYear(int? taxYear)
            => taxYear == null || TaxYears.Count == 0 || TaxYears.Contains(taxYear.Value);

        /// <summary>
        /// The storage target the entry points at — two entries with the same
        /// target and overlapping years are a conflict.
        /// </summary>
        /// <summary>
        /// Round 9 — this entry without its Prefix: the same field on every instance
        /// of the form. Returns this entry when it has none.
        /// </summary>
        public FieldDictionaryEntry WithoutPrefix()
            => !Prefix.HasValue ? this : new FieldDictionaryEntry(Id, Concept, Form, Line, Kind,
                Table, Field, Series, Code, null, Suffix, NeedsSubclient, NeedsState, DataType, Notes,
                TaxYears, VerifiedOn, Source, Screen, Label, MaxLength);

        /// <summary>
        /// Round 9 — true when <paramref name="other"/> is this detail entry limited
        /// to one Prefix (same Series, Code and Suffix), i.e. this entry is the same
        /// mapping for every instance of the form.
        /// </summary>
        public bool IsUnpinnedFormOf(FieldDictionaryEntry other)
            => !IsField && !other.IsField && !Prefix.HasValue && other.Prefix.HasValue
               && Series == other.Series && Code == other.Code && Suffix == other.Suffix;

        public string TargetKey { get; }

        private string BuildTargetKey() => IsField
            ? "field|" + (Table.HasValue ? Table.Value.ToString(CultureInfo.InvariantCulture) : "-") + "|" + Field
            : "detail|" + (Series.HasValue ? Series.Value.ToString(CultureInfo.InvariantCulture) : "-")
              + "|" + (Code.HasValue ? Code.Value.ToString(CultureInfo.InvariantCulture) : "-")
              + "|" + (Prefix.HasValue ? Prefix.Value.ToString(CultureInfo.InvariantCulture) : "-")
              + "|" + (Suffix.HasValue ? Suffix.Value.ToString(CultureInfo.InvariantCulture) : "-");

        /// <summary>
        /// Round 19 — the detail row without its Prefix (Series, Code, Suffix): the key
        /// <see cref="FieldDictionaryLoader.UnpinRecordedInstances"/> groups by. Null for a field entry.
        /// </summary>
        internal string? RowKeyWithoutPrefix => IsField
            ? null
            : (Series.HasValue ? Series.Value.ToString(CultureInfo.InvariantCulture) : "-")
              + "|" + (Code.HasValue ? Code.Value.ToString(CultureInfo.InvariantCulture) : "-")
              + "|" + (Suffix.HasValue ? Suffix.Value.ToString(CultureInfo.InvariantCulture) : "-");

        /// <summary>Human-readable target, e.g. <c>DATA1 C1_37</c> or <c>detail Series 11 Code 1</c>.</summary>
        public string DescribeTarget()
        {
            if (IsField) return "DATA" + Table + " " + Field;
            var sb = new StringBuilder("detail Series " + Series + " Code " + Code);
            if (Prefix.HasValue) sb.Append(" Prefix " + Prefix);
            if (Suffix.HasValue) sb.Append(" Suffix " + Suffix);
            return sb.ToString();
        }

        /// <summary>
        /// Ordered camelCase projection (absent optionals omitted) — the shape
        /// both the on-disk file and the <c>lacerte_field_dictionary</c> tool use.
        /// </summary>
        public IReadOnlyList<KeyValuePair<string, object?>> ToOrderedProperties()
        {
            var p = new List<KeyValuePair<string, object?>>
            {
                new KeyValuePair<string, object?>("id", Id),
                new KeyValuePair<string, object?>("concept", Concept),
                new KeyValuePair<string, object?>("form", Form),
            };
            if (Line != null) p.Add(new KeyValuePair<string, object?>("line", Line));
            p.Add(new KeyValuePair<string, object?>("kind", Kind));
            if (IsField)
            {
                p.Add(new KeyValuePair<string, object?>("table", Table));
                p.Add(new KeyValuePair<string, object?>("field", Field));
            }
            else
            {
                p.Add(new KeyValuePair<string, object?>("series", Series));
                p.Add(new KeyValuePair<string, object?>("code", Code));
                if (Prefix.HasValue) p.Add(new KeyValuePair<string, object?>("prefix", Prefix));
                if (Suffix.HasValue) p.Add(new KeyValuePair<string, object?>("suffix", Suffix));
            }
            p.Add(new KeyValuePair<string, object?>("needsSubclient", NeedsSubclient));
            p.Add(new KeyValuePair<string, object?>("needsState", NeedsState));
            p.Add(new KeyValuePair<string, object?>("dataType", DataType));
            if (MaxLength.HasValue) p.Add(new KeyValuePair<string, object?>("maxLength", MaxLength));
            if (Screen != null) p.Add(new KeyValuePair<string, object?>("screen", Screen));
            if (Label != null) p.Add(new KeyValuePair<string, object?>("label", Label));
            if (Notes != null) p.Add(new KeyValuePair<string, object?>("notes", Notes));
            if (TaxYears.Count > 0) p.Add(new KeyValuePair<string, object?>("taxYears", TaxYears.ToArray()));
            p.Add(new KeyValuePair<string, object?>("verifiedOn", VerifiedOn));
            p.Add(new KeyValuePair<string, object?>("source", Source));
            return p;
        }

        /// <summary>The ordered projection as a dictionary (for tool envelopes).</summary>
        public Dictionary<string, object?> ToDictionary()
        {
            var d = new Dictionary<string, object?>();
            foreach (var kv in ToOrderedProperties()) d[kv.Key] = kv.Value;
            return d;
        }
    }

    /// <summary>One module's parsed dictionary file.</summary>
    public sealed class FieldDictionaryFile
    {
        public FieldDictionaryFile(char module, IReadOnlyList<FieldDictionaryEntry> entries, IReadOnlyList<string>? unpinnedOnLoad = null,
            IReadOnlyList<FieldDictionaryEntry>? asWritten = null, IReadOnlyList<FieldDictionaryEntry>? markers = null)
        {
            Module = module;
            Entries = entries;
            UnpinnedOnLoad = unpinnedOnLoad ?? Array.Empty<string>();
            AsWritten = asWritten ?? entries;
            Markers = markers ?? Array.Empty<FieldDictionaryEntry>();
        }

        public char Module { get; }
        public IReadOnlyList<FieldDictionaryEntry> Entries { get; }

        /// <summary>
        /// Round 10 — map-diff detail entries the file lists with a Prefix, read as
        /// applying to every instance ("1040.w2.wages (was Prefix 1)"); see
        /// <see cref="FieldDictionaryLoader.Parse"/>.
        /// </summary>
        public IReadOnlyList<string> UnpinnedOnLoad { get; }

        /// <summary>The entries exactly as the file lists them (Prefixes included).</summary>
        public IReadOnlyList<FieldDictionaryEntry> AsWritten { get; }

        /// <summary>
        /// Round 25 — the fingerprint: made-up entries that show where a copied dictionary
        /// came from. They are never in <see cref="Entries"/>, so no lookup, count, tool or
        /// write check sees them. Only an encrypted file can say which entries they are.
        /// </summary>
        public IReadOnlyList<FieldDictionaryEntry> Markers { get; }

        /// <summary>Round 25 — how the file is kept on disk.</summary>
        public DictionaryProtection Protection { get; internal set; }
    }

    /// <summary>Cached result of loading one module's dictionary from disk.</summary>
    public sealed class FieldDictionaryLoadResult
    {
        public FieldDictionaryLoadResult(char module, string path, bool fileExists,
            IReadOnlyList<FieldDictionaryEntry> entries, string? error, DictionaryProtection protection = DictionaryProtection.None, int markerCount = 0)
        {
            Module = module;
            Path = path;
            FileExists = fileExists;
            Entries = entries;
            Error = error;
            Protection = protection;
            MarkerCount = markerCount;
            var index = new Dictionary<string, List<FieldDictionaryEntry>>(StringComparer.Ordinal);
            foreach (var e in entries)
            {
                if (!e.IsField) continue;
                var key = FieldDictionaryLoader.FieldIndexKey(e.Table!.Value, e.Field!);
                if (!index.TryGetValue(key, out var list)) index[key] = list = new List<FieldDictionaryEntry>();
                list.Add(e);
            }
            FieldIndex = index;
        }

        public char Module { get; }
        public string Path { get; }
        public bool FileExists { get; }

        /// <summary>Entries in file order; empty when the file is missing or invalid.</summary>
        public IReadOnlyList<FieldDictionaryEntry> Entries { get; }

        /// <summary>Non-null when the file exists but failed validation (entries are then empty — fail-closed).</summary>
        public string? Error { get; }
        /// <summary>The file is there but couldn't be opened just now; the result isn't kept.</summary>
        internal bool CouldNotRead { get; set; }

        /// <summary>Round 25 — how the file is kept on disk.</summary>
        public DictionaryProtection Protection { get; }

        /// <summary>Round 25 — fingerprint entries in the file, none of them in <see cref="Entries"/>.</summary>
        public int MarkerCount { get; }

        internal IReadOnlyDictionary<string, List<FieldDictionaryEntry>> FieldIndex { get; }
    }

    /// <summary>
    /// FP-3 — strict, cached loader for <c>Schema/FieldDictionary/&lt;module&gt;.json</c>.
    ///
    /// <para>
    /// The dictionary is safety-relevant: <see cref="FieldAccessMapLoader"/>
    /// consults it to decide whether the SDK range rules may grant access to a
    /// field that has no literal access-map entry (FP-1a). So parsing is
    /// strict — unknown properties, unknown <c>kind</c> / <c>dataType</c> /
    /// <c>source</c>, missing required properties, a module mismatch,
    /// duplicate ids, or two entries pointing at the same target for
    /// overlapping years all reject the WHOLE file. A rejected or missing file
    /// loads as zero entries (fail-closed: no range-rule fallback for that
    /// module), and the error is kept on <see cref="FieldDictionaryLoadResult.Error"/>
    /// so <c>lacerte_field_dictionary</c> can surface it.
    /// </para>
    ///
    /// <para>
    /// Files live next to the access map (<c>{assemblyDir}/Schema/FieldDictionary</c>,
    /// a sibling of the folder <see cref="FieldAccessMapLoader.GetSchemaRoot"/>
    /// resolves) and are copied to the build output by the server csproj, or in the
    /// folder the operator named (<see cref="FieldDictionaryLocation"/>). On an install
    /// they are encrypted (<see cref="FieldDictionaryStore"/>); plain ones load too.
    /// Caching mirrors <see cref="FieldAccessMapLoader"/>: one immutable
    /// snapshot swapped atomically by <see cref="ReloadCaches"/> (which
    /// <see cref="FieldAccessMapLoader.ReloadCaches"/> also calls, so
    /// <c>lacerte_reload_schema</c> picks up a newly recorded mapping).
    /// </para>
    /// </summary>
    public static class FieldDictionaryLoader
    {
        public const string KindField = "field";
        public const string KindDetail = "detail";
        public const string SourceMapDiff = "map-diff";
        public const string SourceManual = "manual";

        public static readonly IReadOnlyList<string> Kinds = new[] { KindField, KindDetail };
        /// <summary>
        /// The data types an entry may have. Round 19 added <c>decimal</c>: a number with
        /// decimals that is not money (an exchange rate, a rate or fraction Lacerte stores
        /// as 0.01234), stored as typed. <c>percent</c> is a percentage in the points
        /// Lacerte stores (23 for 23%); where Lacerte stores a fraction, use <c>decimal</c>
        /// and say so in the notes.
        /// </summary>
        public static readonly IReadOnlyList<string> DataTypes = new[] { "amount", "text", "date", "bool", "integer", "percent", "decimal" };

        /// <summary>Round 19 — data types whose value must be a number (checked before a field write).</summary>
        public static bool IsNumeric(string? dataType)
            => dataType == "amount" || dataType == "percent" || dataType == "integer" || dataType == "decimal";
        public static readonly IReadOnlyList<string> Sources = new[] { SourceMapDiff, SourceManual };

        /// <summary>Folder name under <c>Schema/</c>.</summary>
        public const string FolderName = "FieldDictionary";

        private static readonly Regex IdPattern = new Regex(
            "^[A-Za-z0-9][A-Za-z0-9_.\\-]{0,127}\\z", RegexOptions.CultureInvariant);

        // C{table}_{n} or C{table}_G{n}, tables 1..4 only (the dictionary maps
        // input fields; DATA5-7 are status / display / forms tables).
        private static readonly Regex FieldPattern = new Regex(
            "^C([1-4])_(G?)(0|[1-9][0-9]{0,4})\\z", RegexOptions.CultureInvariant);

        private static readonly HashSet<string> CommonProps = new HashSet<string>(StringComparer.Ordinal)
        {
            "id", "concept", "form", "line", "kind", "needsSubclient", "needsState",
            "dataType", "notes", "taxYears", "verifiedOn", "source",
            // Round 6: where the field shows in Lacerte, and its width.
            "screen", "label", "maxLength",
        };
        private static readonly HashSet<string> FieldProps = new HashSet<string>(StringComparer.Ordinal) { "table", "field" };
        private static readonly HashSet<string> DetailProps = new HashSet<string>(StringComparer.Ordinal) { "series", "code", "prefix", "suffix" };

        // ---- cache -------------------------------------------------------------------

        private sealed class DictionarySnapshot
        {
            public ConcurrentDictionary<string, FieldDictionaryLoadResult> Modules { get; }
                // Ordinal: module chars are uppercase everywhere else (the access
                // map's caches are case-sensitive); 'i' must not alias 'I'.
                = new ConcurrentDictionary<string, FieldDictionaryLoadResult>(StringComparer.Ordinal);

            // The shipped folder, resolved once per generation: resolving it
            // probes the disk, and FieldAccessMapLoader asks the dictionary on
            // every lookup that has no literal access-map entry.
            public Lazy<string> DefaultRoot { get; } = new Lazy<string>(ResolveDefaultRoot, LazyThreadSafetyMode.ExecutionAndPublication);
        }

        private static DictionarySnapshot _snapshot = new DictionarySnapshot();

        /// <summary>
        /// Test seam: when set (per async flow), the dictionary is read from this
        /// folder instead of the shipped one. The cache is keyed by folder, so a
        /// test's temp dictionary never leaks into another flow's lookups.
        /// </summary>
        internal static readonly AsyncLocal<string?> RootOverrideForTests = new AsyncLocal<string?>();

        /// <summary>Absolute path of the dictionary folder the loader reads.</summary>
        public static string GetRoot() => RootFor(Volatile.Read(ref _snapshot));

        private static string RootFor(DictionarySnapshot snap)
        {
            var overridden = RootOverrideForTests.Value;
            return !string.IsNullOrEmpty(overridden) ? overridden! : snap.DefaultRoot.Value;
        }

        private static string ResolveDefaultRoot()
        {
            return FieldDictionaryLocation.For(FieldAccessMapLoader.GetSchemaRoot(), Environment.GetEnvironmentVariable);
        }

        /// <summary>Path of one module's dictionary file under <paramref name="root"/>, or null for an unknown module.</summary>
        public static string? FilePathFor(char module, string root)
        {
            var basename = Modules.FileBasenameFor(module);
            return basename == null ? null : Path.Combine(root, basename + ".json");
        }

        /// <summary>Loads (or returns the cached) dictionary for <paramref name="module"/>.</summary>
        public static FieldDictionaryLoadResult Load(char module)
        {
            var snap = Volatile.Read(ref _snapshot);
            var root = RootFor(snap);
            var loaded = snap.Modules.GetOrAdd(root + "|" + module, _ => LoadFromDisk(module, root));
            // A file another program held is read again next time, not taken as empty until a reload.
            if (loaded.CouldNotRead) snap.Modules.TryRemove(root + "|" + module, out _);
            return loaded;
        }

        /// <summary>All entries for the module (empty when missing or invalid).</summary>
        public static IReadOnlyList<FieldDictionaryEntry> GetEntries(char module) => Load(module).Entries;

        /// <summary>
        /// The kind=field entry for this exact (table, field) that applies to
        /// <paramref name="taxYear"/>, or null. Field matching is case-insensitive.
        /// </summary>
        public static FieldDictionaryEntry? FindFieldEntry(char module, int table, string field, int taxYear)
        {
            if (string.IsNullOrEmpty(field)) return null;
            var loaded = Load(module);
            if (loaded.FieldIndex.Count == 0) return null;
            if (!loaded.FieldIndex.TryGetValue(FieldIndexKey(table, field.ToUpperInvariant()), out var list)) return null;
            foreach (var e in list)
            {
                if (e.AppliesToYear(taxYear)) return e;
            }
            return null;
        }

        /// <summary>
        /// Every kind=field entry for (module, table) that applies to
        /// <paramref name="taxYear"/>. Used to list dictionary-gated fields in
        /// the access-map catalog.
        /// </summary>
        public static IEnumerable<FieldDictionaryEntry> GetFieldEntries(char module, int table, int taxYear)
            => Load(module).Entries.Where(e => e.IsField && e.Table == table && e.AppliesToYear(taxYear));

        /// <summary>Forget every cached dictionary. Returns how many module entries were evicted.</summary>
        public static int ReloadCaches()
        {
            var prior = Interlocked.Exchange(ref _snapshot, new DictionarySnapshot());
            return prior.Modules.Count;
        }

        internal static string FieldIndexKey(int table, string upperField)
            => table.ToString(CultureInfo.InvariantCulture) + "|" + upperField;

        internal static FieldDictionaryLoadResult LoadFromDisk(char module, string root)
        {
            var path = FilePathFor(module, root);
            if (path == null)
            {
                return new FieldDictionaryLoadResult(module, string.Empty, false, Array.Empty<FieldDictionaryEntry>(), null);
            }
            if (!FieldDictionaryStore.Exists(path))
            {
                // Round 25: a named folder can be on a drive that isn't connected. Say so;
                // "no mappings yet" would send people to record them again.
                return new FieldDictionaryLoadResult(module, path, false, Array.Empty<FieldDictionaryEntry>(),
                    Directory.Exists(root) ? null : "the dictionary folder " + root + " can't be reached.");
            }
            try
            {
                var parsed = ReadFile(path, module);
                return new FieldDictionaryLoadResult(module, path, true, parsed.Entries, null, parsed.Protection, parsed.Markers.Count);
            }
            catch (JsonException ex)
            {
                // Fail closed: an invalid dictionary grants nothing.
                return new FieldDictionaryLoadResult(module, path, true, Array.Empty<FieldDictionaryEntry>(), ex.Message);
            }
            catch (IOException ex)
            {
                return new FieldDictionaryLoadResult(module, path, true, Array.Empty<FieldDictionaryEntry>(), ex.Message) { CouldNotRead = true };
            }
            catch (UnauthorizedAccessException ex)
            {
                return new FieldDictionaryLoadResult(module, path, true, Array.Empty<FieldDictionaryEntry>(), ex.Message) { CouldNotRead = true };
            }
        }

        // ---- validation (the ONE parse path) -------------------------------------------

        /// <summary>
        /// Validates a dictionary file exactly as the loader reads it. Returns the
        /// parsed file, or null with <paramref name="error"/> set.
        /// </summary>
        public static FieldDictionaryFile? ValidateFile(string path, char? expectedModule, out string? error)
            => ValidateFile(path, expectedModule, out error, out _);

        /// <param name="path">The file.</param>
        /// <param name="expectedModule">The module it must be for.</param>
        /// <param name="error">Why it can't be used.</param>
        /// <param name="locked">Round 25 — true when it is encrypted and can't be decrypted here: nothing says it is damaged.</param>
        public static FieldDictionaryFile? ValidateFile(string path, char? expectedModule, out string? error, out bool locked)
        {
            error = null;
            locked = false;
            try
            {
                return ReadFile(path, expectedModule);
            }
            catch (JsonException ex) { error = ex.Message; locked = ex is DictionaryLockedException; return null; }
            catch (IOException ex) { error = ex.Message; return null; }
            catch (UnauthorizedAccessException ex) { error = ex.Message; return null; }
        }

        /// <summary>Round 25 — reads one file, plain or encrypted, through <see cref="Parse(string, char?)"/>.</summary>
        internal static FieldDictionaryFile ReadFile(string path, char? expectedModule)
        {
            var text = FieldDictionaryStore.ReadText(path, out var protection);
            var file = Parse(text, expectedModule, protection != DictionaryProtection.None, null);
            file.Protection = protection;
            return file;
        }

        /// <summary>
        /// Strict parse. Throws <see cref="JsonException"/> for anything the
        /// loader must reject (see the class summary).
        /// </summary>
        public static FieldDictionaryFile Parse(string json, char? expectedModule) => Parse(json, expectedModule, false, null);

        /// <param name="json">The dictionary's text.</param>
        /// <param name="expectedModule">The module it must be for.</param>
        /// <param name="fromEncryptedFile">Round 25 — the text was encrypted: only there may <c>markers</c> name the fingerprint entries.</param>
        /// <param name="knownMarkers">Round 25 — for a plain copy made on this PC: the fingerprint ids this PC knows.</param>
        public static FieldDictionaryFile Parse(string json, char? expectedModule, bool fromEncryptedFile, ISet<string>? knownMarkers)
        {
            if (json == null) throw new JsonException("dictionary text is null.");
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
            }
            catch (JsonException ex)
            {
                throw new JsonException("not valid JSON: " + ex.Message, ex);
            }
            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) throw new JsonException("the root must be an object { \"module\": ..., \"entries\": [...] }.");
                var rootProps = ReadProperties(root, "root");
                foreach (var name in rootProps.Keys)
                {
                    if (name != "module" && name != "entries" && name != MarkersProp && name != MarkersIncludedProp) throw new JsonException($"root: unknown property '{name}'.");
                }
                var markerIds = ReadMarkerIds(rootProps, fromEncryptedFile, knownMarkers, out var markersIncluded);

                if (!rootProps.TryGetValue("module", out var moduleEl) || moduleEl.ValueKind != JsonValueKind.String)
                    throw new JsonException("root: 'module' (a single module character) is required.");
                var moduleStr = moduleEl.GetString() ?? string.Empty;
                if (moduleStr.Length != 1 || Modules.GetByChar(moduleStr[0]) == null)
                    throw new JsonException($"root: 'module' must be one of {string.Join("/", Modules.All.Select(m => m.Char))} (got '{moduleStr}').");
                var module = moduleStr[0];
                if (expectedModule.HasValue && expectedModule.Value != module)
                    throw new JsonException($"root: 'module' is '{module}' but this file belongs to module '{expectedModule.Value}'.");

                if (!rootProps.TryGetValue("entries", out var entriesEl) || entriesEl.ValueKind != JsonValueKind.Array)
                    throw new JsonException("root: 'entries' (an array) is required.");

                var entries = new List<FieldDictionaryEntry>();
                var markers = new List<FieldDictionaryEntry>();
                var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                // Round 19: by target, so the check is linear (a nested scan took
                // 44 s on 13,000 entries, and `record` parses the file twice).
                var byTarget = new Dictionary<string, List<FieldDictionaryEntry>>(StringComparer.Ordinal);
                int index = 0;
                foreach (var el in entriesEl.EnumerateArray())
                {
                    var entry = ParseEntry(el, index);
                    if (!ids.Add(entry.Id)) throw new JsonException($"entries[{index}]: duplicate id '{entry.Id}'.");
                    if (markerIds != null && markerIds.Contains(entry.Id))
                    {
                        markers.Add(entry);
                        index++;
                        continue;
                    }
                    if (!byTarget.TryGetValue(entry.TargetKey, out var sameTarget))
                    {
                        byTarget[entry.TargetKey] = sameTarget = new List<FieldDictionaryEntry>(1);
                    }
                    foreach (var other in sameTarget)
                    {
                        if (YearsOverlap(other, entry))
                        {
                            throw new JsonException(
                                $"entries[{index}] ('{entry.Id}'): same target ({entry.DescribeTarget()}) as '{other.Id}' for overlapping tax years.");
                        }
                    }
                    sameTarget.Add(entry);
                    entries.Add(entry);
                    index++;
                }
                // An entry nobody can tell from a real one would be written to a return.
                if (markersIncluded >= 0 && markers.Count != markersIncluded)
                {
                    throw new JsonException(fromEncryptedFile
                        ? $"root: '{MarkersProp}' names {markersIncluded} fingerprint entries but the file holds {markers.Count} of them."
                        : $"it is an exported copy with {markersIncluded} made-up fingerprint entries mixed in, and only the PC it was exported on can tell which they are, so it can't be used. " +
                          "To move a dictionary to another PC, use the password-protected copy `lacerte-mcp dictionary export` makes: it carries the list.");
                }
                var unpinned = new List<string>();
                return new FieldDictionaryFile(module, UnpinRecordedInstances(entries, unpinned), unpinned, entries, markers);
            }
        }

        /// <summary>In an encrypted file: the ids of its fingerprint entries.</summary>
        private const string MarkersProp = "markers";

        /// <summary>In a plain copy: how many fingerprint entries are in it, not which.</summary>
        private const string MarkersIncludedProp = "markersIncluded";

        private static ISet<string>? ReadMarkerIds(Dictionary<string, JsonElement> root, bool fromEncryptedFile, ISet<string>? known, out int expected)
        {
            expected = 0;
            if (root.TryGetValue(MarkersIncludedProp, out var included))
            {
                if (included.ValueKind != JsonValueKind.Number || !included.TryGetInt32(out expected) || expected < 0)
                    throw new JsonException($"root: '{MarkersIncludedProp}' must be a number.");
                return known;
            }
            if (!root.TryGetValue(MarkersProp, out var list))
            {
                if (known != null) expected = -1;   // a copy made on this PC and edited: whichever are still in it
                return known;
            }
            if (!fromEncryptedFile) throw new JsonException($"root: unknown property '{MarkersProp}'.");
            if (list.ValueKind != JsonValueKind.Array || list.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String))
                throw new JsonException($"root: '{MarkersProp}' must be an array of entry ids.");
            var ids = new HashSet<string>(list.EnumerateArray().Select(x => x.GetString()!), StringComparer.OrdinalIgnoreCase);
            expected = ids.Count;
            return ids;
        }

        /// <summary>
        /// Round 10 — a detail entry `map-diff record` wrote before v0.2.19 kept the
        /// Prefix of the instance typed (W-2 #1), so the server refused a second W-2
        /// (9012). `update` runs the CLI already installed, so v0.2.19's fix in the
        /// update merge never ran on the first update to it. The Prefix is the
        /// form's instance number: a <c>map-diff</c> detail entry's Prefix is read as
        /// unset here, so every reader (server, record, update) sees the entry for
        /// every instance, whichever version wrote the file. It stays when another
        /// detail entry maps the same Series/Code/Suffix for overlapping years (the
        /// two would collide). A hand-written (<c>manual</c>) entry keeps its Prefix.
        /// </summary>
        internal static IReadOnlyList<FieldDictionaryEntry> UnpinRecordedInstances(IReadOnlyList<FieldDictionaryEntry> entries, List<string> unpinned)
        {
            var result = new List<FieldDictionaryEntry>(entries.Count);
            // Round 19: detail entries by Series/Code/Suffix, so the "shares its
            // row" check below doesn't scan the whole file for each entry.
            var byRow = new Dictionary<string, List<FieldDictionaryEntry>>(StringComparer.Ordinal);
            foreach (var x in entries)
            {
                var key = x.RowKeyWithoutPrefix;
                if (key == null) continue;
                if (!byRow.TryGetValue(key, out var list)) byRow[key] = list = new List<FieldDictionaryEntry>(1);
                list.Add(x);
            }
            foreach (var e in entries)
            {
                if (e.IsField || !e.Prefix.HasValue || !string.Equals(e.Source, SourceMapDiff, StringComparison.Ordinal))
                {
                    result.Add(e);
                    continue;
                }
                var shared = byRow[e.RowKeyWithoutPrefix!].Any(x => !ReferenceEquals(x, e) && YearsOverlap(x, e));
                if (shared)
                {
                    result.Add(e);
                    continue;
                }
                unpinned.Add(e.Id + " (was Prefix " + e.Prefix.Value.ToString(CultureInfo.InvariantCulture) + ")");
                result.Add(e.WithoutPrefix());
            }
            return result;
        }

        /// <summary>True when the two entries' tax-year scopes intersect (an empty list means every year).</summary>
        public static bool YearsOverlap(FieldDictionaryEntry a, FieldDictionaryEntry b)
        {
            if (a.TaxYears.Count == 0 || b.TaxYears.Count == 0) return true;
            return a.TaxYears.Intersect(b.TaxYears).Any();
        }

        private static Dictionary<string, JsonElement> ReadProperties(JsonElement obj, string where)
        {
            var props = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var p in obj.EnumerateObject())
            {
                if (props.ContainsKey(p.Name)) throw new JsonException($"{where}: duplicate property '{p.Name}'.");
                props[p.Name] = p.Value;
            }
            return props;
        }

        private static FieldDictionaryEntry ParseEntry(JsonElement el, int index)
        {
            var where = $"entries[{index}]";
            if (el.ValueKind != JsonValueKind.Object) throw new JsonException($"{where}: must be an object.");
            var props = ReadProperties(el, where);

            var id = RequiredString(props, "id", where);
            if (!IdPattern.IsMatch(id))
                throw new JsonException($"{where}: id '{id}' must be 1-128 chars of letters, digits, '.', '_' or '-' (e.g. 1120.gross_receipts).");
            where = $"entries[{index}] ('{id}')";

            var kind = RequiredString(props, "kind", where);
            if (!Kinds.Contains(kind, StringComparer.Ordinal))
                throw new JsonException($"{where}: unknown kind '{kind}' (expected {string.Join(" | ", Kinds)}).");
            var isField = kind == KindField;

            foreach (var name in props.Keys)
            {
                var allowed = CommonProps.Contains(name) || (isField ? FieldProps.Contains(name) : DetailProps.Contains(name));
                if (!allowed)
                {
                    var hint = (isField ? DetailProps : FieldProps).Contains(name) ? $" (not valid for kind={kind})" : string.Empty;
                    throw new JsonException($"{where}: unknown property '{name}'{hint}.");
                }
            }

            var concept = RequiredString(props, "concept", where);
            var form = RequiredString(props, "form", where);
            var line = OptionalString(props, "line", where);
            var notes = OptionalString(props, "notes", where);
            var dataType = RequiredString(props, "dataType", where);
            if (!DataTypes.Contains(dataType, StringComparer.Ordinal))
                throw new JsonException($"{where}: unknown dataType '{dataType}' (expected {string.Join(" | ", DataTypes)}).");
            var source = RequiredString(props, "source", where);
            if (!Sources.Contains(source, StringComparer.Ordinal))
                throw new JsonException($"{where}: unknown source '{source}' (expected {string.Join(" | ", Sources)}).");
            var verifiedOn = RequiredString(props, "verifiedOn", where);
            var needsSubclient = RequiredBool(props, "needsSubclient", where);
            var needsState = RequiredBool(props, "needsState", where);
            var taxYears = OptionalYears(props, where);
            var screen = OptionalString(props, "screen", where);
            var label = OptionalString(props, "label", where);
            var maxLength = OptionalInt(props, "maxLength", where);
            if (maxLength.HasValue && (maxLength.Value < 1 || maxLength.Value > 4000))
                throw new JsonException($"{where}: maxLength must be 1..4000 (got {maxLength}).");

            int? table = null, series = null, code = null, prefix = null, suffix = null;
            string? field = null;
            if (isField)
            {
                table = RequiredInt(props, "table", where);
                if (table < 1 || table > 4) throw new JsonException($"{where}: table must be 1..4 (got {table}).");
                field = RequiredString(props, "field", where);
                var m = FieldPattern.Match(field);
                if (!m.Success)
                    throw new JsonException($"{where}: field '{field}' must be an upper-case C{{table}}_{{n}} or C{{table}}_G{{n}} column of table 1..4.");
                if (m.Groups[1].Value != table.Value.ToString(CultureInfo.InvariantCulture))
                    throw new JsonException($"{where}: field '{field}' does not belong to table {table}.");
                var n = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                if (n == 0)
                    throw new JsonException($"{where}: field '{field}' is a key column (C{{t}}_0 is the client number; G0 does not exist).");
                // Consistency with the table: DATA2/DATA4 rows are per subclient,
                // DATA3/DATA4 rows are per state.
                var wantSub = table == 2 || table == 4;
                var wantState = table == 3 || table == 4;
                if (needsSubclient != wantSub)
                    throw new JsonException($"{where}: needsSubclient must be {(wantSub ? "true" : "false")} for a DATA{table} field.");
                if (needsState != wantState)
                    throw new JsonException($"{where}: needsState must be {(wantState ? "true" : "false")} for a DATA{table} field.");
            }
            else
            {
                series = RequiredInt(props, "series", where);
                code = RequiredInt(props, "code", where);
                prefix = OptionalInt(props, "prefix", where);
                suffix = OptionalInt(props, "suffix", where);
                if (series < 0) throw new JsonException($"{where}: series must be >= 0.");
                if (code < 0) throw new JsonException($"{where}: code must be >= 0.");
                if (prefix < 0) throw new JsonException($"{where}: prefix must be >= 0.");
                if (suffix < 0) throw new JsonException($"{where}: suffix must be >= 0.");
            }

            return new FieldDictionaryEntry(id, concept, form, line, kind, table, field, series, code, prefix, suffix,
                needsSubclient, needsState, dataType, notes, taxYears, verifiedOn, source, screen, label, maxLength);
        }

        private static string RequiredString(Dictionary<string, JsonElement> props, string name, string where)
        {
            if (!props.TryGetValue(name, out var v)) throw new JsonException($"{where}: '{name}' is required.");
            if (v.ValueKind != JsonValueKind.String) throw new JsonException($"{where}: '{name}' must be a string.");
            var s = v.GetString();
            if (string.IsNullOrWhiteSpace(s)) throw new JsonException($"{where}: '{name}' must not be blank.");
            return s!;
        }

        private static string? OptionalString(Dictionary<string, JsonElement> props, string name, string where)
        {
            if (!props.TryGetValue(name, out var v)) return null;
            if (v.ValueKind != JsonValueKind.String) throw new JsonException($"{where}: '{name}' must be a string when present.");
            var s = v.GetString();
            if (string.IsNullOrWhiteSpace(s)) throw new JsonException($"{where}: '{name}' must not be blank when present (omit it instead).");
            return s;
        }

        private static bool RequiredBool(Dictionary<string, JsonElement> props, string name, string where)
        {
            if (!props.TryGetValue(name, out var v)) throw new JsonException($"{where}: '{name}' is required.");
            if (v.ValueKind == JsonValueKind.True) return true;
            if (v.ValueKind == JsonValueKind.False) return false;
            throw new JsonException($"{where}: '{name}' must be true or false.");
        }

        private static int RequiredInt(Dictionary<string, JsonElement> props, string name, string where)
        {
            if (!props.TryGetValue(name, out var v)) throw new JsonException($"{where}: '{name}' is required.");
            return ReadInt(v, name, where);
        }

        private static int? OptionalInt(Dictionary<string, JsonElement> props, string name, string where)
            => props.TryGetValue(name, out var v) ? ReadInt(v, name, where) : (int?)null;

        private static int ReadInt(JsonElement v, string name, string where)
        {
            if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var i))
                throw new JsonException($"{where}: '{name}' must be an integer.");
            return i;
        }

        private static IReadOnlyList<int> OptionalYears(Dictionary<string, JsonElement> props, string where)
        {
            if (!props.TryGetValue("taxYears", out var v)) return Array.Empty<int>();
            if (v.ValueKind != JsonValueKind.Array) throw new JsonException($"{where}: 'taxYears' must be an array of years.");
            var years = new List<int>();
            foreach (var y in v.EnumerateArray())
            {
                var year = ReadInt(y, "taxYears", where);
                if (year < 2018 || year > 2099) throw new JsonException($"{where}: tax year {year} is outside 2018..2099.");
                if (years.Contains(year)) throw new JsonException($"{where}: tax year {year} is listed twice.");
                years.Add(year);
            }
            years.Sort();
            return years;
        }

        // ---- serialization ---------------------------------------------------------------

        /// <summary>
        /// Stable on-disk form: entries sorted by id (ordinal, case-insensitive
        /// then ordinal), fixed property order, two-space indent, LF line
        /// endings, trailing newline. The output always round-trips through
        /// <see cref="Parse"/>.
        /// </summary>
        public static string Serialize(char module, IEnumerable<FieldDictionaryEntry> entries)
            => Serialize(module, entries, Array.Empty<FieldDictionaryEntry>(), false);

        /// <summary>
        /// Round 25 — with fingerprint entries among the others. Only text that will be
        /// encrypted may say which they are (<paramref name="nameMarkers"/>); a plain copy says
        /// how many, so that a server refuses it instead of taking them for mappings.
        /// </summary>
        public static string Serialize(char module, IEnumerable<FieldDictionaryEntry> entries, IReadOnlyList<FieldDictionaryEntry> markers, bool nameMarkers)
        {
            var sorted = entries.Concat(markers)
                .OrderBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.Id, StringComparer.Ordinal)
                .ToList();
            using (var ms = new MemoryStream())
            {
                var options = new JsonWriterOptions
                {
                    Indented = true,
                    NewLine = "\n",
                    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                };
                using (var w = new Utf8JsonWriter(ms, options))
                {
                    w.WriteStartObject();
                    w.WriteString("module", module.ToString());
                    if (markers.Count > 0 && !nameMarkers) w.WriteNumber(MarkersIncludedProp, markers.Count);
                    if (markers.Count > 0 && nameMarkers)
                    {
                        w.WriteStartArray(MarkersProp);
                        foreach (var m in markers.OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase)) w.WriteStringValue(m.Id);
                        w.WriteEndArray();
                    }
                    w.WriteStartArray("entries");
                    foreach (var e in sorted)
                    {
                        w.WriteStartObject();
                        foreach (var kv in e.ToOrderedProperties())
                        {
                            switch (kv.Value)
                            {
                                case string s: w.WriteString(kv.Key, s); break;
                                case bool b: w.WriteBoolean(kv.Key, b); break;
                                case int i: w.WriteNumber(kv.Key, i); break;
                                case int[] arr:
                                    w.WriteStartArray(kv.Key);
                                    foreach (var y in arr) w.WriteNumberValue(y);
                                    w.WriteEndArray();
                                    break;
                                default:
                                    throw new InvalidOperationException($"Unexpected dictionary property type for '{kv.Key}'.");
                            }
                        }
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                return Encoding.UTF8.GetString(ms.ToArray()) + "\n";
            }
        }

        /// <summary>
        /// Round 25 — the bytes to keep on disk for one module, checked with the server's own
        /// parser first: a file it would reject is never written.
        /// </summary>
        public static byte[] ToFile(char module, IEnumerable<FieldDictionaryEntry> entries, IReadOnlyList<FieldDictionaryEntry> markers, DictionaryProtection protection)
        {
            var encrypted = protection != DictionaryProtection.None;
            if (markers.Count > 0 && !encrypted) throw new InvalidOperationException("A dictionary with fingerprint entries must be encrypted.");
            var text = Serialize(module, entries, markers, encrypted);
            Parse(text, module, encrypted, null);
            return FieldDictionaryStore.Protect(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text), protection);
        }
    }
}
