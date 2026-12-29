using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LacertMCP.Server.Diagnostics;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Session;
using LacertMCP.Server.Startup;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace LacertMCP.Server.Web
{
    /// <summary>
    /// HTTP mode (<c>LacertMCP.Server.exe --http</c> or <c>LACERTE_HTTP=1</c>):
    /// serves the MCP Streamable HTTP endpoint at <c>/mcp</c> and the control
    /// page at <c>/</c>, on loopback and this PC's Tailscale address(es) only —
    /// never on a LAN or public interface.
    ///
    /// <para>Who may do what:</para>
    /// <list type="bullet">
    ///   <item>This computer: everything (unless the request was relayed by a local proxy: refused).</item>
    ///   <item>Untagged tailnet devices owned by the same Tailscale login as this (untagged) PC: may open the control page (and grant access).</item>
    ///   <item>Any tailnet device: may use /mcp only after it is granted Read or Read&amp;write on the Access tab. Read devices can never write.</item>
    ///   <item>Anything else: refused.</item>
    /// </list>
    /// </summary>
    public sealed partial class HttpServer : IHostedService, IDisposable
    {
        public const int DefaultPort = 8767;
        private const long MaxBodyBytes = 4 * 1024 * 1024;
        private const long MaxApiBodyBytes = 64 * 1024;
        private const string AdminHeader = "X-Lacerte-Admin";

        /// <summary>Repeats of the same refused / setup event from one device are logged at most this often.</summary>
        internal static readonly TimeSpan RepeatEventWindow = TimeSpan.FromMinutes(5);

        /// <summary>
        /// Headers a reverse proxy or tunnel adds. A loopback request carrying any
        /// of them was relayed from somewhere else (tailscale serve, ssh -L, a local
        /// hub), so it must not inherit "this computer" (full access).
        /// </summary>
        internal static readonly string[] ProxyHeaders =
        {
            "X-Forwarded-For", "X-Forwarded-Host", "X-Forwarded-Proto", "Forwarded", "Via", "X-Real-IP",
            "Tailscale-User-Login", "Tailscale-User-Name",
        };

        private readonly LacerteSessionManager _session;
        private readonly IServiceProvider _services;
        private readonly IOptions<McpServerOptions> _mcpOptions;
        private readonly ILoggerFactory _loggerFactory;
        private readonly ILogger _log;
        private readonly Tailscale _tailscale;
        private readonly DeviceAccess _access;
        private readonly ActivityLog _activity;
        private readonly McpHttpSessions _sessions;
        private int _port;

        private HttpListener? _listener;
        private readonly HashSet<string> _boundTailnetIps = new HashSet<string>();
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private Task _loop = Task.CompletedTask;
        private Task _maintenance = Task.CompletedTask;
        /// <summary>Round 5: the data root as this process sees it (live mode on Windows only).</summary>
        private Session.DataRootWatch? _dataRootWatch;
        private TailnetDevice? _self;
        private string? _bindError;
        private string? _listenFailureSignature;
        private bool _wildcard;
        private string? _lastRecordedBindError;
        private bool _tailscaleWasFailing;
        private readonly DateTime _startedAt = DateTime.UtcNow;

        public HttpServer(
            LacerteSessionManager session,
            IServiceProvider services,
            IOptions<McpServerOptions> mcpOptions,
            ILoggerFactory loggerFactory,
            Tailscale tailscale,
            DeviceAccess access,
            ActivityLog activity,
            McpHttpSessions sessions)
        {
            _session = session;
            _services = services;
            _mcpOptions = mcpOptions;
            _loggerFactory = loggerFactory;
            _log = loggerFactory.CreateLogger<HttpServer>();
            _tailscale = tailscale;
            _access = access;
            _activity = activity;
            _sessions = sessions;
            _port = ResolvePort();
            StartupFailureFile = RecordStartupFailures ? StartupFailure.DefaultPath : null;
        }

        /// <summary>
        /// Set by Program.cs for the real always-on server: a listener that can't
        /// start is recorded in <see cref="StartupFailure.DefaultPath"/> for
        /// <c>lacerte-mcp doctor</c>. Off by default so tests never touch that file.
        /// </summary>
        public static bool RecordStartupFailures { get; set; }

        /// <summary>Where a listener that can't start is recorded; null = not recorded.</summary>
        internal string? StartupFailureFile { get; set; }

        /// <summary>True once the listener is up (false while it is still retrying).</summary>
        internal bool IsListening => _listener != null && _listener.IsListening;

        /// <summary>True when listening on the reserved wildcard address <c>http://+:port/</c>.</summary>
        internal bool IsWildcard => _wildcard;

        /// <summary>Test seam: false skips the <c>http://+:port/</c> attempt (an elevated test run would otherwise always get it).</summary>
        internal bool UseWildcard { get; set; } = true;

        /// <summary>Test seam: maps the address a request ARRIVED on (see <see cref="LocalEndpointAllowed"/>). Never set outside tests.</summary>
        internal Func<IPAddress, IPAddress>? LocalAddressForTests { get; set; }

        /// <summary>
        /// Test seam: maps the socket's remote address before the caller is
        /// identified, so a loopback test can stand in for a tailnet device
        /// (whois then runs against the fake Tailscale CLI). Never set outside tests.
        /// </summary>
        internal Func<IPAddress, IPAddress>? RemoteAddressForTests { get; set; }

        /// <summary>Test seam: the port to listen on (set before <see cref="StartAsync"/>).</summary>
        internal int Port
        {
            get => _port;
            set => _port = value;
        }

        public static int ResolvePort()
        {
            var env = Environment.GetEnvironmentVariable("LACERTE_HTTP_PORT");
            return int.TryParse(env, out var p) && p > 0 && p < 65536 ? p : DefaultPort;
        }

        public static bool IsHttpMode(string[] args)
            => args.Any(a => string.Equals(a, "--http", StringComparison.OrdinalIgnoreCase))
               || Environment.GetEnvironmentVariable("LACERTE_HTTP") == "1";

        // =================================================================
        // Lifecycle
        // =================================================================

        /// <summary>
        /// Round 7 — the run record (why the server stopped). Set by Program for the
        /// real always-on server only; null in tests, which then write nothing.
        /// </summary>
        internal static ServerRunRecord? RunRecord { get; set; }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            // Round 9 — the startup banner (liveDetailWrites=, requireApproval=, …)
            // goes to stderr, which the hidden server has none of: keep it here.
            var settings = Startup.EnvValidator.StartupSettings;
            _activity.Record("info", "system", "Lacerte MCP started (" + _session.Mode.ToString().ToLowerInvariant() + " mode, build " + BuildInfo.Version + ")", null, settings);
            var run = RunRecord;
            if (run != null)
            {
                int pid;
                using (var self = System.Diagnostics.Process.GetCurrentProcess()) pid = self.Id;
                var previous = run.Begin(pid, BuildInfo.Version, DateTime.UtcNow, settings);
                if (previous != null) _activity.Record("warn", "system", previous.Value.Title, null, previous.Value.Detail);
                HookExitReasons(run);
            }
            // Sign-in results go in the activity log too (a startup sign-in that
            // never answered used to leave no trace there).
            StartupRegistration.Reported += OnSignInReported;
            if (!_session.IsRegistered && StartupRegistration.InProgressSince == null && StartupRegistration.LastResult is string early)
            {
                // The startup attempt finished before this server was listening for it.
                OnSignInReported(new StartupRegistration.Report(false, early, StartupRegistration.LastTimedOut, "startup"));
            }
            if (_session.Mode == SessionMode.Live && IsWindows())
            {
                // At logon a network data root may not answer yet: check it in the
                // background now and on every maintenance pass, and say since when.
                var watch = _dataRootWatch = CreateDataRootWatch();
                _ = Task.Run(() => watch.Refresh(DateTime.UtcNow));
            }
            if (TryListen())
            {
                await RefreshTailnetBindingAsync().ConfigureAwait(false);
                _log.LogInformation("[http] listening on {Urls}", string.Join(", ", _listener!.Prefixes));
                _loop = Task.Run(AcceptLoopAsync);
            }
            // Not listening is not fatal: the maintenance loop tries again every 30s.
            // (Throwing here crashed the process, and the launcher restarted it every
            // 15 seconds with nothing recorded but the exception type.)
            _maintenance = Task.Run(MaintenanceLoopAsync);
        }

        /// <summary>
        /// Starts the listener. Order:
        /// <list type="number">
        ///   <item><description><c>http://+:port/</c>, the exact address the installer's URL
        ///     reservation names. Windows grants a non-admin user only the address a
        ///     reservation names: with <c>http://+:port/</c> reserved, <c>localhost:port</c>
        ///     and <c>127.0.0.1:port</c> are REFUSED (code 5) even for the reservation's
        ///     own user (first live install, 2026-12-08). On this address the listener
        ///     hears every network interface, so <see cref="LocalEndpointAllowed"/>
        ///     confines it per request to loopback and this PC's tailnet address.</description></item>
        ///   <item><description><c>localhost</c> + <c>127.0.0.1</c>, then <c>localhost</c> alone:
        ///     a run without the installer (no reservation), where plain localhost
        ///     needs none.</description></item>
        /// </list>
        /// When nothing works: records why (Windows error code, message, addresses
        /// tried) in the log, the activity list and <see cref="StartupFailureFile"/>,
        /// and returns false. Never throws.
        /// </summary>
        internal bool TryListen()
        {
            var ladder = new List<string[]>();
            if (UseWildcard) ladder.Add(new[] { $"http://+:{_port}/" });
            ladder.Add(new[] { $"http://localhost:{_port}/", $"http://127.0.0.1:{_port}/" });
            ladder.Add(new[] { $"http://localhost:{_port}/" });
            var attempts = new List<StartupFailure.Attempt>();
            foreach (var prefixes in ladder)
            {
                HttpListener? listener = null;
                try
                {
                    listener = new HttpListener { IgnoreWriteExceptions = true };
                    foreach (var p in prefixes) listener.Prefixes.Add(p);
                    listener.Start();
                }
                catch (Exception ex)
                {
                    attempts.Add(new StartupFailure.Attempt(prefixes, (ex as HttpListenerException)?.ErrorCode, ex.GetType().Name, ex.Message));
                    try { listener?.Close(); } catch { /* never started */ }
                    continue;
                }

                _listener = listener;
                _wildcard = prefixes[0].StartsWith("http://+:", StringComparison.Ordinal);
                // Only the last rung (localhost alone) means something is missing.
                _bindError = prefixes.Length == 1 && !_wildcard
                    ? "Only http://localhost works (" + attempts[attempts.Count - 1].Message + "). Run the installer to add the URL reservation."
                    : null;
                if (_listenFailureSignature != null)
                {
                    _activity.Record("success", "system", "Listening on port " + _port + " now.");
                    _listenFailureSignature = null;
                }
                StartupFailure.Clear(StartupFailureFile);
                return true;
            }

            // Logged and recorded once per distinct failure, not every 30 seconds.
            var signature = StartupFailure.Signature(attempts);
            if (_listenFailureSignature != signature)
            {
                _listenFailureSignature = signature;
                var text = StartupFailure.Describe(_port, attempts, DateTime.UtcNow, BuildInfo.Version, StartupFailure.RunningAs());
                _log.LogCritical("[http] {Failure}", text);
                _activity.Record("error", "system", "Couldn't start listening on port " + _port + ". Nothing can connect until this is fixed.", null, text);
                StartupFailure.Write(StartupFailureFile, text);
            }
            return false;
        }

        private void OnSignInReported(StartupRegistration.Report report)
        {
            if (report.Source == "reconnect") return; // the Reconnect request records its own result
            var title = report.Ok
                ? (report.Source == "late" ? "Signed in to Lacerte (the earlier sign-in call answered)" : "Signed in to Lacerte")
                : report.TimedOut ? "No live Intuit sign-in: run lacerte-mcp login" : "Lacerte sign-in failed";
            _activity.Record(report.Ok ? "success" : "error", "system", title, null, report.Message);
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            var run = RunRecord;
            if (run != null)
            {
                RecordExit(run, run.PendingReason ?? "asked to stop (its host shut down: the console closed, or Windows or another program ended it)", "info");
            }
            StartupRegistration.Reported -= OnSignInReported;
            _stop.Cancel();
            try { _listener?.Stop(); } catch { /* already stopped */ }
            await _sessions.CloseAllAsync().ConfigureAwait(false);
            try { await Task.WhenAll(_loop, _maintenance).ConfigureAwait(false); } catch { /* cancelled */ }
        }

        public void Dispose()
        {
            StartupRegistration.Reported -= OnSignInReported;
            try { _listener?.Close(); } catch { /* best effort */ }
            _stop.Dispose();
        }

        // -----------------------------------------------------------------
        // Round 7 — why the server stops
        // -----------------------------------------------------------------

        private void RecordExit(ServerRunRecord run, string reason, string level)
        {
            try
            {
                if (run.End(reason, DateTime.UtcNow)) _activity.Record(level, "system", "Server stopping: " + reason);
            }
            catch
            {
                // Best effort on the way out.
            }
        }

        private void HookExitReasons(ServerRunRecord run)
        {
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                var ex = e.ExceptionObject as Exception;
                var message = (ex?.Message ?? string.Empty).Split('\r', '\n')[0];
                RecordExit(run, "crashed: " + (ex?.GetType().Name ?? "unknown error") + (message.Length > 0 ? ": " + message : string.Empty), "error");
            };
            AppDomain.CurrentDomain.ProcessExit += (_, __) =>
                RecordExit(run, run.PendingReason ?? "the process is exiting", "info");
            Console.CancelKeyPress += (_, __) => run.PendingReason = "Ctrl+C or Ctrl+Break in its console window";
            try
            {
                // Raised on its own thread with a message pump (this is not a UI app).
                Microsoft.Win32.SystemEvents.SessionEnding += (_, e) =>
                {
                    var why = e.Reason == Microsoft.Win32.SessionEndReasons.Logoff
                        ? "Windows is signing the user out"
                        : "Windows is shutting down or restarting";
                    run.PendingReason = why;
                    // Recorded now: after this Windows may end the process without waiting.
                    RecordExit(run, why, "warn");
                };
            }
            catch
            {
                // No session events here; the other hooks still record.
            }
        }

        private async Task MaintenanceLoopAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(30), _stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                try
                {
                    await MaintenancePassAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "[http] maintenance pass failed");
                }
            }
        }

        /// <summary>One maintenance pass: start listening if that hasn't worked yet, then the tailnet and idle-session upkeep.</summary>
        internal async Task MaintenancePassAsync()
        {
            RunRecord?.Alive(DateTime.UtcNow);
            if (_session.Mode == SessionMode.Live && IsWindows()) NoteLacerte(LacerteProcesses.Running());
            var watch = _dataRootWatch;
            if (watch != null) _ = Task.Run(() => watch.Refresh(DateTime.UtcNow));
            if (_listener == null)
            {
                if (!TryListen()) return;
                _log.LogInformation("[http] listening on {Urls}", string.Join(", ", _listener!.Prefixes));
                _loop = Task.Run(AcceptLoopAsync);
            }
            await RefreshTailnetBindingAsync().ConfigureAwait(false);
            await _sessions.ReapIdleAsync().ConfigureAwait(false);
            KeepSignedIn();
        }

        private IReadOnlyList<string>? _lacerteSeen;

        private void NoteLacerte(IReadOnlyList<string> now)
        {
            var change = LacerteChange(_lacerteSeen, now);
            _lacerteSeen = now;
            if (change is (string title, string detail)) _activity.Record("info", "system", title, null, detail);
        }

        /// <summary>
        /// Round 12 — the activity entry for Lacerte opening or closing on this PC (seen
        /// by the 30-second maintenance pass), or null. On the office PC the server's
        /// sign-in dropped when Lacerte was closed; with these entries the activity log
        /// shows the two side by side.
        /// </summary>
        internal static (string Title, string Detail)? LacerteChange(IReadOnlyList<string>? before, IReadOnlyList<string> now)
        {
            var list = string.Join(", ", now);
            if (before == null) return now.Count > 0 ? ("Lacerte is open on this PC", list) : ((string, string)?)null;
            var was = string.Join(", ", before);
            if (before.Count == 0 && now.Count > 0) return ("Lacerte opened on this PC", list);
            if (before.Count > 0 && now.Count == 0) return ("Lacerte closed on this PC", "was " + was + " (seen within 30 s)");
            if (!before.SequenceEqual(now, StringComparer.Ordinal)) return ("Lacerte restarted on this PC", "was " + was + ", now " + list);
            return null;
        }

        // -----------------------------------------------------------------
        // Keeping the Intuit sign-in alive
        // -----------------------------------------------------------------

        /// <summary>LACERTE_AUTO_SIGNIN=0 stops the server starting <c>lacerte-mcp login</c> by itself.</summary>
        public const string AutoSignInEnvVar = "LACERTE_AUTO_SIGNIN";
        /// <summary>Set by Program.cs for the real always-on server; off by default so a test never starts a sign-in.</summary>
        public static bool AutoSignInEnabled { get; set; }
        /// <summary>Refresh the sign-in when this much of the 24 hours is left (so about every 20 hours).</summary>
        internal static readonly TimeSpan RefreshWhenLeft = TimeSpan.FromHours(4);
        internal static readonly TimeSpan SignInRetryEvery = TimeSpan.FromMinutes(30);
        internal static readonly TimeSpan RefreshRetryEvery = TimeSpan.FromHours(1);

        internal enum AutoSignIn { None, SignIn, Refresh }

        private int _loginRunning;
        private DateTime? _lastAutoLoginUtc;

        /// <summary>
        /// Should the server start <c>lacerte-mcp login</c> on the desktop now?
        /// The hidden server cannot show the Intuit window itself (with no live
        /// ticket its own sign-in call never answered), and the ticket lasts 24
        /// hours. So: when there is no live sign-in, start the console's login (it
        /// shows the window) at most every 30 minutes; when under 4 hours are left,
        /// start it to refresh (silent while the ticket is live) at most hourly.
        /// Never for a failure a sign-in can't fix (no AppID, SDK missing).
        /// </summary>
        internal static AutoSignIn AutoSignInDue(bool live, bool enabled, bool signedIn, double? minutesLeft,
            bool everSignedIn, bool lastAttemptTimedOut, bool attemptInProgress, bool loginRunning,
            DateTime? lastLaunchUtc, DateTime utcNow)
        {
            if (!live || !enabled || attemptInProgress || loginRunning) return AutoSignIn.None;
            var since = lastLaunchUtc.HasValue ? utcNow - lastLaunchUtc.Value : TimeSpan.MaxValue;
            if (!signedIn)
            {
                // Timed out = no live ticket. Was signed in and isn't now = the 24 hours ran out.
                if (!lastAttemptTimedOut && !everSignedIn) return AutoSignIn.None;
                return since >= SignInRetryEvery ? AutoSignIn.SignIn : AutoSignIn.None;
            }
            if (minutesLeft is double m && m <= RefreshWhenLeft.TotalMinutes)
            {
                return since >= RefreshRetryEvery ? AutoSignIn.Refresh : AutoSignIn.None;
            }
            return AutoSignIn.None;
        }

        private void KeepSignedIn()
        {
            if (!AutoSignInEnabled || !IsWindows()) return;
            var snap = _session.SessionStatus();
            var due = AutoSignInDue(
                live: snap.Mode == SessionMode.Live,
                enabled: Environment.GetEnvironmentVariable(AutoSignInEnvVar) != "0",
                signedIn: snap.IsRegistered,
                minutesLeft: snap.MinutesUntilExpiry,
                everSignedIn: snap.ExpiresAt.HasValue,
                lastAttemptTimedOut: StartupRegistration.LastTimedOut,
                attemptInProgress: StartupRegistration.InProgressSince != null,
                loginRunning: Volatile.Read(ref _loginRunning) != 0,
                lastLaunchUtc: _lastAutoLoginUtc,
                utcNow: DateTime.UtcNow);
            if (due == AutoSignIn.None) return;
            _lastAutoLoginUtc = DateTime.UtcNow;
            var started = StartCliLogin(out var message);
            _activity.Record(started ? "info" : "error", "system",
                due == AutoSignIn.Refresh
                    ? (started ? "Refreshing the Lacerte sign-in (under 4 hours were left)" : "Couldn't start the Lacerte sign-in refresh")
                    : (started ? "No live Intuit sign-in: opened the sign-in window on this PC" : "No live Intuit sign-in, and the sign-in couldn't be started"),
                null, message);
        }

        /// <summary>
        /// Re-resolves this PC's tailnet identity and addresses and binds any new
        /// address. Runs at start and every 30s, so a server started before
        /// Tailscale was up becomes reachable on its own once Tailscale connects.
        /// </summary>
        private async Task RefreshTailnetBindingAsync()
        {
            var (self, _, error) = await _tailscale.StatusAsync().ConfigureAwait(false);
            if (error != null)
            {
                if (!_tailscaleWasFailing) _activity.Record("error", "system", "Tailscale check failed. Other devices can't reach the Lacerte MCP until this is fixed.", null, error);
                _tailscaleWasFailing = true;
                return;
            }
            if (_tailscaleWasFailing) _activity.Record("success", "system", "Tailscale is working again.");
            _tailscaleWasFailing = false;
            if (self != null) _self = self;
            var ips = (self?.Addresses ?? Array.Empty<string>())
                .Where(a => IPAddress.TryParse(a, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
                .ToList();
            foreach (var ip in ips)
            {
                lock (_boundTailnetIps)
                {
                    if (_boundTailnetIps.Contains(ip) || _listener == null) continue;
                }
                try
                {
                    // On http://+:port/ the tailnet address is already covered (and a
                    // second, host-specific prefix would need its own reservation):
                    // only start accepting it (Host check + LocalEndpointAllowed).
                    if (!_wildcard) _listener.Prefixes.Add($"http://{ip}:{_port}/");
                    lock (_boundTailnetIps) _boundTailnetIps.Add(ip);
                    _bindError = null;
                    _lastRecordedBindError = null;
                    _activity.Record("success", "system", "Listening on the tailnet at http://" + ip + ":" + _port + "/");
                }
                catch (Exception ex)
                {
                    _bindError = "Couldn't listen on the tailnet address " + ip + ": " + ex.Message
                        + ". This server is listening on localhost only, because Windows has no URL reservation for http://+:" + _port
                        + "/ for this user. Run the installer (it adds `netsh http add urlacl url=http://+:" + _port + "/ user=<you>`), then restart the server.";
                    // Retried every 30s: record it once per distinct failure, like the Tailscale-failure path.
                    if (_lastRecordedBindError != _bindError)
                    {
                        _activity.Record("error", "system", "Couldn't listen on the tailnet address " + ip, null, ex.Message);
                        _lastRecordedBindError = _bindError;
                    }
                }
            }
        }

        private async Task AcceptLoopAsync()
        {
            while (!_stop.IsCancellationRequested && _listener != null && _listener.IsListening)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await _listener.GetContextAsync().ConfigureAwait(false);
                }
                catch when (_stop.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "[http] accept failed");
                    continue;
                }
                _ = Task.Run(() => HandleAsync(ctx));
            }
        }

        // =================================================================
        // Request pipeline
        // =================================================================

        private async Task HandleAsync(HttpListenerContext ctx)
        {
            var req = ctx.Request;
            var res = ctx.Response;
            try
            {
                SetSecurityHeaders(res);
                // Which of this PC's addresses did the request arrive on? Checked in
                // every mode, and what keeps the wildcard listener (http://+:port/) to
                // loopback and the tailnet address: a LAN or public interface is refused
                // here whatever the Host header says.
                var local = req.LocalEndPoint?.Address;
                if (local != null && LocalAddressForTests != null) local = LocalAddressForTests(local);
                if (!LocalEndpointAllowed(local, BoundIps()))
                {
                    _activity.RecordThrottled("wrong-interface:" + local, RepeatEventWindow, "warn", "security",
                        "Refused a request that arrived on a network address this server doesn't serve", local?.ToString());
                    await SendJson(res, 403, new { error = "This server only answers on this computer and on its Tailscale address." }).ConfigureAwait(false);
                    return;
                }
                if (!HostAllowed(req))
                {
                    await SendJson(res, 421, new { error = "Unrecognized Host header. Use this PC's Tailscale IP address, not a name." }).ConfigureAwait(false);
                    return;
                }
                var path = req.Url?.AbsolutePath ?? "/";
                var remote = req.RemoteEndPoint?.Address ?? IPAddress.None;
                if (RemoteAddressForTests != null) remote = RemoteAddressForTests(remote);

                if (IPAddress.IsLoopback(remote) && IsProxied(req.Headers))
                {
                    _activity.RecordThrottled("proxied", RepeatEventWindow, "warn", "security",
                        "Refused a request relayed to this computer through a proxy or tunnel", null, path);
                    await SendJson(res, 403, new { error = "Refused: this request was relayed through a proxy or tunnel on the Lacerte PC (it carries forwarding headers), so it can't be treated as this computer. Connect directly to this PC's Tailscale address instead." }).ConfigureAwait(false);
                    return;
                }

                if (path == "/healthz")
                {
                    if (!IPAddress.IsLoopback(remote)) { await SendJson(res, 403, new { error = "healthz is only answered on this computer." }).ConfigureAwait(false); return; }
                    var h = await HealthAsync(deep: true).ConfigureAwait(false);
                    await SendJson(res, h.All(c => c.Status != "bad") ? 200 : 503, new { ok = h.All(c => c.Status != "bad"), checks = h }).ConfigureAwait(false);
                    return;
                }

                var (caller, refusal, refusalStatus) = await IdentifyAsync(remote).ConfigureAwait(false);
                if (caller == null)
                {
                    await SendJson(res, refusalStatus, new { error = refusal }).ConfigureAwait(false);
                    return;
                }

                // Workstation setup: any identified tailnet device may fetch these (they
                // carry no data, only this server's address); access is still enforced on /mcp.
                if (req.HttpMethod == "GET" && (path == "/setup.ps1" || path == "/bridge.ps1" || path == "/access-check"))
                {
                    await HandleWorkstationSetupAsync(req, res, caller, path).ConfigureAwait(false);
                    return;
                }

                if (path == "/mcp")
                {
                    await HandleMcpAsync(ctx, caller).ConfigureAwait(false);
                    return;
                }

                if (!caller.IsOwner)
                {
                    await SendJson(res, 403, new { error = "Only this computer and the owner's tailnet devices can open the Lacerte MCP control page." }).ConfigureAwait(false);
                    return;
                }

                if (path == "/" && req.HttpMethod == "GET")
                {
                    await SendText(res, 200, "text/html; charset=utf-8", ControlPage.Html).ConfigureAwait(false);
                    return;
                }
                if (path.StartsWith("/api/", StringComparison.Ordinal))
                {
                    await HandleApiAsync(ctx, caller, path).ConfigureAwait(false);
                    return;
                }
                await SendJson(res, 404, new { error = "Not found." }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "[http] request failed");
                try { await SendJson(res, 500, new { error = "Internal error: " + ex.Message }).ConfigureAwait(false); } catch { /* client gone */ }
            }
            finally
            {
                try { res.Close(); } catch { /* client gone */ }
            }
        }

        /// <summary>
        /// The request came from the control page itself: it carries the
        /// X-Lacerte-Admin header (a cross-site page can't send a custom header
        /// without a CORS preflight, which this server never answers) and, when the
        /// browser sent an Origin, it is this server's own origin.
        /// </summary>
        private static bool IsFromControlPage(HttpListenerRequest req)
        {
            var origin = req.Headers["Origin"];
            return req.Headers[AdminHeader] == "1"
                   && (string.IsNullOrEmpty(origin) || origin == "http://" + req.Headers["Host"]);
        }

        internal static bool IsProxied(System.Collections.Specialized.NameValueCollection headers)
            => ProxyHeaders.Any(h => headers[h] != null);

        /// <summary>
        /// May a request that arrived on <paramref name="local"/> (one of this PC's
        /// own addresses) be served? Only loopback and this PC's known tailnet
        /// addresses. The caller can choose the Host header, not the address the
        /// connection landed on, so this holds even when the listener is bound to
        /// every interface.
        /// </summary>
        internal static bool LocalEndpointAllowed(IPAddress? local, IEnumerable<string> tailnetIps)
        {
            if (local == null) return false;
            if (local.IsIPv4MappedToIPv6) local = local.MapToIPv4();
            if (IPAddress.IsLoopback(local)) return true;
            var text = local.ToString();
            return tailnetIps.Any(ip => string.Equals(ip, text, StringComparison.OrdinalIgnoreCase));
        }

        private bool HostAllowed(HttpListenerRequest req)
        {
            var host = (req.Headers["Host"] ?? string.Empty).ToLowerInvariant();
            if (host == "localhost:" + _port || host == "127.0.0.1:" + _port) return true;
            lock (_boundTailnetIps)
            {
                return _boundTailnetIps.Any(ip => host == ip + ":" + _port);
            }
        }

        /// <summary>
        /// Identifies the caller. Distinguishes "Tailscale itself is broken"
        /// (503, real cause in the message) from "not a tailnet device" (403).
        /// </summary>
        private async Task<(Caller? Caller, string Refusal, int Status)> IdentifyAsync(IPAddress remote)
        {
            if (IPAddress.IsLoopback(remote)) return (Caller.Local(remote.ToString()), string.Empty, 0);
            if (!Tailscale.IsTailnetAddress(remote))
            {
                _activity.RecordThrottled("outside:" + remote, RepeatEventWindow, "warn", "security", "Refused a request from outside the tailnet", remote.ToString());
                return (null, "Only this computer and devices on its tailnet may connect.", 403);
            }
            var who = await _tailscale.WhoisAsync(remote).ConfigureAwait(false);
            if (who.Failed)
            {
                return (null, "The Lacerte MCP can't verify devices right now because " + who.Error
                    + " Fix Tailscale on the Lacerte PC (is it running and signed in?).", 503);
            }
            if (who.Device == null)
            {
                return (null, "No tailnet device answers to " + remote + ".", 403);
            }
            // Tagged nodes all share one "tagged-devices" user, so ownership only
            // counts between untagged nodes: if this PC is tagged, no remote device
            // is the owner (this computer itself still is).
            var isOwner = TailnetDevice.SameOwner(_self, who.Device);
            return (new Caller(false, who.Device.StableId, who.Device.Name, isOwner, remote.ToString(), who.Device.OwnerLogin), string.Empty, 0);
        }

        /// <summary>When each tailnet device last ran the workstation setup (shown on the Access tab until it has access).</summary>
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _setupRuns = new System.Collections.Concurrent.ConcurrentDictionary<string, DateTime>();

        private async Task HandleWorkstationSetupAsync(HttpListenerRequest req, HttpListenerResponse res, Caller caller, string path)
        {
            var level = LevelFor(caller);
            if (path == "/access-check")
            {
                // Only the setup script calls this, after it has started: the install
                // path asks for the device's access, the uninstall path says it
                // removed itself (?uninstall=1). Fetching /setup.ps1 alone records
                // nothing, because the uninstall flag lives on the workstation.
                if (!caller.IsLocal)
                {
                    if (req.QueryString["uninstall"] == "1")
                    {
                        _setupRuns.TryRemove(caller.StableId, out _);
                        _activity.RecordThrottled("unsetup:" + caller.StableId, RepeatEventWindow, "info", "access",
                            "Workstation setup removed from this device", caller.Name);
                    }
                    else
                    {
                        _setupRuns[caller.StableId] = DateTime.UtcNow;
                        _activity.RecordThrottled("setup:" + caller.StableId, RepeatEventWindow,
                            level == AccessLevel.None ? "warn" : "info", "access",
                            level == AccessLevel.None ? "Workstation setup ran. Give this device access on the Access tab." : "Workstation setup ran",
                            caller.Name);
                    }
                }
                await SendJson(res, 200, new { device = caller.Name, level = level.ToString().ToLowerInvariant() }).ConfigureAwait(false);
                return;
            }
            if (path == "/bridge.ps1")
            {
                await SendText(res, 200, "text/plain; charset=us-ascii", WorkstationSetup.BridgeScript()).ConfigureAwait(false);
                return;
            }
            // HostAllowed already checked the Host header is this PC's tailnet IP (or loopback) + port.
            var baseUrl = "http://" + req.Headers["Host"];
            await SendText(res, 200, "text/plain; charset=us-ascii", WorkstationSetup.SetupScript(baseUrl)).ConfigureAwait(false);
        }

        private AccessLevel LevelFor(Caller caller) => caller.IsLocal ? AccessLevel.Write : _access.LevelFor(caller.StableId);

        // =================================================================
        // MCP endpoint
        // =================================================================

        private async Task HandleMcpAsync(HttpListenerContext ctx, Caller caller)
        {
            var req = ctx.Request;
            var res = ctx.Response;
            if (!string.IsNullOrEmpty(req.Headers["Origin"]))
            {
                // Browsers never need /mcp; refusing any Origin closes DNS-rebinding / drive-by CSRF.
                await SendJson(res, 403, new { error = "Cross-origin requests are not allowed." }).ConfigureAwait(false);
                return;
            }

            var level = LevelFor(caller);
            if (level == AccessLevel.None)
            {
                _activity.RecordThrottled("noaccess:" + caller.StableId, RepeatEventWindow, "warn", "security", "Refused an agent: this device has no Lacerte access yet", caller.Name);
                await SendJsonRpcError(res, 403,
                    "This device (" + caller.Name + ") hasn't been given access to Lacerte. On the Lacerte PC open the Lacerte MCP control page, Access tab, and choose Read only or Read & write for it.").ConfigureAwait(false);
                return;
            }

            var sessionId = req.Headers["Mcp-Session-Id"];
            switch (req.HttpMethod)
            {
                case "POST":
                    await HandleMcpPostAsync(ctx, caller, level, sessionId).ConfigureAwait(false);
                    return;
                case "GET":
                    // No standalone server-to-client SSE stream: this server never sends
                    // unsolicited messages, and HttpListener never notices a dead GET
                    // client, so a held-open stream pinned its session (never reaped or
                    // evicted) until the cap refused every new agent. The Streamable
                    // HTTP spec allows 405 here; clients then use POST responses only.
                    res.Headers["Allow"] = "POST, DELETE";
                    await SendJsonRpcError(res, 405, "Method Not Allowed: this server does not offer a server-to-client event stream; use POST.").ConfigureAwait(false);
                    return;
                case "DELETE":
                    if (!string.IsNullOrEmpty(sessionId) && _sessions.TryGet(sessionId!, out var del) && SameCaller(del, caller))
                    {
                        await _sessions.RemoveAsync(sessionId!, "the agent disconnected").ConfigureAwait(false);
                    }
                    res.StatusCode = 200;
                    return;
                default:
                    await SendJson(res, 405, new { error = "Method not allowed." }).ConfigureAwait(false);
                    return;
            }
        }

        private static bool SameCaller(McpHttpSession s, Caller c) => s.Caller.StableId == c.StableId;

        private async Task HandleMcpPostAsync(HttpListenerContext ctx, Caller caller, AccessLevel level, string? sessionId)
        {
            var req = ctx.Request;
            var res = ctx.Response;
            if (req.ContentLength64 > MaxBodyBytes)
            {
                await SendJsonRpcError(res, 413, "Request too large.").ConfigureAwait(false);
                return;
            }
            JsonRpcMessage? message;
            try
            {
                // The cap is enforced on the bytes actually read, so a chunked body
                // (no Content-Length) can't bypass it and exhaust memory.
                using var body = new LimitedReadStream(req.InputStream, MaxBodyBytes);
                message = await JsonSerializer.DeserializeAsync<JsonRpcMessage>(body, McpJsonUtilities.DefaultOptions).ConfigureAwait(false);
            }
            catch (RequestTooLargeException)
            {
                await SendJsonRpcError(res, 413, "Request too large.").ConfigureAwait(false);
                return;
            }
            catch (JsonException)
            {
                message = null;
            }
            if (message == null)
            {
                await SendJsonRpcError(res, 400, "Bad Request: the body is not a JSON-RPC message.").ConfigureAwait(false);
                return;
            }

            McpHttpSession? session;
            if (string.IsNullOrEmpty(sessionId))
            {
                if (!(message is JsonRpcRequest r && r.Method == RequestMethods.Initialize))
                {
                    await SendJsonRpcError(res, 400, "Bad Request: start with an initialize request (no Mcp-Session-Id header was sent).").ConfigureAwait(false);
                    return;
                }
                session = CreateSession(caller);
                if (!await _sessions.TryAddAsync(session).ConfigureAwait(false))
                {
                    await session.DisposeAsync().ConfigureAwait(false);
                    await SendJsonRpcError(res, 503, "Too many agent connections are busy right now (limit " + McpHttpSessions.MaxSessionsPerDevice
                        + " per device, " + McpHttpSessions.MaxSessions + " in all). Try again shortly.").ConfigureAwait(false);
                    return;
                }
                _activity.Record("info", "connection", "Agent connected (" + (level == AccessLevel.Read ? "read only" : "read & write") + ")", caller.Name);
            }
            else if (!_sessions.TryGet(sessionId!, out session) || !SameCaller(session, caller))
            {
                // Round 8 — say why, and what the client must do: the Streamable
                // HTTP spec has a client start a new session (initialize, without
                // the header) after a 404, but not every client does it by itself.
                await SendJsonRpcError(res, 404, SessionNotFoundMessage(_sessions.TryGetEnded(sessionId!, caller.StableId, out var ended) ? ended : null, ProcessStartedLocal()), -32001).ConfigureAwait(false);
                return;
            }

            // Access can change between requests (revoked / downgraded on the page).
            session.Scope.ReadOnlyAccess = level == AccessLevel.Read;
            res.Headers["Mcp-Session-Id"] = session.Id;

            using (session.Enter())
            {
                res.ContentType = "text/event-stream";
                res.Headers["Cache-Control"] = "no-cache,no-store";
                res.SendChunked = true;
                // The tool call inherits this AsyncLocal because the transport
                // flows the request's ExecutionContext (FlowExecutionContextFromRequests).
                SessionScope.Current = session.Scope;
                try
                {
                    var wrote = await session.Transport.HandlePostRequestAsync(message, res.OutputStream, _stop.Token).ConfigureAwait(false);
                    if (!wrote)
                    {
                        // On net48, turning SendChunked off leaves ContentLength64 at -1 and
                        // HttpListener then sends "Content-Length: -1", which Node's fetch
                        // (the MCP TypeScript SDK) and curl reject as malformed.
                        res.SendChunked = false;
                        res.ContentType = null;
                        res.ContentLength64 = 0;
                        res.StatusCode = 202;
                    }
                }
                finally
                {
                    SessionScope.Current = null;
                }
            }
        }

        private McpHttpSession CreateSession(Caller caller)
        {
            var id = McpHttpSessions.NewId();
            var transport = new StreamableHttpServerTransport(_loggerFactory)
            {
                SessionId = id,
                FlowExecutionContextFromRequests = true,
            };
            var server = McpServer.Create(transport, _mcpOptions.Value, _loggerFactory, _services);
            var scope = new SessionScope { DeviceName = caller.Name };
            var session = new McpHttpSession(id, transport, server, scope, caller);
            session.RunTask = Task.Run(async () =>
            {
                try { await server.RunAsync(session.Stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { /* closed */ }
                catch (Exception ex) { _log.LogWarning(ex, "[http] MCP session {Id} ended with an error", id); }
            });
            return session;
        }

        // =================================================================
        // Control page API
        // =================================================================

        private async Task HandleApiAsync(HttpListenerContext ctx, Caller caller, string path)
        {
            var req = ctx.Request;
            var res = ctx.Response;
            if (IsProposalPath(path))
            {
                await HandleProposalApiAsync(ctx, caller, path).ConfigureAwait(false);
                return;
            }
            if (req.HttpMethod == "GET" && path == "/api/state")
            {
                await SendJson(res, 200, await StateAsync().ConfigureAwait(false)).ConfigureAwait(false);
                return;
            }
            if (req.HttpMethod != "POST")
            {
                await SendJson(res, 405, new { error = "Method not allowed." }).ConfigureAwait(false);
                return;
            }
            // Writes: same-origin page only (custom header can't be sent cross-site without a preflight we never answer).
            if (!IsFromControlPage(req))
            {
                await SendJson(res, 403, new { error = "Refused: this request did not come from the control page." }).ConfigureAwait(false);
                return;
            }
            if (req.ContentLength64 > MaxApiBodyBytes)
            {
                await SendJson(res, 413, new { error = "Request too large." }).ConfigureAwait(false);
                return;
            }
            JsonElement body;
            try
            {
                using var limited = new LimitedReadStream(req.InputStream, MaxApiBodyBytes);
                using var doc = await JsonDocument.ParseAsync(limited).ConfigureAwait(false);
                body = doc.RootElement.Clone();
            }
            catch (RequestTooLargeException)
            {
                await SendJson(res, 413, new { error = "Request too large." }).ConfigureAwait(false);
                return;
            }
            catch
            {
                body = default;
            }

            switch (path)
            {
                case "/api/access":
                {
                    var stableId = Str(body, "stableId");
                    var name = Str(body, "name");
                    var level = DeviceGrant.ParseLevel(Str(body, "level"));
                    if (stableId.Length == 0 || stableId == "local")
                    {
                        await SendJson(res, 400, new { error = "Pick a tailnet device." }).ConfigureAwait(false);
                        return;
                    }
                    _access.Set(stableId, name, level, caller.Name);
                    var label = level == AccessLevel.Write ? "read & write" : level == AccessLevel.Read ? "read only" : "no access";
                    var note = await ApplyAccessToLiveSessionsAsync(stableId, level).ConfigureAwait(false);
                    _activity.Record(level == AccessLevel.None ? "warn" : "success", "access", "Set " + name + " to " + label, caller.Name, note);
                    await SendJson(res, 200, new { ok = true, note }).ConfigureAwait(false);
                    return;
                }
                case "/api/disconnect":
                {
                    var id = Str(body, "sessionId");
                    await _sessions.RemoveAsync(id, "disconnected from the control page by " + caller.Name).ConfigureAwait(false);
                    await SendJson(res, 200, new { ok = true }).ConfigureAwait(false);
                    return;
                }
                case "/api/test-folder":
                {
                    var result = await TestFolderAsync(Str(body, "path"), IntOr(body, "taxYear", 0), Str(body, "module")).ConfigureAwait(false);
                    await SendJson(res, 200, result).ConfigureAwait(false);
                    return;
                }
                case "/api/reconnect":
                {
                    // Fresh: the operator has just done something about it, so an attempt
                    // that began before that (and may be hung) is not shared.
                    var ok = await StartupRegistration.TryRegisterAsync(_session, _log, CancellationToken.None, source: "reconnect", fresh: true).ConfigureAwait(false);
                    _activity.Record(ok ? "success" : "error", "system", ok ? "Reconnected to Lacerte" : "Reconnect to Lacerte failed", caller.Name, StartupRegistration.LastResult);
                    await SendJson(res, 200, new { ok, message = StartupRegistration.LastResult }).ConfigureAwait(false);
                    return;
                }
                case "/api/signin":
                {
                    var started = StartCliLogin(out var message);
                    _activity.Record(started ? "info" : "error", "system", started ? "Started Lacerte sign-in on this PC" : "Couldn't start Lacerte sign-in", caller.Name, message);
                    await SendJson(res, started ? 200 : 500, new { ok = started, message }).ConfigureAwait(false);
                    return;
                }
                default:
                    await SendJson(res, 404, new { error = "Not found." }).ConfigureAwait(false);
                    return;
            }
        }

        /// <summary>
        /// Makes an access change take effect on the device's live connections now,
        /// not just on its next request: removing access closes them; any other
        /// level updates their read-only flag at once, so a downgrade to Read stops
        /// an in-flight bulk write at its next row. Returns a note for the operator
        /// when an upgrade can't fully apply by itself (a context opened while the
        /// device was read only stays read only until the agent sets it again).
        /// </summary>
        internal async Task<string?> ApplyAccessToLiveSessionsAsync(string stableId, AccessLevel level)
        {
            var live = _sessions.ForDevice(stableId);
            if (level == AccessLevel.None)
            {
                foreach (var s in live)
                    await _sessions.RemoveAsync(s.Id, "access removed").ConfigureAwait(false);
                return null;
            }
            foreach (var s in live) s.Scope.ReadOnlyAccess = level == AccessLevel.Read;
            if (level == AccessLevel.Write && live.Any(s => s.Scope.Context?.ReadOnly == true))
            {
                return "Agents already connected from this device opened their client file read only; each must call lacerte_set_context again (or reconnect) before it can write.";
            }
            return null;
        }

        private async Task<object> TestFolderAsync(string path, int taxYear, string module)
        {
            if (path.Length == 0 || taxYear == 0 || module.Length != 1)
                return new { ok = false, message = "Pick a data folder first." };
            var sw = Stopwatch.StartNew();
            try
            {
                var rows = await _session.ListClientsAt(path, taxYear, char.ToUpperInvariant(module[0]), limit: 100_000).ConfigureAwait(false);
                return new { ok = true, clients = rows.Count, ms = sw.ElapsedMilliseconds, message = "Read " + rows.Count + " client(s) in " + sw.ElapsedMilliseconds + " ms." };
            }
            catch (LacerteSDKError ex)
            {
                return new { ok = false, message = ex.StatusName + ": " + ex.UserMessage, remediation = ex.Remediation };
            }
            catch (Exception ex)
            {
                return new { ok = false, message = ex.Message };
            }
        }

        /// <summary>Round 16 — what the server's own <c>lacerte-mcp login</c> runs with.</summary>
        internal const string LoginArguments = "login --no-server-reconnect --no-read-check";

        /// <summary>Launches <c>lacerte-mcp login</c> on this PC's desktop (the Intuit dialogs appear there).</summary>
        private bool StartCliLogin(out string message)
        {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var candidates = new[]
            {
                Path.Combine(baseDir, "lacerte-mcp.exe"),
                Path.GetFullPath(Path.Combine(baseDir, "..", "cli", "lacerte-mcp.exe")),
            };
            var exe = candidates.FirstOrDefault(File.Exists);
            if (exe == null)
            {
                message = "lacerte-mcp.exe was not found next to the server (looked in " + string.Join(", ", candidates) + ").";
                return false;
            }
            try
            {
                if (Volatile.Read(ref _loginRunning) != 0)
                {
                    message = "A Lacerte sign-in is already open on the Lacerte PC. Finish the Intuit window there; this server then reconnects by itself.";
                    return true;
                }
                // --no-server-reconnect: this server re-attaches itself when the login exits.
                // --no-read-check (round 16): this login is for the server's sign-in, and the
                // server reconnects only on exit 0; the CLI's read check is the operator's to run.
                var p = Process.Start(new ProcessStartInfo(exe, LoginArguments) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! });
                message = "The Intuit sign-in window is opening on the Lacerte PC. Finish it there; this server then reconnects by itself (press Reconnect if it doesn't).";
                if (p != null)
                {
                    Interlocked.Exchange(ref _loginRunning, 1);
                    _ = Task.Run(async () =>
                    {
                        try { await Task.Run(() => p.WaitForExit()).ConfigureAwait(false); }
                        finally { Interlocked.Exchange(ref _loginRunning, 0); }
                        var code = p.ExitCode;
                        _activity.Record(code == 0 ? "success" : "error", "system",
                            code == 0 ? "Lacerte sign-in finished" : "Lacerte sign-in did not complete (exit " + code + ")");
                        if (code == 0) await StartupRegistration.TryRegisterAsync(_session, _log, CancellationToken.None, source: "after sign-in", fresh: true).ConfigureAwait(false);
                    });
                }
                return true;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return false;
            }
        }

        // =================================================================
        // State + health
        // =================================================================

        public sealed record HealthCheck(string Name, string Status, string Summary, string? Fix);

        /// <summary>Round 13 — the "CLI sign-in (lacerte-mcp)" row: the last recorded outcome; never "bad".</summary>
        internal static HealthCheck CliSignInCheck(Odbc.CliSignInState.Entry? last, DateTime nowUtc,
            IReadOnlyList<Odbc.SignInWindows.WindowInfo>? openNow)
        {
            var (status, summary, fix) = Odbc.CliSignInState.Describe(last, nowUtc, openNow);
            return new HealthCheck(Odbc.CliSignInState.RowName, status, summary, fix);
        }

        private async Task<List<HealthCheck>> HealthAsync(bool deep)
        {
            var list = new List<HealthCheck>();
            var snap = _session.SessionStatus();

            if (snap.Mode == SessionMode.Live)
                list.Add(new HealthCheck("Mode", "ok", "Live: agents work with your real Lacerte returns.", null));
            else
                list.Add(new HealthCheck("Mode", "warn", "Simulation: agents see built-in sample clients, not your returns.",
                    snap.ModeResolutionReason ?? "Set LACERTE_LIVE=1 for the server (the installer does this) and restart it."));

            if (snap.IsRegistered && snap.MinutesUntilExpiry is double m)
            {
                var hours = Math.Floor(m / 60);
                list.Add(m < 120
                    ? new HealthCheck("Lacerte sign-in", "warn", "Signed in; the 24-hour Intuit login ends in " + (int)m + " min.", "Use Sign in to Lacerte before it runs out.")
                    : new HealthCheck("Lacerte sign-in", "ok", "Signed in (" + hours + " h left on the 24-hour Intuit login).", null));
            }
            else
            {
                list.Add(SignInCheck(StartupRegistration.InProgressSince, StartupRegistration.LastTimedOut,
                    StartupRegistration.LastResult, StartupRegistration.RegisterTimeout, DateTime.UtcNow,
                    snap.Mode == SessionMode.Live && IsWindows() ? Odbc.SignInWindows.IntuitSignInWindows() : null));
            }

            if (snap.Mode == SessionMode.Live && IsWindows())
            {
                // Round 13 — lacerte-mcp commands sign in apart from this server (the
                // office PC: "Signed in (23 h left)" here while the CLI needed a login).
                list.Add(CliSignInCheck(Odbc.CliSignInState.Read(Odbc.CliSignInState.DefaultPath()), DateTime.UtcNow,
                    Odbc.SignInWindows.IntuitSignInWindows()));
                list.Add(OdbcDriverInstalled()
                    ? new HealthCheck("Lacerte ODBC driver", "ok", "LacerteDSIIDriver is installed.", null)
                    : new HealthCheck("Lacerte ODBC driver", "bad", "The 64-bit Lacerte ODBC driver (LacerteDSIIDriver) is not installed, so nothing can be read.", "Install the 64-bit Lacerte SDK MSI from Intuit."));
                list.Add(Bridge.SdkProgIds.IsRegistered()
                    ? new HealthCheck("Lacerte SDK", "ok", "The Lacerte SDK (COM) is registered.", null)
                    : new HealthCheck("Lacerte SDK", "bad", "The Lacerte SDK COM component isn't registered, so writes and sign-in can't work.", "Install the 64-bit Lacerte SDK MSI, then restart this server."));
                var dataAccess = DataAccessCheck(DataAccessNow(_session.SignInTaxYear(DateTime.UtcNow)));
                if (dataAccess != null) list.Add(dataAccess);
            }

            list.Add(WritableFieldCheck(Path.Combine(Schema.FieldAccessMapLoader.GetSchemaRoot(), "base"), DictionaryLabelledFields(),
                DictionaryDetailCodes(), _session.Mode == SessionMode.Live ? _session.LiveDetailWritesEnabled : (bool?)null));
            list.Add(DictionaryCheck());

            var watch = _dataRootWatch;
            if (watch != null)
            {
                // Cached by the background check: a slow or dead share never holds up /healthz.
                foreach (var row in watch.Rows(DateTime.UtcNow)) list.Add(new HealthCheck(row.Name, row.Status, row.Summary, row.Fix));
            }
            else
            {
                var root = DataRoot();
                var folders = Tools.SessionTools.DiscoverDatapaths(root);
                list.Add(folders.Count > 0
                    ? new HealthCheck("Data folders", "ok", folders.Count + " Lacerte data folder(s) under " + root + ".", null)
                    : new HealthCheck("Data folders", "warn", "No {YY}Tax\\{Module}Data folders under " + root + ".", "If Lacerte data lives elsewhere (for example a file server), set LACERTE_DATA_ROOT and restart."));
            }

            if (deep || _tailscale.LastError != null)
            {
                if (deep) await _tailscale.StatusAsync().ConfigureAwait(false);
            }
            list.Add(_tailscale.LastError == null
                ? new HealthCheck("Tailscale", "ok", "Tailscale is connected" + (_self != null ? " as " + _self.Name : string.Empty) + ".", null)
                : new HealthCheck("Tailscale", "bad", _tailscale.LastError, "Open Tailscale on this PC and make sure it is running and signed in."));

            bool bound;
            lock (_boundTailnetIps) bound = _boundTailnetIps.Count > 0;
            list.Add(bound
                ? new HealthCheck("Reachable from the tailnet", "ok", "Other devices can connect at " + string.Join(", ", BoundIps().Select(ip => "http://" + ip + ":" + _port + "/mcp")) + ".", null)
                : new HealthCheck("Reachable from the tailnet", "bad", _bindError ?? "Not listening on a Tailscale address yet.", "Run the installer again (it adds the URL reservation and firewall rule), or check Tailscale."));
            return list;
        }

        private static readonly object s_dataAccessGate = new object();
        private static Bridge.DataAccessProbe.Result? s_dataAccess;
        private static int? s_dataAccessYear;
        private static DateTime s_dataAccessAt;

        /// <summary>
        /// Can this process load Lacerte's client-data component for the sign-in
        /// year? A success is kept for that year (the DLLs are loaded); a failure
        /// is looked at again after 30 s; a new year is always checked again.
        /// </summary>
        private static Bridge.DataAccessProbe.Result DataAccessNow(int year)
            => DataAccessFor(year, DateTime.UtcNow, Bridge.DataAccessProbe.TryCreate);

        /// <summary>
        /// <see cref="DataAccessNow"/> with the probe passed in (tests). Before
        /// 2026-12 the first check ran before sign-in had finished, with no year,
        /// so the newest registered component (2026) was tried, and that success
        /// was kept for good whatever year the server then signed in for.
        /// </summary>
        internal static Bridge.DataAccessProbe.Result DataAccessFor(int year, DateTime utcNow, Func<int?, Bridge.DataAccessProbe.Result> probe)
        {
            lock (s_dataAccessGate)
            {
                if (s_dataAccess != null && s_dataAccessYear == year
                    && (s_dataAccess.Ok || utcNow - s_dataAccessAt < TimeSpan.FromSeconds(30)))
                {
                    return s_dataAccess;
                }
                s_dataAccess = probe(year);
                s_dataAccessYear = year;
                s_dataAccessAt = utcNow;
                return s_dataAccess;
            }
        }

        /// <summary>Test seam: forgets the kept result.</summary>
        internal static void ResetDataAccessForTest()
        {
            lock (s_dataAccessGate)
            {
                s_dataAccess = null;
                s_dataAccessYear = null;
            }
        }

        /// <summary>The "Lacerte data access" row; null when there was nothing to check.</summary>
        internal static HealthCheck? DataAccessCheck(Bridge.DataAccessProbe.Result r)
        {
            const string Name = "Lacerte data access";
            if (!r.Checked) return null;
            if (r.Ok) return new HealthCheck(Name, "ok", "Lacerte's data component (" + r.ProgId + ") loads in this server.", null);
            return r.MissingModule
                ? new HealthCheck(Name, "bad",
                    "Lacerte's data component (" + r.ProgId + ") can't load in this server, so nothing can be read: a DLL it needs was not found.",
                    Bridge.DataAccessProbe.RestartFix)
                : new HealthCheck(Name, "warn",
                    "Lacerte's data component (" + r.ProgId + ") could not be created in this server: " + r.Error,
                    "If reads fail, restart Windows, then run `lacerte-mcp doctor`; if they still fail, re-run the 64-bit Lacerte SDK installer.");
        }

        /// <summary>
        /// The "Lacerte sign-in" row while not signed in: still trying, given up
        /// on (no live Intuit ticket), or refused. Shown by /healthz, the control
        /// page and <c>lacerte-mcp doctor</c>.
        /// </summary>
        internal static HealthCheck SignInCheck(DateTime? inProgressSince, bool timedOut, string? lastResult, TimeSpan timeout, DateTime utcNow,
            IReadOnlyList<Odbc.SignInWindows.WindowInfo>? openWindows = null)
        {
            var row = SignInCheckCore(inProgressSince, timedOut, lastResult, timeout, utcNow);
            if (openWindows == null || openWindows.Count == 0) return row;
            // Round 16 — after the v0.2.25 update the server's sign-in opened two "Sign In"
            // windows behind the others, and the operator at the PC never saw them (Run 20).
            return row with
            {
                Fix = "An Intuit sign-in window is open on this PC: " + Odbc.SignInWindows.Describe(openWindows)
                    + ". It can open behind other windows. " + SignInWindowFix + " " + row.Fix,
            };
        }

        /// <summary>Round 16 — what to do about a sign-in window the operator can't see.</summary>
        internal const string SignInWindowFix =
            "In a normal PowerShell window on this PC run `lacerte-mcp login`: it brings the window to the front and waits while you finish it.";

        private static HealthCheck SignInCheckCore(DateTime? inProgressSince, bool timedOut, string? lastResult, TimeSpan timeout, DateTime utcNow)
        {
            const string Name = "Lacerte sign-in";
            if (inProgressSince is DateTime since)
            {
                var waited = Math.Max(0, (int)(utcNow - since).TotalSeconds);
                return new HealthCheck(Name, "bad",
                    "Signing in to Lacerte (" + waited + " s so far; given up on at " + (int)timeout.TotalSeconds + " s). Agents get NotSignedIn errors until it finishes.",
                    "Wait a minute. If it does not finish: " + StartupRegistration.NoLiveSignIn);
            }
            if (timedOut)
            {
                return new HealthCheck(Name, "bad", "No live Intuit sign-in. Agents get NotSignedIn errors.",
                    string.IsNullOrEmpty(lastResult) ? StartupRegistration.NoLiveSignIn : lastResult);
            }
            return new HealthCheck(Name, "bad", "Not signed in. Agents get NotSignedIn errors.",
                ((lastResult ?? string.Empty) + " Use Sign in to Lacerte, finish the Intuit window on this PC, then Reconnect.").Trim());
        }

        /// <summary>
        /// Field writes are refused for any field not in the access map (fail
        /// closed). The shipped base shards hold only a few curated writable rows
        /// (none for C/S/F), so surface that instead of letting every write fail
        /// with 9012 and nobody knowing why.
        /// </summary>
        /// <summary>The source the shipped, hand-curated shard rows carry (from the SDK PDF).</summary>
        internal const string CuratedFieldSource = "sdk-pdf";

        /// <summary>Round 25 — whether the field dictionary loads, is encrypted and has a copy elsewhere.</summary>
        private static HealthCheck DictionaryCheck()
        {
            try
            {
                var dir = Schema.FieldDictionaryLoader.GetRoot();
                var parent = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
                var installRoot = File.Exists(Path.Combine(parent, "install.json")) ? parent : Schema.FieldDictionaryLocation.InstallRootOf(dir);
                var h = Schema.FieldDictionaryHealth.Check(dir, installRoot, Schema.FieldDictionaryGuard.AppDataDir());
                return new HealthCheck("Field dictionary", h.Status, h.Summary, h.Fix);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return new HealthCheck("Field dictionary", "warn", "Couldn't be checked: " + ex.Message, null);
            }
        }

        /// <summary>
        /// Counts real field rules (shard entries: "M|table|field" → { access, source, … }),
        /// how many are ReadWrite, and how many were added on this PC (any source other
        /// than the curated release rows — `field-access set`, or the dumper once its
        /// live probe exists). The release ships only a handful of curated ReadWrite
        /// rows, so until fields are added nearly every write is refused; warn about
        /// that instead of reporting the curated rows as a loaded map.
        /// </summary>
        internal static HealthCheck WritableFieldCheck(string dir) => WritableFieldCheck(dir, DictionaryLabelledFields());

        /// <summary>Round 9 — field-dictionary detail entries (Series/Code), all modules.</summary>
        private static int DictionaryDetailCodes()
        {
            var n = 0;
            try
            {
                foreach (var m in Schema.Modules.All)
                {
                    n += Schema.FieldDictionaryLoader.GetEntries(m.Char).Count(e => !e.IsField);
                }
            }
            catch (Exception)
            {
                // Unreadable dictionary: counted as none.
            }
            return n;
        }

        /// <summary>Round 6 — field-dictionary field entries with a recorded Lacerte screen and label (all modules).</summary>
        private static int DictionaryLabelledFields()
        {
            var n = 0;
            try
            {
                foreach (var m in Schema.Modules.All)
                {
                    n += Schema.FieldDictionaryLoader.GetEntries(m.Char).Count(e => e.Kind == Schema.FieldDictionaryLoader.KindField && e.HasLabel);
                }
            }
            catch (Exception)
            {
                // Unreadable dictionary: counted as none.
            }
            return n;
        }

        /// <summary>
        /// "Writable fields": round 6 — a field is written only when it is
        /// ReadWrite AND its Lacerte screen and label are recorded (access-map
        /// entry, or a field-dictionary entry from map-diff), so that is what
        /// is counted.
        /// </summary>
        internal static HealthCheck WritableFieldCheck(string dir, int labelledInDictionary)
            => WritableFieldCheck(dir, labelledInDictionary, 0, null);

        /// <summary>
        /// Round 9 — also counts the field dictionary's detail codes (income,
        /// deduction and W-2 amounts). They are written in live mode only while live
        /// detail writes are on (<paramref name="liveDetailWrites"/>; null in
        /// simulation, where detail rows are always written).
        /// </summary>
        internal static HealthCheck WritableFieldCheck(string dir, int labelledInDictionary, int detailCodes, bool? liveDetailWrites)
        {
            int entries = 0, readWrite = 0, labelled = 0;
            try
            {
                if (Directory.Exists(dir))
                {
                    foreach (var f in Directory.GetFiles(dir, "*.json"))
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(f));
                        if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                        foreach (var p in doc.RootElement.EnumerateObject())
                        {
                            if (p.Value.ValueKind != JsonValueKind.Object) continue;
                            var access = Prop(p.Value, "access");
                            if (access.Length == 0) continue;
                            entries++;
                            if (!string.Equals(access, "ReadWrite", StringComparison.OrdinalIgnoreCase)) continue;
                            readWrite++;
                            if (Prop(p.Value, "screen").Trim().Length > 0 && Prop(p.Value, "label").Trim().Length > 0) labelled++;
                        }
                    }
                }
            }
            catch
            {
                return new HealthCheck("Writable fields", "warn", "Couldn't read the field access map.", null);
            }
            labelled += Math.Max(0, labelledInDictionary);
            var fix = "On the Lacerte PC, with a test client: lacerte-mcp map-diff snapshot ... --out before.json, enter ONE value on ONE Lacerte screen and close the client, " +
                      "snapshot again (--out after.json), then lacerte-mcp map-diff record --before before.json --after after.json ... --expect <value> --screen \"<screen>\" --label \"<label>\"; " +
                      "then call lacerte_reload_schema (or restart).";
            string details;
            var detailsWritable = detailCodes > 0 && liveDetailWrites != false;
            if (detailCodes <= 0)
                details = " No detail code (income, deduction or W-2 amount) is mapped, so every live detail write is refused.";
            else if (liveDetailWrites == false)
                details = " " + detailCodes + " detail code(s) are mapped, but live detail writes are off (" + Bridge.Writer.LiveDetailWritesEnvVar + "=1 turns them on), so they are not written.";
            else
                details = " " + detailCodes + " detail code(s) can be written" + (liveDetailWrites == true ? " (live detail writes are on)" : "") + "; other detail codes are refused.";

            if (labelled > 0)
                return new HealthCheck("Writable fields", "ok", labelled + " field(s) can be written: each has a recorded Lacerte screen and label (" + entries + " field rules loaded, " + readWrite + " ReadWrite). Writes to any other field are refused." + details, null);
            if (detailsWritable)
                return new HealthCheck("Writable fields", "ok", "No field can be written yet (none has a recorded Lacerte screen and label)." + details, null);
            if (readWrite > 0)
                return new HealthCheck("Writable fields", "warn", "No field can be written yet: the " + readWrite + " ReadWrite field rule(s) loaded have no recorded Lacerte screen and label, so every field write is refused (reads work)." + details, fix);
            if (entries > 0)
                return new HealthCheck("Writable fields", "warn", entries + " field rules loaded, none writable, so every field write is refused (reads work)." + details, fix);
            return new HealthCheck("Writable fields", "warn", "The field access map is empty, so every field write is refused (reads work)." + details, fix);
        }

        private static string Prop(JsonElement e, string name)
        {
            foreach (var p in e.EnumerateObject())
            {
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
                    return p.Value.GetString() ?? string.Empty;
            }
            return string.Empty;
        }

        private List<string> BoundIps()
        {
            lock (_boundTailnetIps) return _boundTailnetIps.ToList();
        }

        private static bool IsWindows() => Environment.OSVersion.Platform == PlatformID.Win32NT;

        private static bool OdbcDriverInstalled()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\ODBC\ODBCINST.INI\LacerteDSIIDriver");
                return key != null;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>The data-root watch for this server's process env (live mode).</summary>
        private Session.DataRootWatch CreateDataRootWatch()
        {
            var root = DataRoot();
            var allowUnc = Environment.GetEnvironmentVariable("LACERTE_ALLOW_UNC") == "1";
            var slow = TimeSpan.FromSeconds(10);
            return new Session.DataRootWatch(root, allowUnc, DateTime.UtcNow,
                r => Session.LacerteDataPaths.Reach(Session.NetworkPaths.ToUnc(r), slow),
                r => Session.LacerteDataPaths.Judge(r, Session.LacerteDataPaths.ScanThisPc(r),
                    _session.SignInTaxYear(DateTime.UtcNow), p => Session.LacerteDataPaths.FolderNewest(p, slow), Session.NetworkPaths.DriveRemote),
                r => Tools.SessionTools.DiscoverDatapaths(Session.NetworkPaths.ToUnc(r)).Count,
                Session.NetworkPaths.DriveRemote);
        }

        private static string DataRoot()
        {
            var env = Environment.GetEnvironmentVariable("LACERTE_DATA_ROOT");
            return string.IsNullOrWhiteSpace(env) ? @"C:\Lacerte" : env!;
        }

        private async Task<object> StateAsync()
        {
            var snap = _session.SessionStatus();
            var health = await HealthAsync(deep: false).ConfigureAwait(false);
            var (self, peers, tsError) = await _tailscale.StatusAsync().ConfigureAwait(false);
            var grants = _access.All;
            // "Today" is the operator's day on this PC, not the UTC day (events are stored in UTC).
            var today = DateTime.Now.Date.ToUniversalTime();
            var urls = new List<string>();
            lock (_boundTailnetIps) urls.AddRange(_boundTailnetIps.Select(ip => "http://" + ip + ":" + _port + "/mcp"));

            return new
            {
                version = BuildInfo.Version,
                startedAt = _startedAt,
                now = DateTime.UtcNow,
                pc = self?.Name ?? Environment.MachineName,
                mode = snap.Mode.ToString().ToLowerInvariant(),
                signedIn = snap.IsRegistered,
                signInExpiresAt = snap.ExpiresAt,
                lastSignInResult = StartupRegistration.LastResult,
                mcpUrls = urls,
                localUrl = "http://localhost:" + _port + "/mcp",
                setupUrls = urls.Select(u => u.Substring(0, u.Length - "/mcp".Length) + "/setup.ps1").ToList(),
                health,
                tailscaleError = tsError,
                counts = new
                {
                    connections = _sessions.Count,
                    devicesWithAccess = grants.Count(g => g.Parsed != AccessLevel.None),
                    toolCallsToday = _activity.CountSince(today, e => e.Category == "tool" || e.Category == "write"),
                    writesToday = _activity.CountSince(today, e => e.Category == "write" && e.Level == "success" && e.Verified),
                    problemsToday = _activity.CountSince(today, e => e.Level == "error"),
                },
                connections = _sessions.All.Select(s => new
                {
                    id = s.Id,
                    device = s.Caller.Name,
                    client = s.ClientName,
                    since = s.CreatedAt,
                    lastSeen = s.LastSeenAt,
                    busy = s.ActiveRequests > 0,
                    readOnly = s.Scope.ReadOnlyAccess,
                    context = s.Scope.Context == null ? null : new
                    {
                        dataPath = s.Scope.Context.DataPath,
                        taxYear = s.Scope.Context.Year,
                        module = s.Scope.Context.Module.ToString(),
                    },
                }),
                devices = peers.Select(p => new
                {
                    stableId = p.StableId,
                    name = p.Name,
                    os = p.Os,
                    online = p.Online,
                    address = p.Addresses.FirstOrDefault(a => a.Contains('.')),
                    sameOwner = TailnetDevice.SameOwner(self, p),
                    tagged = p.IsTagged,
                    level = (grants.FirstOrDefault(g => g.StableId == p.StableId)?.Parsed ?? AccessLevel.None).ToString().ToLowerInvariant(),
                    setupAt = _setupRuns.TryGetValue(p.StableId, out var ranAt) ? ranAt : (DateTime?)null,
                }),
                // Grants for devices no longer on the tailnet, so they can still be removed.
                orphanGrants = grants.Where(g => peers.All(p => p.StableId != g.StableId)).Select(g => new { g.StableId, g.Name, g.Level }),
                proposals = ProposalCounts(),
                dataRoot = DataRoot(),
                dataFolders = _dataRootWatch != null && !_dataRootWatch.LastOk
                    ? new List<object>() // a share that isn't answering would hold up the page
                    : Tools.SessionTools.DiscoverDatapaths(DataRoot()),
                activity = _activity.Recent(300),
                storage = new
                {
                    accessFile = _access.FilePath,
                    activityFile = _activity.FilePath,
                    appIdStore = "Windows Credential Manager (lacerte-mcp)",
                    idempotencyCache = Environment.GetEnvironmentVariable("LACERTE_IDEMPOTENCY_PERSIST_PATH")
                        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "lacerte-mcp", "idempotency-cache.json"),
                    debugLog = snap.DebugWireEnabled ? snap.WireLogPath : null,
                },
            };
        }

        // =================================================================
        // Helpers
        // =================================================================

        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };

        private static void SetSecurityHeaders(HttpListenerResponse res)
        {
            res.Headers["X-Content-Type-Options"] = "nosniff";
            res.Headers["Referrer-Policy"] = "no-referrer";
            res.Headers["X-Frame-Options"] = "DENY";
            res.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
            res.Headers["Cache-Control"] = "no-store";
        }

        private static Task SendJson(HttpListenerResponse res, int status, object body)
            => SendText(res, status, "application/json; charset=utf-8", JsonSerializer.Serialize(body, JsonOpts));

        /// <summary>Round 8 — the 404 text for an unknown or closed MCP session.</summary>
        internal static string SessionNotFoundMessage(McpHttpSessions.EndedSession? ended, DateTime? serverStartedLocal)
        {
            var why = ended != null
                ? "this connection was closed at " + ended.AtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + " (" + ended.Reason + ")"
                : "the server does not know this connection; it keeps none across a restart" +
                  (serverStartedLocal.HasValue ? " (it started at " + serverStartedLocal.Value.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + ")" : string.Empty);
            return "Session not found: " + why + ". Start a new session: send initialize again without the Mcp-Session-Id header. " +
                   "Most MCP clients do this when they reconnect; otherwise reconnect the Lacerte connector or restart the client. Idle connections are kept " +
                   McpHttpSessions.Describe(McpHttpSessions.IdleTimeout) + ".";
        }

        private static DateTime? ProcessStartedLocal()
        {
            try
            {
                using var p = System.Diagnostics.Process.GetCurrentProcess();
                return p.StartTime;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static Task SendJsonRpcError(HttpListenerResponse res, int status, string message, int code = -32000)
            => SendText(res, status, "application/json; charset=utf-8",
                JsonSerializer.Serialize(new { jsonrpc = "2.0", error = new { code, message }, id = (object?)null }));

        private static async Task SendText(HttpListenerResponse res, int status, string contentType, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            res.StatusCode = status;
            res.ContentType = contentType;
            res.ContentLength64 = bytes.Length;
            await res.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
        }

        private static string Str(JsonElement e, string name)
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;

        private static int IntOr(JsonElement e, string name, int fallback)
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : fallback;
    }
}
