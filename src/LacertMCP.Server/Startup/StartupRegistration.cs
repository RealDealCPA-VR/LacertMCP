using System;
using System.Threading;
using System.Threading.Tasks;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LacertMCP.Server.Startup
{
    /// <summary>
    /// Runs <see cref="LacerteSessionManager.Register"/> once when the server
    /// starts (ARCHITECTURE Boundary Invariant 8: "Registration … called once
    /// at startup"). Before this existed nothing outside the test suite ever
    /// called Register(), so every read/write tool failed with 203 NotSignedIn
    /// in BOTH modes — the server could not serve a single data call.
    ///
    /// <para>
    /// Live: this makes the same SDK <c>Register</c> call as
    /// <c>lacerte-mcp login</c>. With a valid cached 24h Intuit login it
    /// re-attaches silently; with a cold ticket the SDK may show its sign-in
    /// window on the desktop, so the call runs in the background and never
    /// blocks server startup. A failure is logged with the remediation and left
    /// for the operator (control page "Reconnect to Lacerte", or the CLI) —
    /// tools keep returning the structured NotSignedIn / AppNotRegistered error.
    /// </para>
    ///
    /// <para>
    /// An attempt is waited for at most <see cref="RegisterTimeout"/> (60 s):
    /// with no live ticket the hidden always-on server's call never returned.
    /// </para>
    /// </summary>
    public sealed class StartupRegistration : IHostedService
    {
        private readonly LacerteSessionManager _session;
        private readonly ILogger<StartupRegistration> _log;

        public StartupRegistration(LacerteSessionManager session, ILogger<StartupRegistration> log)
        {
            _session = session;
            _log = log;
        }

        /// <summary>Result of the most recent attempt, for the control page.</summary>
        public static string? LastResult { get; private set; }
        public static DateTime? LastAttemptAt { get; private set; }

        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private Task? _attempt;

        /// <summary>
        /// Set by Program.cs in HTTP mode. There the sign-in runs in the
        /// background: hosted services start one after another, and awaiting
        /// the Lacerte COM call (which can wait on an Intuit sign-in window
        /// with a cold ticket, or on AutoReconnect back-off) held back the
        /// listener, so the control page's Reconnect was unreachable. Under
        /// stdio it is awaited as before: nothing else needs to answer first,
        /// and the client's first tool calls must not race it into 203
        /// NotSignedIn (Boundary Invariant 8: sign in at startup, not mid-tool).
        /// </summary>
        public static bool RunInBackground { get; set; }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            if (RunInBackground)
            {
                _attempt = Task.Run(() => TryRegisterAsync(_session, _log, _stop.Token));
                return;
            }
            _attempt = TryRegisterAsync(_session, _log, cancellationToken);
            await _attempt.ConfigureAwait(false);
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            _stop.Cancel();
            return Task.CompletedTask;
        }

        /// <summary>The in-flight startup attempt (tests await it).</summary>
        internal Task? Attempt => _attempt;

        private static readonly object s_inflightGate = new object();
        private static Task<bool>? s_inflight;
        private static CancellationTokenSource? s_giveUp;
        private static int s_stuck;

        public const string TimeoutEnvVar = "LACERTE_SIGNIN_TIMEOUT_SECONDS";
        public const int DefaultRegisterTimeoutSeconds = 60;
        public static readonly TimeSpan DefaultRegisterTimeout = TimeSpan.FromSeconds(DefaultRegisterTimeoutSeconds);

        /// <summary>
        /// How long one sign-in attempt is waited for. First real-data run
        /// (2026-12): with no live Intuit ticket the SDK's Register never
        /// returned in the hidden server (it has no desktop to show the Intuit
        /// window on), so "signing in" lasted for ever and Reconnect joined the
        /// same hung call. LACERTE_SIGNIN_TIMEOUT_SECONDS overrides (10..600).
        /// </summary>
        /// <remarks>
        /// Round 16 — declared after <see cref="DefaultRegisterTimeout"/> and read from a
        /// constant: static initializers run in textual order, and from v0.2.13 to v0.2.25
        /// this one ran first, read the default while it was still zero, and so gave every
        /// sign-in 0 s ("did not answer the sign-in within 0 seconds", office PC Run 20).
        /// The server then signed in only when a call it had given up on answered late.
        /// </remarks>
        public static TimeSpan RegisterTimeout { get; set; } = ReadTimeout(Environment.GetEnvironmentVariable(TimeoutEnvVar));

        /// <summary>Sign-in calls that were given up on and have still not returned.</summary>
        public static int StuckCalls => Volatile.Read(ref s_stuck);
        /// <summary>After this many unanswered calls no new one is started (each holds a thread and an SDK object).</summary>
        public const int MaxStuckCalls = 3;

        /// <summary>True when the last attempt was given up on because the SDK did not answer.</summary>
        public static bool LastTimedOut { get; private set; }
        /// <summary>When the attempt now running began (null when none is running).</summary>
        public static DateTime? InProgressSince { get; private set; }

        /// <summary>What to tell the operator when the SDK does not answer a sign-in.</summary>
        public const string NoLiveSignIn =
            "No live Intuit sign-in: run `lacerte-mcp login` on the Lacerte PC and finish the Intuit window (the control page's \"Sign in to Lacerte\" does this), then Reconnect.";

        /// <summary>One finished attempt: for the activity log (the HTTP server subscribes).</summary>
        public sealed class Report
        {
            public Report(bool ok, string message, bool timedOut, string source)
            { Ok = ok; Message = message; TimedOut = timedOut; Source = source; }
            public bool Ok { get; }
            public string Message { get; }
            public bool TimedOut { get; }
            /// <summary>"startup", "reconnect", "after sign-in", or "late" (a call given up on that then answered).</summary>
            public string Source { get; }
        }

        public static event Action<Report>? Reported;

        internal static TimeSpan ReadTimeout(string? raw)
            => TimeSpan.FromSeconds(int.TryParse(raw, out var n) && n >= 10 && n <= 600 ? n : DefaultRegisterTimeoutSeconds);

        /// <summary>Test seam: forget attempts from an earlier test.</summary>
        internal static void ResetForTest()
        {
            lock (s_inflightGate)
            {
                s_inflight = null;
                s_giveUp = null;
                Interlocked.Exchange(ref s_stuck, 0);
                LastResult = null;
                LastAttemptAt = null;
                LastTimedOut = false;
                InProgressSince = null;
                RegisterTimeout = DefaultRegisterTimeout;
            }
        }

        /// <summary>
        /// Attempts registration; never throws. Returns true on AccessGranted.
        /// Single-flight: a caller arriving while an attempt is running (the
        /// background startup sign-in, the post-login re-attach) shares it instead
        /// of starting a second COM Register. An attempt is waited for at most
        /// <see cref="RegisterTimeout"/>; then it is given up on with
        /// <see cref="NoLiveSignIn"/>, so the next caller starts a new one.
        /// </summary>
        /// <param name="fresh">
        /// The operator has just done something about it (pressed Reconnect, or
        /// finished <c>lacerte-mcp login</c>): give up on an attempt that began
        /// before that and start a new one, instead of sharing the old one's fate.
        /// </param>
        public static Task<bool> TryRegisterAsync(LacerteSessionManager session, ILogger? log, CancellationToken ct,
            string source = "startup", bool fresh = false)
        {
            lock (s_inflightGate)
            {
                Task<bool>? prior = null;
                if (s_inflight != null && !s_inflight.IsCompleted)
                {
                    if (!fresh) return s_inflight;
                    prior = s_inflight;
                    try { s_giveUp?.Cancel(); } catch (ObjectDisposedException) { /* already finished */ }
                }
                var giveUp = new CancellationTokenSource();
                s_giveUp = giveUp;
                s_inflight = TryRegisterCoreAsync(session, log, ct, source, prior, giveUp);
                return s_inflight;
            }
        }

        private static void Raise(Report report)
        {
            try { Reported?.Invoke(report); } catch (Exception) { /* a listener must not break sign-in */ }
        }

        private static async Task<bool> TryRegisterCoreAsync(LacerteSessionManager session, ILogger? log, CancellationToken ct,
            string source, Task<bool>? prior, CancellationTokenSource giveUp)
        {
            await Task.Yield(); // leave the lock before the COM call starts
            if (prior != null)
            {
                try { await prior.ConfigureAwait(false); } catch (Exception) { /* it reports itself */ }
            }
            if (StuckCalls >= MaxStuckCalls)
            {
                LastTimedOut = true;
                LastResult = StuckCalls + " sign-in calls to the Lacerte SDK have not answered, so no new one was started. "
                    + "Run `lacerte-mcp login` on the Lacerte PC, then restart the Lacerte MCP server (sign out of Windows and back in, or run `lacerte-mcp setup`).";
                log?.LogWarning("[startup] {Message}", LastResult);
                Raise(new Report(false, LastResult, true, source));
                return false;
            }

            LastAttemptAt = DateTime.UtcNow;
            InProgressSince = LastAttemptAt;
            try
            {
                // Register makes the COM call before its first await, so it is run on
                // the pool: only then can this method stop waiting for it.
                var call = Task.Run(() => session.Register(ct));
                var timeout = RegisterTimeout;
                var first = await Task.WhenAny(call, Task.Delay(timeout, giveUp.Token)).ConfigureAwait(false);
                if (first != call)
                {
                    // The COM call cannot be cancelled. Stop waiting; if it answers
                    // later the session is signed in by Register itself.
                    Interlocked.Increment(ref s_stuck);
                    _ = call.ContinueWith(t =>
                    {
                        Interlocked.Decrement(ref s_stuck);
                        if (t.Status == TaskStatus.RanToCompletion && t.Result == StatusCodes.AccessGranted)
                        {
                            LastTimedOut = false;
                            LastResult = "Connected to Lacerte (" + session.Mode.ToString().ToLowerInvariant() + " mode).";
                            log?.LogInformation("[startup] a sign-in call that had been given up on answered: AccessGranted");
                            Raise(new Report(true, LastResult, false, "late"));
                        }
                        else
                        {
                            _ = t.Exception; // observed
                        }
                    }, TaskScheduler.Default);

                    var superseded = giveUp.IsCancellationRequested;
                    LastTimedOut = true;
                    LastResult = NoLiveSignIn + (superseded
                        ? string.Empty
                        : " (The Lacerte SDK did not answer the sign-in within " + (int)timeout.TotalSeconds + " seconds.)");
                    if (!superseded)
                    {
                        log?.LogWarning("[startup] Lacerte registration did not answer within {Seconds} s. {Message}", (int)timeout.TotalSeconds, NoLiveSignIn);
                        Raise(new Report(false, LastResult, true, source));
                    }
                    return false;
                }

                var status = await call.ConfigureAwait(false);
                LastTimedOut = false;
                var info = StatusCodes.GetStatusInfo(status);
                if (status == StatusCodes.AccessGranted)
                {
                    LastResult = "Connected to Lacerte (" + session.Mode.ToString().ToLowerInvariant() + " mode).";
                    log?.LogInformation("[startup] Lacerte registration: AccessGranted (mode={Mode})", session.Mode);
                    Raise(new Report(true, LastResult, false, source));
                    return true;
                }
                // Say which tax year the SDK was asked for: "setup required" is about one year.
                var tried = session.LastSignIn?.TriedNote;
                LastResult = "Lacerte did not grant access: " + info.Name + ". "
                    + (string.IsNullOrEmpty(tried) ? string.Empty : tried + " ") + info.Remediation;
                log?.LogWarning("[startup] Lacerte registration returned {Status} {Name}. {Tried} {Remediation}", status, info.Name, tried, info.Remediation);
                Raise(new Report(false, LastResult, false, source));
                return false;
            }
            catch (LacerteSDKError ex)
            {
                LastTimedOut = false;
                LastResult = ex.StatusName + ": " + ex.UserMessage + " " + ex.Remediation;
                log?.LogWarning("[startup] Lacerte registration failed: {Status} {Message} {Remediation}", ex.StatusName, ex.UserMessage, ex.Remediation);
                Raise(new Report(false, LastResult, false, source));
                return false;
            }
            catch (Exception ex)
            {
                LastTimedOut = false;
                LastResult = "Registration failed: " + ex.Message;
                log?.LogWarning(ex, "[startup] Lacerte registration threw");
                Raise(new Report(false, LastResult, false, source));
                return false;
            }
            finally
            {
                InProgressSince = null;
                giveUp.Dispose();
            }
        }
    }
}
