using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using LacertMCP.Server.Bridge;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Odbc;
using LacertMCP.Server.Session;
using Xunit;

namespace LacertMCP.Tests.Session
{
    /// <summary>
    /// Live-mode read path (LacerteSessionManager.Live.cs) and write read-back
    /// verification (LacerteSessionManager.Verify.cs), driven through a fake
    /// ODBC connection that answers SQL with canned DataTables. These pin the
    /// shape contract (trimmed DBF strings, camelCase meta keys, sim-identical
    /// filters) — the real driver's column names still need a live-box pass.
    /// </summary>
    [Collection(LacertMCP.Tests.AccessMapMutationCollection.Name)]
    public class LiveReadPathTests
    {
        private const string DataPath = @"C:\Lacerte\24Tax\IData";

        // ---------------------------------------------------------------
        // Fake ODBC: SQL text -> DataTable
        // ---------------------------------------------------------------

        private sealed class FakeDb
        {
            public readonly List<string> Sql = new List<string>();
            public int ConnectionsOpened;
            public Func<string, DataTable> Answer = _ => new DataTable();
            /// <summary>The driver's table list (GetSchema("Tables")); null = the driver can't list tables.</summary>
            public string[]? TableNames;
            public int SchemaCalls;

            public LacerteDsnReader Factory(string cs)
            {
                ConnectionsOpened++;
                var ctor = typeof(LacerteDsnReader).GetConstructor(
                    BindingFlags.NonPublic | BindingFlags.Instance, null,
                    new[] { typeof(string), typeof(Func<string, DbConnection>) }, null);
                return (LacerteDsnReader)ctor!.Invoke(new object[] { cs, (Func<string, DbConnection>)(_ => new Conn(this)) });
            }

            private sealed class Conn : DbConnection
            {
                private readonly FakeDb _db;
                private ConnectionState _state = ConnectionState.Closed;
                public Conn(FakeDb db) { _db = db; }
                public override string ConnectionString { get; set; } = string.Empty;
                public override string Database => "fake";
                public override string DataSource => "fake";
                public override string ServerVersion => "0";
                public override ConnectionState State => _state;
                public override void ChangeDatabase(string databaseName) { }
                public override void Close() { _state = ConnectionState.Closed; }
                public override void Open() { _state = ConnectionState.Open; }
                protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
                protected override DbCommand CreateDbCommand() => new Cmd(_db);
                public override DataTable GetSchema(string collectionName)
                {
                    _db.SchemaCalls++;
                    if (_db.TableNames == null) throw new NotSupportedException();
                    var t = new DataTable();
                    t.Columns.Add("TABLE_CAT", typeof(string));
                    t.Columns.Add("TABLE_SCHEM", typeof(string));
                    t.Columns.Add("TABLE_NAME", typeof(string));
                    foreach (var n in _db.TableNames) t.Rows.Add(null, null, n);
                    return t;
                }
            }

            private sealed class Cmd : DbCommand
            {
                private readonly FakeDb _db;
                public Cmd(FakeDb db) { _db = db; }
                public override string CommandText { get; set; } = string.Empty;
                public override int CommandTimeout { get; set; }
                public override CommandType CommandType { get; set; }
                public override bool DesignTimeVisible { get; set; }
                public override UpdateRowSource UpdatedRowSource { get; set; }
                protected override DbConnection? DbConnection { get; set; }
                protected override DbParameterCollection DbParameterCollection => throw new NotSupportedException();
                protected override DbTransaction? DbTransaction { get; set; }
                public override void Cancel() { }
                public override int ExecuteNonQuery() => throw new NotSupportedException();
                public override object? ExecuteScalar() => throw new NotSupportedException();
                public override void Prepare() { }
                protected override DbParameter CreateDbParameter() => throw new NotSupportedException();
                protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
                {
                    _db.Sql.Add(CommandText);
                    return _db.Answer(CommandText).CreateDataReader();
                }
            }
        }

        private sealed class StubBridge : ILacerteBridge
        {
            public bool NewApis = true;
            public int Register(string appName, string appId, int taxYear) => StatusCodes.AccessGranted;
            public void Dispose() { }
            public IReadOnlyList<IReadOnlyDictionary<string, object?>> ListClients(string dataPath, int year, char module) => throw new NotSupportedException("reads go through ODBC");
            public IReadOnlyDictionary<string, object?>? ReadClient(string dataPath, int year, char module, string clientNumber) => throw new NotSupportedException("reads go through ODBC");
            public IReadOnlyList<IReadOnlyDictionary<string, object?>> ReadTable(string dataPath, int year, char module, int table, string? clientNumber = null, string? stateAbbrev = null) => throw new NotSupportedException("reads go through ODBC");
            public bool CanUseNewApis(string appId, int year, char module) => NewApis;
            public int WriteField(string appId, string dataPath, int year, char module, int table, int rowNum, string field, object? value) => StatusCodes.Success;
            public int UpdateTaxReturn(string appId, string dataPath, int year, char module, int table, string clientNumber, string field, object? value, int? subClientId, string? stateAbbrev) => StatusCodes.Success;
            public int WriteDetail(string appId, string dataPath, int year, char module, string clientNumber, DetailRow row, int? replaceIndex) => StatusCodes.Success;
            public BridgeCreateClientResult CreateClient(string appId, string dataPath, int year, char module, string clientId, string taxType, string? firstName, string? lastName, string? emailId)
                => new BridgeCreateClientResult(StatusCodes.Success, ReturnsClientNumber ? clientId : null);
            /// <summary>The real SDK returned no number for a created client (TY2025).</summary>
            public bool ReturnsClientNumber = true;
        }

        private static LacerteSessionManager NewLive(FakeDb db, ILacerteBridge? bridge = null)
        {
            var ctor = typeof(LacerteSessionManager).GetConstructor(
                BindingFlags.NonPublic | BindingFlags.Instance, null,
                new[] { typeof(ILacerteBridge), typeof(IDictionary<string, string?>) }, null);
            var mgr = (LacerteSessionManager)ctor!.Invoke(new object?[] { bridge ?? new StubBridge(), null });
            mgr.SetRegisteredForTest(true);
            mgr.LiveReaderFactory = db.Factory;
            mgr.SetContext(DataPath, 2024, 'I');
            return mgr;
        }

        private static DataTable Table(string[] cols, params object?[][] rows)
        {
            var t = new DataTable();
            foreach (var c in cols) t.Columns.Add(c, typeof(object));
            foreach (var r in rows) t.Rows.Add(r.Select(v => v ?? DBNull.Value).ToArray());
            return t;
        }

        // ---------------------------------------------------------------
        // Reads
        // ---------------------------------------------------------------

        [Fact]
        public async Task ListClients_Live_TrimsDbfPadding_AndAddsClientNumber()
        {
            var db = new FakeDb
            {
                Answer = _ => Table(new[] { "C1_0", "C1_1", "C1_2" },
                    new object?[] { "SMIT    ", "John      ", "Smith     " },
                    new object?[] { "JONE    ", "Ann       ", "Jones     " }),
            };
            using var mgr = NewLive(db);

            var rows = await mgr.ListClients(limit: 10);

            Assert.Equal(2, rows.Count);
            // Sorted by clientNumber like sim (R7-11), not DBF physical order.
            Assert.Equal("JONE", rows[0]["clientNumber"]);
            Assert.Equal("SMIT", rows[1]["clientNumber"]);
            Assert.Equal("Smith", rows[1]["C1_2"]);
            Assert.Single(db.Sql);
        }

        [Fact]
        public async Task ListClients_Live_NameFilter_IsCaseInsensitive_InMemory_LikeSim()
        {
            var db = new FakeDb
            {
                Answer = _ => Table(new[] { "C1_0", "C1_4" },   // C1_4 = Individual last name
                    new object?[] { "SMIT", "SMITH" },
                    new object?[] { "JONE", "Jones" },
                    new object?[] { "SMI2", "smithers" }),
            };
            using var mgr = NewLive(db);

            var rows = await mgr.ListClients(lastNameFilter: "smi", limit: 10);

            Assert.Equal(new[] { "SMI2", "SMIT" }, rows.Select(r => (string)r["clientNumber"]!).ToArray());
            Assert.DoesNotContain(db.Sql, s => s.Contains("like"));
        }

        [Fact]
        public async Task ReadClient_Live_NormalizesKey_AndReturnsNullWhenAbsent()
        {
            var db = new FakeDb { Answer = _ => Table(new[] { "C1_0" }) };
            using var mgr = NewLive(db);

            var row = await mgr.ReadClient(" smit ");

            Assert.Null(row);
            Assert.Contains("C1_0 = 'SMIT'", db.Sql.Single());
        }

        [Fact]
        public async Task ReadClient_Live_RejectsInjectionShapedClientNumber()
        {
            using var mgr = NewLive(new FakeDb());
            var ex = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.ReadClient("X' OR '1'='1"));
            Assert.Equal(StatusCodes.InValidClientName, ex.StatusCode);
        }

        [Fact]
        public async Task ReadTable_Live_State_NewForm_FiltersAndStampsMeta()
        {
            var db = new FakeDb
            {
                Answer = _ => Table(new[] { "C3_G1", "C3_5" },
                    new object?[] { "CA", "x" },
                    new object?[] { "NY", "y" }),
            };
            using var mgr = NewLive(db);

            var rows = await mgr.ReadTable(3, "ACME", "ny");

            var r = Assert.Single(rows);
            Assert.Equal("NY", r["stateAbbrev"]);
            Assert.Equal("ACME", r["clientNumber"]);
            Assert.Contains("[ACME-Detail-ClientStateInfo]", db.Sql.Single()); // R7: TY21+ name per the SDK PDF
        }

        // R8 — a whole-firm read (lacerte_client_query) no longer errors in
        // live: with an empty roster it is simply empty, like sim.
        [Fact]
        public async Task ReadTable_Live_PerClientTable_WithoutClient_EmptyRoster_IsEmpty()
        {
            using var mgr = NewLive(new FakeDb());
            var rows = await mgr.ReadTable(2);
            Assert.Empty(rows);
        }

        [Fact]
        public async Task ReadDetail_Live_MapsNumericColumnsToSimShape()
        {
            var db = new FakeDb
            {
                Answer = _ => Table(
                    new[] { "Series", "Prefix", "Code", "Suffix", "StateAbbr", "CityAbbr", "Source", "TSJ", "ImportSrc", "Amount", "Description" },
                    new object?[] { 11m, "  ", 1m, "", "", "", "", "T ", "", 52000.50m, "Wages      " }),
            };
            using var mgr = NewLive(db);

            var rows = await mgr.ReadDetail("SMIT", seriesFilter: 11);

            var d = Assert.Single(rows);
            Assert.Equal("11", d.Series);
            Assert.Equal("1", d.Code);
            Assert.Equal("T", d.TSJ);
            Assert.Equal(52000.50, d.Amount);
            Assert.Equal("Wages", d.Description);
            Assert.Contains("Series = 11", db.Sql.Single());
        }

        [Fact]
        public async Task ReadEFStatus_Live_ProjectsSimKeys()
        {
            var db = new FakeDb
            {
                Answer = _ => Table(new[] { "ClientId", "EFilingId", "EFId", "InstanceId", "Status", "StatusDate" },
                    new object?[] { "SMIT  ", 1, "E1", "I1", "Accepted ", new DateTime(2025, 3, 1) }),
            };
            using var mgr = NewLive(db);

            var rows = await mgr.ReadEFStatus();

            var r = Assert.Single(rows);
            Assert.Equal(new[] { "ClientId", "EFilingId", "EFId", "InstanceId", "Status", "StatusDate" }, r.Keys.ToArray());
            Assert.Equal("SMIT", r["ClientId"]);
            Assert.Equal("Accepted", r["Status"]);
            Assert.Equal("2025-03-01", r["StatusDate"]);
        }

        // ---------------------------------------------------------------
        // Write read-back verification
        // ---------------------------------------------------------------

        [Fact]
        public async Task VerifyFieldWrite_Live_Match_UsesFreshConnection()
        {
            var db = new FakeDb { Answer = _ => Table(new[] { "C1_0", "C1_5" }, new object?[] { "SMIT", "555-1234     " }) };
            using var mgr = NewLive(db);
            await mgr.ListClients(limit: 1); // warms the cached reader
            var before = db.ConnectionsOpened;

            var v = await mgr.VerifyFieldWrite(1, "SMIT", "C1_5", "555-1234", null, null);

            Assert.True(v.Verified);
            Assert.Equal(before + 1, db.ConnectionsOpened);
        }

        [Fact]
        public async Task VerifyFieldWrite_Live_Mismatch_ReportsReadBack()
        {
            var db = new FakeDb { Answer = _ => Table(new[] { "C1_0", "C1_5" }, new object?[] { "SMIT", "OLD" }) };
            using var mgr = NewLive(db);

            var v = await mgr.VerifyFieldWrite(1, "SMIT", "C1_5", "NEW", null, null);

            Assert.False(v.Verified);
            Assert.Equal("OLD", v.ReadBack);
        }

        [Fact]
        public async Task VerifyFieldWrite_Live_MissingRow_IsNotVerified()
        {
            using var mgr = NewLive(new FakeDb { Answer = _ => Table(new[] { "C1_0" }) });
            var v = await mgr.VerifyFieldWrite(1, "SMIT", "C1_5", "x", null, null);
            Assert.False(v.Verified);
        }

        [Fact]
        public async Task VerifyFieldWrite_Live_AmbiguousSubclientRows_MakesNoClaim()
        {
            var db = new FakeDb { Answer = _ => Table(new[] { "C2_3" }, new object?[] { "a" }, new object?[] { "b" }) };
            using var mgr = NewLive(db);

            var v = await mgr.VerifyFieldWrite(2, "SMIT", "C2_3", "a", 1, null);

            Assert.Null(v.Verified);
            Assert.NotNull(v.Note);
        }

        [Theory]
        [InlineData("Smith", "Smith", true)]
        [InlineData("smith", "SMITH", true)]          // Lacerte upper-cases some fields
        [InlineData("1000", "1,000.00", true)]
        [InlineData("07001", "7001", false)]          // ZIP leading zero is significant
        [InlineData("123-45-6789", "123-45-6788", false)]
        [InlineData("01/02/1980", "1980-01-02", true)]
        [InlineData("01/02/1980", "1980-02-01", false)]
        [InlineData("", "", true)]
        [InlineData("x", "", false)]
        public void ValuesMatch_Cases(string written, string stored, bool expected)
        {
            Assert.Equal(expected, LacerteSessionManager.ValuesMatch(written, stored, out _));
        }

        [Fact]
        public void ValuesMatch_NumericWrite_AgainstDecimalColumn()
        {
            Assert.True(LacerteSessionManager.ValuesMatch(52000.5, 52000.50m, out _));
            Assert.False(LacerteSessionManager.ValuesMatch(52000.5, 52000.49m, out _));
        }

        [Fact]
        public void ValuesMatch_BoolWrite_AgainstCheckboxStorage()
        {
            Assert.True(LacerteSessionManager.ValuesMatch(true, "X", out _));
            Assert.True(LacerteSessionManager.ValuesMatch(false, "", out _));
            Assert.False(LacerteSessionManager.ValuesMatch(true, "", out _));
        }

        // R8 — MCP binds tool args as JsonElement, so a JSON true/false must
        // be compared as a checkbox, not as the text "True"/"False".
        [Theory]
        [InlineData("true", "X", true)]
        [InlineData("true", "Y", true)]
        [InlineData("true", "1", true)]
        [InlineData("false", "", true)]
        [InlineData("false", "N", true)]
        [InlineData("true", "", false)]
        public void ValuesMatch_JsonBoolWrite_AgainstCheckboxStorage(string json, string stored, bool expected)
        {
            var element = System.Text.Json.JsonDocument.Parse(json).RootElement;
            Assert.Equal(expected, LacerteSessionManager.ValuesMatch(element, stored, out _));
        }

        [Theory]
        [InlineData("12152024", "20241215", true)]   // numeric-looking dates in two formats
        [InlineData("100", "200", false)]
        public void ValuesMatch_NumericLookingDates(string written, string stored, bool expected)
        {
            Assert.Equal(expected, LacerteSessionManager.ValuesMatch(written, stored, out _));
        }

        // Clearing a NUMERIC column that reads back as 0 is a match; a text
        // field still holding "0" after a failed clear is not.
        [Fact]
        public void ValuesMatch_ClearedNumericColumn_OnlyForNumberTypes()
        {
            Assert.True(LacerteSessionManager.ValuesMatch("", 0m, out _));
            Assert.True(LacerteSessionManager.ValuesMatch(null, 0.0, out _));
            Assert.False(LacerteSessionManager.ValuesMatch("", 5m, out _));
            Assert.False(LacerteSessionManager.ValuesMatch("", "0", out _));
            Assert.False(LacerteSessionManager.ValuesMatch("", "0.00", out _));
        }

        [Fact]
        public void NormalizeLiveRow_Data4_MapsC4_1ToSubClientId()
        {
            var row = LacerteSessionManager.NormalizeLiveRow(4,
                new Dictionary<string, object?> { ["C4_0"] = "ACME", ["C4_1"] = 2m, ["C4_G1"] = "CA" });
            Assert.Equal(2, row["subClientId"]);
            Assert.Equal("CA", row["stateAbbrev"]);

            var bad = LacerteSessionManager.NormalizeLiveRow(2,
                new Dictionary<string, object?> { ["C2_0"] = "ACME", ["C2_1"] = "Alice" });
            Assert.False(bad.ContainsKey("subClientId")); // non-numeric never invents an id
        }

        [Fact]
        public async Task ReadClient_Live_RequiresExactKey_NotPrefixMatch()
        {
            // An xBase driver with SET EXACT OFF can answer C1_0 = '10' with 1001.
            var db = new FakeDb { Answer = _ => Table(new[] { "C1_0" }, new object?[] { "1001" }, new object?[] { "10" }) };
            using var mgr = NewLive(db);
            var row = await mgr.ReadClient("10");
            Assert.NotNull(row);
            Assert.Equal("10", row!["clientNumber"]);
        }

        [Fact]
        public async Task ReadTable_Live_WholeFirm_GlobalTable_NoClientNumber()
        {
            var db = new FakeDb
            {
                Answer = sql => sql.Contains("DATA5-Status Info")
                    ? Table(new[] { "C5_0", "C5_3" }, new object?[] { "SMIT", "a" }, new object?[] { "BROW", "b" })
                    : Table(new[] { "C1_0" }),
            };
            using var mgr = NewLive(db);
            var rows = await mgr.ReadTable(5);
            Assert.Equal(new[] { "BROW", "SMIT" }, rows.Select(r => (string)r["clientNumber"]!).ToArray());
            Assert.Contains("select * from [DATA5-Status Info]", db.Sql);
        }

        [Fact]
        public async Task ReadTable_Live_WholeFirm_PerClientTables_WalkRoster()
        {
            var db = new FakeDb
            {
                Answer = sql =>
                {
                    if (sql.Contains("DATA1-Client Info")) return Table(new[] { "C1_0" }, new object?[] { "SMIT" }, new object?[] { "ACME" });
                    if (sql.Contains("[ACME-Detail-SubClientInfo]")) return Table(new[] { "C2_1", "C2_3" }, new object?[] { 1, "Alice" });
                    if (sql.Contains("[SMIT-Detail-SubClientInfo]")) throw new LacerteSDKError(StatusCodes.DBNotSupported); // no table: no subclients
                    return Table(new[] { "C2_1" });
                },
            };
            using var mgr = NewLive(db, new StubBridge { NewApis = true });
            var rows = await mgr.ReadTable(2);
            var r = Assert.Single(rows);
            Assert.Equal("ACME", r["clientNumber"]);
            Assert.Equal(1, r["subClientId"]);
        }

        [Fact]
        public void StatusDateOnOrAfter_ExactWatermark()
        {
            var since = new DateTime(2024, 3, 1, 12, 0, 0, DateTimeKind.Utc);
            Assert.False(LacerteSessionManager.StatusDateOnOrAfter("2024-03-01T11:59:59", since));
            Assert.True(LacerteSessionManager.StatusDateOnOrAfter("2024-03-01T12:00:00", since));
            Assert.True(LacerteSessionManager.StatusDateOnOrAfter(new DateTime(2024, 3, 2), since));
            Assert.False(LacerteSessionManager.StatusDateOnOrAfter(null, since));
        }

        // ---------------------------------------------------------------
        // DATA2–7 table names (first real-data run, TY2025: per-client
        // "<client>-Detail-…" tables, DATA6-Tax Info, no DATA2/3/4 tables)
        // ---------------------------------------------------------------

        private static LacerteSDKError NoSuchTable() => new LacerteSDKError(StatusCodes.DBNotSupported);

        private static LacerteSessionManager NewLiveYear(FakeDb db, int year, bool newApis)
        {
            var mgr = NewLive(db, new StubBridge { NewApis = newApis });
            mgr.SetContext(year >= 2021 ? @"C:\Lacerte\25Tax\IData" : @"C:\Lacerte\19Tax\IData", year, 'I');
            return mgr;
        }

        [Fact]
        public async Task Subclients_Ty21Plus_ReadFromThePerClientDetailTable()
        {
            var db = new FakeDb
            {
                Answer = sql => sql.Contains("[ACME-Detail-SubClientInfo]")
                    ? Table(new[] { "C2_1", "C2_3" }, new object?[] { 1, "Alice" })
                    : throw NoSuchTable(),
            };
            using var mgr = NewLiveYear(db, 2025, newApis: true);

            var rows = await mgr.ReadSubclients("ACME");

            Assert.Equal("ACME", Assert.Single(rows)["clientNumber"]);
            Assert.Equal("select * from [ACME-Detail-SubClientInfo]", db.Sql.Single());
        }

        [Theory]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public async Task Ty21Plus_MissingPerClientTable_IsAnError_NotZeroRows(int table)
        {
            // Every table is "missing" EXCEPT the shared DATA2/3/4, which a driver that
            // answers a missing table with no rows would make look like a real, empty table.
            var db = new FakeDb { Answer = sql => sql.Contains("[DATA") ? Table(new[] { "C2_0" }) : throw NoSuchTable() };
            using var mgr = NewLiveYear(db, 2025, newApis: true);

            var ex = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.ReadTable(table, "ZZTEST1"));

            Assert.Equal(SyntheticStatusCodes.TableNotFound, ex.StatusCode);
            Assert.Equal("TableNotFound", ex.StatusName);
            Assert.Contains("This is an error, not an empty result", (string)ex.Context["reason"]!);
            Assert.Contains("ZZTEST1-Detail-", string.Join(",", (string[])ex.Context["tablesTried"]!));
            Assert.DoesNotContain(db.Sql, q => q.Contains("[DATA"));   // the shared table was never asked
        }

        [Fact]
        public async Task Ty21Plus_NewApisProbeSaysNo_StillReadsPerClientTablesFirst()
        {
            var db = new FakeDb { Answer = sql => sql.Contains("[ACME-Detail-ClientStateInfo]") ? Table(new[] { "C3_G1" }, new object?[] { "CA" }) : throw NoSuchTable() };
            using var mgr = NewLiveYear(db, 2025, newApis: false);

            var rows = await mgr.ReadStates("ACME");

            Assert.Equal("CA", Assert.Single(rows)["stateAbbrev"]);
            Assert.DoesNotContain(db.Sql, q => q.Contains("[DATA3-"));
        }

        [Fact]
        public async Task PreTy21_ReadsTheSharedTableFilteredByClient()
        {
            var db = new FakeDb { Answer = sql => sql.Contains("[DATA2-Subclient Info]") ? Table(new[] { "C2_0", "C2_1" }, new object?[] { "ACME", 1 }) : throw NoSuchTable() };
            using var mgr = NewLiveYear(db, 2019, newApis: false);

            var rows = await mgr.ReadSubclients("ACME");

            Assert.Single(rows);
            Assert.Equal("select * from [DATA2-Subclient Info] where C2_0 = 'ACME'", db.Sql.Single());
        }

        [Fact]
        public async Task TableList_PicksTheNameThatExists_WithoutTryingTheOthers()
        {
            var db = new FakeDb
            {
                TableNames = new[] { "DATA1-Client Info", "ACME-SubClientInfo", "DATA5-Status Info" },
                Answer = sql => Table(new[] { "C2_1" }, new object?[] { 1 }),
            };
            using var mgr = NewLiveYear(db, 2025, newApis: true);

            await mgr.ReadSubclients("ACME");

            Assert.Equal("select * from [ACME-SubClientInfo]", db.Sql.Single());
        }

        [Fact]
        public async Task TableList_TableNotListed_IsAnError_WithoutAQuery()
        {
            // The driver would answer any query with rows; the list says the table isn't there.
            var db = new FakeDb
            {
                TableNames = new[] { "DATA1-Client Info", "DATA5-Status Info", "SMIT-Detail-ClientStateInfo" },
                Answer = sql => Table(new[] { "C3_G1" }, new object?[] { "CA" }),
            };
            using var mgr = NewLiveYear(db, 2025, newApis: true);

            var ex = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.ReadStates("ZZTEST1"));

            Assert.Equal(SyntheticStatusCodes.TableNotFound, ex.StatusCode);
            Assert.Empty(db.Sql);
        }

        [Fact]
        public async Task TableList_SharedTableListed_IsUsedForATy21PlusYear()
        {
            var db = new FakeDb
            {
                TableNames = new[] { "DATA1-Client Info", "DATA3-State Client Info" },
                Answer = sql => Table(new[] { "C3_0", "C3_G1" }, new object?[] { "ACME", "NY" }),
            };
            using var mgr = NewLiveYear(db, 2024, newApis: true);

            var rows = await mgr.ReadStates("ACME");

            Assert.Single(rows);
            Assert.Equal("select * from [DATA3-State Client Info] where C3_0 = 'ACME'", db.Sql.Single());
        }

        [Fact]
        public async Task TableList_WithoutTheClientRoster_IsNotTrusted()
        {
            // A list in some unexpected form must not turn a read that works into "missing".
            var db = new FakeDb
            {
                TableNames = new[] { "dbo.something" },
                Answer = sql => sql.Contains("[ACME-Detail-SubClientInfo]") ? Table(new[] { "C2_1" }, new object?[] { 1 }) : throw NoSuchTable(),
            };
            using var mgr = NewLiveYear(db, 2025, newApis: true);

            Assert.Single(await mgr.ReadSubclients("ACME"));
        }

        [Fact]
        public async Task Data6_ReadsTaxInfo_AndFallsBackToTheOlderName()
        {
            var db = new FakeDb { Answer = sql => sql.Contains("[DATA6-Display Info]") ? Table(new[] { "C6_0", "C6_1" }, new object?[] { "ACME", "x" }) : throw NoSuchTable() };
            using var mgr = NewLiveYear(db, 2019, newApis: false);

            var rows = await mgr.ReadTable(6, "ACME");

            Assert.Single(rows);
            Assert.Equal(new[]
            {
                "select * from [DATA6-Tax Info] where C6_0 = 'ACME'",
                "select * from [DATA6-Display Info] where C6_0 = 'ACME'",
            }, db.Sql.ToArray());

            // The name that worked is remembered for this connection.
            db.Sql.Clear();
            await mgr.ReadTable(6, "ACME");
            Assert.Equal("select * from [DATA6-Display Info] where C6_0 = 'ACME'", db.Sql.Single());
        }

        [Fact]
        public async Task Data6_NeitherNameExists_IsAnErrorNamingBoth()
        {
            var db = new FakeDb { Answer = _ => throw NoSuchTable() };
            using var mgr = NewLiveYear(db, 2025, newApis: true);

            var ex = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.ReadTable(6, "ACME"));

            Assert.Equal(new[] { "DATA6-Tax Info", "DATA6-Display Info" }, (string[])ex.Context["tablesTried"]!);
        }

        [Fact]
        public async Task WholeFirm_Ty21Plus_WalksTheRoster_AndNeverAsksForASharedTable()
        {
            var db = new FakeDb
            {
                Answer = sql =>
                {
                    if (sql.Contains("DATA1-Client Info")) return Table(new[] { "C1_0" }, new object?[] { "ACME" }, new object?[] { "ZZTEST1" });
                    if (sql.Contains("[ACME-Detail-ClientStateInfo]")) return Table(new[] { "C3_G1" }, new object?[] { "CA" });
                    if (sql.Contains("[DATA")) return Table(new[] { "C3_0" });
                    throw NoSuchTable();
                },
            };
            using var mgr = NewLiveYear(db, 2025, newApis: true);

            var rows = await mgr.ReadTable(3);

            Assert.Equal("ACME", Assert.Single(rows)["clientNumber"]);
            Assert.DoesNotContain(db.Sql, q => q.Contains("[DATA3-"));
        }

        // ---------------------------------------------------------------
        // lacerte_client_create reports what the driver shows about the new
        // client, and never calls it verified (TY2025: ZZTEST1 was in DATA1
        // but not in Lacerte; ZZTEST2 passed every check and was not in
        // Lacerte either). Live creates are off unless allowed (9025).
        // ---------------------------------------------------------------

        private static async Task<System.Text.Json.JsonElement> CreateZzTest2Async(FakeDb db)
        {
            using var mgr = NewLiveYear(db, 2025, newApis: true);
            mgr.SdkCreateAllowed = true;
            mgr.SetContext(@"C:\Lacerte\25Tax\IData", 2025, 'I');
            var json = await new LacertMCP.Server.Tools.CreateClientTools(mgr).LacerteClientCreate(
                "ZZTEST2", "Individual", "Test", "McpClient", "test@example.com");
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            Assert.True(doc.RootElement.GetProperty("success").GetBoolean(), json);
            return doc.RootElement.GetProperty("result").Clone();
        }

        private static string? Str(System.Text.Json.JsonElement e, string name)
            => e.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;

        [Fact]
        public async Task ClientCreate_SkeletonRecord_NamesWhatIsMissing_AndIsNeverVerified()
        {
            // What the PC showed for ZZTEST1: in DATA1, no status row, none of the
            // per-client tables every real client has.
            var db = new FakeDb
            {
                TableNames = new[] { "DATA1-Client Info", "DATA5-Status Info", "REAL1-Detail", "REAL1-Detail-SubClientInfo" },
                Answer = sql => sql.Contains("[DATA1-Client Info]")
                    ? Table(new[] { "C1_0", "C1_2", "C1_4" }, new object?[] { "ZZTEST2", "Test", "McpClient" })
                    : sql.Contains("[DATA5-Status Info]") ? Table(new[] { "C5_0" }) : throw NoSuchTable(),
            };

            var result = await CreateZzTest2Async(db);

            Assert.Equal(StatusCodes.Success, result.GetProperty("statusCode").GetInt32());
            Assert.False(result.GetProperty("confirmedInLacerte").GetBoolean());
            Assert.False(result.TryGetProperty("verified", out _));
            Assert.False(result.TryGetProperty("verification", out _));
            // The number the SDK did not return is read from the roster.
            Assert.Equal("ZZTEST2", result.GetProperty("clientNumber").GetString());
            var warning = Str(result, "warning");
            Assert.StartsWith("Created; not confirmed visible in Lacerte. The operator must check that Lacerte lists and opens ZZTEST2 before any write to it.", warning);
            Assert.Contains("found a problem", warning);
            Assert.Contains("no status row", warning);
            Assert.Contains("detail tables do not exist", warning);
            Assert.Contains("Do not re-run the create", warning);
            var c = result.GetProperty("checks");
            Assert.True(c.GetProperty("inRoster").GetBoolean());
            Assert.False(c.GetProperty("hasStatusRow").GetBoolean());
            Assert.False(c.GetProperty("hasDetailTables").GetBoolean());
        }

        [Fact]
        public async Task ClientCreate_PassingEveryCheck_IsStillNotConfirmed()
        {
            // ZZTEST2 on the PC: roster row, status row and detail tables all there,
            // and Lacerte still did not list or open it. Passing is not confirming.
            var db = new FakeDb
            {
                TableNames = new[] { "DATA1-Client Info", "DATA5-Status Info", "ZZTEST2-Detail", "ZZTEST2-Detail-SubClientInfo" },
                Answer = sql => sql.Contains("[DATA1-Client Info]")
                    ? Table(new[] { "C1_0", "C1_2", "C1_4" }, new object?[] { "ZZTEST2", "Test", "McpClient" })
                    : sql.Contains("[DATA5-Status Info]") ? Table(new[] { "C5_0", "C5_1" }, new object?[] { "ZZTEST2", "1" }) : throw NoSuchTable(),
            };

            var result = await CreateZzTest2Async(db);

            Assert.False(result.GetProperty("confirmedInLacerte").GetBoolean());
            Assert.False(result.TryGetProperty("verified", out _));
            Assert.False(result.TryGetProperty("note", out _));
            Assert.Equal("ZZTEST2", result.GetProperty("clientNumber").GetString());
            var warning = Str(result, "warning");
            Assert.Contains("not confirmed visible in Lacerte", warning);
            Assert.Contains("cannot confirm it", warning);
            Assert.DoesNotContain("found a problem", warning);
            var c = result.GetProperty("checks");
            Assert.True(c.GetProperty("inRoster").GetBoolean());
            Assert.True(c.GetProperty("hasStatusRow").GetBoolean());
            Assert.True(c.GetProperty("hasDetailTables").GetBoolean());
        }

        [Fact]
        public async Task ClientCreate_NotInTheRoster_SaysSo()
        {
            var db = new FakeDb
            {
                TableNames = new[] { "DATA1-Client Info", "DATA5-Status Info" },
                Answer = sql => sql.Contains("[DATA1-Client Info]") ? Table(new[] { "C1_0" }) : throw NoSuchTable(),
            };

            var result = await CreateZzTest2Async(db);

            Assert.False(result.GetProperty("confirmedInLacerte").GetBoolean());
            Assert.Contains("not in the client list", Str(result, "warning"));
        }

        [Fact]
        public async Task ClientCreate_WhenNothingCanBeReadBack_SaysWhatWasNotChecked()
        {
            var db = new FakeDb { Answer = _ => throw new LacerteSDKError(StatusCodes.DBFNotAccessable) };

            var result = await CreateZzTest2Async(db);

            Assert.False(result.GetProperty("confirmedInLacerte").GetBoolean());
            Assert.Contains("not confirmed visible in Lacerte", Str(result, "warning"));
            Assert.Contains("Not checked: roster", Str(result, "warning"));
            Assert.DoesNotContain("found a problem", Str(result, "warning"));
        }

        [Fact]
        public async Task ClientCreate_Live_IsRefusedByDefault_AndNothingReachesTheSdk()
        {
            var bridge = new CountingCreateBridge();
            var db = new FakeDb();
            using var mgr = NewLive(db, bridge);
            mgr.SetContext(@"C:\Lacerte\25Tax\IData", 2025, 'I');

            var json = await new LacertMCP.Server.Tools.CreateClientTools(mgr).LacerteClientCreate(
                "ZZTEST4", "Individual", "Test", "McpClient", "test@example.com");

            using var doc = System.Text.Json.JsonDocument.Parse(json);
            Assert.False(doc.RootElement.GetProperty("success").GetBoolean(), json);
            Assert.Equal(SyntheticStatusCodes.ClientCreateDisabled, doc.RootElement.GetProperty("statusCode").GetInt32());
            Assert.Equal("ClientCreateDisabled", doc.RootElement.GetProperty("statusName").GetString());
            Assert.Contains("LACERTE_ALLOW_SDK_CREATE=1", json);
            Assert.Equal(0, bridge.Creates);
            Assert.Empty(db.Sql);
        }

        [Fact]
        public async Task ClientCreate_Live_DryRun_StillWorksWhenCreatesAreOff()
        {
            var bridge = new CountingCreateBridge();
            using var mgr = NewLive(new FakeDb(), bridge);

            var json = await new LacertMCP.Server.Tools.CreateClientTools(mgr).LacerteClientCreate(
                "ZZTEST4", "Individual", "Test", "McpClient", "test@example.com", dryRun: true);

            using var doc = System.Text.Json.JsonDocument.Parse(json);
            Assert.True(doc.RootElement.GetProperty("success").GetBoolean(), json);
            Assert.Equal(0, bridge.Creates);
        }

        [Fact]
        public async Task ClientCreateBulk_Live_IsRefusedBeforeAnyRow_ByDefault()
        {
            var bridge = new CountingCreateBridge();
            using var mgr = NewLive(new FakeDb(), bridge);
            var entries = new[]
            {
                new LacertMCP.Server.Tools.ClientCreateBulkTools.BulkCreateEntry { ClientId = "ZZA", TaxType = "Individual", FirstName = "A", LastName = "B", EmailId = "a@x.com" },
                new LacertMCP.Server.Tools.ClientCreateBulkTools.BulkCreateEntry { ClientId = "ZZB", TaxType = "Individual", FirstName = "A", LastName = "B", EmailId = "b@x.com" },
            };

            var json = await new LacertMCP.Server.Tools.ClientCreateBulkTools(mgr).LacerteClientCreateBulk(entries);

            using var doc = System.Text.Json.JsonDocument.Parse(json);
            Assert.False(doc.RootElement.GetProperty("success").GetBoolean(), json);
            Assert.Equal(SyntheticStatusCodes.ClientCreateDisabled, doc.RootElement.GetProperty("statusCode").GetInt32());
            Assert.Contains("\"entryCount\":2", json);
            Assert.Equal(0, bridge.Creates);

            // A dry run of the same batch still runs.
            var dry = await new LacertMCP.Server.Tools.ClientCreateBulkTools(mgr).LacerteClientCreateBulk(entries, dryRun: true);
            using var dryDoc = System.Text.Json.JsonDocument.Parse(dry);
            Assert.True(dryDoc.RootElement.GetProperty("success").GetBoolean(), dry);
            Assert.Equal(2, dryDoc.RootElement.GetProperty("result").GetProperty("succeededCount").GetInt32());
            Assert.Equal(0, bridge.Creates);
        }

        [Fact]
        public async Task ClientCreateBulk_Live_WhenAllowed_EveryRowCarriesTheWarning()
        {
            var db = new FakeDb
            {
                TableNames = new[] { "DATA1-Client Info", "DATA5-Status Info", "ZZA-Detail", "ZZB-Detail" },
                Answer = sql => sql.Contains("C1_0 = 'ZZA'") ? Table(new[] { "C1_0" }, new object?[] { "ZZA" })
                    : sql.Contains("C1_0 = 'ZZB'") ? Table(new[] { "C1_0" }, new object?[] { "ZZB" })
                    : sql.Contains("[DATA5-Status Info]") ? Table(new[] { "C5_0" }, new object?[] { "ZZA" })
                    : Table(new[] { "C1_0" }),
            };
            using var mgr = NewLive(db, new CountingCreateBridge());
            mgr.SdkCreateAllowed = true;
            var entries = new[]
            {
                new LacertMCP.Server.Tools.ClientCreateBulkTools.BulkCreateEntry { ClientId = "ZZA", TaxType = "Individual", FirstName = "A", LastName = "B", EmailId = "a@x.com" },
                new LacertMCP.Server.Tools.ClientCreateBulkTools.BulkCreateEntry { ClientId = "ZZB", TaxType = "Individual", FirstName = "A", LastName = "B", EmailId = "b@x.com" },
            };

            var json = await new LacertMCP.Server.Tools.ClientCreateBulkTools(mgr).LacerteClientCreateBulk(entries);

            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var r = doc.RootElement.GetProperty("result");
            Assert.Equal(2, r.GetProperty("createdCount").GetInt32());
            Assert.Contains("none is confirmed visible in Lacerte", Str(r, "warning"));
            Assert.False(r.TryGetProperty("unverifiedCount", out _));
            foreach (var row in r.GetProperty("rows").EnumerateArray())
            {
                Assert.False(row.GetProperty("confirmedInLacerte").GetBoolean());
                Assert.False(row.TryGetProperty("verified", out _));
                Assert.Contains("not confirmed visible in Lacerte", Str(row, "warning"));
                Assert.True(row.GetProperty("checks").GetProperty("inRoster").GetBoolean());
            }
        }

        [Fact]
        public void SdkCreate_IsAllowedOnlyByTheEnvVarSetToOne()
        {
            LacerteSessionManager Make(string? value)
            {
                var ctor = typeof(LacerteSessionManager).GetConstructor(
                    BindingFlags.NonPublic | BindingFlags.Instance, null,
                    new[] { typeof(ILacerteBridge), typeof(IDictionary<string, string?>) }, null);
                var env = new Dictionary<string, string?> { [LacerteSessionManager.SdkCreateEnvVar] = value };
                return (LacerteSessionManager)ctor!.Invoke(new object?[] { new StubBridge(), env });
            }
            using (var on = Make("1")) Assert.True(on.SdkCreateAllowed);
            using (var off = Make("true")) Assert.False(off.SdkCreateAllowed);
            using (var unset = Make(null)) Assert.False(unset.SdkCreateAllowed);
        }

        [Fact]
        public void TableNotFound_HasItsOwnStatus_WithTheSameContext()
        {
            var ex = LiveTables.Missing(2, "ZZTEST1", new[] { "ZZTEST1-Detail-SubClientInfo", "DATA2-Subclient Info" });
            Assert.Equal(SyntheticStatusCodes.TableNotFound, ex.StatusCode);
            Assert.Equal("TableNotFound", ex.StatusName);
            Assert.Equal("ZZTEST1", ex.Context["clientNumber"]);
            Assert.Contains("This is an error, not an empty result", (string)ex.Context["reason"]!);
            Assert.Contains("lacerte_client_check", SyntheticStatusCodes.StatusTable[SyntheticStatusCodes.TableNotFound].Remediation);
        }

        // ---------------------------------------------------------------
        // lacerte_client_check over the live read path
        // ---------------------------------------------------------------

        [Fact]
        public async Task ClientCheck_Live_FlagsColumnsEmptyOnlyForTheSkeleton_NamesOnly()
        {
            // Five real clients with preparer (C1_90) and resident state (C1_91);
            // the skeleton has neither, and no status row.
            var roster = new List<object?[]>
            {
                new object?[] { "AAA1", "Ann", "P1", "CA" },
                new object?[] { "BBB2", "Bob", "P1", "NY" },
                new object?[] { "CCC3", "Cid", "P2", "TX" },
                new object?[] { "DDD4", "Dee", "P1", "CA" },
                new object?[] { "EEE5", "Eve", "P3", "WA" },
                new object?[] { "ZZTEST2", "Test", null, "  " },
            };
            var cols = new[] { "C1_0", "C1_2", "C1_90", "C1_91" };
            var db = new FakeDb
            {
                Answer = sql =>
                {
                    if (sql.Contains("[DATA1-Client Info]") && sql.Contains("C1_0 = 'ZZTEST2'")) return Table(cols, roster[5]);
                    if (sql.Contains("[DATA1-Client Info]")) return Table(cols, roster.ToArray());
                    if (sql.Contains("[DATA5-Status Info]") && sql.Contains("'ZZTEST2'")) return Table(new[] { "C5_0", "C5_3" });
                    if (sql.Contains("[DATA5-Status Info]")) return Table(new[] { "C5_0", "C5_3" }, new object?[] { "X", 0 });
                    throw NoSuchTable();
                },
            };
            using var mgr = NewLiveYear(db, 2025, newApis: true);

            var json = await new LacertMCP.Server.Tools.ClientsTools(mgr).LacerteClientCheck("ZZTEST2");

            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var r = doc.RootElement.GetProperty("result");
            Assert.Equal("gaps", r.GetProperty("finding").GetString());
            Assert.Equal(5, r.GetProperty("sampleSize").GetInt32());
            var tables = r.GetProperty("tables").EnumerateArray().ToList();
            var data1 = tables.Single(t => t.GetProperty("table").GetInt32() == 1);
            Assert.Equal(new[] { "C1_90", "C1_91" }, data1.GetProperty("emptyHereFilledElsewhere").EnumerateArray().Select(g => g.GetProperty("column").GetString()).ToArray());
            var data5 = tables.Single(t => t.GetProperty("table").GetInt32() == 5);
            Assert.False(data5.GetProperty("clientHasRows").GetBoolean());
            Assert.Contains("no rows in status (DATA5)", r.GetProperty("summary").GetString());
            // Names and counts only: no value of any client, and no other client's number.
            foreach (var secret in new[] { "Ann", "P1", "CA", "AAA1", "BBB2" }) Assert.DoesNotContain("\"" + secret + "\"", json);
        }

        [Fact]
        public async Task ClientCheck_Live_AClientLikeTheOthers_IsNothingFound_AndSaysThatProvesNothing()
        {
            var cols = new[] { "C1_0", "C1_2", "C1_90" };
            var db = new FakeDb
            {
                Answer = sql =>
                {
                    if (sql.Contains("[DATA1-Client Info]") && sql.Contains("C1_0 = 'ZZTEST3'")) return Table(cols, new object?[] { "ZZTEST3", "Test", "P1" });
                    if (sql.Contains("[DATA1-Client Info]"))
                        return Table(cols, new object?[] { "AAA1", "Ann", "P1" }, new object?[] { "BBB2", "Bob", "P2" }, new object?[] { "CCC3", "Cid", "P1" }, new object?[] { "ZZTEST3", "Test", "P1" });
                    if (sql.Contains("[DATA5-Status Info]")) return Table(new[] { "C5_0", "C5_3" }, new object?[] { "X", 1 });
                    throw NoSuchTable();
                },
            };
            using var mgr = NewLiveYear(db, 2025, newApis: true);

            var json = await new LacertMCP.Server.Tools.ClientsTools(mgr).LacerteClientCheck("ZZTEST3");

            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var r = doc.RootElement.GetProperty("result");
            Assert.Equal("nothing found", r.GetProperty("finding").GetString());
            Assert.Contains("does not prove Lacerte shows the client", r.GetProperty("summary").GetString());
            Assert.Equal(3, r.GetProperty("sampleSize").GetInt32());
        }

        private sealed class CountingCreateBridge : ILacerteBridge
        {
            public int Creates;
            public int Register(string appName, string appId, int taxYear) => StatusCodes.AccessGranted;
            public void Dispose() { }
            public IReadOnlyList<IReadOnlyDictionary<string, object?>> ListClients(string dataPath, int year, char module) => throw new NotSupportedException();
            public IReadOnlyDictionary<string, object?>? ReadClient(string dataPath, int year, char module, string clientNumber) => throw new NotSupportedException();
            public IReadOnlyList<IReadOnlyDictionary<string, object?>> ReadTable(string dataPath, int year, char module, int table, string? clientNumber = null, string? stateAbbrev = null) => throw new NotSupportedException();
            public bool CanUseNewApis(string appId, int year, char module) => true;
            public int WriteField(string appId, string dataPath, int year, char module, int table, int rowNum, string field, object? value) => StatusCodes.Success;
            public int UpdateTaxReturn(string appId, string dataPath, int year, char module, int table, string clientNumber, string field, object? value, int? subClientId, string? stateAbbrev) => StatusCodes.Success;
            public int WriteDetail(string appId, string dataPath, int year, char module, string clientNumber, DetailRow row, int? replaceIndex) => StatusCodes.Success;
            public BridgeCreateClientResult CreateClient(string appId, string dataPath, int year, char module, string clientId, string taxType, string? firstName, string? lastName, string? emailId)
            {
                Creates++;
                return new BridgeCreateClientResult(StatusCodes.Success, clientId);
            }
        }
    }
}
