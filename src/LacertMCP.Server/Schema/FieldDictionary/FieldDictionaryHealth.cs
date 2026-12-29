using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace LacertMCP.Server.Schema
{
    /// <summary>
    /// Round 25 — whether the dictionary loads, is encrypted and has a copy that survives this
    /// PC, for <c>/healthz</c>, <c>lacerte-mcp doctor</c> and <c>lacerte-mcp dictionary status</c>.
    /// Counts and file names only.
    /// </summary>
    public sealed class FieldDictionaryHealth
    {
        /// <summary>Below this many entries a lost dictionary is recorded again in an hour; no copy is asked for.</summary>
        public const int WorthACopy = 50;

        internal const string ExportRecordFile = "dictionary-export.json";

        public string Status { get; private set; } = "ok";
        public string Summary { get; private set; } = string.Empty;
        public string? Fix { get; private set; }

        /// <param name="dir">The dictionary folder in use.</param>
        /// <param name="installRoot">The install, for its other copies; null for none.</param>
        /// <param name="appDataDir"><c>%APPDATA%\lacerte-mcp</c>.</param>
        public static FieldDictionaryHealth Check(string dir, string? installRoot, string? appDataDir)
        {
            var h = new FieldDictionaryHealth();
            if (!Directory.Exists(dir))
            {
                h.Set("bad", "The dictionary folder " + dir + " can't be reached, so nothing is mapped and field and detail writes are refused.",
                    "Connect the drive or share, then call lacerte_reload_schema; or name another folder with `lacerte-mcp dictionary location --set <folder>`.");
                return h;
            }
            int files = 0, encrypted = 0, entries = 0;
            var errors = new List<string>();
            foreach (var m in Modules.All)
            {
                var path = FieldDictionaryLoader.FilePathFor(m.Char, dir);
                if (path == null || !FieldDictionaryStore.Exists(path)) continue;
                files++;
                // The loader's own copy when it is the folder in use: a health check mustn't decrypt nine files each time.
                var inUse = FieldDictionaryLocation.Same(FieldDictionaryLoader.GetRoot(), dir);
                if (inUse)
                {
                    var loaded = FieldDictionaryLoader.Load(m.Char);
                    entries += loaded.Entries.Count;
                    if (loaded.Error != null) errors.Add(Path.GetFileName(path) + ": " + loaded.Error);
                }
                else
                {
                    var parsed = FieldDictionaryLoader.ValidateFile(path, m.Char, out var error);
                    entries += parsed?.Entries.Count ?? 0;
                    if (error != null) errors.Add(Path.GetFileName(path) + ": " + error);
                }
                if (FieldDictionaryStore.IsProtected(path)) encrypted++;
            }
            var count = entries.ToString("N0", CultureInfo.InvariantCulture) + (entries == 1 ? " entry" : " entries");
            if (errors.Count > 0)
            {
                h.Set("bad", count + " loaded, but " + errors.Count + " file(s) didn't, so their modules have no mappings: " + string.Join(" ", errors.Take(3).Select(e => e.TrimEnd('.') + ".")),
                    "Bring back a copy with `lacerte-mcp dictionary import --from <file>`, or fix the file; then call lacerte_reload_schema.");
                return h;
            }
            if (FieldDictionaryStore.ProtectionFor(dir) == DictionaryProtection.None)
            {
                h.Set("ok", count + ", in plain text (a source checkout or build output).", null);
                return h;
            }
            var plainHere = files - encrypted;
            var elsewhere = installRoot == null
                ? Array.Empty<string>()
                : (IReadOnlyList<string>)FieldDictionaryGuard.PlainFiles(FieldDictionaryGuard.OtherCopies(installRoot, appDataDir, null).Where(d => !FieldDictionaryLocation.Same(d, dir)));
            if (plainHere > 0 || elsewhere.Count > 0)
            {
                h.Set("warn", count + ". " + (plainHere > 0 ? plainHere + " of " + files + " file(s) in use are in plain text." : "The files in use are encrypted.") +
                              (elsewhere.Count > 0 ? " " + elsewhere.Count + " older copies are in plain text (for example " + elsewhere[0] + ")." : string.Empty),
                    "Run `lacerte-mcp dictionary protect` to do it now. The server does it by itself when it starts, and for an update's backup an hour after the update (until then a failed update can be undone).");
                return h;
            }
            var exported = LastExport(appDataDir);
            if (entries >= WorthACopy && exported == null)
            {
                h.Set("warn", count + ", encrypted. No copy that can be read on another PC has been made: if this PC or its Windows profile is lost, so are they.",
                    "Run `lacerte-mcp dictionary export --out <file>` in a console window and keep the file and its password somewhere else.");
                return h;
            }
            h.Set("ok", count + ", encrypted" + (exported == null ? "." : "; last password-protected copy " + exported.Value.AtUtc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) +
                " (" + exported.Value.Entries.ToString("N0", CultureInfo.InvariantCulture) + " entries)."), null);
            return h;
        }

        private void Set(string status, string summary, string? fix)
        {
            Status = status;
            Summary = summary;
            Fix = fix;
        }

        /// <summary>When a password-protected copy was last made, and how many entries it held.</summary>
        public static (DateTime AtUtc, int Entries)? LastExport(string? appDataDir)
        {
            if (string.IsNullOrEmpty(appDataDir)) return null;
            try
            {
                var path = Path.Combine(appDataDir!, ExportRecordFile);
                if (!File.Exists(path)) return null;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                return (doc.RootElement.GetProperty("atUtc").GetDateTime().ToUniversalTime(), doc.RootElement.GetProperty("entries").GetInt32());
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is KeyNotFoundException
                                       || ex is InvalidOperationException || ex is FormatException)
            {
                return null;
            }
        }

        public static void RecordExport(string appDataDir, DateTime atUtc, int entries)
        {
            Directory.CreateDirectory(appDataDir);
            File.WriteAllText(Path.Combine(appDataDir, ExportRecordFile), JsonSerializer.Serialize(new { atUtc = atUtc.ToUniversalTime(), entries }));
        }
    }
}
