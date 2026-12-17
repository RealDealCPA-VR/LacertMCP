using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Schema;
using ModelContextProtocol.Server;

namespace LacertMCP.Server.Tools
{
    /// <summary>
    /// FP-3 — <c>lacerte_field_dictionary</c>: the verified map from tax
    /// concepts (e.g. "1120 gross receipts", K-1 boxes) to Lacerte DATA1–4
    /// columns or detail Series/Code, read from
    /// <c>Schema/FieldDictionary/&lt;module&gt;.json</c>.
    ///
    /// <para>
    /// Read-only and mode-independent (pure schema metadata, no session or
    /// wire I/O), so simulation and live answer identically. Entries are only
    /// added after being observed on a real Lacerte install with
    /// <c>lacerte-mcp map-diff</c>; until then a module's dictionary is empty
    /// and the response says so explicitly — the model must not fill the gap
    /// by guessing field or detail codes, which would write wrong cells on a
    /// real return.
    /// </para>
    /// </summary>
    [McpServerToolType]
    public sealed class FieldDictionaryTools
    {
        internal const string EmptyNote =
            "No verified mappings for this module yet. Mappings are added on the Lacerte PC with " +
            "`lacerte-mcp map-diff` (snapshot a test client, enter one known value on one Lacerte input screen, " +
            "snapshot again, record the change). Do not guess Lacerte field names (C{table}_{n}) or detail " +
            "Series/Code numbers — a guessed code writes the wrong cell on a real return. Ask the operator to " +
            "enter the value in Lacerte, or to record the mapping first.";

        internal const string NoMatchNote =
            "No verified mapping matches this search. Do not guess a field or detail code; ask the operator, " +
            "or have them record the mapping with `lacerte-mcp map-diff`.";

        [McpServerTool]
        [Description("Look up the verified field dictionary for a Lacerte module: which DATA1-4 column (kind=field: table + field, e.g. C1_37) or detail-file Series/Code (kind=detail) holds a tax concept such as '1120 gross receipts' or a K-1 box. Read-only, no session needed. Every entry was observed on a real Lacerte install (`verifiedOn`); `taxYears` (empty = all years) limits where it applies, `needsSubclient` / `needsState` say whether a write needs a subclient number / state. A field listed here with no literal access-map entry is classified by the SDK range rules (see lacerte_field_access_map). When the module has no entries the response carries a `note`: do NOT guess field or detail codes — mappings are added on the Lacerte PC with `lacerte-mcp map-diff`. The 1040 dictionary holds thousands of entries: search per document or screen (e.g. \"W-2\", \"1099-INT\", \"Schedule E rents\"); results come one page at a time (limit, default 100; offset; hasMore / nextOffset), and a page with more to come lists the forms matched (byForm) so the search can be narrowed.")]
        public Task<string> LacerteFieldDictionary(
            [Description("Module: a single character I, C, P, S, F, R, T, N or B, or a return-type alias such as 1120, 1120S, 1065, 1041, Corporate, Partnership.")] string module,
            [Description("Optional case-insensitive search. Every word must appear in the entry's id, concept, form, line, Lacerte screen, label or notes (e.g. \"gross receipts\", \"K-1\", \"W-2 state wages\"). Omit to list every entry, one page at a time.")] string? search = null,
            [Description("Optional tax year (>= 2018): keep only entries verified for that year (entries without taxYears apply to every year).")] int? taxYear = null,
            [Description("Entries per page: omit for 100, up to 1000; 0 returns only the counts (and byForm).")] int? limit = null,
            [Description("Entries to skip (paging): pass the previous page's nextOffset.")] int? offset = null)
        {
            return WrapToolHandler.Run(() =>
            {
                var info = ResolveModule(module);
                if (taxYear.HasValue && taxYear.Value < 2018)
                {
                    throw new LacerteSDKError(
                        SyntheticStatusCodes.TaxYearTooOld,
                        new Dictionary<string, object?> { ["taxYear"] = taxYear.Value, ["floor"] = 2018 });
                }

                if (limit.HasValue && limit.Value < 0) throw PagingError("limit", limit.Value, "limit must be omitted (100), 0 (counts only) or a positive number up to 1000.");
                if (offset.HasValue && offset.Value < 0) throw PagingError("offset", offset.Value, "offset must be 0 or more.");

                var loaded = FieldDictionaryLoader.Load(info.Char);
                var all = loaded.Entries;
                var term = string.IsNullOrWhiteSpace(search) ? null : search!.Trim();
                var words = term == null
                    ? Array.Empty<string>()
                    : term.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

                var matched = all
                    .Where(e => e.AppliesToYear(taxYear))
                    .Where(e => words.All(w => Matches(e, w)))
                    .OrderBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                // Round 19: the Phase B 1040 dictionary holds about 13,000 entries
                // (several MB as JSON), so the list comes one page at a time.
                var page = Pagination.Pagination.Page(matched, limit ?? Pagination.Pagination.DefaultLimit, offset);

                var result = new Dictionary<string, object?>
                {
                    ["module"] = info.Char.ToString(),
                    ["moduleName"] = info.Name,
                    ["taxYear"] = taxYear,
                    ["search"] = term,
                    ["count"] = matched.Count,
                    ["totalEntries"] = all.Count,
                    ["entries"] = page.Rows.Select(e => (object)e.ToDictionary()).ToList(),
                    ["limit"] = page.Limit,
                    ["offset"] = page.Offset,
                    ["returnedCount"] = page.ReturnedCount,
                    ["hasMore"] = page.HasMore,
                    ["nextOffset"] = page.NextOffset,
                };
                if (page.HasMore || (page.ReturnedCount == 0 && matched.Count > 0))
                {
                    // Which forms the search matched, so the next call can narrow it.
                    result["byForm"] = matched
                        .GroupBy(e => e.Form, StringComparer.OrdinalIgnoreCase)
                        .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
                }
                if (loaded.Error != null)
                {
                    // Fail-closed load: the file exists but was rejected, so it
                    // grants nothing. Surface why so the operator can fix it.
                    result["loadError"] = loaded.Error;
                    result["note"] = "The module's dictionary file was rejected and is treated as empty: " + EmptyNote;
                }
                else if (all.Count == 0)
                {
                    result["note"] = EmptyNote;
                }
                else if (matched.Count == 0)
                {
                    result["note"] = NoMatchNote;
                }
                return Task.FromResult<object>(result);
            });
        }

        private static bool Matches(FieldDictionaryEntry e, string term)
        {
            bool Has(string? s) => s != null && s.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0;
            return Has(e.Id) || Has(e.Concept) || Has(e.Form) || Has(e.Line) || Has(e.Screen) || Has(e.Label) || Has(e.Notes);
        }

        private static LacerteSDKError PagingError(string argument, int value, string reason)
            => new LacerteSDKError(SyntheticStatusCodes.InvalidArgument, new Dictionary<string, object?>
            {
                ["argument"] = argument,
                [argument] = value,
                ["reason"] = reason,
            });

        private static ModuleInfo ResolveModule(string? module)
        {
            var raw = module?.Trim() ?? string.Empty;
            ModuleInfo? info = null;
            if (raw.Length == 1)
            {
                info = Modules.GetByChar(char.ToUpperInvariant(raw[0]));
            }
            else if (raw.Length > 1)
            {
                info = Modules.All.FirstOrDefault(m =>
                    string.Equals(m.Name, raw, StringComparison.OrdinalIgnoreCase)
                    || m.TaxTypeAliases.Any(a => string.Equals(a, raw, StringComparison.OrdinalIgnoreCase)));
            }
            if (info == null)
            {
                throw new LacerteSDKError(
                    SyntheticStatusCodes.InvalidArgument,
                    new Dictionary<string, object?>
                    {
                        ["argument"] = "module",
                        ["module"] = module,
                        ["validModules"] = string.Join(",", Modules.All.Select(m => m.Char)),
                        ["validAliases"] = string.Join(",", Modules.All.SelectMany(m => m.TaxTypeAliases)),
                    });
            }
            return info;
        }
    }
}
