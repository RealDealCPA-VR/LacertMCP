using System;
using System.Text.Json;
using System.Threading.Tasks;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Tools;
using Xunit;

namespace LacertMCP.Tests.Tools
{
    /// <summary>
    /// Phase 8 #60-61: metadata discovery tools.
    /// </summary>
    public class MetadataToolsTests
    {
        private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

        [Fact]
        public async Task FieldAccessMap_MissingArguments_AreNamed()
        {
            // First real-data run: a call without its arguments got a generic
            // "error invoking the tool" and the caller could not tell what to add.
            var tool = new MetadataTools();
            var root = ToolTestHelpers.Parse(await tool.LacerteFieldAccessMap(module: "I"));
            Assert.False(root.GetProperty("success").GetBoolean());
            Assert.Equal(9017, root.GetProperty("statusCode").GetInt32());
            var json = root.GetRawText();
            Assert.Contains("Missing required arguments: table, taxYear", json);
            Assert.DoesNotContain("module,", json.Substring(json.IndexOf("Missing required", StringComparison.Ordinal), 45));

            var none = ToolTestHelpers.Parse(await tool.LacerteFieldAccessMap()).GetRawText();
            Assert.Contains("Missing required arguments: module, table, taxYear", none);
        }

        [Fact]
        public async Task FieldAccessMap_Individual_Table1_TY24_IncludesC1_0_AsReadOnly()
        {
            var tool = new MetadataTools();
            // P16-027 — module is `string` (length-1) for JSON-binding parity
            // with SessionTools.SetContext + CanUseNewApis.
            var json = await tool.LacerteFieldAccessMap("I", 1, 2024);
            var root = Parse(json);
            Assert.True(root.GetProperty("success").GetBoolean(), json);

            var fields = root.GetProperty("result").GetProperty("fields");
            Assert.True(fields.TryGetProperty("C1_0", out var c10));
            Assert.Equal("ReadOnly", c10.GetString());
            // P16-069/P16-079 — response field is `taxYear`.
            Assert.Equal(2024, root.GetProperty("result").GetProperty("taxYear").GetInt32());
        }

        [Fact]
        public async Task FieldAccessMap_InvalidModule_Throws()
        {
            var tool = new MetadataTools();
            var json = await tool.LacerteFieldAccessMap("Z", 1, 2024);
            var root = Parse(json);
            Assert.False(root.GetProperty("success").GetBoolean());
        }

        [Fact]
        public async Task FieldAccessMap_EmptyModule_Returns24()
        {
            // P16-027 — empty-string module rejected with the same
            // InValidClientName (24) the SessionTools guards emit, so all
            // three module-accepting tools fail identically.
            var tool = new MetadataTools();
            var json = await tool.LacerteFieldAccessMap("", 1, 2024);
            var root = Parse(json);
            Assert.False(root.GetProperty("success").GetBoolean());
            Assert.Equal(24, root.GetProperty("statusCode").GetInt32());
        }

        [Fact]
        public async Task FieldAccessMap_RejectsMultiCharModule_Returns24()
        {
            // P16-049 — multi-character module rejected with the same
            // InValidClientName (24) the SessionTools guards emit, so
            // every module-accepting tool fails identically when the
            // single-character contract is violated.
            var tool = new MetadataTools();
            var json = await tool.LacerteFieldAccessMap("II", 1, 2024);
            var root = Parse(json);
            Assert.False(root.GetProperty("success").GetBoolean());
            Assert.Equal(24, root.GetProperty("statusCode").GetInt32());
        }

        [Fact]
        public async Task FieldAccessMap_InvalidTable_Throws()
        {
            var tool = new MetadataTools();
            var json = await tool.LacerteFieldAccessMap("I", 8, 2024); // DATA8 reserved
            var root = Parse(json);
            Assert.False(root.GetProperty("success").GetBoolean());
        }

        [Fact]
        public async Task FieldAccessMap_TaxYearTooOld_Returns9003()
        {
            var tool = new MetadataTools();
            var json = await tool.LacerteFieldAccessMap("I", 1, 2017);
            var root = Parse(json);
            Assert.False(root.GetProperty("success").GetBoolean());
            Assert.Equal(SyntheticStatusCodes.TaxYearTooOld,
                root.GetProperty("statusCode").GetInt32());
        }

        [Fact]
        public async Task ReturnCodes_ReturnsAtLeast30Entries()
        {
            var tool = new MetadataTools();
            var json = await tool.LacerteReturnCodes();
            var root = Parse(json);
            Assert.True(root.GetProperty("success").GetBoolean(), json);

            var count = root.GetProperty("result").GetProperty("count").GetInt32();
            Assert.True(count >= 30, $"expected at least 30 codes, got {count}");
        }

        [Fact]
        public async Task ReturnCodes_IncludesSuccessAndSyntheticCodes()
        {
            var tool = new MetadataTools();
            var json = await tool.LacerteReturnCodes();
            var root = Parse(json);

            var codes = root.GetProperty("result").GetProperty("codes");
            bool hasSuccess = false;
            bool hasFieldIsReadOnly = false;
            bool hasNotSignedIn = false;
            foreach (var entry in codes.EnumerateArray())
            {
                var code = entry.GetProperty("code").GetInt32();
                if (code == StatusCodes.Success) hasSuccess = true;
                if (code == SyntheticStatusCodes.FieldIsReadOnly) hasFieldIsReadOnly = true;
                if (code == StatusCodes.NotSignedIn) hasNotSignedIn = true;
            }
            Assert.True(hasSuccess);
            Assert.True(hasFieldIsReadOnly);
            Assert.True(hasNotSignedIn);
        }
    }
}
