using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LacertMCP.Server.Schema;

namespace LacertMCP.Cli.Storage
{
    /// <summary>
    /// Round 25 — the optional fingerprint: a few made-up entries, chosen at random, mixed into a
    /// dictionary. A copy that turns up elsewhere with them in it was made from this one.
    ///
    /// <para>
    /// They look like the entries around them (same form, screen, date and Series), so they can't
    /// be picked out of a copy. Which ones they are is written only inside the encrypted file;
    /// the loader keeps them out of every lookup and count. Their Code lies above the Codes the
    /// dictionary knows for that Series, so it is unlikely to be a real input line; should one
    /// be recorded there later, it takes the made-up entry's place.
    /// </para>
    /// </summary>
    public static class DictionaryFingerprint
    {
        public const int DefaultPerModule = 8;
        public const int MaxPerModule = 50;

        /// <summary>A module with fewer detail entries gets none: they would stand out.</summary>
        public const int MinEntries = 40;

        private static readonly string[] First =
        {
            "Adjusted", "Allocable", "Deferred", "Excess", "Prior-year", "Recaptured", "Reserve", "Supplemental", "Suspended", "Unrecovered", "Apportioned", "Elective",
        };

        private static readonly string[] Second =
        {
            "allowance", "basis", "carryover", "credit", "expense", "income", "limitation", "loss", "recapture", "reduction",
        };

        private static readonly string[] Third =
        {
            "adjustment", "amount", "from worksheet", "not reported above", "per books", "subject to limit", "override", "for this activity",
        };

        /// <summary>New fingerprint entries for one module; empty when it has too few detail entries to hide them among.</summary>
        public static IReadOnlyList<FieldDictionaryEntry> Create(IReadOnlyList<FieldDictionaryEntry> entries, int count)
        {
            // Codes of a billion and more are Lacerte's own numbering for text rows; leave those Series alone.
            var templates = entries.Where(e => !e.IsField && e.Code < 100_000 && e.DataType == "amount" && !string.IsNullOrEmpty(e.Screen) && !string.IsNullOrEmpty(e.Label)).ToList();
            if (templates.Count < MinEntries) return Array.Empty<FieldDictionaryEntry>();

            var highest = entries.Where(e => !e.IsField && e.Code < 100_000).GroupBy(e => e.Series!.Value).ToDictionary(g => g.Key, g => g.Max(e => e.Code!.Value));
            var ids = new HashSet<string>(entries.Select(e => e.Id), StringComparer.OrdinalIgnoreCase);
            var result = new List<FieldDictionaryEntry>();
            using (var rng = RandomNumberGenerator.Create())
            {
                for (var tries = 0; result.Count < count && tries < count * 50; tries++)
                {
                    var t = templates[Next(rng, templates.Count)];
                    var code = highest[t.Series!.Value] + 1 + Next(rng, 400);
                    var label = First[Next(rng, First.Length)] + " " + Second[Next(rng, Second.Length)] + " " + Third[Next(rng, Third.Length)];
                    var dot = t.Id.LastIndexOf('.');
                    var id = (dot > 0 ? t.Id.Substring(0, dot + 1) : string.Empty) + label.ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
                    if (id.Length > 128 || result.Any(r => r.Series == t.Series && r.Code == code) || !ids.Add(id)) continue;
                    result.Add(new FieldDictionaryEntry(id, t.Form + " " + label.ToLowerInvariant(), t.Form, null, t.Kind, null, null, t.Series, code, null, t.Suffix,
                        t.NeedsSubclient, t.NeedsState, t.DataType, null, t.TaxYears, t.VerifiedOn, t.Source, t.Screen, label, t.MaxLength));
                }
            }
            return result;
        }

        /// <summary>A uniform number from 0 to <paramref name="below"/> - 1.</summary>
        private static int Next(RandomNumberGenerator rng, int below)
        {
            var b = new byte[4];
            var limit = uint.MaxValue - uint.MaxValue % (uint)below;
            uint v;
            do { rng.GetBytes(b); v = BitConverter.ToUInt32(b, 0); } while (v >= limit);
            return (int)(v % (uint)below);
        }

        /// <summary>
        /// Which of <paramref name="markers"/> a suspected copy holds. A dictionary file is
        /// compared entry by entry (id, or Series, Code and label: ids are easily renamed); any
        /// other text (a list, a program's source, a table) is searched for the ids and labels
        /// together with the Code.
        /// </summary>
        public static IReadOnlyList<FieldDictionaryEntry> FindIn(string text, IReadOnlyList<FieldDictionaryEntry> markers)
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("entries", out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var rows = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var e in list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
                    {
                        string Get(string name) => e.TryGetProperty(name, out var v) ? v.ToString() : string.Empty;
                        ids.Add(Get("id"));
                        rows.Add(Get("series") + ":" + Get("code") + ":" + Get("label"));
                    }
                    return markers.Where(m => ids.Contains(m.Id) || rows.Contains(m.Series + ":" + m.Code + ":" + m.Label)).ToList();
                }
            }
            catch (JsonException)
            {
                // Not JSON: searched as text.
            }
            var lines = text.Split('\n');
            return markers.Where(m =>
            {
                if (text.IndexOf(m.Id, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                var code = m.Code!.Value.ToString(CultureInfo.InvariantCulture);
                return lines.Any(l => l.IndexOf(m.Label!, StringComparison.OrdinalIgnoreCase) >= 0 && l.Contains(code));
            }).ToList();
        }
    }
}
