using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using LacertMCP.Cli.Commands;
using LacertMCP.Server.Session;
using LacertMCP.Server.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;
using Xunit;

namespace LacertMCP.Tests.Web
{
    /// <summary>
    /// First live install (2026-12-07): HttpListener.Start() threw on every launch
    /// and the hidden server crashed with nothing recorded but the exception type.
    /// A listener that can't start must now leave the server running, record the
    /// Windows error code, message and addresses tried, and recover on its own.
    /// </summary>
    [Collection(LacertMCP.Tests.AccessMapMutationCollection.Name)]
    public class ListenFailureTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "lmcp-listen-" + Guid.NewGuid().ToString("N"));

        public ListenFailureTests() => Directory.CreateDirectory(_dir);

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch { }
        }

        private static int FreePort()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        private HttpServer NewServer(LacerteSessionManager mgr, int port, string failureFile)
        {
            var activity = new ActivityLog(persist: false);
            var ts = new Tailscale { Run = _ => Task.FromResult(@"{""BackendState"":""Running"",""Self"":{""ID"":""nSelf"",""HostName"":""pc"",""TailscaleIPs"":[],""UserID"":1}}") };
            var server = new HttpServer(mgr, new ServiceCollection().BuildServiceProvider(), Options.Create(new McpServerOptions()),
                NullLoggerFactory.Instance, ts, new DeviceAccess(Path.Combine(_dir, "access.json")), activity, new McpHttpSessions(activity));
            server.Port = port;
            server.StartupFailureFile = failureFile;
            return server;
        }

        [Fact]
        public async Task AddressAlreadyTaken_ServerStaysUp_RecordsWhy_ThenRecovers()
        {
            var port = FreePort();
            var failureFile = Path.Combine(_dir, StartupFailure.FileName);
            using var mgr = new LacerteSessionManager(new Dictionary<string, string?> { ["LACERTE_SIMULATION"] = "1" });

            // Something else already holds the address.
            var blocker = new HttpListener();
            blocker.Prefixes.Add("http://localhost:" + port + "/");
            blocker.Start();

            var server = NewServer(mgr, port, failureFile);
            try
            {
                await server.StartAsync(default);          // must not throw
                Assert.False(server.IsListening);

                var recorded = StartupFailure.Read(failureFile);
                Assert.NotNull(recorded);
                Assert.Contains("could not start listening on port " + port, recorded);
                Assert.Contains("http://localhost:" + port + "/", recorded);
                Assert.Contains("HttpListenerException code ", recorded);
                Assert.Contains("tries again every 30 seconds", recorded);

                // Still blocked: another pass changes nothing and does not throw.
                await server.MaintenancePassAsync();
                Assert.False(server.IsListening);

                // The address frees up: the next pass starts listening and clears the record.
                blocker.Close();
                await server.MaintenancePassAsync();
                Assert.True(server.IsListening);
                Assert.Null(StartupFailure.Read(failureFile));

                var req = (HttpWebRequest)WebRequest.Create("http://localhost:" + port + "/healthz");
                req.Timeout = 10000;
                // Any answer proves the listener is serving (healthz is 503 when a check is red).
                HttpWebResponse res;
                try { res = (HttpWebResponse)await req.GetResponseAsync(); }
                catch (WebException ex) when (ex.Response is HttpWebResponse r) { res = r; }
                using (res)
                {
                    Assert.Contains(res.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable });
                    Assert.Contains("json", res.ContentType);
                }
            }
            finally
            {
                try { blocker.Close(); } catch { }
                await server.StopAsync(default);
                server.Dispose();
            }
        }

        [Fact]
        public async Task NormalStart_ClearsAStaleRecord()
        {
            var port = FreePort();
            var failureFile = Path.Combine(_dir, StartupFailure.FileName);
            File.WriteAllText(failureFile, "old failure");
            using var mgr = new LacerteSessionManager(new Dictionary<string, string?> { ["LACERTE_SIMULATION"] = "1" });
            var server = NewServer(mgr, port, failureFile);
            try
            {
                await server.StartAsync(default);
                Assert.True(server.IsListening);
                Assert.False(File.Exists(failureFile));
            }
            finally
            {
                await server.StopAsync(default);
                server.Dispose();
            }
        }

        [Fact]
        public void RecordingIsOffUnlessProgramTurnsItOn()
        {
            // Tests (and anything else that builds an HttpServer) must not touch %APPDATA%\lacerte-mcp\startup-error.txt.
            Assert.False(HttpServer.RecordStartupFailures);
        }

        [Theory]
        [InlineData(5, "access denied", "netsh http show urlacl")]
        [InlineData(183, "conflicts with an existing registration", "servicestate")]
        [InlineData(32, "in use", "excludedportrange")]
        public void Describe_ExplainsTheKnownWindowsErrorCodes(int code, string meaning, string command)
        {
            var attempts = new[]
            {
                new StartupFailure.Attempt(new[] { "http://localhost:8767/", "http://127.0.0.1:8767/" }, code, "HttpListenerException", "native message"),
                new StartupFailure.Attempt(new[] { "http://localhost:8767/" }, code, "HttpListenerException", "native message"),
            };
            var text = StartupFailure.Describe(8767, attempts, new DateTime(2026, 12, 7, 23, 0, 0, DateTimeKind.Utc), "0.2.10", @"PC\someone (not elevated)");

            Assert.Contains("Tried http://localhost:8767/, http://127.0.0.1:8767/ -> HttpListenerException code " + code + ": native message", text);
            Assert.Contains("Tried http://localhost:8767/ -> HttpListenerException code " + code, text);
            Assert.Contains("2026-12-07 23:00:00Z", text);
            Assert.Contains(@"Running as: PC\someone (not elevated)", text);
            Assert.Contains(meaning, text);
            Assert.Contains(command, text);
            // The same hint is not printed once per attempt.
            Assert.Equal(text.IndexOf("What this usually means", StringComparison.Ordinal), text.LastIndexOf("What this usually means", StringComparison.Ordinal));
        }

        [Fact]
        public void Describe_UnknownCode_SaysSo()
        {
            var text = StartupFailure.Describe(8767,
                new[] { new StartupFailure.Attempt(new[] { "http://localhost:8767/" }, 1214, "HttpListenerException", "x") },
                DateTime.UtcNow, "0.2.10", "PC\\u");
            Assert.Contains("code 1214", text);
            Assert.Contains("no known cause yet", text);
        }

        [Fact]
        public void Doctor_NotAnswering_WithARecordedFailure_FailsAndShowsIt()
        {
            var installJson = Path.Combine(_dir, "install.json");
            File.WriteAllText(installJson, "{\"port\": 8767, \"simulation\": false}");
            var launcher = Path.Combine(_dir, "LacertMCP.vbs");
            File.WriteAllText(launcher, "' launcher");

            var r = DoctorCommand.ProbeAlwaysOnServer(installJson, launcher, _ => false,
                () => "Lacerte MCP server could not start listening on port 8767.\r\nTried http://localhost:8767/ -> HttpListenerException code 5: Access is denied");

            Assert.Equal(DoctorCommand.ProbeStatus.Fail, r!.Status);
            Assert.Contains("HttpListenerException code 5: Access is denied", r.Detail);
            Assert.DoesNotContain("\n", r.Detail);
            Assert.DoesNotContain("wscript.exe", r.Remediation);
        }

        [Fact]
        public void Doctor_Answering_IgnoresAStaleRecordedFailure()
        {
            var installJson = Path.Combine(_dir, "install.json");
            File.WriteAllText(installJson, "{\"port\": 8767, \"simulation\": false}");
            var r = DoctorCommand.ProbeAlwaysOnServer(installJson, Path.Combine(_dir, "LacertMCP.vbs"), _ => true, () => "old failure");
            Assert.Equal(DoctorCommand.ProbeStatus.Pass, r!.Status);
            Assert.DoesNotContain("old failure", r.Detail);
        }
    }
}
