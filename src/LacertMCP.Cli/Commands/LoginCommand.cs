using System;
using System.CommandLine;
using System.Linq;
using LacertMCP.Cli.Storage;
using LacertMCP.Server.Bridge;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Session;

namespace LacertMCP.Cli.Commands
{
    /// <summary>
    /// <c>lacerte-mcp login [--app-name X] [--tax-year Y]</c>
    ///
    /// <para>
    /// Re-runs the SDK <c>Register()</c> against the existing GUID to refresh the 24-hour
    /// Intuit session. Silent if the ticket cache is warm; surfaces the Intuit sign-in window
    /// if expired. Per agent 02 §3, this is the only path that legitimately re-opens the
    /// sign-in dialog — the MCP server itself never does. Wired through
    /// <see cref="Registration.Register"/> (same wire call as <c>register</c>; the one-time
    /// consent is already on file so only the sign-in dialog can appear).
    /// </para>
    ///
    /// <para>
    /// Exit codes mirror <see cref="RegisterCommand"/>: 0 AccessGranted (or off-Windows no-op),
    /// 1 refresh failed (NotSignedIn etc., or no AppID minted yet), 2 PARTIAL (Lacerte SDK COM
    /// surface unavailable on this Windows box).
    /// </para>
    /// </summary>
    public static class LoginCommand
    {
        public static Command Build()
        {
            var cmd = new Command("login",
                "Refresh the 24-hour Intuit sign-in for the existing AppID, then check with a one-row read that lacerte-mcp commands can read Lacerte; " +
                "when Lacerte asks for a sign-in, its window is brought to the front and the read waits for you to finish it. " +
                "Exit 0 when signed in and the read answered, 1 on a failed refresh (or no AppID), 2 when the Lacerte SDK is unavailable, " +
                "4 when Lacerte still asks for a sign-in, 5 when the read got no answer.");

            var appNameOpt = new Option<string>("--app-name", () => RegisterCommand.DefaultAppName(),
                "Friendly name to pass to Register (must match the one used at first register). " +
                "Default: LACERTE_APP_NAME when set, else \"" + RegisterCommand.FallbackAppName + "\".");
            var taxYearOpt = new Option<int?>("--tax-year", () => null,
                "Tax year to sign in for. Default: the same year the server uses (LACERTE_DEFAULT_TAX_YEAR, " +
                "else the newest Lacerte year installed under the data root); `lacerte-mcp default-year` shows it.");

            var noReconnectOpt = new Option<bool>("--no-server-reconnect", () => false,
                "Don't tell the always-on server on this PC to reconnect after a successful sign-in.");
            var waitOpt = new Option<int>("--wait", () => LoginReadCheck.DefaultWaitSeconds,
                "How many seconds the read check waits for you to finish Intuit's Sign In window (10-1800).");
            var noReadOpt = new Option<bool>("--no-read-check", () => false,
                "Only refresh the SDK's session; don't check with a read that lacerte-mcp commands can read Lacerte.");

            cmd.AddOption(appNameOpt);
            cmd.AddOption(taxYearOpt);
            cmd.AddOption(noReconnectOpt);
            cmd.AddOption(waitOpt);
            cmd.AddOption(noReadOpt);

            cmd.SetHandler((context) =>
            {
                var appName = context.ParseResult.GetValueForOption(appNameOpt)!;
                var taxYear = context.ParseResult.GetValueForOption(taxYearOpt);
                var year = CliTaxYear.Resolve(taxYear);
                var code = Run(appName, year, Registration.Register);
                var windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
                // Round 16 — the SDK's refresh doesn't show that lacerte-mcp's reads work
                // (office PC, Run 20): check with a read, and let the operator finish the
                // driver's sign-in window. Only the read is recorded for the control page.
                var readCode = 0;
                if (code == 0 && windows && !context.ParseResult.GetValueForOption(noReadOpt))
                {
                    readCode = LoginReadCheck.Run(year.Year,
                        new LoginReadCheck.Deps { Wait = WaitFrom(context.ParseResult.GetValueForOption(waitOpt)) },
                        Console.Out, Console.Error);
                }
                if (code == 0 && !context.ParseResult.GetValueForOption(noReconnectOpt) && windows)
                {
                    TellServer(Update.ServerHealth.Port(CliTaxYear.InstallJsonPath()), Update.ServerHealth.Get, port => Update.ServerHealth.Reconnect(port), Console.Out);
                }
                context.ExitCode = code != 0 ? code : readCode;
                Console.Out.Flush();
                Console.Error.Flush();
                // A read given up on is still inside the driver: end the process rather than wait on it.
                if (readCode != 0 && windows) LacertMCP.Server.Odbc.SignInWindows.TerminateThisProcess(readCode);
            });

            return cmd;
        }

        /// <summary>Round 16 — <c>--wait</c>, kept to 10-1800 s.</summary>
        internal static TimeSpan WaitFrom(int seconds) => TimeSpan.FromSeconds(Math.Min(1800, Math.Max(10, seconds)));

        /// <summary>
        /// After a successful sign-in: if the always-on server is running on this PC
        /// and is not signed in, tell it to sign in now. Its own attempt gives up
        /// after a minute when there is no live Intuit ticket, and until this was
        /// added it stayed signed out until someone pressed Reconnect. Says nothing
        /// when no server answers (a stdio install has none).
        /// </summary>
        public static void TellServer(int port, Func<int, int, Update.HealthzAnswer> health,
            Func<int, (bool Answered, bool Ok, string? Message)> reconnect, System.IO.TextWriter stdout)
        {
            Update.HealthzAnswer before;
            try { before = health(port, 5000); }
            catch (Exception) { return; }
            if (!before.Answered) return;
            var signIn = before.Checks.FirstOrDefault(c => c.Name == "Lacerte sign-in");
            if (signIn != null && signIn.Status == "ok") return;

            stdout.WriteLine("Telling the Lacerte MCP server on this PC to connect...");
            (bool Answered, bool Ok, string? Message) r;
            try { r = reconnect(port); }
            catch (Exception) { return; }
            if (!r.Answered) return;
            stdout.WriteLine(r.Ok
                ? "  The server is connected to Lacerte."
                : "  The server did not connect: " + (r.Message ?? "no reason given") + " Open http://localhost:" + port + "/ and press Reconnect.");
        }

        /// <summary>
        /// Production entry point — runs the real <see cref="Registration.Register"/> refresh.
        /// </summary>
        public static int Run(string appName, int taxYear)
            => Run(appName, taxYear, Registration.Register);

        /// <summary>
        /// Testable seam (mirrors <see cref="RegisterCommand"/>): <paramref name="ceremony"/>
        /// stands in for <see cref="Registration.Register"/> so tests can pin the exit-code
        /// matrix without COM or interactive dialogs.
        /// </summary>
        public static int Run(string appName, int taxYear, Func<string, string, int, int> ceremony)
            => Run(appName, CliTaxYear.Explicit(taxYear), ceremony);

        /// <summary>Same, with the tax year as a <see cref="TaxYearChoice"/> (see <see cref="RegisterCommand"/>).</summary>
        public static int Run(string appName, TaxYearChoice year, Func<string, string, int, int> ceremony)
        {
            if (ceremony == null) throw new ArgumentNullException(nameof(ceremony));
            if (year == null) throw new ArgumentNullException(nameof(year));

            var existing = AppIdStore.Get();
            if (!existing.HasValue)
            {
                Console.Error.WriteLine("No AppID found. Run `lacerte-mcp register` first.");
                return 1;
            }

            Console.WriteLine("Refreshing Lacerte SDK session:");
            // Login runs frequently (every 24h ticket refresh); always print the masked AppID.
            // The full GUID was already surfaced once at register-time for the operator's backup —
            // re-echoing it on every refresh is unnecessary credential exposure. Re-fetch the full
            // GUID via `lacerte-mcp status --show-app-id` if a backup is needed.
            Console.WriteLine($"  AppID  : {AppIdStore.Mask(existing.Value)}");
            Console.WriteLine($"  AppName: {appName}");
            Console.WriteLine($"  TaxYear: {year.Year} ({year.Source})");
            Console.WriteLine();

            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
            {
                // Off-Windows: keep exit 0 (cross-platform dev convenience —
                // operator can't run the sign-in refresh off-Windows anyway).
                Console.WriteLine("[skipped] Live login requires Windows + the Lacerte SDK.");
                Console.WriteLine("          Run `lacerte-mcp login` on the Windows + Lacerte box to refresh the ticket.");
                return 0;
            }

            // P15-028 / P16-004 context preserved: login runs on a cron (every 24h
            // ticket refresh), so a silent success-looking exit on a failed refresh
            // would let a stale ticket lurk until tools return LoginExpired (9007).
            // Wired now (R6-05): the refresh either completes (AccessGranted, exit 0)
            // or fails loudly (exit 1 / 2) so the cron wrapper can alarm.
            TaxYearSignIn signIn;
            try
            {
                signIn = TaxYearDefault.SignIn(year, y => ceremony(appName, existing.Value.ToString("D"), y));
            }
            catch (LacerteSDKError ex) when (ex.StatusCode == SyntheticStatusCodes.BridgeUnavailable)
            {
                Console.Error.WriteLine("PARTIAL: login refresh could not run — the Lacerte SDK COM surface is");
                Console.Error.WriteLine("         unavailable on this machine.");
                Console.Error.WriteLine($"         {ex.UserMessage}");
                Console.Error.WriteLine("         Run `lacerte-mcp doctor` to verify the SDK install, then retry.");
                Console.Error.WriteLine("         Until the refresh succeeds, tools will return LoginExpired (9007)");
                Console.Error.WriteLine("         once the current 24h ticket lapses.");
                return 2;
            }
            catch (LacerteSDKError ex)
            {
                Console.Error.WriteLine($"FAIL: login refresh failed with {ex.StatusName} ({ex.StatusCode}).");
                Console.Error.WriteLine($"      {ex.UserMessage}");
                if (!string.IsNullOrEmpty(ex.Remediation))
                {
                    Console.Error.WriteLine($"      → {ex.Remediation}");
                }
                return 1;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("FAIL: login refresh threw unexpectedly: " + ex.Message);
                Console.Error.WriteLine("      Re-run `lacerte-mcp doctor` to verify the install, then retry.");
                return 1;
            }

            return RegisterCommand.ReportCeremonyStatus(signIn, verb: "login refresh");
        }
    }
}
