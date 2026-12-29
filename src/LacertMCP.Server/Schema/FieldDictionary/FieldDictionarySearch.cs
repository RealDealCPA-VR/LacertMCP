using System;
using System.Collections.Generic;
using System.Linq;

namespace LacertMCP.Server.Schema
{
    /// <summary>
    /// Round 25 — finding entries, with one rule for the tool and for
    /// <c>lacerte-mcp dictionary show</c>: a request gets the entries it asks for by name, never
    /// a listing of the dictionary. Without a search, or when one matches more than
    /// <see cref="MaxMatches"/> entries, only counts by form (and by screen, when that narrows it
    /// down) come back.
    /// </summary>
    public sealed class FieldDictionarySearch
    {
        /// <summary>More matches than this is a listing, not a lookup. The largest input screens stay under it.</summary>
        public const int MaxMatches = 200;

        /// <summary>Forms at or under this number are broken down by screen.</summary>
        private const int FormsToBreakDown = 3;

        private readonly List<FieldDictionaryEntry> _matched;

        private FieldDictionarySearch(string? term, List<FieldDictionaryEntry> matched)
        {
            Term = term;
            _matched = matched;
        }

        public string? Term { get; }
        public int Count => _matched.Count;
        public bool TooBroad => Term != null && _matched.Count > MaxMatches;

        /// <summary>The matches, by id. Empty without a search and when it is <see cref="TooBroad"/>.</summary>
        public IReadOnlyList<FieldDictionaryEntry> Found => Term == null || TooBroad ? (IReadOnlyList<FieldDictionaryEntry>)Array.Empty<FieldDictionaryEntry>() : _matched;

        public static FieldDictionarySearch Run(IReadOnlyList<FieldDictionaryEntry> entries, string? search, int? taxYear)
        {
            var term = string.IsNullOrWhiteSpace(search) ? null : search!.Trim();
            var words = term == null ? Array.Empty<string>() : term.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            return new FieldDictionarySearch(term, entries
                .Where(e => e.AppliesToYear(taxYear) && words.All(w => Matches(e, w)))
                .OrderBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
                .ToList());
        }

        private static bool Matches(FieldDictionaryEntry e, string word)
        {
            bool Has(string? s) => s != null && s.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;
            return Has(e.Id) || Has(e.Concept) || Has(e.Form) || Has(e.Line) || Has(e.Screen) || Has(e.Label) || Has(e.Notes);
        }

        /// <summary>How many matches each form has: what a narrower search can name.</summary>
        public IReadOnlyDictionary<string, int> ByForm() => CountBy(e => e.Form);

        /// <summary>The same by Lacerte screen, when at most three forms matched; else null.</summary>
        public IReadOnlyDictionary<string, int>? ByScreen()
            => _matched.Select(e => e.Form).Distinct(StringComparer.OrdinalIgnoreCase).Take(FormsToBreakDown + 1).Count() <= FormsToBreakDown
                ? CountBy(e => e.Screen ?? "(no screen recorded)")
                : null;

        private IReadOnlyDictionary<string, int> CountBy(Func<FieldDictionaryEntry, string> key)
            => _matched.GroupBy(key, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
    }
}
