using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Prompts;
using LacertMCP.Server.Session;
using LacertMCP.Server.Session.Fixtures;
using LacertMCP.Server.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace LacertMCP.Tests.Tools
{
    /// <summary>
    /// Round 11 — on the PC a <c>lacerte_detail_write</c> with a misspelled
    /// <c>"trueRun": true</c> and no <c>dryRun</c> ran as a real write. Write tools
    /// now refuse arguments their schema doesn't list (9017, nothing run).
    /// </summary>
    public sealed class ToolArgumentCheckTests
    {
        private static JsonElement Schema(params string[] names)
        {
            var props = string.Join(",", names.Select(n => "\"" + n + "\":{\"type\":\"string\"}"));
            return JsonDocument.Parse("{\"type\":\"object\",\"properties\":{" + props + "}}").RootElement.Clone();
        }

        [Fact]
        public async Task MisspelledDryRun_OnAWriteTool_IsRefused_WithAHint()
        {
            var schema = Schema("clientNumber", "series", "code", "amount", "description", "dryRun", "idempotencyKey");

            var json = await ToolArgumentCheck.RefusalFor("lacerte_detail_write", schema, new[] { "clientNumber", "series", "trueRun" });

            Assert.NotNull(json);
            var root = JsonDocument.Parse(json!).RootElement;
            Assert.False(root.GetProperty("success").GetBoolean());
            Assert.Equal(SyntheticStatusCodes.InvalidArgument, root.GetProperty("statusCode").GetInt32());
            var ctx = root.GetProperty("context");
            Assert.Equal("lacerte_detail_write", ctx.GetProperty("tool").GetString());
            Assert.Equal(new[] { "trueRun" }, ctx.GetProperty("unknownArguments").EnumerateArray().Select(e => e.GetString()));
            Assert.Contains("dryRun", ctx.GetProperty("allowedArguments").EnumerateArray().Select(e => e.GetString()));
            var reason = ctx.GetProperty("reason").GetString()!;
            Assert.Contains("lacerte_detail_write does not take the argument 'trueRun'. Nothing was run or written", reason);
            Assert.Contains("'trueRun' (did you mean 'dryRun'?)", reason);
        }

        [Fact]
        public async Task KnownArguments_ReadTools_AndToolsWithoutASchema_PassThrough()
        {
            var schema = Schema("clientNumber", "dryRun");
            Assert.Null(await ToolArgumentCheck.RefusalFor("lacerte_detail_write", schema, new[] { "clientNumber", "dryRun" }));
            Assert.Null(await ToolArgumentCheck.RefusalFor("lacerte_detail_write", schema, null));
            Assert.Null(await ToolArgumentCheck.RefusalFor("lacerte_client_list", Schema("limit"), new[] { "limitt" }));
            Assert.Null(await ToolArgumentCheck.RefusalFor("lacerte_set_context", JsonDocument.Parse("{}").RootElement, new[] { "x" }));
            // A tool outside the list is a write tool when its schema takes dryRun.
            Assert.NotNull(await ToolArgumentCheck.RefusalFor("lacerte_some_future_write", Schema("dryRun"), new[] { "dry_run" }));
            Assert.NotNull(await ToolArgumentCheck.RefusalFor("lacerte_set_context", Schema("dataPath", "readOnly"), new[] { "readonly" }));
        }

        [Fact]
        public void Closest_SuggestsOnlyNearNames()
        {
            var allowed = new[] { "dryRun", "idempotencyKey", "clientNumber" };
            Assert.Equal("dryRun", ToolArgumentCheck.Closest("trueRun", allowed));
            Assert.Equal("dryRun", ToolArgumentCheck.Closest("dryrun", allowed));
            Assert.Equal("idempotencyKey", ToolArgumentCheck.Closest("idempotencykey", allowed));
            Assert.Null(ToolArgumentCheck.Closest("zzz", allowed));
        }

        // ---- over the wire ---------------------------------------------------------------------

        internal static async Task<(McpClient client, IHost host, LacerteSessionManager session)> StartAsync(CancellationToken ct)
        {
            var clientToServer = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out, System.IO.HandleInheritability.None);
            var serverIn = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.In, clientToServer.GetClientHandleAsString());
            var serverToClient = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out, System.IO.HandleInheritability.None);
            var clientIn = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.In, serverToClient.GetClientHandleAsString());

            var session = new LacerteSessionManager(new Dictionary<string, string?>());
            await session.Register();
            session.SetContext(SeedData.DataPathIData2024, 2024, 'I');

            var builder = Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            builder.Services.AddSingleton(session);
            var mcp = builder.Services
                .AddMcpServer(opts => opts.ServerInfo = new Implementation { Name = "lacerte-mcp", Version = "0.0.0" })
                .WithStreamServerTransport(serverIn, serverToClient)
                .WithToolsFromAssembly(typeof(SessionTools).Assembly)
                .WithPromptsFromAssembly(typeof(WorkflowPrompts).Assembly);
            ToolArgumentCheck.AddTo(mcp);
            var host = builder.Build();
            _ = host.StartAsync(ct);

            var client = await McpClient.CreateAsync(
                new StreamClientTransport(serverOutput: clientIn, serverInput: clientToServer, loggerFactory: NullLoggerFactory.Instance),
                new McpClientOptions { ClientInfo = new Implementation { Name = "lacertemcp-tests", Version = "0.0.0" } },
                NullLoggerFactory.Instance, ct).ConfigureAwait(false);
            return (client, host, session);
        }

        private static JsonElement Envelope(CallToolResult r)
            => JsonDocument.Parse(((TextContentBlock)r.Content.Single()).Text).RootElement;

        [Fact]
        public async Task OverTheWire_TrueRunIsRefused_NothingWritten_AndTheSpelledCallRuns()
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var (client, host, session) = await StartAsync(cts.Token);
            try
            {
                var before = (await session.ReadDetail("1001")).Count;
                var args = new Dictionary<string, object?>
                {
                    ["clientNumber"] = "1001",
                    ["series"] = "11",
                    ["code"] = "1",
                    ["amount"] = 2345.67,
                    ["description"] = "MCP TEST",
                    ["trueRun"] = true,
                };

                var refused = Envelope(await client.CallToolAsync("lacerte_detail_write", args, cancellationToken: cts.Token));
                Assert.False(refused.GetProperty("success").GetBoolean(), refused.ToString());
                Assert.Equal(SyntheticStatusCodes.InvalidArgument, refused.GetProperty("statusCode").GetInt32());
                Assert.Equal(before, (await session.ReadDetail("1001")).Count);

                args.Remove("trueRun");
                args["dryRun"] = true;
                var preview = Envelope(await client.CallToolAsync("lacerte_detail_write", args, cancellationToken: cts.Token));
                Assert.True(preview.GetProperty("success").GetBoolean(), preview.ToString());
                Assert.Equal(before, (await session.ReadDetail("1001")).Count);

                // A read tool still ignores a name it doesn't take.
                var read = Envelope(await client.CallToolAsync("lacerte_session_status",
                    new Dictionary<string, object?> { ["verbose"] = true }, cancellationToken: cts.Token));
                Assert.True(read.GetProperty("success").GetBoolean(), read.ToString());
            }
            finally
            {
                await host.StopAsync(CancellationToken.None);
                host.Dispose();
                session.Dispose();
            }
        }

        [Fact]
        public async Task EveryWriteToolNameExists_AndEveryToolTakingDryRunKeyOrReadOnlyIsChecked()
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var (client, host, session) = await StartAsync(cts.Token);
            try
            {
                var tools = await client.ListToolsAsync(cancellationToken: cts.Token);
                var byName = tools.ToDictionary(t => t.Name, t => t.ProtocolTool.InputSchema);

                foreach (var name in ToolArgumentCheck.WriteTools)
                {
                    Assert.True(byName.ContainsKey(name), "WriteTools names a tool the server doesn't have: " + name);
                }
                foreach (var kv in byName)
                {
                    var args = ToolArgumentCheck.AllowedArguments(kv.Value);
                    if (args.Any(a => a == "dryRun" || a == "idempotencyKey" || a == "readOnly" || a == "previewToken"))
                    {
                        Assert.True(ToolArgumentCheck.IsWriteTool(kv.Key, kv.Value), kv.Key + " takes a write argument but isn't checked");
                    }
                }
                Assert.False(ToolArgumentCheck.IsWriteTool("lacerte_client_list", byName["lacerte_client_list"]));
            }
            finally
            {
                await host.StopAsync(CancellationToken.None);
                host.Dispose();
                session.Dispose();
            }
        }

        [Fact]
        public async Task IdempotencyConflict_SaysNothingWasWritten()
        {
            using var mgr = new LacerteSessionManager(new Dictionary<string, string?>());
            await mgr.Register();
            mgr.SetContext(SeedData.DataPathIData2024, 2024, 'I');
            var row = new DetailRow("11", "", "1", "", "", "", "Source", "T", "", 1, "R11 a");
            await mgr.WriteDetail("1001", row, idempotencyKey: "r11-9102");

            var ex = await Assert.ThrowsAsync<LacerteSDKError>(() =>
                mgr.WriteDetail("1001", row with { Description = "R11 b" }, idempotencyKey: "r11-9102"));

            Assert.Equal(SyntheticStatusCodes.IdempotencyConflict, ex.StatusCode);
            Assert.Contains("Nothing was written", ex.UserMessage);
            Assert.Contains("Nothing was written", (string)ex.Context["reason"]!);
            Assert.Contains("A new key is safe here", ex.Remediation);
        }
    }
}
