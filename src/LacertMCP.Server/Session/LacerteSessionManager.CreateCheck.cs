using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Odbc;

namespace LacertMCP.Server.Session
{
    /// <summary>
    /// What could be confirmed about a client right after it was created.
    /// <see cref="Complete"/> means every check passed; it does NOT prove that
    /// Lacerte lists the client (only a person looking at Lacerte can).
    /// </summary>
    public sealed class ClientCreateCheck
    {
        /// <summary>The client's number in the roster (DATA1 <c>C1_0</c>), or null when it isn't there.</summary>
        public string? ClientNumber { get; set; }
        public bool InRoster { get; set; }
        /// <summary>A DATA5 status row exists (null = could not be checked).</summary>
        public bool? HasStatusRow { get; set; }
        /// <summary>The per-client detail table exists (null = could not be checked).</summary>
        public bool? HasDetailTables { get; set; }
        public List<string> NotChecked { get; } = new List<string>();

        public bool Complete => InRoster && HasStatusRow == true && HasDetailTables == true;

        /// <summary>What is missing, in words ("" when nothing is).</summary>
        public string Missing()
        {
            var parts = new List<string>();
            if (!InRoster) parts.Add("it is not in the client list (DATA1)");
            if (HasStatusRow == false) parts.Add("it has no status row (DATA5)");
            if (HasDetailTables == false) parts.Add("its detail tables do not exist");
            return string.Join("; ", parts);
        }
    }

    public sealed partial class LacerteSessionManager
    {
        /// <summary>
        /// Looks at a just-created client the way the read tools would: is it in
        /// the roster, does it have a status row, do its detail tables exist?
        ///
        /// <para>
        /// First real-data run (TY2025, 2026-12): <c>IClientList.CreateClient</c>
        /// returned Success and the client appeared in DATA1 over ODBC, but
        /// Lacerte neither listed it nor opened it by number (its return record
        /// had no status and no status transaction). So a create is reported with
        /// these checks, never as a bare success. Read-only; never throws (the
        /// client exists whatever the checks say).
        /// </para>
        /// </summary>
        /// <param name="clientId">The ClientID that was passed to the create.</param>
        /// <param name="createdNumber">The ClientNumber the create returned, when it returned one.</param>
        /// <param name="freshTableList">
        /// Ask the driver for its table list again (a list read before the create
        /// cannot hold the new client's tables). A batch passes false after its
        /// first check.
        /// </param>
        public Task<ClientCreateCheck> CheckCreatedClient(string clientId, string? createdNumber, CancellationToken cancellationToken = default,
            bool freshTableList = true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ctx = RequireContext();
            var check = new ClientCreateCheck();
            if (Mode == SessionMode.Live)
            {
                LiveCheckCreatedClient(ctx, clientId, createdNumber, check, freshTableList);
                return Task.FromResult(check);
            }

            UnderSimRead(() =>
            {
                var module = RequireSimModule(ctx);
                var row = module.Clients.Values.FirstOrDefault(r =>
                    (createdNumber != null && string.Equals(r.ClientNumber, createdNumber, StringComparison.OrdinalIgnoreCase))
                    || (r.Fields.TryGetValue("ClientID", out var id) && id is string s && string.Equals(s, clientId, StringComparison.OrdinalIgnoreCase)));
                if (row != null)
                {
                    check.InRoster = true;
                    check.ClientNumber = row.ClientNumber;
                    // The simulator's create stands in for one Lacerte completes: the
                    // client is usable at once. It keeps no status row for a new
                    // client (the pre-filing check reports that), so the status
                    // check is taken as passed here rather than read.
                    check.HasStatusRow = true;
                    check.HasDetailTables = module.Details.ContainsKey(row.ClientNumber);
                }
                return 0;
            });
            return Task.FromResult(check);
        }

        private void LiveCheckCreatedClient(SessionContext ctx, string clientId, string? createdNumber, ClientCreateCheck check, bool freshTableList)
        {
            // On real data the new client's number IS its ClientID (C1_0 = "ZZTEST1").
            string key;
            try
            {
                key = LiveClientKey(string.IsNullOrWhiteSpace(createdNumber) ? clientId : createdNumber!);
            }
            catch (LacerteSDKError)
            {
                check.NotChecked.Add("roster (the client id is not a readable client number)");
                return;
            }

            try
            {
                var rows = LiveQuery(ctx, SqlTemplates.Data1Where(key), 1, fresh: true);
                check.InRoster = rows.Any(r => r.TryGetValue("clientNumber", out var v)
                    && string.Equals((v as string)?.Trim(), key, StringComparison.OrdinalIgnoreCase));
                if (check.InRoster) check.ClientNumber = key;
            }
            catch (Exception)
            {
                check.NotChecked.Add("roster (DATA1 could not be read)");
                return;
            }
            if (!check.InRoster) return;

            try
            {
                check.HasStatusRow = LiveQueryTable(ctx, 5, key, perClientFirst: false, fresh: true).Count > 0;
            }
            catch (Exception)
            {
                check.NotChecked.Add("status row (DATA5 could not be read)");
            }

            try
            {
                var names = LiveTableNames(ctx, refresh: true, force: freshTableList);
                if (names != null)
                {
                    check.HasDetailTables = names.Contains(key + "-Detail");
                }
                else
                {
                    // The driver gave no table list. A query that fails with "no such
                    // table" settles it; one that returns rows settles it the other
                    // way; an empty answer settles nothing (a missing table has been
                    // seen to read as no rows), so it is reported as not checked.
                    try
                    {
                        if (LiveQuery(ctx, "select top 1 * from [" + key + "-Detail]", table: 0, fresh: true).Count > 0)
                        {
                            check.HasDetailTables = true;
                        }
                        else
                        {
                            check.NotChecked.Add("detail tables (the driver gave no table list)");
                        }
                    }
                    catch (LacerteSDKError ex) when (ex.StatusCode == StatusCodes.DBNotSupported)
                    {
                        check.HasDetailTables = false;
                    }
                }
            }
            catch (Exception)
            {
                check.NotChecked.Add("detail tables (could not be listed)");
            }
        }
    }
}
