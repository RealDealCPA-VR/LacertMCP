using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LacertMCP.Server.Errors;

namespace LacertMCP.Server.Session
{
    /// <summary>One column that is empty for the client but filled for (nearly) every sampled client.</summary>
    public sealed class ClientRecordGap
    {
        /// <summary>Round 6 — a column the operator fills by entering the return (name, address…): empty on a new client.</summary>
        public const string KindNotEnteredYet = "not entered yet";
        /// <summary>Round 6 — a column Lacerte fills when it sets a client up (status, preparer, due date…).</summary>
        public const string KindSetup = "setup";

        public ClientRecordGap(string column, int filledIn, int of, string kind = KindSetup)
        {
            Column = column;
            FilledIn = filledIn;
            Of = of;
            Kind = kind;
        }

        public string Column { get; }
        /// <summary>Round 6 — <see cref="KindNotEnteredYet"/> or <see cref="KindSetup"/>.</summary>
        public string Kind { get; }
        /// <summary>How many of the sampled clients with rows in this table have the column filled.</summary>
        public int FilledIn { get; }
        /// <summary>How many sampled clients have rows in this table.</summary>
        public int Of { get; }
    }

    /// <summary>The comparison for one table (1 = client list, 5 = status).</summary>
    public sealed class ClientRecordTable
    {
        public int Table { get; set; }
        public string Name { get; set; } = string.Empty;
        /// <summary>The client has at least one row in this table (null = could not be read).</summary>
        public bool? ClientHasRows { get; set; }
        /// <summary>Sampled clients that have rows in this table.</summary>
        public int SampledWithRows { get; set; }
        /// <summary>Sampled clients whose rows could not be read (left out of the comparison).</summary>
        public int SampledUnreadable { get; set; }
        /// <summary>Distinct columns seen in this table.</summary>
        public int ColumnsCompared { get; set; }
        public List<ClientRecordGap> EmptyHereFilledElsewhere { get; } = new List<ClientRecordGap>();
        /// <summary>Why this table was not compared, or null.</summary>
        public string? NotChecked { get; set; }
    }

    /// <summary>
    /// The result of <see cref="LacerteSessionManager.CheckClientRecords"/>:
    /// column NAMES and counts only, never a value.
    /// </summary>
    public sealed class ClientRecordCheck
    {
        public string ClientNumber { get; set; } = string.Empty;
        public int SampleSize { get; set; }
        public List<ClientRecordTable> Tables { get; } = new List<ClientRecordTable>();

        /// <summary>The client has no rows in a table most sampled clients have rows in, or a column gap was found.</summary>
        public bool FoundGaps => Tables.Any(t => t.EmptyHereFilledElsewhere.Count > 0 || MissingRows(t));

        /// <summary>
        /// Round 6 — a sign that Lacerte never set the client up: no status
        /// rows, or an empty set-up column (not a name / address column the
        /// operator simply hasn't entered yet).
        /// </summary>
        public bool FoundSetupGaps => Tables.Any(t => MissingRows(t) || t.EmptyHereFilledElsewhere.Any(g => g.Kind == ClientRecordGap.KindSetup));

        /// <summary>Round 6 — the only gaps are columns the operator fills by entering the return.</summary>
        public bool OnlyNotEnteredYet => FoundGaps && !FoundSetupGaps;

        /// <summary>Not one table could be compared (too few clients, or nothing readable).</summary>
        public bool NothingCompared => Tables.All(t => t.NotChecked != null);

        internal static bool MissingRows(ClientRecordTable t)
            => t.NotChecked == null && t.ClientHasRows == false && t.SampledWithRows >= LacerteSessionManager.ClientCheckMinCompared;
    }

    public sealed partial class LacerteSessionManager
    {
        /// <summary>Default number of other clients compared.</summary>
        public const int ClientCheckDefaultSample = 20;

        /// <summary>Largest sample a call may ask for.</summary>
        public const int ClientCheckMaxSample = 50;

        /// <summary>Fewer sampled clients with rows than this: the table is not compared.</summary>
        public const int ClientCheckMinCompared = 3;

        /// <summary>
        /// Share of sampled clients that must have a column filled before an
        /// empty one on this client is reported. Not 100%: one other skeleton
        /// in the sample (the PC has two) must not hide every gap.
        /// </summary>
        public const double ClientCheckFilledShare = 0.9;

        /// <summary>
        /// Round 6 — columns the operator fills by entering the return, so they
        /// are empty on a client made in Lacerte with nothing entered yet (seen
        /// on the office PC's blank test client ZZTEST3, made in Lacerte: the
        /// taxpayer/spouse name and address columns of DATA1, and C5_G7).
        /// Only Individual is known; for other return types every gap counts
        /// as a set-up gap.
        /// </summary>
        internal static readonly IReadOnlyDictionary<char, HashSet<string>> ClientCheckNotEnteredYet = new Dictionary<char, HashSet<string>>
        {
            ['I'] = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "C1_2", "C1_4", "C1_6", "C1_8", "C1_10", "C1_14", "C1_15", "C1_16", "C1_17",
                "C1_22", "C1_30", "C1_37", "C1_46", "C1_50", "C1_51", "C1_52", "C5_G7",
            },
        };

        /// <summary>Meta keys the read path adds to every row; not Lacerte columns.</summary>
        private static readonly HashSet<string> ClientCheckMetaKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "clientNumber", "stateAbbrev", "subClientId",
        };

        /// <summary>
        /// Compares one client's client-list row (DATA1) and status rows (DATA5)
        /// with those of a sample of other clients, and lists the columns that
        /// are filled for (nearly) every sampled client but empty for this one.
        ///
        /// <para>
        /// Why: a client created through the SDK on TY2025 passes every existence
        /// check (roster row, status row, detail tables) and Lacerte still does
        /// not show it; its return record was almost empty where clients Lacerte
        /// created have a preparer, an e-file setting, a resident state and so on.
        /// Whether those columns are visible over ODBC is unknown, so "nothing
        /// found" does not prove Lacerte shows the client.
        /// </para>
        ///
        /// <para>
        /// Read-only. Column names and counts only: no value, and no other
        /// client's number, is returned. Uses the ordinary read chokepoints, so
        /// simulation and live answer in the same shape. Returns null when the
        /// client is not in the client list.
        /// </para>
        /// </summary>
        public async Task<ClientRecordCheck?> CheckClientRecords(string clientNumber, int sampleSize = ClientCheckDefaultSample,
            CancellationToken cancellationToken = default)
        {
            var key = RequireClientNumber(clientNumber, "ClientCheck");
            if (sampleSize < 1 || sampleSize > ClientCheckMaxSample)
            {
                throw new LacerteSDKError(SyntheticStatusCodes.InvalidArgument, new Dictionary<string, object?>
                {
                    ["op"] = "ClientCheck",
                    ["argument"] = "sampleSize",
                    ["value"] = sampleSize,
                    ["reason"] = "sampleSize must be between 1 and " + ClientCheckMaxSample + ".",
                });
            }

            var target = await ReadClient(key, cancellationToken).ConfigureAwait(false);
            if (target == null) return null;
            var targetNumber = RowClientNumber(target) ?? key;

            // Spread the sample over the whole roster (sorted by number, as both
            // modes list it) rather than the first N: the first numbers are often
            // the oldest clients.
            var roster = await ListClients(null, 100_000, cancellationToken).ConfigureAwait(false);
            var others = roster.Where(r =>
            {
                var n = RowClientNumber(r);
                return !string.IsNullOrEmpty(n) && !string.Equals(n, targetNumber, StringComparison.OrdinalIgnoreCase);
            }).ToList();
            var sample = Spread(others, sampleSize);

            var result = new ClientRecordCheck { ClientNumber = targetNumber, SampleSize = sample.Count };
            ClientCheckNotEnteredYet.TryGetValue(Context?.Module ?? ' ', out var notEnteredYet);

            // DATA1: the roster rows are whole DATA1 rows.
            result.Tables.Add(Compare(1, "client list (DATA1)", new[] { target }, sample.Select(r => (IReadOnlyList<IReadOnlyDictionary<string, object?>>?)new[] { r }).ToList(), notEnteredYet));

            // DATA5: read per client.
            IReadOnlyList<IReadOnlyDictionary<string, object?>>? targetStatus;
            string? statusError = null;
            try
            {
                targetStatus = await ReadTable(5, targetNumber, null, cancellationToken).ConfigureAwait(false);
            }
            catch (LacerteSDKError ex)
            {
                targetStatus = null;
                statusError = "the client's status rows could not be read (" + ex.StatusName + ")";
            }
            if (targetStatus == null)
            {
                result.Tables.Add(new ClientRecordTable { Table = 5, Name = "status (DATA5)", NotChecked = statusError });
            }
            else
            {
                var sampledStatus = new List<IReadOnlyList<IReadOnlyDictionary<string, object?>>?>();
                foreach (var r in sample)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        sampledStatus.Add(await ReadTable(5, RowClientNumber(r), null, cancellationToken).ConfigureAwait(false));
                    }
                    catch (LacerteSDKError)
                    {
                        sampledStatus.Add(null);
                    }
                }
                result.Tables.Add(Compare(5, "status (DATA5)", targetStatus, sampledStatus, notEnteredYet));
            }
            return result;
        }

        private static string? RowClientNumber(IReadOnlyDictionary<string, object?> row)
        {
            foreach (var kv in row)
            {
                if (string.Equals(kv.Key, "clientNumber", StringComparison.OrdinalIgnoreCase))
                {
                    return (kv.Value as string)?.Trim() ?? kv.Value?.ToString();
                }
            }
            return null;
        }

        /// <summary>Up to <paramref name="count"/> items spread evenly over the list (all of it when shorter).</summary>
        internal static List<T> Spread<T>(IReadOnlyList<T> items, int count)
        {
            if (items.Count <= count) return items.ToList();
            var picked = new List<T>(count);
            for (int i = 0; i < count; i++)
            {
                picked.Add(items[(int)((long)i * items.Count / count)]);
            }
            return picked;
        }

        /// <summary>A value counts as filled unless it is null or blank text. 0 and false count as filled.</summary>
        internal static bool IsFilled(object? value)
        {
            switch (value)
            {
                case null: return false;
                case DBNull _: return false;
                case string s: return s.Trim().Length > 0;
                default: return true;
            }
        }

        /// <summary>Columns filled in any of the rows (a client may have several status rows).</summary>
        private static HashSet<string> FilledColumns(IEnumerable<IReadOnlyDictionary<string, object?>> rows, ISet<string> allColumns)
        {
            var filled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                foreach (var kv in row)
                {
                    if (ClientCheckMetaKeys.Contains(kv.Key)) continue;
                    allColumns.Add(kv.Key);
                    if (IsFilled(kv.Value)) filled.Add(kv.Key);
                }
            }
            return filled;
        }

        internal static ClientRecordTable Compare(int table, string name,
            IReadOnlyList<IReadOnlyDictionary<string, object?>> clientRows,
            IReadOnlyList<IReadOnlyList<IReadOnlyDictionary<string, object?>>?> sampledRows,
            ISet<string>? notEnteredYet = null)
        {
            var t = new ClientRecordTable { Table = table, Name = name, ClientHasRows = clientRows.Count > 0 };
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var mine = FilledColumns(clientRows, columns);
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var rows in sampledRows)
            {
                if (rows == null) { t.SampledUnreadable++; continue; }
                if (rows.Count == 0) continue;
                t.SampledWithRows++;
                foreach (var c in FilledColumns(rows, columns))
                {
                    counts[c] = counts.TryGetValue(c, out var n) ? n + 1 : 1;
                }
            }
            t.ColumnsCompared = columns.Count;
            if (t.SampledWithRows < ClientCheckMinCompared)
            {
                t.NotChecked = "fewer than " + ClientCheckMinCompared + " other clients have rows here (" + t.SampledWithRows + "), too few to compare";
                return t;
            }
            if (clientRows.Count == 0) return t;   // reported as "no rows" (ClientRecordCheck.MissingRows)
            var needed = (int)Math.Ceiling(ClientCheckFilledShare * t.SampledWithRows);
            foreach (var kv in counts.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (kv.Value >= needed && !mine.Contains(kv.Key))
                {
                    var kind = notEnteredYet != null && notEnteredYet.Contains(kv.Key) ? ClientRecordGap.KindNotEnteredYet : ClientRecordGap.KindSetup;
                    t.EmptyHereFilledElsewhere.Add(new ClientRecordGap(kv.Key, kv.Value, t.SampledWithRows, kind));
                }
            }
            return t;
        }
    }
}
