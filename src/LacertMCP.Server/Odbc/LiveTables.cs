using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LacertMCP.Server.Errors;

namespace LacertMCP.Server.Odbc
{
    /// <summary>One ODBC table a DATA2–DATA7 read can come from.</summary>
    public sealed class LiveTable
    {
        internal LiveTable(int table, string pattern, string name, bool perClient)
        {
            Table = table;
            Pattern = pattern;
            Name = name;
            PerClient = perClient;
        }

        public int Table { get; }
        /// <summary>The naming scheme, without the client number (what is remembered once a read works).</summary>
        public string Pattern { get; }
        /// <summary>The table name as the driver lists it, e.g. <c>SMIT-Detail-SubClientInfo</c>.</summary>
        public string Name { get; }
        /// <summary>True for one table per client; false for one table for the whole firm (filtered by <c>C{t}_0</c>).</summary>
        public bool PerClient { get; }

        /// <summary>The read for one client (<paramref name="client"/> already validated), or the whole table when null.</summary>
        public string Sql(string? client)
        {
            if (PerClient || client == null) return "select * from [" + Name + "]";
            SqlTemplates.ValidateClient(client);
            return "select * from [" + Name + "] where C" + Table.ToString(CultureInfo.InvariantCulture) + "_0 = '" + client + "'";
        }
    }

    /// <summary>
    /// Which ODBC table holds DATA2–DATA7 for a year. The names differ by year
    /// and the SDK's documents don't match every install, so a read tries the
    /// known names and remembers the one that exists.
    ///
    /// <para>
    /// First real-data run (TY2025, 2026-12): the driver lists, per client,
    /// <c>{client}-Detail-SubClientInfo</c>, <c>{client}-Detail-ClientStateInfo</c>
    /// and <c>{client}-Detail-SubClientStateInfo</c>; shared
    /// <c>DATA5-Status Info</c>, <c>DATA6-Tax Info</c>, <c>DATA7-Form Info</c>;
    /// and no <c>DATA2-…</c>, <c>DATA3-…</c> or <c>DATA4-…</c> table at all.
    /// The older names stay as fallbacks for years not yet seen.
    /// </para>
    /// </summary>
    public static class LiveTables
    {
        /// <summary>
        /// Candidate tables for <paramref name="table"/> (2–7), in the order to
        /// try them. <paramref name="client"/> null = a whole-firm read, which
        /// only a shared table can answer.
        /// </summary>
        public static IReadOnlyList<LiveTable> Candidates(int table, string? client, bool perClientFirst)
        {
            if (client != null) SqlTemplates.ValidateClient(client);
            var perClient = new List<LiveTable>();
            var shared = new List<LiveTable>();
            void PerClient(string suffix)
            {
                if (client != null) perClient.Add(new LiveTable(table, "{client}" + suffix, client + suffix, true));
            }
            void Shared(string name) => shared.Add(new LiveTable(table, name, name, false));

            switch (table)
            {
                case 2:
                    PerClient("-Detail-SubClientInfo");
                    PerClient("-SubClientInfo");
                    Shared("DATA2-Subclient Info");
                    break;
                case 3:
                    PerClient("-Detail-ClientStateInfo");
                    Shared("DATA3-State Client Info");
                    break;
                case 4:
                    PerClient("-Detail-SubClientStateInfo");
                    Shared("DATA4-State Subclient Info");
                    break;
                case 5: Shared("DATA5-Status Info"); break;
                case 6:
                    Shared("DATA6-Tax Info");
                    Shared("DATA6-Display Info");
                    break;
                case 7: Shared("DATA7-Form Info"); break;
                default:
                    throw new LacerteSDKError(StatusCodes.DBNotSupported,
                        new Dictionary<string, object?> { ["table"] = table });
            }
            return perClientFirst ? perClient.Concat(shared).ToList() : shared.Concat(perClient).ToList();
        }

        /// <summary>
        /// Reads from the first candidate that exists. A table the driver
        /// reports as missing (<see cref="StatusCodes.DBNotSupported"/>) moves
        /// to the next; when none exists the read FAILS with
        /// <see cref="SyntheticStatusCodes.TableNotFound"/>, naming every table
        /// tried. It never answers "no rows" for a table that isn't there.
        /// </summary>
        /// <param name="query">Runs one SQL statement.</param>
        /// <param name="knownNames">The driver's table list when available: candidates not in it are skipped without a query.</param>
        public static IReadOnlyList<T> Read<T>(
            IReadOnlyList<LiveTable> candidates, string? client, Func<string, IReadOnlyList<T>> query,
            ICollection<string>? knownNames, out LiveTable used)
        {
            if (candidates == null || candidates.Count == 0) throw new ArgumentException("No candidate tables.", nameof(candidates));
            var tried = new List<string>();
            LacerteSDKError? last = null;
            foreach (var c in candidates)
            {
                tried.Add(c.Name);
                if (knownNames != null && !knownNames.Contains(c.Name)) continue;
                try
                {
                    var rows = query(c.Sql(client));
                    used = c;
                    return rows;
                }
                catch (LacerteSDKError ex) when (ex.StatusCode == StatusCodes.DBNotSupported)
                {
                    last = ex;
                }
            }
            throw Missing(candidates[0].Table, client, tried, last);
        }

        public static LacerteSDKError Missing(int table, string? client, IReadOnlyList<string> tried, Exception? inner = null)
        {
            var ctx = new Dictionary<string, object?>
            {
                ["table"] = table,
                ["tablesTried"] = tried.ToArray(),
                ["reason"] = "DATA" + table.ToString(CultureInfo.InvariantCulture) + " could not be read: "
                    + (tried.Count == 1 ? "the table [" + tried[0] + "] does not exist" : "none of these tables exist: " + string.Join(", ", tried.Select(t => "[" + t + "]")))
                    + " in this year's data. This is an error, not an empty result"
                    + (client != null ? "; a client Lacerte has fully set up has these tables." : "."),
            };
            if (client != null) ctx["clientNumber"] = client;
            // Its own status since 2026-12 (was DBNotSupported, which reads as
            // "not supported" rather than "this table is not there").
            return inner == null
                ? new LacerteSDKError(SyntheticStatusCodes.TableNotFound, ctx)
                : new LacerteSDKError(SyntheticStatusCodes.TableNotFound, ctx, inner);
        }
    }
}
