using System;
using System.Collections.Generic;
using System.Globalization;
using LacertMCP.Server.Errors;

namespace LacertMCP.Server.Schema
{
    /// <summary>Where a field shows in Lacerte, and what it holds.</summary>
    public sealed class FieldLabel
    {
        public FieldLabel(string screen, string label, int? maxLength, string? dataType, string source, string? dictionaryId)
        {
            Screen = screen;
            Label = label;
            MaxLength = maxLength;
            DataType = dataType;
            Source = source;
            DictionaryId = dictionaryId;
        }

        /// <summary>The Lacerte input screen (e.g. <c>1 - Client Information</c>).</summary>
        public string Screen { get; }
        /// <summary>The field's label on that screen.</summary>
        public string Label { get; }
        /// <summary>The most characters the field holds, when known.</summary>
        public int? MaxLength { get; }
        /// <summary><c>amount</c>, <c>text</c>, <c>date</c>, <c>bool</c>, <c>integer</c>, <c>percent</c>, or null.</summary>
        public string? DataType { get; }
        /// <summary><c>field-dictionary</c> (recorded with map-diff) or <c>access-map</c>.</summary>
        public string Source { get; }
        public string? DictionaryId { get; }

        /// <summary>The wire shape (tool results).</summary>
        public Dictionary<string, object?> ToWire() => new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["screen"] = Screen,
            ["label"] = Label,
            ["maxLength"] = MaxLength,
            ["dataType"] = DataType,
            ["labelSource"] = Source,
            ["dictionaryId"] = DictionaryId,
        };
    }

    /// <summary>
    /// Round 6 — a field is written only when its Lacerte screen and label are
    /// known, and a value is checked against the field's width and type before
    /// anything is sent to Lacerte (dry run included).
    ///
    /// <para>
    /// The office PC's first field write went to <c>C1_G13</c>, one of the three
    /// Individual table-1 fields the SDK manual lists as writable. The manual says
    /// only "Global field": the operator could not find the value anywhere in
    /// Lacerte, a sibling field held the create date, and the field kept 3 of the
    /// 8 characters sent. So access alone is not enough to write.
    /// </para>
    ///
    /// <para>
    /// Labels come from the field dictionary (<c>lacerte-mcp map-diff record
    /// --screen --label</c>: the operator entered a value on that screen and the
    /// snapshots showed this field change), else from an access-map entry that
    /// carries <c>screen</c> and <c>label</c>.
    /// </para>
    /// </summary>
    public static class FieldLabels
    {
        public const string SourceDictionary = "field-dictionary";
        public const string SourceAccessMap = "access-map";

        /// <summary>The field's Lacerte screen and label for (module, table, field, year), or null.</summary>
        public static FieldLabel? Find(char module, int table, string field, int taxYear)
        {
            if (string.IsNullOrWhiteSpace(field)) return null;
            var norm = field.ToUpperInvariant();
            var entry = FieldAccessMapLoader.FindEntry(module, table, norm);
            FieldDictionaryEntry? dict = null;
            try
            {
                dict = FieldDictionaryLoader.FindFieldEntry(module, table, norm, taxYear);
            }
            catch (Exception)
            {
                dict = null;
            }
            if (dict != null && dict.HasLabel)
            {
                return new FieldLabel(dict.Screen!, dict.Label!, dict.MaxLength ?? entry?.MaxLength, dict.DataType ?? entry?.DataType,
                    SourceDictionary, dict.Id);
            }
            if (entry != null && !string.IsNullOrWhiteSpace(entry.Screen) && !string.IsNullOrWhiteSpace(entry.Label))
            {
                return new FieldLabel(entry.Screen!, entry.Label!, entry.MaxLength ?? dict?.MaxLength, entry.DataType ?? dict?.DataType,
                    SourceAccessMap, dict?.Id);
            }
            return null;
        }

        /// <summary>Throws <c>9026 FieldNotIdentified</c> when the field has no recorded screen and label; returns the label otherwise.</summary>
        public static FieldLabel AssertIdentified(char module, int table, string field, int taxYear)
        {
            var label = Find(module, table, field, taxYear);
            if (label != null) return label;
            throw new LacerteSDKError(SyntheticStatusCodes.FieldNotIdentified, new Dictionary<string, object?>
            {
                ["module"] = module.ToString(),
                ["table"] = table,
                ["field"] = field,
                ["taxYear"] = taxYear,
                ["suggestedCli"] = "lacerte-mcp map-diff record --screen \"<Lacerte screen>\" --label \"<field label>\"",
            });
        }

        /// <summary>
        /// Throws <c>9027 ValueTooLong</c> when <paramref name="value"/> is longer
        /// than the field holds, or not a number for an amount / integer / percent
        /// field. A null value (clear the field) always fits.
        /// </summary>
        public static void AssertFits(FieldLabel label, string field, object? value)
        {
            if (label == null || value == null) return;
            var text = value is string s ? s : Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;

            if (label.MaxLength.HasValue && text.Length > label.MaxLength.Value)
            {
                throw new LacerteSDKError(SyntheticStatusCodes.ValueTooLong, new Dictionary<string, object?>
                {
                    ["field"] = field,
                    ["label"] = label.Label,
                    ["maxLength"] = label.MaxLength.Value,
                    ["length"] = text.Length,
                    ["dataType"] = label.DataType,
                    ["reason"] = "The value has " + text.Length + " characters; " + field + " (" + label.Label + ") holds " + label.MaxLength.Value + ".",
                });
            }

            var numeric = label.DataType == "amount" || label.DataType == "percent" || label.DataType == "integer";
            if (numeric && text.Length > 0)
            {
                var ok = label.DataType == "integer"
                    ? long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)
                    : decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _);
                if (!ok)
                {
                    throw new LacerteSDKError(SyntheticStatusCodes.ValueTooLong, new Dictionary<string, object?>
                    {
                        ["field"] = field,
                        ["label"] = label.Label,
                        ["maxLength"] = label.MaxLength,
                        ["length"] = text.Length,
                        ["dataType"] = label.DataType,
                        ["reason"] = field + " (" + label.Label + ") holds " + (label.DataType == "integer" ? "a whole number" : "a number")
                            + " (digits, an optional leading minus" + (label.DataType == "integer" ? string.Empty : " and decimal point") + "; no commas, $ or %).",
                    });
                }
            }
        }
    }
}
