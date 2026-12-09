using System;
using System.Collections.Generic;

namespace LacertMCP.Server.Schema
{
    /// <summary>
    /// Which DATA1 columns hold a client's name and email, per module. The one
    /// place the tools, the proposals and the simulation seed take them from.
    ///
    /// <para>
    /// Individual (confirmed on a real TY2025 install, 2026-12, on two clients):
    /// <c>C1_2</c> first name (with middle initial), <c>C1_4</c> last name,
    /// <c>C1_22</c> "First Last", <c>C1_37</c> "Last, First", <c>C1_57</c> email.
    /// <c>C1_1</c> holds a numeric code there, not a name. Before this the code
    /// assumed C1_1 = first, C1_2 = last, C1_3 = email, so a search by last name
    /// never matched.
    /// </para>
    /// <para>
    /// Entity modules: <c>C1_1</c> is the entity name (confirmed for S and P).
    /// The entity email column has NOT been seen on real data; <c>C1_3</c> is the
    /// earlier assumption, kept until it is checked.
    /// </para>
    /// </summary>
    public sealed class ClientColumns
    {
        private ClientColumns(bool individual, string? first, string? last, string? full, string? sort, string? entity, string email)
        {
            IsIndividual = individual;
            FirstName = first;
            LastName = last;
            FullName = full;
            SortName = sort;
            EntityName = entity;
            Email = email;
        }

        public static readonly ClientColumns Individual = new ClientColumns(true, "C1_2", "C1_4", "C1_22", "C1_37", null, "C1_57");
        public static readonly ClientColumns Entity = new ClientColumns(false, null, null, null, null, "C1_1", "C1_3");

        /// <summary>
        /// Simulation-only key for the Individual filing status. The real column
        /// has not been identified, so it is not a <c>C1_n</c> code: live rows
        /// simply don't carry it.
        /// </summary>
        public const string SimFilingStatusKey = "FilingStatus";

        public static ClientColumns For(char module) => char.ToUpperInvariant(module) == 'I' ? Individual : Entity;

        public bool IsIndividual { get; }
        public string? FirstName { get; }
        public string? LastName { get; }
        /// <summary>"First Last" (Individual).</summary>
        public string? FullName { get; }
        /// <summary>"Last, First" (Individual).</summary>
        public string? SortName { get; }
        public string? EntityName { get; }
        public string Email { get; }

        /// <summary>The column a "name is required" check points at: first name, or the entity name.</summary>
        public string PrimaryName => IsIndividual ? FirstName! : EntityName!;

        /// <summary>A column's value as trimmed text ("" when absent, null or not text). Key case is ignored.</summary>
        public static string Text(IReadOnlyDictionary<string, object?> row, string? column)
        {
            if (row == null || string.IsNullOrEmpty(column)) return string.Empty;
            if (!row.TryGetValue(column!, out var v))
            {
                v = null;
                foreach (var kv in row)
                {
                    if (string.Equals(kv.Key, column, StringComparison.OrdinalIgnoreCase)) { v = kv.Value; break; }
                }
            }
            return v is string s ? s.Trim() : string.Empty;
        }

        public string First(IReadOnlyDictionary<string, object?> row) => Text(row, FirstName);
        public string Last(IReadOnlyDictionary<string, object?> row) => Text(row, LastName);
        public string EmailOf(IReadOnlyDictionary<string, object?> row) => Text(row, Email);

        /// <summary>The name to show a person: "First Last" for Individual, the entity name otherwise ("" when none).</summary>
        public string DisplayName(IReadOnlyDictionary<string, object?> row)
        {
            if (!IsIndividual) return Text(row, EntityName);
            var built = (First(row) + " " + Last(row)).Trim();
            if (built.Length > 0) return built;
            return Text(row, FullName);
        }

        /// <summary>Every name form a search should look in (non-empty values only).</summary>
        public IReadOnlyList<string> SearchNames(IReadOnlyDictionary<string, object?> row)
        {
            var list = new List<string>(4);
            void Add(string? col)
            {
                var t = Text(row, col);
                if (t.Length > 0) list.Add(t);
            }
            if (IsIndividual) { Add(FirstName); Add(LastName); Add(FullName); Add(SortName); }
            else Add(EntityName);
            return list;
        }
    }
}
