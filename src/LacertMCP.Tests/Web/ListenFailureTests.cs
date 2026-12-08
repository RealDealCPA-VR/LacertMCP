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

        private HttpServer NewServer(LacerteSessionManager mgr, int port, string? failureFile, string tailnetIps = "")
        {
            var activity = new ActivityLog(persist: false);
            var ts = new Tailscale { Run = _ => Task.FromResult(@"{""BackendState"":""Running"",""Self"":{""ID"":""nSelf"",""HostName"":""pc"",""TailscaleIPs"":[" + tailnetIps + @"],""UserID"":1}}") };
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
            // An elevated run (CI) could take http://+:port/ despite the blocker; this
            // test is about every address being refused.
            server.UseWildcard = false;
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
            if (code == 5)
            {
                // The real cause on the first live install: the reservation existed and
                // matched the user, but named http://+:port/, not localhost.
                Assert.Contains("only the exact address a URL reservation names", text);
                Assert.DoesNotContain("is missing or belongs to another user", text);
            }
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

        // ---------------------------------------------------------------
        // Listening on the reserved address (http://+:port/)
        // ---------------------------------------------------------------

        private static bool Elevated()
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }

        private static async Task<(HttpStatusCode Status, string Body)> GetAsync(int port, string path, string? host = null)
        {
            var req = (HttpWebRequest)WebRequest.Create("http://localhost:" + port + path);
            req.Timeout = 10000;
            req.Proxy = null;
            if (host != null) req.Host = host;
            HttpWebResponse res;
            try { res = (HttpWebResponse)await req.GetResponseAsync(); }
            catch (WebException ex) when (ex.Response is HttpWebResponse r) { res = r; }
            using (res)
            using (var reader = new StreamReader(res.GetResponseStream()!))
            {
                return (res.StatusCode, await reader.ReadToEndAsync());
            }
        }

        [Theory]
        [InlineData("127.0.0.1", true)]
        [InlineData("::1", true)]
        [InlineData("::ffff:127.0.0.1", true)]
        [InlineData("100.88.12.7", true)]            // this PC's tailnet address
        [InlineData("::ffff:100.88.12.7", true)]
        [InlineData("100.99.1.1", false)]            // a tailnet address, but not this PC's
        [InlineData("192.168.1.20", false)]          // LAN interface
        [InlineData("10.0.0.5", false)]
        [InlineData("203.0.113.9", false)]           // public interface
        [InlineData("fe80::1", false)]
        public void LocalEndpointAllowed_OnlyLoopbackAndThisPcsTailnetAddress(string local, bool expected)
        {
            Assert.Equal(expected, HttpServer.LocalEndpointAllowed(IPAddress.Parse(local), new[] { "100.88.12.7" }));
        }

        [Fact]
        public void LocalEndpointAllowed_UnknownAddress_IsRefused()
        {
            Assert.False(HttpServer.LocalEndpointAllowed(null, new[] { "100.88.12.7" }));
        }

        // First live install (2026-12-08): the installer reserves http://+:8767/, and
        // with that in place Windows refuses localhost:8767 to the same user. The
        // server must take the reserved address when it can, and what it serves must
        // not widen: loopback and this PC's tailnet address only.
        [Fact]
        public async Task ListensOnTheReservedAddressWhenWindowsAllowsIt_AndStillServesOnlyLoopbackAndTailnet()
        {
            var port = FreePort();
            using var mgr = new LacerteSessionManager(new Dictionary<string, string?> { ["LACERTE_SIMULATION"] = "1" });
            var server = NewServer(mgr, port, null, tailnetIps: @"""100.88.12.7""");
            try
            {
                await server.StartAsync(default);
                Assert.True(server.IsListening);
                // Elevated (CI): Windows grants http://+:port/ without a reservation, so it must be used.
                // Not elevated and no reservation: refused, and the server falls back to localhost.
                Assert.Equal(Elevated(), server.IsWildcard);

                // This computer, on loopback: served.
                var ok = await GetAsync(port, "/healthz");
                Assert.Contains(ok.Status, new[] { HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable });

                // The same request arriving on a LAN interface: refused, whatever the Host header says.
                server.LocalAddressForTests = _ => IPAddress.Parse("192.168.1.20");
                var lan = await GetAsync(port, "/healthz");
                Assert.Equal(HttpStatusCode.Forbidden, lan.Status);
                Assert.Contains("only answers on this computer and on its Tailscale address", lan.Body);
                var lanSpoofedHost = await GetAsync(port, "/");
                Assert.Equal(HttpStatusCode.Forbidden, lanSpoofedHost.Status);
                server.LocalAddressForTests = null;

                // A caller from the LAN (not loopback, not tailnet): refused.
                server.RemoteAddressForTests = _ => IPAddress.Parse("192.168.1.50");
                var outsider = await GetAsync(port, "/");
                Assert.Equal(HttpStatusCode.Forbidden, outsider.Status);
                Assert.Contains("tailnet", outsider.Body);
                server.RemoteAddressForTests = null;

                if (server.IsWildcard)
                {
                    // On the reserved address the tailnet IP needs no prefix of its own:
                    // a request that arrives on it is served. (Only the arrival address can
                    // be simulated here. Windows itself answers 400 when a Host header names
                    // an IP address the connection did not arrive on, so a request with
                    // Host: <tailnet IP> can't be sent over loopback.)
                    server.LocalAddressForTests = _ => IPAddress.Parse("100.88.12.7");
                    var tailnet = await GetAsync(port, "/healthz");
                    Assert.Contains(tailnet.Status, new[] { HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable });
                    // ...but not one that arrives on a tailnet address that isn't this PC's.
                    server.LocalAddressForTests = _ => IPAddress.Parse("100.99.1.1");
                    Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(port, "/healthz")).Status);
                    server.LocalAddressForTests = null;

                    // A Host that is neither localhost nor this PC's tailnet address is
                    // refused: by this server (421), or by Windows before it gets here (400).
                    var wrongHost = await GetAsync(port, "/healthz", host: "evil.example:" + port);
                    Assert.Contains(wrongHost.Status, new[] { (HttpStatusCode)421, HttpStatusCode.BadRequest });
                }
            }
            finally
            {
                await server.StopAsync(default);
                server.Dispose();
            }
        }

        [Fact]
        public async Task WildcardOff_ListensOnLocalhost()
        {
            var port = FreePort();
            using var mgr = new LacerteSessionManager(new Dictionary<string, string?> { ["LACERTE_SIMULATION"] = "1" });
            var server = NewServer(mgr, port, null);
            server.UseWildcard = false;
            try
            {
                await server.StartAsync(default);
                Assert.True(server.IsListening);
                Assert.False(server.IsWildcard);
                var ok = await GetAsync(port, "/healthz");
                Assert.Contains(ok.Status, new[] { HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable });
            }
            finally
            {
                await server.StopAsync(default);
                server.Dispose();
            }
        }

        // ---------------------------------------------------------------
        // A fatal error must not become a crash every 20 seconds
        // ---------------------------------------------------------------

        [Fact]
        public async Task FatalError_IsRecorded_AndTheProcessExitsCleanly()
        {
            var file = Path.Combine(_dir, StartupFailure.FileName);
            var err = new StringWriter();
            var code = await FatalStartup.RunGuardedAsync(
                () => throw new InvalidOperationException("could not build the host"), file, TimeSpan.Zero, err);

            Assert.Equal(FatalStartup.ExitCode, code);
            var recorded = StartupFailure.Read(file);
            Assert.NotNull(recorded);
            Assert.Contains("stopped on an error", recorded);
            Assert.Contains("System.InvalidOperationException: could not build the host", recorded);
            Assert.Contains("could not build the host", err.ToString());
        }

        [Fact]
        public async Task FatalError_WaitsBeforeExiting_SoTheLauncherCannotRestartItEvery15Seconds()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await FatalStartup.RunGuardedAsync(() => throw new InvalidOperationException("x"), null, TimeSpan.FromMilliseconds(400), TextWriter.Null);
            Assert.True(sw.ElapsedMilliseconds >= 350, "held " + sw.ElapsedMilliseconds + " ms");
            Assert.True(FatalStartup.HoldBeforeExit >= TimeSpan.FromMinutes(5));
        }

        [Fact]
        public async Task NormalStop_IsNotAFailure()
        {
            var file = Path.Combine(_dir, StartupFailure.FileName);
            Assert.Equal(0, await FatalStartup.RunGuardedAsync(() => Task.CompletedTask, file, TimeSpan.FromMinutes(10), TextWriter.Null));
            Assert.Equal(0, await FatalStartup.RunGuardedAsync(() => throw new OperationCanceledException(), file, TimeSpan.FromMinutes(10), TextWriter.Null));
            Assert.False(File.Exists(file));
        }

        [Fact]
        public void InstallerLauncher_BacksOffAfterRepeatedFastExits()
        {
            var dir = AppContext.BaseDirectory;
            string? script = null;
            for (var d = new DirectoryInfo(dir); d != null; d = d.Parent)
            {
                var candidate = Path.Combine(d.FullName, "scripts", "install-http.ps1");
                if (File.Exists(candidate)) { script = File.ReadAllText(candidate); break; }
            }
            Assert.NotNull(script);
            Assert.Contains("fastExits >= 5", script);
            Assert.Contains("WScript.Sleep 600000", script);
            Assert.Contains("http://+:$Port/", script);   // the reservation the server's first listen attempt relies on
        }
    }
}
