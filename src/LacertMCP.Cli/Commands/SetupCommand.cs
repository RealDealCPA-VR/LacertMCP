using System;
using System.Collections.Generic;
using System.CommandLine;
using System.IO;
using System.Linq;
using System.Threading;
using LacertMCP.Cli.Storage;
using LacertMCP.Cli.Update;
using LacertMCP.Server.Bridge;
using LacertMCP.Server.Session;

namespace LacertMCP.Cli.Commands
{
    /// <summary>
    /// <c>lacerte-mcp setup [--tax-year Y] [--app-name X]</c>
    ///
    /// <para>
    /// One command to get from "installed" to "ready": signs in to Lacerte for the
    /// right tax year (<c>register</c> the first time, <c>login</c> after that;
    /// the Intuit window appears on this desktop), makes sure the always-on server
    /// is running, tells it to connect, waits until <c>/healthz</c> answers 200
    /// and prints <c>Ready</c>. Run it in a normal (not Administrator) PowerShell
    /// as the Windows user who uses Lacerte.
    /// </para>
    ///
    /// <para>Exit codes: 0 ready (or signed in with no always-on server installed),
    /// 1 sign-in failed or the server is not ready, 2 the Lacerte SDK is unavailable.</para>
    /// </summary>
    public static class SetupCommand
    {
        public sealed class Deps
        {
            public Func<bool> HasAppId { get; set; } = () => AppIdStore.Get().HasValue;
            public Func<string, TaxYearChoice, int> Register { get; set; } = (app, year) => RegisterCommand.Run(app, year, reset: false, Registration.Register);
            public Func<string, TaxYearChoice, int> Login { get; set; } = (app, year) => LoginCommand.Run(app, year, Registration.Register);
            /// <summary>
            /// Round 16 — <c>login</c>'s read check (year, stdout, stderr) → exit code: whether
            /// lacerte-mcp commands can read Lacerte. Off Windows it is skipped (0).
            /// </summary>
            public Func<int, TextWriter, TextWriter, int> ReadCheck { get; set; } = (year, o, e) =>
                Environment.OSVersion.Platform == PlatformID.Win32NT ? LoginReadCheck.Run(year, new LoginReadCheck.Deps(), o, e) : 0;
            public Func<string, ServiceInfo?> FindService { get; set; } = serverDir => new LauncherService().Find(serverDir);
            public Action<ServiceInfo> StartService { get; set; } = service => new LauncherService().Start(service);
            public Func<int, HealthzAnswer> Health { get; set; } = port => ServerHealth.Get(port);
            public Func<int, (bool Answered, bool Ok, string? Message)> Reconnect { get; set; } = port => ServerHealth.Reconnect(port);
            public Func<string, int?, string?, List<string>> PatchLauncher { get; set; } = (path, year, dir) => LacertMCP.Server.Startup.LauncherPatch.ApplyToFile(path, year, dir, out _);
            public Action<TimeSpan> Sleep { get; set; } = Thread.Sleep;
            public Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;
            /// <summary>How long the server gets to start answering at all.</summary>
            public TimeSpan StartTimeout { get; set; } = TimeSpan.FromSeconds(60);
            /// <summary>How long the server gets to become ready once it answers (its sign-in gives up at 60 s).</summary>
            public TimeSpan ReadyTimeout { get; set; } = TimeSpan.FromSeconds(150);
        }

        public static Command Build()
        {
            var cmd = new Command("setup",
                "Sign in to Lacerte, start the always-on server and wait until it is ready. " +
                "Exit 0 when ready, 1 when sign-in failed or the server is not ready, 2 when the Lacerte SDK is unavailable.");
            var appNameOpt = new Option<string>("--app-name", () => RegisterCommand.DefaultAppName(),
                "Friendly name to pass to Register. Default: LACERTE_APP_NAME when set, else \"" + RegisterCommand.FallbackAppName + "\".");
            var taxYearOpt = new Option<int?>("--tax-year", () => null,
                "Tax year to sign in for. Default: the year the server uses (`lacerte-mcp default-year` shows it).");
            cmd.AddOption(appNameOpt);
            cmd.AddOption(taxYearOpt);
            cmd.SetHandler(context =>
            {
                var appName = context.ParseResult.GetValueForOption(appNameOpt)!;
                var taxYear = context.ParseResult.GetValueForOption(taxYearOpt);
                var install = ReleaseInstaller.Detect(null, AppContext.BaseDirectory);
                context.ExitCode = Run(appName, CliTaxYear.Resolve(taxYear), install, CliTaxYear.InstallJsonPath(),
                    new Deps(), Console.Out, Console.Error);
            });
            return cmd;
        }

        public static int Run(string appName, TaxYearChoice year, InstallInfo install, string? installJsonPath,
            Deps deps, TextWriter stdout, TextWriter stderr)
        {
            if (year == null) throw new ArgumentNullException(nameof(year));
            if (deps == null) throw new ArgumentNullException(nameof(deps));

            // 1. The always-on server's launcher, if this PC has one.
            ServiceInfo? service = null;
            try { service = install.Layout == InstallLayout.Release ? deps.FindService(install.ServerDir) : null; }
            catch (Exception) { service = null; }
            if (service != null)
            {
                CliTaxYear.ReadInstallJson(installJsonPath, out _, out var installRoot);
                var installed = TaxYearDefault.InstalledYearsFor(installRoot);
                var added = deps.PatchLauncher(service.LauncherPath, installed.Count > 0 ? installed[0] : (int?)null, install.Root);
                foreach (var change in added) stdout.WriteLine("Startup launcher: added " + change + " (used the next time the server starts).");
            }

            // 2. Sign in (the Intuit window, when one is needed, appears on this desktop).
            stdout.WriteLine("Step 1 of 3: signing in to Lacerte for tax year " + year.Year + " (" + year.Source + ").");
            var hasAppId = deps.HasAppId();
            var code = hasAppId ? deps.Login(appName, year) : deps.Register(appName, year);
            if (code != 0)
            {
                stderr.WriteLine();
                stderr.WriteLine("Not ready: the Lacerte sign-in did not complete (see above). Fix that, then run `lacerte-mcp setup` again.");
                return code;
            }
            // Round 16 — the SDK's answer isn't enough (office PC, Run 20): check with a read.
            // A failure is reported at the end; the server's steps still run.
            var readCode = deps.ReadCheck(year.Year, stdout, stderr);
            const string CliNotReady = "lacerte-mcp commands can't read Lacerte yet (see the read check above): run `lacerte-mcp login` and finish Intuit's Sign In window while it waits, then run `lacerte-mcp setup` again.";

            if (service == null)
            {
                stdout.WriteLine();
                stdout.WriteLine("Signed in. No always-on server is installed for this Windows user (no Startup launcher), so there is nothing to start.");
                stdout.WriteLine("To install it, run install-http.ps1 from the unzipped release in PowerShell as Administrator.");
                if (readCode != 0)
                {
                    stderr.WriteLine("Not ready: " + CliNotReady);
                    return readCode;
                }
                return 0;
            }

            // 3. The server: running?
            var port = service.Port;
            stdout.WriteLine("Step 2 of 3: the always-on server (port " + port + ").");
            var health = deps.Health(port);
            if (!health.Answered)
            {
                stdout.WriteLine("  It is not answering; starting it.");
                try { deps.StartService(service); }
                catch (Exception ex)
                {
                    stderr.WriteLine("Not ready: the server could not be started: " + ex.Message);
                    stderr.WriteLine("Run `lacerte-mcp doctor`; its \"Always-on server\" row shows why.");
                    return 1;
                }
                health = WaitUntil(deps, port, h => h.Answered, deps.StartTimeout);
                if (!health.Answered)
                {
                    stderr.WriteLine("Not ready: the server did not answer on http://localhost:" + port + "/healthz within "
                        + (int)deps.StartTimeout.TotalSeconds + " s.");
                    stderr.WriteLine("Run `lacerte-mcp doctor`; its \"Always-on server\" row shows the error the server recorded.");
                    return 1;
                }
            }
            stdout.WriteLine("  It is answering.");

            // 4. Have it sign in now (its own attempt may have given up before the login above).
            stdout.WriteLine("Step 3 of 3: connecting the server to Lacerte.");
            if (!health.Ready)
            {
                var (answered, ok, message) = deps.Reconnect(port);
                if (answered && !string.IsNullOrWhiteSpace(message)) stdout.WriteLine("  " + (ok ? string.Empty : "Server: ") + message);
                health = WaitUntil(deps, port, h => h.Ready, deps.ReadyTimeout);
            }

            foreach (var row in health.Checks.Where(c => c.Status == "warn"))
            {
                stdout.WriteLine("  Note: " + row.Name + ": " + row.Summary + (string.IsNullOrWhiteSpace(row.Fix) ? string.Empty : " " + row.Fix));
            }
            if (health.Ready && readCode != 0)
            {
                stderr.WriteLine();
                stderr.WriteLine("Not ready: the server is signed in and answering (control page: http://localhost:" + port + "/), but " + CliNotReady);
                return readCode;
            }
            if (health.Ready)
            {
                stdout.WriteLine();
                stdout.WriteLine("Ready: the Lacerte MCP is signed in and answering, and lacerte-mcp commands can read Lacerte. Control page: http://localhost:" + port + "/");
                return 0;
            }

            stderr.WriteLine();
            stderr.WriteLine(health.Answered
                ? "Not ready: the server is running, but: " + health.DescribeFailing()
                : "Not ready: the server stopped answering on http://localhost:" + port + "/healthz.");
            var fix = health.FixForFailing();
            if (!string.IsNullOrEmpty(fix)) stderr.WriteLine("  -> " + fix);
            return 1;
        }

        private static HealthzAnswer WaitUntil(Deps deps, int port, Func<HealthzAnswer, bool> done, TimeSpan timeout)
        {
            var deadline = deps.UtcNow() + timeout;
            var last = deps.Health(port);
            while (!done(last) && deps.UtcNow() < deadline)
            {
                deps.Sleep(TimeSpan.FromSeconds(2));
                last = deps.Health(port);
            }
            return last;
        }
    }
}
