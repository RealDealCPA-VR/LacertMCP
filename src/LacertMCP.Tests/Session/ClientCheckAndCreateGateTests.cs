using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Session;
using LacertMCP.Server.Session.Fixtures;
using LacertMCP.Server.Tools;
using LacertMCP.Tests.Tools;
using Xunit;

namespace LacertMCP.Tests.Session
{
    /// <summary>
    /// Round 4 (2026-12): a created client is never "verified" (ZZTEST2 passed
    /// every ODBC check and Lacerte did not show it); lacerte_client_check
    /// compares a client's records with other clients'; the health check signs
    /// for the sign-in year. Live-path versions are in LiveReadPathTests.
    /// </summary>
    public class ClientCheckAndCreateGateTests
    {
        private static IReadOnlyDictionary<string, object?> Row(params (string Key, object? Value)[] cells)
            => cells.ToDictionary(c => c.Key, c => c.Value, StringComparer.OrdinalIgnoreCase);

        private static IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows(params IReadOnlyDictionary<string, object?>[] rows) => rows;

        // ---------------------------------------------------------------
        // The comparison itself
        // ---------------------------------------------------------------

        [Fact]
        public void Compare_OneOtherSkeletonInTheSample_DoesNotHideAGap()
        {
            // Ten sampled clients, one of them another skeleton: 9 of 10 is >= 90%.
            var sampled = Enumerable.Range(0, 9).Select(i => (IReadOnlyList<IReadOnlyDictionary<string, object?>>?)Rows(Row(("C1_90", "P1"))))
                .Append(Rows(Row(("C1_90", null)))).ToList();

            var t = LacerteSessionManager.Compare(1, "client list (DATA1)", Rows(Row(("C1_90", "  "))), sampled);

            var gap = Assert.Single(t.EmptyHereFilledElsewhere);
            Assert.Equal("C1_90", gap.Column);
            Assert.Equal(9, gap.FilledIn);
            Assert.Equal(10, gap.Of);
        }

        [Fact]
        public void Compare_AColumnMostOthersLeaveEmpty_IsNotReported()
        {
            var sampled = Enumerable.Range(0, 10).Select(i => (IReadOnlyList<IReadOnlyDictionary<string, object?>>?)Rows(Row(("C1_77", i < 8 ? "x" : null)))).ToList();

            var t = LacerteSessionManager.Compare(1, "client list (DATA1)", Rows(Row(("C1_77", null))), sampled);

            Assert.Empty(t.EmptyHereFilledElsewhere);
        }

        [Fact]
        public void Compare_ZeroAndFalseCountAsFilled_BlankTextDoesNot()
        {
            Assert.True(LacerteSessionManager.IsFilled(0));
            Assert.True(LacerteSessionManager.IsFilled(false));
            Assert.False(LacerteSessionManager.IsFilled(null));
            Assert.False(LacerteSessionManager.IsFilled(DBNull.Value));
            Assert.False(LacerteSessionManager.IsFilled("   "));
            Assert.True(LacerteSessionManager.IsFilled("N"));
        }

        [Fact]
        public void Compare_TooFewClientsWithRows_IsNotCompared()
        {
            var sampled = new List<IReadOnlyList<IReadOnlyDictionary<string, object?>>?>
            {
                Rows(Row(("C5_1", "1"))), Rows(Row(("C5_1", "1"))), Rows(), null,
            };

            var t = LacerteSessionManager.Compare(5, "status (DATA5)", Rows(), sampled);

            Assert.NotNull(t.NotChecked);
            Assert.Equal(2, t.SampledWithRows);
            Assert.Equal(1, t.SampledUnreadable);
        }

        [Fact]
        public void Compare_MetaKeysAreNotColumns()
        {
            var sampled = Enumerable.Range(0, 5).Select(i => (IReadOnlyList<IReadOnlyDictionary<string, object?>>?)Rows(Row(("clientNumber", "A" + i), ("stateAbbrev", "CA"), ("C3_1", "x")))).ToList();

            var t = LacerteSessionManager.Compare(3, "x", Rows(Row(("clientNumber", "Z"), ("C3_1", "x"))), sampled);

            Assert.Empty(t.EmptyHereFilledElsewhere);
            Assert.Equal(1, t.ColumnsCompared);
        }

        [Fact]
        public void Spread_TakesItemsFromTheWholeList()
        {
            var items = Enumerable.Range(0, 100).ToList();
            Assert.Equal(new[] { 0, 25, 50, 75 }, LacerteSessionManager.Spread(items, 4));
            Assert.Equal(3, LacerteSessionManager.Spread(new[] { 1, 2, 3 }, 20).Count);
        }

        // ---------------------------------------------------------------
        // lacerte_client_check in simulation
        // ---------------------------------------------------------------

        [Fact]
        public async Task ClientCheck_Sim_ACreatedClient_ShowsGaps_LikeALiveSkeleton()
        {
            // TY2020 Individual: three seed clients (the check needs three to compare).
            var mgr = ToolTestHelpers.NewSimManager();
            mgr.SetContext(SeedData.DataPathIData2020, 2020, 'I');
            var created = ToolTestHelpers.Parse(await new CreateClientTools(mgr).LacerteClientCreate("ZZTEST9", "Individual", "Test", "McpClient", "t@example.com"));
            var number = created.GetProperty("result").GetProperty("clientNumber").GetString()!;

            var json = await new ClientsTools(mgr).LacerteClientCheck(number);

            var r = ToolTestHelpers.Parse(json).GetProperty("result");
            Assert.Equal("gaps", r.GetProperty("finding").GetString());
            var data1 = r.GetProperty("tables").EnumerateArray().Single(t => t.GetProperty("table").GetInt32() == 1);
            Assert.Contains("FilingStatus", data1.GetProperty("emptyHereFilledElsewhere").EnumerateArray().Select(g => g.GetProperty("column").GetString()));
            var data5 = r.GetProperty("tables").EnumerateArray().Single(t => t.GetProperty("table").GetInt32() == 5);
            Assert.False(data5.GetProperty("clientHasRows").GetBoolean());
            Assert.DoesNotContain("McpClient", json);
        }

        [Fact]
        public async Task ClientCheck_Sim_UnknownClient_IsNotFound()
        {
            var mgr = ToolTestHelpers.NewSimManager();
            mgr.SetContext(SeedData.DataPathIData2024, 2024, 'I');

            var r = ToolTestHelpers.Parse(await new ClientsTools(mgr).LacerteClientCheck("NOPE")).GetProperty("result");

            Assert.False(r.GetProperty("found").GetBoolean());
            Assert.Contains("lacerte_client_find", r.GetProperty("hint").GetString());
        }

        [Fact]
        public async Task ClientCheck_SampleSizeOutOfRange_IsInvalidArgument()
        {
            var mgr = ToolTestHelpers.NewSimManager();
            mgr.SetContext(SeedData.DataPathIData2024, 2024, 'I');

            var root = ToolTestHelpers.Parse(await new ClientsTools(mgr).LacerteClientCheck("1001", 51));

            Assert.False(root.GetProperty("success").GetBoolean());
            Assert.Equal(SyntheticStatusCodes.InvalidArgument, root.GetProperty("statusCode").GetInt32());
        }

        // ---------------------------------------------------------------
        // Create: same answer shape in both modes; simulation is never gated
        // ---------------------------------------------------------------

        [Fact]
        public async Task ClientCreate_Sim_IsNotGated_AndAnswersLikeLive()
        {
            var mgr = ToolTestHelpers.NewSimManager();
            mgr.SetContext(SeedData.DataPathIData2024, 2024, 'I');
            Assert.False(mgr.SdkCreateAllowed);

            var r = ToolTestHelpers.Parse(await new CreateClientTools(mgr).LacerteClientCreate("ZZSIM1", "Individual", "Test", "McpClient", "t@example.com")).GetProperty("result");

            Assert.Equal(StatusCodes.Success, r.GetProperty("statusCode").GetInt32());
            Assert.False(r.GetProperty("confirmedInLacerte").GetBoolean());
            Assert.False(r.TryGetProperty("verified", out _));
            Assert.StartsWith("Created; not confirmed visible in Lacerte. The operator must check", r.GetProperty("warning").GetString());
            Assert.True(r.GetProperty("checks").GetProperty("inRoster").GetBoolean());
        }

        [Fact]
        public async Task ClientCreateBulk_Sim_IsNotGated_AndCarriesTheBatchWarning()
        {
            var mgr = ToolTestHelpers.NewSimManager();
            mgr.SetContext(SeedData.DataPathIData2024, 2024, 'I');
            var entries = new[]
            {
                new ClientCreateBulkTools.BulkCreateEntry { ClientId = "ZZS1", TaxType = "Individual", FirstName = "A", LastName = "B", EmailId = "a@x.com" },
            };

            var r = ToolTestHelpers.Parse(await new ClientCreateBulkTools(mgr).LacerteClientCreateBulk(entries)).GetProperty("result");

            Assert.Equal(1, r.GetProperty("createdCount").GetInt32());
            Assert.Contains("none is confirmed visible in Lacerte", r.GetProperty("warning").GetString());
            var row = r.GetProperty("rows").EnumerateArray().Single();
            Assert.False(row.GetProperty("confirmedInLacerte").GetBoolean());
        }

        [Fact]
        public void ClientCreateDisabled_HasItsOwnStatus()
        {
            var info = SyntheticStatusCodes.StatusTable[SyntheticStatusCodes.ClientCreateDisabled];
            Assert.Equal("ClientCreateDisabled", info.Name);
            Assert.Contains("LACERTE_ALLOW_SDK_CREATE=1", info.Remediation);
            Assert.Contains("by hand", info.Remediation);
        }

        // ---------------------------------------------------------------
        // The sign-in year the health check uses
        // ---------------------------------------------------------------

        [Fact]
        public async Task SignInTaxYear_BeforeSignIn_UsesTheSignInRule_ThenTheSignedInYear()
        {
            var mgr = new LacerteSessionManager(new Dictionary<string, string?> { [TaxYearDefault.EnvVar] = "2024" });

            Assert.Null(mgr.LastSignIn);
            Assert.Equal(2024, mgr.SignInTaxYear(DateTime.UtcNow));

            await mgr.Register();
            Assert.Equal(mgr.LastSignIn!.Year, mgr.SignInTaxYear(DateTime.UtcNow));
        }

        [Fact]
        public void HealthDataAccess_ASuccessIsKeptForItsYearOnly()
        {
            LacertMCP.Server.Web.HttpServer.ResetDataAccessForTest();
            var asked = new List<int?>();
            LacertMCP.Server.Bridge.DataAccessProbe.Result Probe(int? y)
            {
                asked.Add(y);
                return new LacertMCP.Server.Bridge.DataAccessProbe.Result { Checked = true, Ok = true, ProgId = "ClientDataAccess.ClientDataAccess." + y };
            }
            var now = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
            try
            {
                Assert.Equal("ClientDataAccess.ClientDataAccess.2025", LacertMCP.Server.Web.HttpServer.DataAccessFor(2025, now, Probe).ProgId);
                LacertMCP.Server.Web.HttpServer.DataAccessFor(2025, now.AddHours(1), Probe);
                Assert.Equal(new int?[] { 2025 }, asked);

                // The year changes (sign-in finished for another year): checked again.
                Assert.Equal("ClientDataAccess.ClientDataAccess.2024", LacertMCP.Server.Web.HttpServer.DataAccessFor(2024, now.AddHours(1), Probe).ProgId);
                Assert.Equal(new int?[] { 2025, 2024 }, asked);
            }
            finally
            {
                LacertMCP.Server.Web.HttpServer.ResetDataAccessForTest();
            }
        }

        [Fact]
        public void HealthDataAccess_AFailureIsLookedAtAgainAfter30Seconds()
        {
            LacertMCP.Server.Web.HttpServer.ResetDataAccessForTest();
            int calls = 0;
            LacertMCP.Server.Bridge.DataAccessProbe.Result Probe(int? y)
            {
                calls++;
                return new LacertMCP.Server.Bridge.DataAccessProbe.Result { Checked = true, Ok = false, MissingModule = true, ProgId = "x" };
            }
            var now = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
            try
            {
                LacertMCP.Server.Web.HttpServer.DataAccessFor(2025, now, Probe);
                LacertMCP.Server.Web.HttpServer.DataAccessFor(2025, now.AddSeconds(10), Probe);
                Assert.Equal(1, calls);
                LacertMCP.Server.Web.HttpServer.DataAccessFor(2025, now.AddSeconds(31), Probe);
                Assert.Equal(2, calls);
            }
            finally
            {
                LacertMCP.Server.Web.HttpServer.ResetDataAccessForTest();
            }
        }
    }
}
