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

        internal const string SearchNote =
            "Only the counts: entries are returned for a search, not as a list of the dictionary. Search for the document or " +
            "screen being entered and what is on it (e.g. \"W-2 wages\"); `byForm` names the forms that are mapped.";

        internal static readonly string TooBroadNote =
            "Only the counts: this search matches more than " + FieldDictionarySearch.MaxMatches + " entries. Add a word from the screen, " +
            "section or line being entered (see `byForm` / `byScreen`).";

        /// <summary>Entries per call: omit for 50, up to 100.</summary>
        internal const int DefaultLimit = 50;
        internal const int MaxLimit = 100;

        [McpServerTool]
        [Description("Look up the verified field dictionary for a Lacerte module: which DATA1-4 column (kind=field: table + field, e.g. C1_37) or detail-file Series/Code (kind=detail) holds a tax concept such as '1120 gross receipts' or a K-1 box. Read-only, no session needed. Give a `search` for what is being entered (e.g. \"W-2 wages\", \"1099-INT\", \"Schedule E rents\"): only entries that match are returned, and the dictionary can't be listed. Without a search, or when one matches more than 200 entries, the response holds counts only (`byForm`, and `byScreen` when few forms matched) with a `note`, to narrow the search. Every entry was observed on a real Lacerte install (`verifiedOn`); `taxYears` (empty = all years) limits where it applies, `needsSubclient` / `needsState` say whether a write needs a subclient number / state. A field listed here with no literal access-map entry is classified by the SDK range rules (see lacerte_field_access_map). When the module has no entries the response carries a `note`: do NOT guess field or detail codes — mappings are added on the Lacerte PC with `lacerte-mcp map-diff`.")]
        public Task<string> LacerteFieldDictionary(
            [Description("Module: a single character I, C, P, S, F, R, T, N or B, or a return-type alias such as 1120, 1120S, 1065, 1041, Corporate, Partnership.")] string module,
            [Description("What to look up, case-insensitive. Every word must appear in the entry's id, concept, form, line, Lacerte screen, label or notes (e.g. \"gross receipts\", \"K-1 box 4\", \"W-2 state wages\"). Omit it for counts only: how many entries the module has, and for which forms.")] string? search = null,
            [Description("Optional tax year (>= 2018): keep only entries verified for that year (entries without taxYears apply to every year).")] int? taxYear = null,
            [Description("Entries per call: omit for 50, up to 100; 0 returns only the counts (and byForm).")] int? limit = null,
            [Description("Entries to skip when a search has more matches than fit in one call: pass the previous response's nextOffset.")] int? offset = null)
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

                if (limit.HasValue && limit.Value < 0) throw PagingError("limit", limit.Value, "limit must be omitted (50), 0 (counts only) or a positive number up to 100.");
                if (offset.HasValue && offset.Value < 0) throw PagingError("offset", offset.Value, "offset must be 0 or more.");

                var loaded = FieldDictionaryLoader.Load(info.Char);
                var all = loaded.Entries;
                // Round 25: the entries a request names, never the dictionary page by page.
                var found = FieldDictionarySearch.Run(all, search, taxYear);
                var page = Pagination.Pagination.Page(found.Found, Math.Min(limit ?? DefaultLimit, MaxLimit), offset);

                var result = new Dictionary<string, object?>
                {
                    ["module"] = info.Char.ToString(),
                    ["moduleName"] = info.Name,
                    ["taxYear"] = taxYear,
                    ["search"] = found.Term,
                    ["count"] = found.Count,
                    ["totalEntries"] = all.Count,
                    ["entries"] = page.Rows.Select(e => (object)e.ToDictionary()).ToList(),
                    ["limit"] = page.Limit,
                    ["offset"] = page.Offset,
                    ["returnedCount"] = page.ReturnedCount,
                    ["hasMore"] = page.HasMore,
                    ["nextOffset"] = page.NextOffset,
                };
                if (found.Count > page.ReturnedCount && page.Offset == 0)
                {
                    // Which forms (and screens) the search matched, so the next call can narrow it.
                    result["byForm"] = found.ByForm();
                    if (found.TooBroad && found.ByScreen() is { } screens) result["byScreen"] = screens;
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
                else if (found.Count == 0)
                {
                    result["note"] = NoMatchNote;
                }
                else if (found.Term == null)
                {
                    result["note"] = SearchNote;
                }
                else if (found.TooBroad)
                {
                    result["note"] = TooBroadNote;
                }
                return Task.FromResult<object>(result);
            });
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
