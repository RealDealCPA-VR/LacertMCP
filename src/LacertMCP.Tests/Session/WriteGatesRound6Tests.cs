using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Schema;
using LacertMCP.Server.Session;
using LacertMCP.Server.Session.Fixtures;
using LacertMCP.Server.Tools;
using LacertMCP.Tests.Tools;
using Xunit;

namespace LacertMCP.Tests.Session
{
    /// <summary>
    /// Round 6 — a field write reaches only fields whose Lacerte screen and
    /// label are known (9026), only with a value that fits the field (9027),
    /// and never while the client is open in Lacerte (9028). All three run
    /// before anything is sent, dry run included.
    /// </summary>
    [Collection(LacertMCP.Tests.AccessMapMutationCollection.Name)]
    public sealed class WriteGatesRound6Tests
    {
        // C1_15: labelled, 3 characters (like the office's C1_G13).
        // C1_16: ReadWrite from the SDK manual with no screen or label.
        // C1_17: labelled amount.
        private const string Shard = "{\n" +
            "  \"I|1|C1_15\": { \"access\": \"ReadWrite\", \"source\": \"test-fixture\", \"maxLength\": 3, \"screen\": \"1 - Client Information\", \"label\": \"Office code\" },\n" +
            "  \"I|1|C1_16\": { \"access\": \"ReadWrite\", \"source\": \"sdk-pdf\", \"description\": \"Global field (documented access)\" },\n" +
            "  \"I|1|C1_17\": { \"access\": \"ReadWrite\", \"source\": \"test-fixture\", \"dataType\": \"amount\", \"screen\": \"Income\", \"label\": \"Other income\" }\n" +
            "}\n";

        private static LacerteSessionManager NewManager()
        {
            var mgr = new LacerteSessionManager(new Dictionary<string, string?>());
            mgr.Register().GetAwaiter().GetResult();
            mgr.SetContext(SeedData.DataPathIData2024, 2024, 'I', false);
            return mgr;
        }

        private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

        [Fact]
        public async Task FieldWithoutScreenAndLabel_IsRefused_DryRunToo()
        {
            using var fixture = new AccessMapTestFixture(Shard);
            var mgr = NewManager();
            foreach (var dry in new[] { true, false })
            {
                var ex = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.WriteField(1, "1001", "C1_16", "X", dryRun: dry));
                Assert.Equal(SyntheticStatusCodes.FieldNotIdentified, ex.StatusCode);
                Assert.Equal("C1_16", ex.Context!["field"]);
            }
        }

        [Fact]
        public async Task ValueLongerThanTheField_IsRefused_BeforeAnythingIsSent()
        {
            using var fixture = new AccessMapTestFixture(Shard);
            var mgr = NewManager();
            foreach (var dry in new[] { true, false })
            {
                var ex = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.WriteField(1, "1001", "C1_15", "MCPTEST1", dryRun: dry));
                Assert.Equal(SyntheticStatusCodes.ValueTooLong, ex.StatusCode);
                Assert.Equal(3, ex.Context!["maxLength"]);
                Assert.Equal(8, ex.Context["length"]);
            }
            // Nothing was written.
            var row = await mgr.ReadTable(1, "1001");
            object? stored = null;
            row.FirstOrDefault()?.TryGetValue("C1_15", out stored);
            Assert.NotEqual("MCPTEST1", stored?.ToString());
        }

        [Fact]
        public async Task NonNumberForAnAmountField_IsRefused()
        {
            using var fixture = new AccessMapTestFixture(Shard);
            var mgr = NewManager();
            var ex = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.WriteField(1, "1001", "C1_17", "1,000", dryRun: true));
            Assert.Equal(SyntheticStatusCodes.ValueTooLong, ex.StatusCode);
            Assert.Equal("amount", ex.Context!["dataType"]);
            Assert.Equal(StatusCodes.Success, await mgr.WriteField(1, "1001", "C1_17", "-1000.50", dryRun: true));
        }

        [Fact]
        public async Task ClientOpenInLacerte_IsRefused_FieldAndDetailWrites()
        {
            using var fixture = new AccessMapTestFixture(Shard);
            var mgr = NewManager();
            var seen = new List<string>();
            mgr.LockFileExists = p => { seen.Add(p); return p.EndsWith(@"\1001.IL4", StringComparison.OrdinalIgnoreCase); };

            foreach (var dry in new[] { true, false })
            {
                var ex = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.WriteField(1, "1001", "C1_15", "ABC", dryRun: dry));
                Assert.Equal(SyntheticStatusCodes.ClientOpenInLacerte, ex.StatusCode);
                Assert.Equal("1001.IL4", ex.Context!["lockFile"]);
            }
            Assert.Contains(seen, p => p.StartsWith(SeedData.DataPathIData2024, StringComparison.OrdinalIgnoreCase));

            var row = new DetailRow(Series: "11", Prefix: "", Code: "1", Suffix: "", StateAbbr: "", CityAbbr: "",
                Source: "Source", TSJ: "T", ImportSrc: "", Amount: 10, Description: "x");
            var dex = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.WriteDetail("1001", row, dryRun: true));
            Assert.Equal(SyntheticStatusCodes.ClientOpenInLacerte, dex.StatusCode);

            // Another client is not affected.
            mgr.LockFileExists = p => p.EndsWith(@"\9999.IL4", StringComparison.OrdinalIgnoreCase);
            Assert.Equal(StatusCodes.Success, await mgr.WriteField(1, "1001", "C1_15", "ABC", dryRun: true));
        }

        [Fact]
        public void LockFileName_FollowsLacertesPattern()
        {
            Assert.Equal("ZZTEST3.IL5", LacerteLock.FileName(" zztest3 ", 'i', 2025));
            Assert.Equal("ACME.CL4", LacerteLock.FileName("ACME", 'C', 2024));
            Assert.Null(LacerteLock.Find(@"C:\x", "ACME", 'C', 2024, _ => throw new UnauthorizedAccessException()));
        }

        [Fact]
        public void ClientOpenInLacerte_Remediation_NeverSaysToDeleteTheLockFile()
        {
            var info = SyntheticStatusCodes.StatusTable[SyntheticStatusCodes.ClientOpenInLacerte];
            Assert.Contains("never delete", info.Remediation, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("delete the", info.Remediation, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("remove the", info.Remediation, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task FieldWriteResult_CarriesTheLacerteScreenAndLabel()
        {
            using var fixture = new AccessMapTestFixture(Shard);
            var mgr = NewManager();
            var root = Parse(await new FieldWriteTools(mgr).LacerteFieldWrite(1, "1001", "C1_15", "ABC"));
            Assert.True(root.GetProperty("success").GetBoolean(), root.ToString());
            var result = root.GetProperty("result");
            Assert.True(result.GetProperty("verified").GetBoolean());
            var lf = result.GetProperty("lacerteField");
            Assert.Equal("1 - Client Information", lf.GetProperty("screen").GetString());
            Assert.Equal("Office code", lf.GetProperty("label").GetString());
            Assert.Equal(3, lf.GetProperty("maxLength").GetInt32());
        }

        [Fact]
        public async Task FieldAccessMap_ShowsLabels_AndWhichFieldsAreWritable()
        {
            using var fixture = new AccessMapTestFixture(Shard);
            var root = Parse(await new MetadataTools().LacerteFieldAccessMap("I", 1, 2024));
            Assert.True(root.GetProperty("success").GetBoolean(), root.ToString());
            var r = root.GetProperty("result");
            var writable = r.GetProperty("writable").EnumerateArray().Select(e => e.GetString()).ToList();
            Assert.Contains("C1_15", writable);
            Assert.Contains("C1_17", writable);
            Assert.DoesNotContain("C1_16", writable);
            Assert.Equal(new[] { "C1_16" }, r.GetProperty("readWriteWithoutLabel").EnumerateArray().Select(e => e.GetString()).ToArray());
            var labels = r.GetProperty("lacerteFields").EnumerateArray().ToDictionary(e => e.GetProperty("field").GetString()!, e => e);
            Assert.Equal("Office code", labels["C1_15"].GetProperty("label").GetString());
            Assert.Equal("ReadWrite", labels["C1_15"].GetProperty("access").GetString());
            Assert.Equal(3, labels["C1_15"].GetProperty("maxLength").GetInt32());
            Assert.Contains("map-diff", r.GetProperty("hint").GetString());
            // Every writable field has a label.
            foreach (var f in writable)
            {
                Assert.False(string.IsNullOrWhiteSpace(labels[f!].GetProperty("label").GetString()));
            }
        }

        [Fact]
        public void DictionaryLabel_WinsOverTheAccessMap_AndANullValueAlwaysFits()
        {
            var label = new FieldLabel("S", "L", 2, "text", FieldLabels.SourceAccessMap, null);
            FieldLabels.AssertFits(label, "C1_15", null);
            FieldLabels.AssertFits(label, "C1_15", "AB");
            Assert.Throws<LacerteSDKError>(() => FieldLabels.AssertFits(label, "C1_15", "ABC"));
            var wire = label.ToWire();
            Assert.Equal("access-map", wire["labelSource"]);
        }
    }
}
