using System;
using System.Collections.Generic;
using System.CommandLine;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using LacertMCP.Cli.Storage;
using LacertMCP.Server.Bridge;
using LacertMCP.Server.Diagnostics;
using LacertMCP.Server.Schema;

namespace LacertMCP.Cli.Commands
{
    /// <summary>
    /// <c>lacerte-mcp doctor [--json]</c>
    ///
    /// <para>
    /// Pre-flight probe for the operator install — mirrors the QB MCP <c>cli/doctor.ts</c> contract:
    /// </para>
    /// <list type="bullet">
    ///   <item><description>Exit 0 — every probe is green.</description></item>
    ///   <item><description>Exit 1 — at least one red (real failure).</description></item>
    ///   <item><description>Exit 2 — PARTIAL: at least one warn (advisory) or skipped (probe inapplicable on this OS), and no reds. (R6-29: Warn now lands in the PARTIAL bucket so a warn-only run no longer claims "all probes green".)</description></item>
    /// </list>
    ///
    /// <para>
    /// Probes (P15-031 + P15-032 expanded): Build version, Windows version, x64 process,
    /// App.config shim (useLegacyV2RuntimeActivationPolicy + supportedRuntime),
    /// .NET 4.8, ODBC DSN <c>LacerteDSII</c>, Lacerte SDK install dir, Lacerte COM
    /// ProgID resolves, operating-mode resolution, <c>LACERTE_DATA_PATH</c> env +
    /// directory-exists, <c>LACERTE_DATA_ROOT</c> env + directory-exists, FieldAccessMap
    /// base shards present, AppID GUID parses. Every red gets a one-line remediation pointer.
    /// </para>
    ///
    /// <para>
    /// Output is the human table by default; pass <c>--json</c> for a machine-parseable payload
    /// (<c>exitCode</c> + <c>probes[]</c>) the way <c>tools</c> and <c>status</c> already work.
    /// (P15-027 harmonized the three diagnostic verbs on a single JSON contract.)
    /// </para>
    /// </summary>
    public static class DoctorCommand
    {
        public enum ProbeStatus { Pass, Warn, Fail, Skipped }

        public sealed class ProbeResult
        {
            public string Name { get; }
            public ProbeStatus Status { get; }
            public string Detail { get; }
            public string? Remediation { get; }

            public ProbeResult(string name, ProbeStatus status, string detail, string? remediation = null)
            {
                Name = name;
                Status = status;
                Detail = detail;
                Remediation = remediation;
            }

            /// <summary>
            /// P15-065: returns a status badge that's safe on the active console encoding.
            /// On UTF-8 terminals (Windows Terminal, PowerShell 7, modern Linux) we emit the
            /// pretty Unicode glyphs; on legacy OEM code pages (cmd.exe CP437/CP850) we fall
            /// back to ASCII tags so the operator's first-touch diagnostic surface doesn't
            /// render as mojibake `?` boxes. Type changed from <c>char</c> to <c>string</c>
            /// because <c>[OK]</c> et al. don't fit in one char.
            /// </summary>
            public string Glyph
            {
                get
                {
                    if (SupportsUnicode())
                    {
                        return Status switch
                        {
                            ProbeStatus.Pass => "✓",     // U+2713
                            ProbeStatus.Warn => "⚠",     // U+26A0
                            ProbeStatus.Fail => "✗",     // U+2717
                            ProbeStatus.Skipped => "-",
                            _ => "?",
                        };
                    }
                    return Status switch
                    {
                        ProbeStatus.Pass => "[OK]",
                        ProbeStatus.Warn => "[WARN]",
                        ProbeStatus.Fail => "[FAIL]",
                        ProbeStatus.Skipped => "[--]",
                        _ => "[?]",
                    };
                }
            }

            /// <summary>
            /// P15-065: testable seam — when the active console encoding is UTF-8 (CP 65001)
            /// or self-identifies as utf-8, emit the pretty glyphs; otherwise ASCII fallback.
            /// </summary>
            private static bool SupportsUnicode()
            {
                try
                {
                    var enc = Console.OutputEncoding;
                    if (enc == null) return false;
                    if (enc.CodePage == 65001) return true;
                    if (string.Equals(enc.WebName, "utf-8", StringComparison.OrdinalIgnoreCase)) return true;
                    return false;
                }
                catch { return false; }
            }
        }

        public static Command Build()
        {
            var cmd = new Command("doctor",
                "Probe the install for prerequisites; exit 0 (green) / 1 (red) / 2 (partial: warnings, or probes skipped on this OS). " +
                "Human table by default; pass --json for machine-parseable output.");

            // P15-027: machine-parseable shape so CI smoke can fail on specific probes
            // instead of swallowing exit 1 silently.
            var jsonOpt = new Option<bool>("--json", () => false,
                "Emit machine-parseable JSON (exitCode + probes[]) instead of the human table.");
            cmd.AddOption(jsonOpt);

            cmd.SetHandler((context) =>
            {
                var asJson = context.ParseResult.GetValueForOption(jsonOpt);
                context.ExitCode = Run(Console.Out, asJson);
            });
            return cmd;
        }

        /// <summary>
        /// Back-compat overload — preserved for older test call sites that pre-date the
        /// P15-027 <c>asJson</c> parameter. Defaults to the human table.
        /// </summary>
        public static int Run(TextWriter writer) => Run(writer, asJson: false);

        public static int Run(TextWriter writer, bool asJson)
            => Run(writer, asJson, RunAllProbes());

        /// <summary>
        /// R6-29: results-injectable seam so tests can pin the Warn rendering
        /// (remediation line + PARTIAL summary + exit 2) with synthetic probe
        /// lists instead of depending on the host's real environment.
        /// </summary>
        public static int Run(TextWriter writer, bool asJson, IList<ProbeResult> results)
        {
            var exit = ComputeExitCode(results);

            if (asJson)
            {
                var payload = new
                {
                    exitCode = exit,
                    probes = results.Select(r => new
                    {
                        name = r.Name,
                        status = r.Status,
                        detail = r.Detail,
                        remediation = r.Remediation,
                    }),
                };
                var options = new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                    // P16-068: load-bearing — the App.config remediation literally
                    // contains `<startup>` and `<supportedRuntime>` XML, which the
                    // default HTML-safe encoder turns into `<` noise that is
                    // unreadable when an operator pastes it into a bug report.
                    // Doctor JSON is shell/terminal/jq-bound, never embedded in HTML.
                    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                };
                // CRITICAL: PropertyNamingPolicy does NOT apply to enum values; without
                // this converter ProbeStatus would serialize as the int 0/1/2/3.
                options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
                writer.WriteLine(JsonSerializer.Serialize(payload, options));
                return exit;
            }

            writer.WriteLine("lacerte-mcp doctor");
            writer.WriteLine(new string('-', 60));
            foreach (var r in results)
            {
                // P15-065: Glyph is now a string (may be ASCII tag like "[OK]" on legacy
                // consoles or Unicode glyph "✓" on UTF-8); keep one space between glyph
                // and name regardless of width.
                writer.WriteLine($" {r.Glyph} {r.Name}: {r.Detail}");
                // R6-29(a): Warn remediation is now printed too — previously only
                // Fail rows surfaced their `→` hint, so the operator saw a ⚠ row
                // with no guidance on what to do about it.
                if ((r.Status == ProbeStatus.Fail || r.Status == ProbeStatus.Warn)
                    && !string.IsNullOrEmpty(r.Remediation))
                {
                    writer.WriteLine($"      → {r.Remediation}");
                }
            }
            writer.WriteLine(new string('-', 60));

            // R6-29(b): summary must not claim "all probes green" when warns
            // exist — warn-only runs are PARTIAL (exit 2), same bucket as skips.
            var warnCount = results.Count(r => r.Status == ProbeStatus.Warn);
            var skipCount = results.Count(r => r.Status == ProbeStatus.Skipped);
            switch (exit)
            {
                case 1:
                    writer.WriteLine("Result: FAIL (one or more probes red). Exit 1.");
                    break;
                case 2:
                    if (warnCount > 0 && skipCount > 0)
                        writer.WriteLine($"Result: PARTIAL ({warnCount} warning(s), {skipCount} probe(s) skipped). Exit 2.");
                    else if (warnCount > 0)
                        writer.WriteLine($"Result: PARTIAL ({warnCount} warning(s)). Exit 2.");
                    else
                        writer.WriteLine("Result: PARTIAL (one or more probes skipped — not on Windows). Exit 2.");
                    break;
                default:
                    writer.WriteLine("Result: OK (all probes green). Exit 0.");
                    break;
            }

            // P16-073: append an exit-code-keyed "Next:" block to human output so
            // doctor doesn't end as a probe table the operator has to context-switch
            // to the README to act on. Mirrors the self-curing discipline status
            // command adopted in P16-041. Skip on --json (JSON consumers have the
            // exitCode + per-probe remediation already and the schema is contract-pinned
            // by P15-027).
            writer.WriteLine();
            switch (exit)
            {
                case 0:
                    writer.WriteLine("Next: `lacerte-mcp tools` lists what the server exposes. To go live, set LACERTE_LIVE=1 in your MCP client config (Claude Desktop / Cursor / Windsurf) and restart the host.");
                    break;
                case 1:
                    // If AppID-missing is the only fail, push register; otherwise generic.
                    var appIdFail = results.FirstOrDefault(r => r.Name == "AppID GUID" && r.Status == ProbeStatus.Fail);
                    var failCount = results.Count(r => r.Status == ProbeStatus.Fail);
                    if (appIdFail != null && failCount == 1)
                    {
                        writer.WriteLine("Next: run `lacerte-mcp register --app-name \"Operator Lacerte MCP\" --tax-year <year>` from an interactive PowerShell (the Intuit consent dialog needs a desktop).");
                    }
                    else
                    {
                        writer.WriteLine("Next: address the red probe(s) above (each has a `→` remediation). Re-run `lacerte-mcp doctor` to confirm green. See README.md Troubleshooting for context.");
                    }
                    break;
                case 2:
                    // R6-29: warn-only (or warn+skip) PARTIAL gets actionable
                    // guidance; skip-only keeps the original off-Windows note.
                    if (warnCount > 0)
                    {
                        writer.WriteLine("Next: review the warn probe(s) above (advisory — each prints a `→` remediation when one applies). Skipped probes are normal off-Windows. Re-run `lacerte-mcp doctor` after addressing warnings to confirm green.");
                    }
                    else
                    {
                        writer.WriteLine("Next: PARTIAL is normal off-Windows — Windows-only probes are skipped. For sim/dev work: `lacerte-mcp tools` lists the surface and `$env:LACERTE_SIMULATION = \"1\"` keeps the server in in-memory fixture mode. See README.md Quick Start.");
                    }
                    break;
            }
            return exit;
        }

        /// <summary>
        /// P14-071: pure, side-effect-free exit-code decision so the
        /// <c>0 green / 1 red / 2 partial</c> contract (Fail trumps everything)
        /// is directly testable without I/O. Public so xUnit can pin it
        /// with synthetic <see cref="ProbeResult"/> lists.
        ///
        /// <para>
        /// R6-29: Warn now lands in the PARTIAL bucket (exit 2) alongside
        /// Skipped — previously a warn-only box exited 0 "all probes green"
        /// while showing visible ⚠ rows, so scripts gating on the exit code
        /// could never see advisory problems.
        /// </para>
        /// </summary>
        public static int ComputeExitCode(IList<ProbeResult> results)
        {
            if (results == null) throw new ArgumentNullException(nameof(results));

            var hasFail = false;
            var hasPartial = false;
            foreach (var r in results)
            {
                if (r.Status == ProbeStatus.Fail) hasFail = true;
                if (r.Status == ProbeStatus.Skipped || r.Status == ProbeStatus.Warn) hasPartial = true;
            }
            // Fail trumps Warn/Skip — a red probe always wins over a partial one.
            if (hasFail) return 1;
            if (hasPartial) return 2;
            return 0;
        }

        public static IList<ProbeResult> RunAllProbes()
            => RunAllProbes(envOverrides: null);

        /// <summary>
        /// Test seam: <paramref name="envOverrides"/> lets a test pin the value
        /// of LACERTE_DATA_PATH / LACERTE_DATA_ROOT (null value = treat as
        /// unset) WITHOUT mutating process-wide environment variables. Mutating
        /// the real env races concurrently-running test collections whose
        /// SetContext validation reads LACERTE_DATA_ROOT at call time.
        /// </summary>
        public static IList<ProbeResult> RunAllProbes(
            IDictionary<string, string?>? envOverrides)
        {
            string? Env(string name) =>
                envOverrides != null && envOverrides.TryGetValue(name, out var v)
                    ? v
                    : Environment.GetEnvironmentVariable(name);

            var results = new List<ProbeResult>();
            var onWindows = Environment.OSVersion.Platform == PlatformID.Win32NT;

            // 0. Build version — always Pass; exists so the operator can copy
            //    the build stamp into bug reports (P14-040). Sourced from
            //    Directory.Build.props -> AssemblyInformationalVersion.
            results.Add(new ProbeResult("Build version", ProbeStatus.Pass, BuildInfo.Version));

            // 1. OS / Windows version
            if (onWindows)
            {
                results.Add(new ProbeResult("Windows version",
                    ProbeStatus.Pass,
                    DescribeWindowsVersion()));
            }
            else
            {
                results.Add(new ProbeResult("Windows version",
                    ProbeStatus.Skipped,
                    $"skipped: not on Windows (running {Environment.OSVersion.Platform})"));
            }

            // 2. x64 process
            if (Environment.Is64BitProcess)
            {
                results.Add(new ProbeResult("x64 process", ProbeStatus.Pass, "process is 64-bit"));
            }
            else
            {
                results.Add(new ProbeResult("x64 process",
                    ProbeStatus.Fail,
                    "process is 32-bit",
                    "Rebuild with <PlatformTarget>x64</PlatformTarget> and use the 64-bit Lacerte SDK MSI."));
            }

            // 2b. P15-032: App.config runtime shim. The mixed-mode LacerteSDK.Access
            //     CLR requires the legacy v2 runtime activation policy + supportedRuntime
            //     declaration in the HOST exe's config. Without it,
            //     `new LacerteSDK.Access.LacerteAccess()` throws on construction and
            //     the operator sees a raw COM HRESULT via BridgeUnavailable — NOT
            //     "App.config missing." Both LacertMCP.Server.exe.config (the MCP
            //     server) and lacerte-mcp.exe.config (register/login activate
            //     LacerteAccess → CreateTPRegister() in-process) need it. Probe ships with the .exe
            //     regardless of OS (it's a build-output check, not Windows-only),
            //     so we always run it.
            results.Add(ProbeAppConfigShim());

            // 3. .NET Framework 4.8 installed (Windows-only check)
            if (onWindows)
            {
                results.Add(ProbeNetFx48());
            }
            else
            {
                results.Add(new ProbeResult(".NET Framework 4.8",
                    ProbeStatus.Skipped,
                    "skipped: not on Windows (net48 is the deployment target)"));
            }

            // 4. ODBC DSN LacerteDSII present
            if (onWindows)
            {
                results.Add(ProbeOdbcDsn());
            }
            else
            {
                results.Add(new ProbeResult("ODBC DSN LacerteDSII",
                    ProbeStatus.Skipped,
                    "skipped: not on Windows (ODBC DSN check uses Win registry)"));
            }

            // 5. Lacerte SDK install location
            if (onWindows)
            {
                results.Add(ProbeLacerteSdkInstall());
            }
            else
            {
                results.Add(new ProbeResult("Lacerte SDK install",
                    ProbeStatus.Skipped,
                    "skipped: not on Windows (Lacerte is a Windows-only product)"));
            }

            // 5b. P15-031: Lacerte COM ProgID resolves — catches the "MSI files present
            //     but regsvr32 not applied" half-install where (5) passes but tools die
            //     at the first COM call.
            if (onWindows)
            {
                results.Add(ProbeLacerteComProgId());
            }
            else
            {
                results.Add(new ProbeResult("Lacerte COM ProgID",
                    ProbeStatus.Skipped,
                    "skipped: not on Windows (COM ProgID lookup is Win-only)"));
            }

            // 5c. P15-031: Operating mode resolution — informational probe so the
            //     operator can see which mode (sim/live) the server WOULD start in
            //     given the current env vars and OS. Warn on conflict (both env
            //     flags set; or LACERTE_LIVE=1 off-Windows).
            results.Add(ProbeOperatingMode(onWindows));

            // 5d. An install-http.ps1 install: is its always-on server answering, and
            //     which mode is IT configured for (the probe above is this console's).
            if (onWindows)
            {
                var alwaysOn = ProbeAlwaysOnServer();
                if (alwaysOn != null) results.Add(alwaysOn);

                // 5d'. Its Startup launcher: does it have what a current installer
                //      writes (sign-in tax year, working folder)? The server adds
                //      them itself when it starts and records why it couldn't.
                var launcherRow = ProbeStartupLauncher();
                if (launcherRow != null) results.Add(launcherRow);

                // 5e. Which tax year sign-in asks Lacerte for, and whether that
                //     year's Lacerte is installed (register / login / the server
                //     share one rule: TaxYearDefault).
                var signInYear = ProbeSignInTaxYear(Env, CliTaxYear.InstallJsonPath(), DateTime.UtcNow);
                if (signInYear != null) results.Add(signInYear);
                int? dataYear = null;
                try { dataYear = CliTaxYear.Resolve(null, Env, CliTaxYear.InstallJsonPath(), DateTime.UtcNow).Year; } catch (Exception) { /* no year: the newest component is tried */ }
                var dataAccess = ProbeDataAccess(LacertMCP.Server.Bridge.DataAccessProbe.TryCreate(dataYear));
                if (dataAccess != null) results.Add(dataAccess);

                // 5f. Round 5: is the data root where Lacerte's own settings keep the
                //     data (not a stale local copy), and can it be opened from here?
                var dataPathRow = ProbeLacerteDataPath(dataYear);
                if (dataPathRow != null) results.Add(dataPathRow);

                // 5g. Round 5: who may call the HTTP endpoint (no key/token: per-device grants).
                var endpointRow = ProbeEndpointAccess();
                if (endpointRow != null) results.Add(endpointRow);

                // 5h. Round 7: is Lacerte open on this PC, and does a read answer while it is?
                //     Round 13: the same one-row read tells whether lacerte-mcp itself is
                //     signed in (the server's sign-in does not carry over to it).
                results.AddRange(ProbeLacerteOpenAndCliSignIn(dataYear));
            }

            // 6. LACERTE_DATA_PATH env (mode-independent — useful even off-Windows for sim)
            //    P15-031: when set, also probe the directory exists on disk.
            //    P16-023: per-env-var remediation + bonus tier-down so an operator
            //    with LACERTE_DATA_ROOT correctly configured isn't told (falsely)
            //    that DATA_PATH must be set via `lacerte_set_context`.
            //    Round 6: the always-on server gets LACERTE_DATA_ROOT from its
            //    Startup launcher (and install.json), not from this console, so
            //    read it there when this console doesn't set it.
            var dataRootValue = Env("LACERTE_DATA_ROOT");
            var dataRootSource = "this console's environment";
            if (string.IsNullOrWhiteSpace(dataRootValue) && !(envOverrides != null && envOverrides.ContainsKey("LACERTE_DATA_ROOT")))
            {
                dataRootValue = ConfiguredDataRoot(out dataRootSource);
            }
            var dataRootSet = !string.IsNullOrWhiteSpace(dataRootValue);
            results.AddRange(ProbeDataPathEnv(
                "LACERTE_DATA_PATH",
                Env("LACERTE_DATA_PATH"),
                unsetDetail: dataRootSet
                    ? "not set; per-call dataPath will resolve from LACERTE_DATA_ROOT (current discovery covers this)"
                    : "not set (call the `lacerte_set_context` tool per-session, or set LACERTE_DATA_PATH in env for a persistent default)",
                unsetRemediation: null,
                downgradeUnsetToPass: dataRootSet));

            // 6b. P15-031: LACERTE_DATA_ROOT + each folder opens.
            //    P16-023: distinct remediation — DATA_ROOT is NOT settable via
            //    lacerte_set_context (that tool only writes DATA_PATH).
            results.AddRange(ProbeDataRootSetting(dataRootValue, dataRootSource));

            // 6c. P15-031: FieldAccessMap base shards present — without them every
            //     write returns Unknown access; an operator with a corrupt build dir
            //     deserves a direct signal.
            results.Add(ProbeFieldAccessMapShards());
            results.Add(ProbeFieldDictionary(new DictionaryCommand.Place()));

            // 7. AppID persisted — P15-031: now distinguishes "absent" from
            //    "persisted but malformed" via AppIdStore.GetDiagnostic().
            results.Add(ProbeAppId());

            return results;
        }

        // ---- Individual probes ------------------------------------------------------

        /// <summary>
        /// P15-032: locate the App.config shim that ships next to
        /// <c>LacertMCP.Server.exe</c> and validate the load-bearing runtime
        /// keys. Wrapper that resolves the canonical file path and delegates
        /// to <see cref="ProbeAppConfigShimAt(string)"/>; the helper is pure
        /// so it can be exercised off-Windows with synthetic paths.
        ///
        /// <para>
        /// Resolution: <c>{AppContext.BaseDirectory}/LacertMCP.Server.exe.config</c>
        /// — operator install layout (and dev bin layout) places the CLI and
        /// Server .exe + .config side-by-side in one bin dir.
        /// </para>
        /// </summary>
        private static ProbeResult ProbeAppConfigShim()
        {
            try
            {
                return ProbeAppConfigShims(ResolveServerConfigPath(), ResolveCliConfigPath());
            }
            catch (Exception ex)
            {
                return new ProbeResult("App.config shim",
                    ProbeStatus.Fail,
                    "probe threw: " + ex.Message,
                    "Verify LacertMCP.Server.exe.config and lacerte-mcp.exe.config are readable next to their executables (see ARCHITECTURE.md \"Build & Runtime\").");
            }
        }

        /// <summary>
        /// Path to the CLI's OWN exe config (<c>lacerte-mcp.exe.config</c>) — the config
        /// the runtime applies to this process, which is what matters when
        /// <c>register</c>/<c>login</c> activate <c>LacerteSDK.Access.LacerteAccess</c> (→ <c>CreateTPRegister()</c>)
        /// in-process. Resolved from the CLI assembly's location (equal to
        /// <c>AppDomain.CurrentDomain.SetupInformation.ConfigurationFile</c> when running
        /// as lacerte-mcp.exe, and still pointing at the CLI's config under a test host).
        /// </summary>
        public static string ResolveCliConfigPath()
        {
            // Shadow-copy-proof original path (see SchemaDirResolver.CliAssemblyPath).
            var asmPath = SchemaDirResolver.CliAssemblyPath();
            return string.IsNullOrEmpty(asmPath) ? string.Empty : asmPath + ".config";
        }

        /// <summary>
        /// Combined shim probe: BOTH the server's and the CLI's exe configs must carry the
        /// shim. Red if either fails; the detail names which file(s) are broken. Public +
        /// path-injectable for tests.
        /// </summary>
        public static ProbeResult ProbeAppConfigShims(string serverConfigPath, string cliConfigPath)
        {
            var server = ProbeAppConfigShimAt(serverConfigPath);
            var cli = ProbeAppConfigShimAt(cliConfigPath);
            if (server.Status == ProbeStatus.Pass && cli.Status == ProbeStatus.Pass)
            {
                return new ProbeResult(server.Name, ProbeStatus.Pass,
                    "runtime shim present in LacertMCP.Server.exe.config and lacerte-mcp.exe.config (useLegacyV2RuntimeActivationPolicy=true, supportedRuntime v4.0)");
            }

            var problems = new List<string>();
            if (server.Status != ProbeStatus.Pass) problems.Add("server (LacertMCP.Server.exe.config): " + server.Detail);
            if (cli.Status != ProbeStatus.Pass) problems.Add("CLI (lacerte-mcp.exe.config — register/login COM activation): " + cli.Detail);
            return new ProbeResult(server.Name, ProbeStatus.Fail,
                string.Join("; ", problems),
                server.Status != ProbeStatus.Pass ? server.Remediation : cli.Remediation);
        }

        /// <summary>
        /// P15-032: best-effort path to <c>LacertMCP.Server.exe.config</c>. Public
        /// for tests; returns the AppContext.BaseDirectory-relative path so the
        /// probe finds the file in both the dev bin layout AND the operator's
        /// installed layout (the .exe + .config get copied side-by-side at
        /// build/publish time).
        /// </summary>
        public static string ResolveServerConfigPath()
        {
            var baseDir = AppContext.BaseDirectory ?? string.Empty;
            return Path.Combine(baseDir, "LacertMCP.Server.exe.config");
        }

        /// <summary>
        /// P15-032: pure probe — given a path to a candidate App.config, return
        /// a ProbeResult. Public + path-injectable so xUnit can pin all four
        /// outcomes (missing / malformed XML / missing keys / valid) off-Windows
        /// without touching the real build output.
        ///
        /// <para>Pass criteria — ALL must hold:</para>
        /// <list type="bullet">
        ///   <item><description>File exists at <paramref name="configPath"/>.</description></item>
        ///   <item><description>XML parses without throwing.</description></item>
        ///   <item><description><c>/configuration/startup</c> exists with attribute <c>useLegacyV2RuntimeActivationPolicy="true"</c>.</description></item>
        ///   <item><description><c>/configuration/startup/supportedRuntime</c> exists with attribute <c>version="v4.0"</c>.</description></item>
        /// </list>
        ///
        /// <para>
        /// Remediation always points at the canonical 14-line file shape in
        /// <c>src/LacertMCP.Server/App.config</c> (ARCHITECTURE.md "Build &amp;
        /// Runtime"). The mixed-mode LacerteSDK.Access CLR will throw on
        /// construction without the shim — and the existing
        /// <c>LacerteAccessClient</c> catch path reduces that to a raw COM
        /// HRESULT, so doctor is the only surface that names the actual cause.
        /// </para>
        /// </summary>
        public static ProbeResult ProbeAppConfigShimAt(string configPath)
        {
            const string Name = "App.config shim";
            const string CanonicalRemediation =
                "Restore App.config per ARCHITECTURE.md \"Build & Runtime\" — the file " +
                "is load-bearing for the mixed-mode CLR shim and must ship next to " +
                "LacertMCP.Server.exe AND lacerte-mcp.exe (as <exe>.config) with " +
                "<startup useLegacyV2RuntimeActivationPolicy=\"true\"> " +
                "and <supportedRuntime version=\"v4.0\" />. See src/LacertMCP.Server/App.config " +
                "(and src/LacertMCP.Cli/App.config) for the canonical file.";

            if (string.IsNullOrEmpty(configPath))
            {
                return new ProbeResult(Name,
                    ProbeStatus.Fail,
                    "config path could not be resolved",
                    CanonicalRemediation);
            }

            if (!File.Exists(configPath))
            {
                return new ProbeResult(Name,
                    ProbeStatus.Fail,
                    $"{Path.GetFileName(configPath)} not found (looked at {configPath})",
                    CanonicalRemediation);
            }

            XmlDocument doc;
            try
            {
                doc = new XmlDocument();
                doc.Load(configPath);
            }
            catch (XmlException ex)
            {
                return new ProbeResult(Name,
                    ProbeStatus.Fail,
                    $"App.config XML is malformed: {ex.Message}",
                    CanonicalRemediation);
            }

            // /configuration/startup[@useLegacyV2RuntimeActivationPolicy='true']
            var startup = doc.SelectSingleNode("/configuration/startup") as XmlElement;
            if (startup == null)
            {
                return new ProbeResult(Name,
                    ProbeStatus.Fail,
                    "App.config is missing the <startup> element",
                    CanonicalRemediation);
            }

            var legacyAttr = startup.GetAttribute("useLegacyV2RuntimeActivationPolicy");
            if (!string.Equals(legacyAttr, "true", StringComparison.OrdinalIgnoreCase))
            {
                return new ProbeResult(Name,
                    ProbeStatus.Fail,
                    $"App.config <startup> is missing useLegacyV2RuntimeActivationPolicy=\"true\" (found: \"{legacyAttr}\")",
                    CanonicalRemediation);
            }

            // /configuration/startup/supportedRuntime[@version='v4.0']
            var supportedRuntime = startup.SelectSingleNode("supportedRuntime") as XmlElement;
            if (supportedRuntime == null)
            {
                return new ProbeResult(Name,
                    ProbeStatus.Fail,
                    "App.config is missing <supportedRuntime> under <startup>",
                    CanonicalRemediation);
            }

            var versionAttr = supportedRuntime.GetAttribute("version");
            if (!string.Equals(versionAttr, "v4.0", StringComparison.OrdinalIgnoreCase))
            {
                return new ProbeResult(Name,
                    ProbeStatus.Fail,
                    $"App.config <supportedRuntime> version is \"{versionAttr}\", expected \"v4.0\"",
                    CanonicalRemediation);
            }

            return new ProbeResult(Name,
                ProbeStatus.Pass,
                "runtime shim present (useLegacyV2RuntimeActivationPolicy=true, supportedRuntime v4.0)");
        }

        /// <summary>
        /// Real Windows version for the "Windows version" probe.
        /// <see cref="Environment.OSVersion"/> is version-lied for processes without a
        /// compatibility manifest (net48 exes report "6.2.9200" on Windows 8.1/10/11),
        /// so read <c>HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion</c> instead and
        /// fall back to OSVersion only if the registry read fails.
        /// </summary>
        private static string DescribeWindowsVersion()
        {
            var fallback = Environment.OSVersion.Version;
            try
            {
                using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (key != null)
                    {
                        return FormatWindowsVersion(
                            key.GetValue("ProductName") as string,
                            key.GetValue("DisplayVersion") as string ?? key.GetValue("ReleaseId") as string,
                            key.GetValue("CurrentMajorVersionNumber") as int?,
                            key.GetValue("CurrentMinorVersionNumber") as int?,
                            key.GetValue("CurrentBuildNumber") as string ?? key.GetValue("CurrentBuild") as string,
                            key.GetValue("UBR") as int?,
                            fallback);
                    }
                }
            }
            catch
            {
                // Fall through to the OSVersion fallback.
            }
            return FormatWindowsVersion(null, null, null, null, null, null, fallback);
        }

        /// <summary>
        /// Pure formatter for the Windows-version probe detail (public for tests).
        /// Registry values win over <paramref name="fallback"/> (the version-lied
        /// <see cref="Environment.OSVersion"/>). Corrects the well-known quirk where
        /// Windows 11 still stores <c>ProductName = "Windows 10 ..."</c>: build &gt;= 22000
        /// on major 10 is Windows 11.
        /// </summary>
        public static string FormatWindowsVersion(
            string? productName,
            string? displayVersion,
            int? major,
            int? minor,
            string? buildNumber,
            int? ubr,
            Version fallback)
        {
            int build = 0;
            var haveBuild = !string.IsNullOrWhiteSpace(buildNumber)
                && int.TryParse(buildNumber!.Trim(), System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out build);

            if (major == null || !haveBuild)
            {
                // Not enough registry data — report the (possibly version-lied) OSVersion.
                return $"Windows NT {fallback.Major}.{fallback.Minor}.{fallback.Build} (from Environment.OSVersion; registry version unavailable)";
            }

            var version = $"{major}.{minor ?? 0}.{build}" + (ubr.HasValue ? "." + ubr.Value : string.Empty);

            var name = string.IsNullOrWhiteSpace(productName) ? "Windows" : productName!.Trim();
            if (major == 10 && build >= 22000 && name.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase))
            {
                name = "Windows 11" + name.Substring("Windows 10".Length);
            }
            if (!string.IsNullOrWhiteSpace(displayVersion))
            {
                name += " " + displayVersion!.Trim();
            }
            return $"{name} ({version})";
        }

        private static ProbeResult ProbeNetFx48()
        {
            try
            {
                // The canonical .NET 4.8 detection: HKLM\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full\Release >= 528040
                using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
                {
                    if (key == null)
                    {
                        return new ProbeResult(".NET Framework 4.8",
                            ProbeStatus.Fail,
                            "registry key missing",
                            "Install .NET Framework 4.8 from https://dotnet.microsoft.com/download/dotnet-framework/net48.");
                    }
                    var release = key.GetValue("Release") as int?;
                    if (release.HasValue && release.Value >= 528040)
                    {
                        return new ProbeResult(".NET Framework 4.8",
                            ProbeStatus.Pass,
                            $"Release={release.Value} (>= 528040)");
                    }
                    return new ProbeResult(".NET Framework 4.8",
                        ProbeStatus.Fail,
                        $"Release={release?.ToString() ?? "(missing)"} (< 528040)",
                        "Install .NET Framework 4.8 from https://dotnet.microsoft.com/download/dotnet-framework/net48.");
                }
            }
            catch (Exception ex)
            {
                return new ProbeResult(".NET Framework 4.8",
                    ProbeStatus.Fail,
                    "probe threw: " + ex.Message,
                    "Verify .NET Framework 4.8 is installed and the registry hive is readable.");
            }
        }

        private static ProbeResult ProbeOdbcDsn()
        {
            // ODBC DSNs live under HKLM\SOFTWARE\ODBC\ODBC.INI for System DSNs
            // and HKCU\SOFTWARE\ODBC\ODBC.INI for User DSNs. Probe both.
            try
            {
                if (HasOdbcDsn(Microsoft.Win32.Registry.LocalMachine, "LacerteDSII") ||
                    HasOdbcDsn(Microsoft.Win32.Registry.CurrentUser, "LacerteDSII"))
                {
                    return new ProbeResult("ODBC DSN LacerteDSII",
                        ProbeStatus.Pass,
                        "DSN registered");
                }
                return new ProbeResult("ODBC DSN LacerteDSII",
                    ProbeStatus.Warn,
                    "DSN not found (DSN-less connection string is still usable)",
                    null);
            }
            catch (Exception ex)
            {
                return new ProbeResult("ODBC DSN LacerteDSII",
                    ProbeStatus.Fail,
                    "probe threw: " + ex.Message,
                    "Open ODBC Data Sources (64-bit) and add a System DSN named LacerteDSII.");
            }
        }

        private static bool HasOdbcDsn(Microsoft.Win32.RegistryKey hive, string dsnName)
        {
            using (var ini = hive.OpenSubKey(@"SOFTWARE\ODBC\ODBC.INI"))
            {
                if (ini == null) return false;
                foreach (var sub in ini.GetSubKeyNames())
                {
                    if (string.Equals(sub, dsnName, StringComparison.OrdinalIgnoreCase)) return true;
                }
                return false;
            }
        }

        private static ProbeResult ProbeLacerteSdkInstall()
        {
            var pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

            var candidates = new[]
            {
                Path.Combine(pf, "Common Files", "Lacerte Shared", "LacerteSDK"),
                Path.Combine(pfx86, "Common Files", "Lacerte Shared", "LacerteSDK"),
            };
            foreach (var path in candidates)
            {
                if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
                {
                    return new ProbeResult("Lacerte SDK install",
                        ProbeStatus.Pass,
                        path);
                }
            }
            return new ProbeResult("Lacerte SDK install",
                ProbeStatus.Fail,
                "not found in Program Files\\Common Files\\Lacerte Shared\\LacerteSDK",
                "Install the 64-bit Lacerte SDK MSI from Intuit's developer portal.");
        }

        /// <summary>
        /// P15-031: Catches the "MSI files present but COM not registered" half-install
        /// where ProbeLacerteSdkInstall passes but tools die at the first COM call.
        /// </summary>
        private static ProbeResult ProbeLacerteComProgId()
            => ProbeLacerteComProgId(Type.GetTypeFromProgID, ProbeLacerteSdkInstall().Status == ProbeStatus.Pass);

        /// <summary>
        /// The only directly-creatable SDK class is LacerteAccess; ITPRegistration /
        /// IDBFReader / IDBFWriter come from its factory methods (Bridge/SdkAccess.cs).
        /// The 64-bit SDK MSI registers it as <c>LacerteSDK.Access.LacerteAccess</c>;
        /// the documented <c>LacerteSDK_Access.LacerteAccess</c> spelling is tried as
        /// a fallback (first live run, 2026-12-07). The remediation depends on
        /// whether the SDK folder is there at all.
        /// </summary>
        public static ProbeResult ProbeLacerteComProgId(Func<string, Type?> lookup, bool sdkFolderPresent)
        {
            try
            {
                var t = SdkProgIds.ResolveLacerteAccess(lookup, out var progId);
                if (t != null)
                {
                    return new ProbeResult("Lacerte COM ProgID",
                        ProbeStatus.Pass,
                        progId + " ProgID resolves");
                }

                return new ProbeResult("Lacerte COM ProgID",
                    ProbeStatus.Fail,
                    "missing: " + SdkProgIds.CandidatesText,
                    sdkFolderPresent
                        ? "The SDK folder is present but its COM class is not registered under either name. Run `lacerte-mcp sdk-inspect` and send the output to the developer. " +
                          "Re-running the 64-bit Lacerte SDK MSI as Administrator repairs a broken registration (the SDK is a .NET assembly: the installer registers it, not regsvr32)."
                        : "The Lacerte SDK is not installed. Install the 64-bit Lacerte SDK MSI from Intuit's developer portal.");
            }
            catch (Exception ex)
            {
                return new ProbeResult("Lacerte COM ProgID",
                    ProbeStatus.Fail,
                    "probe threw: " + ex.Message,
                    "Run `lacerte-mcp sdk-inspect` and send the output to the developer.");
            }
        }

        /// <summary>
        /// For an <c>install-http.ps1</c> install (an <c>install.json</c> next to the
        /// <c>cli</c> folder): is the always-on server answering, and which mode is it
        /// configured for? This console's own mode (the probe above) comes from this
        /// console's environment and says nothing about that server. Returns null when
        /// there is no <c>install.json</c> (a stdio / dev-checkout install).
        /// </summary>
        public static ProbeResult? ProbeAlwaysOnServer(string installJsonPath, string launcherPath, Func<int, bool> answersHealthz, Func<string?>? readStartupFailure = null)
            => ProbeAlwaysOnServerAnswer(installJsonPath, launcherPath,
                port => answersHealthz(port) ? Update.HealthzAnswer.Parse(200, null) : Update.HealthzAnswer.None(),
                readStartupFailure);

        /// <summary>
        /// Same, from the server's whole <c>/healthz</c> answer. A server that
        /// answers 503 with its checks is RUNNING and not ready; before 2026-12
        /// that was reported as "not answering", with advice to start a server
        /// that was already up.
        /// </summary>
        public static ProbeResult? ProbeAlwaysOnServerAnswer(string installJsonPath, string launcherPath, Func<int, Update.HealthzAnswer> healthz, Func<string?>? readStartupFailure = null)
        {
            const string Name = "Always-on server";
            if (string.IsNullOrEmpty(installJsonPath) || !File.Exists(installJsonPath)) return null;

            int port = 8767;
            bool simulation = false;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(installJsonPath));
                var rootEl = doc.RootElement;
                if (rootEl.TryGetProperty("port", out var p) && p.ValueKind == JsonValueKind.Number) port = p.GetInt32();
                if (rootEl.TryGetProperty("simulation", out var s) && (s.ValueKind == JsonValueKind.True || s.ValueKind == JsonValueKind.False)) simulation = s.GetBoolean();
            }
            catch (Exception ex)
            {
                return new ProbeResult(Name, ProbeStatus.Warn,
                    "install.json could not be read: " + ex.Message,
                    "Re-run install-http.ps1 as Administrator.");
            }

            var configured = "configured for " + (simulation ? "Simulation" : "Live") + " on port " + port + " (install.json)";
            Update.HealthzAnswer answer;
            try { answer = healthz(port) ?? Update.HealthzAnswer.None(); }
            catch (Exception) { answer = Update.HealthzAnswer.None(); }
            if (answer.Ready)
            {
                return new ProbeResult(Name, ProbeStatus.Pass, "answering at http://localhost:" + port + "/healthz; " + configured);
            }
            if (answer.Answered)
            {
                // Up, but one of its own checks fails: say which, with the server's fix.
                var needsRestart = answer.Failing.Any(c => c.Name == "Lacerte data access");
                return new ProbeResult(Name, needsRestart ? ProbeStatus.Fail : ProbeStatus.Warn,
                    "running, not ready: " + answer.DescribeFailing() + "; " + configured,
                    answer.FixForFailing() ?? "Open http://localhost:" + port + "/ on this PC: the Health panel lists what to fix.");
            }

            // The server itself records why it couldn't listen (Windows error code,
            // message, addresses tried): show that instead of guessing.
            string? recorded = null;
            try { recorded = readStartupFailure?.Invoke(); }
            catch (Exception) { recorded = null; }
            if (!string.IsNullOrWhiteSpace(recorded))
            {
                var oneLine = string.Join(" | ", recorded!.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
                return new ProbeResult(Name, ProbeStatus.Fail,
                    "not answering at http://localhost:" + port + "/healthz; " + configured + ". The server recorded why: " + oneLine,
                    "Windows is refusing the server's address; restarting it won't help. Follow the \"What this usually means\" part above, or send this row to the developer.");
            }

            if (!File.Exists(launcherPath))
            {
                return new ProbeResult(Name, ProbeStatus.Warn,
                    "not answering at http://localhost:" + port + "/healthz, and the Startup launcher is missing (" + launcherPath + "); " + configured,
                    "Re-run install-http.ps1 as Administrator to put the launcher back and start the server.");
            }
            return new ProbeResult(Name, ProbeStatus.Warn,
                "not answering at http://localhost:" + port + "/healthz; " + configured,
                "Start it from a normal (not admin) PowerShell: wscript.exe \"" + launcherPath + "\" (or sign out of Windows and back in). " +
                "If Windows says VBScript or Windows Script Host is not available, tell the developer.");
        }

        /// <summary>
        /// The tax year <c>register</c>, <c>login</c> and the server sign in for, with a
        /// warning when that year's Lacerte is not installed under the data root (the
        /// SDK then answers LacerteTaxSetupRequired). Null when there is nothing to
        /// say: no configured year, no install.json and no installed year found.
        /// </summary>
        public static ProbeResult? ProbeSignInTaxYear(Func<string, string?> env, string? installJsonPath, DateTime utcNow)
        {
            const string Name = "Sign-in tax year";
            try
            {
                var choice = CliTaxYear.Resolve(null, env, installJsonPath, utcNow);
                CliTaxYear.ReadInstallJson(installJsonPath, out _, out var installRoot);
                var envRoot = env(LacertMCP.Server.Session.TaxYearDefault.DataRootEnvVar);
                var configuredRoot = string.IsNullOrWhiteSpace(envRoot) ? installRoot : envRoot;
                var installed = LacertMCP.Server.Session.TaxYearDefault.InstalledYearsFor(configuredRoot, out var foundUnder);
                var dataRoot = installed.Count > 0 ? foundUnder : LacertMCP.Server.Session.TaxYearDefault.DataRoot(configuredRoot);
                var hasInstall = !string.IsNullOrEmpty(installJsonPath) && File.Exists(installJsonPath);
                var installedText = string.Join(", ", installed);

                if (!choice.IsExplicit && installed.Count == 0)
                {
                    if (!hasInstall) return null;
                    return new ProbeResult(Name, ProbeStatus.Warn,
                        "no installed Lacerte year found under " + dataRoot + "; sign-in will try " + string.Join(", then ", choice.Candidates),
                        "If Lacerte's data is elsewhere, re-run install-http.ps1 with -DataRoot <folder>; or choose the year with -DefaultTaxYear <yyyy>.");
                }
                if (choice.IsExplicit && installed.Count > 0 && !installed.Contains(choice.Year))
                {
                    return new ProbeResult(Name, ProbeStatus.Warn,
                        choice.Year + " (" + choice.Source + "), but Lacerte " + choice.Year + " is not installed under " + dataRoot + " (installed: " + installedText + ")",
                        "Sign-in for a year that isn't installed is answered with LacerteTaxSetupRequired. Install Lacerte " + choice.Year
                        + ", or re-run install-http.ps1 with -DefaultTaxYear " + installed[0] + " (or -DefaultTaxYear 0 for the newest installed year).");
                }
                var detail = choice.Year + " (" + choice.Source + ")";
                if (choice.IsExplicit && installed.Count > 0 && installed[0] > choice.Year)
                {
                    detail += "; a newer Lacerte (" + installed[0] + ") is installed: re-run install-http.ps1 to move the server to it, or pass -DefaultTaxYear " + choice.Year + " to stay";
                }
                return new ProbeResult(Name, ProbeStatus.Pass, detail);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// For an <c>install-http.ps1</c> install: is the Startup launcher up to
        /// date (the sign-in tax year and a working folder, which installers
        /// before v0.2.12 did not write)? Says what is missing and, when the
        /// server tried and failed to add it, why. Null when there is no
        /// install.json or no launcher (the "Always-on server" row covers that).
        /// </summary>
        public static ProbeResult? ProbeStartupLauncher(string installJsonPath, string launcherPath, string serverDir, Func<string?> readServerStatus)
        {
            const string Name = "Startup launcher";
            if (string.IsNullOrEmpty(installJsonPath) || !File.Exists(installJsonPath)) return null;
            if (string.IsNullOrEmpty(launcherPath) || !File.Exists(launcherPath)) return null;
            string text;
            try
            {
                text = File.ReadAllText(launcherPath);
            }
            catch (Exception ex)
            {
                return new ProbeResult(Name, ProbeStatus.Warn, "could not be read (" + launcherPath + "): " + ex.Message,
                    "Re-run install-http.ps1 as Administrator to write it again.");
            }
            var serverExe = Path.Combine(serverDir, LacertMCP.Server.Startup.LauncherPatch.ServerExeName);
            if (!LacertMCP.Server.Startup.LauncherPatch.Launches(text, serverExe))
            {
                return new ProbeResult(Name, ProbeStatus.Warn, launcherPath + " does not start this install's server (" + serverExe + ")",
                    "Re-run install-http.ps1 from this install's release as Administrator.");
            }
            var installRoot = Path.GetDirectoryName(Path.GetFullPath(installJsonPath));
            var missing = LacertMCP.Server.Startup.LauncherPatch.MissingLines(text, installRoot);
            string? recorded = null;
            try { recorded = readServerStatus(); } catch (Exception) { recorded = null; }
            if (missing.Count == 0)
            {
                var env = LacertMCP.Server.Startup.LauncherPatch.EnvValues(text);
                var year = env.TryGetValue(LacertMCP.Server.Session.TaxYearDefault.EnvVar, out var y) && !string.IsNullOrWhiteSpace(y) ? "sign-in tax year " + y : "no sign-in tax year (the server finds it)";
                return new ProbeResult(Name, ProbeStatus.Pass, "up to date: " + year + ", working folder set (" + launcherPath + ")");
            }
            var detail = "missing " + string.Join(" and ", missing) + " (" + launcherPath + ")";
            if (!string.IsNullOrWhiteSpace(recorded))
            {
                var oneLine = string.Join(" | ", recorded!.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
                return new ProbeResult(Name, ProbeStatus.Warn, detail + ". The server recorded why it could not add them: " + oneLine,
                    "Run `lacerte-mcp setup` in a normal PowerShell (it adds them too). If that cannot write the file either, something on this PC blocks changes to it (security software?): re-run install-http.ps1 as Administrator.");
            }
            return new ProbeResult(Name, ProbeStatus.Warn, detail + ". The server adds them itself the next time it starts.",
                "Run `lacerte-mcp setup` to add them now. The running server does not need them: it finds its tax year and working folder by itself; they matter from the next Windows sign-in.");
        }

        /// <summary>
        /// Round 5 — "Lacerte data path": is the always-on server's data root the
        /// folder Lacerte's own settings keep its data in, is it the live copy (not
        /// an older one), can it be opened from here, and does the launcher allow
        /// it (a network root needs LACERTE_ALLOW_UNC=1). Null when this PC has
        /// neither an install nor Lacerte settings to compare.
        /// </summary>
        public static ProbeResult? ProbeLacerteDataPath(string root, string rootSource, bool hasInstall,
            IReadOnlyDictionary<string, string>? launcherEnv, LacerteMCPDataPathInputs inputs, int? year)
        {
            const string Name = "Lacerte data path";
            // Round 6: the data root may name several folders (`;`), one per place
            // Lacerte keeps return types; each must open.
            var parts = LacertMCP.Server.Session.DataRoots.Split(root);
            if (parts.Count == 0) parts = new[] { root };
            var uncParts = parts.Select(r => LacertMCP.Server.Session.NetworkPaths.Normalize(r, inputs.DriveRemote)).ToList();
            var unc = LacertMCP.Server.Session.DataRoots.Join(uncParts);
            var anyUnc = uncParts.Any(LacertMCP.Server.Session.NetworkPaths.IsUnc);
            bool ok = true;
            string? error = null, failed = null;
            foreach (var one in uncParts)
            {
                var r = inputs.Reach(one);
                if (r.Ok) continue;
                ok = false;
                error = r.Error;
                failed = one;
                break;
            }
            if (!ok)
            {
                if (!hasInstall && !inputs.LacerteInstalled) return null;
                return new ProbeResult(Name, ProbeStatus.Fail,
                    "the data root " + failed + " (" + rootSource + ") can't be opened from here: " + error,
                    LacertMCP.Server.Session.NetworkPaths.IsUnc(failed!)
                        ? "Check that the file server is on and that this Windows user can open " + failed + " in File Explorer; if Lacerte's data is elsewhere, run `lacerte-mcp data-root --from-lacerte`."
                        : "Run `lacerte-mcp data-root` to see where Lacerte keeps its data, then `lacerte-mcp data-root --from-lacerte`.");
            }

            if (launcherEnv != null && anyUnc
                && !(launcherEnv.TryGetValue("LACERTE_ALLOW_UNC", out var allow) && allow == "1"))
            {
                return new ProbeResult(Name, ProbeStatus.Fail,
                    "the data root " + root + " is (or includes) a network path, but the Startup launcher does not set LACERTE_ALLOW_UNC=1, so the server refuses every client on the share",
                    "Run `lacerte-mcp data-root --set \"" + unc + "\"` (writes both settings and restarts the server).");
            }

            var scan = inputs.Scan(root);
            if (!scan.Found && !hasInstall && !inputs.LacerteInstalled) return null;
            var verdict = LacertMCP.Server.Session.LacerteDataPaths.Judge(unc, scan, year, inputs.Newest, inputs.DriveRemote);
            var status = verdict.Status switch
            {
                "ok" => ProbeStatus.Pass,
                "bad" => ProbeStatus.Fail,
                _ => ProbeStatus.Warn,
            };
            var detail = verdict.Summary;
            string? fix = status == ProbeStatus.Pass ? null : verdict.Fix;
            var mappedPart = parts.Where((p, i) => !LacertMCP.Server.Session.NetworkPaths.IsUnc(p) && LacertMCP.Server.Session.NetworkPaths.IsUnc(uncParts[i])).FirstOrDefault();
            if (status == ProbeStatus.Pass && mappedPart != null)
            {
                status = ProbeStatus.Warn;
                detail += " The data root is stored as the mapped drive " + mappedPart.Substring(0, 2) + ", which may not be connected when the server starts at logon.";
                fix = "Run `lacerte-mcp data-root --set \"" + unc + "\"` to store the network path.";
            }
            return new ProbeResult(Name, status, detail, fix);
        }

        /// <summary>What <see cref="ProbeLacerteDataPath"/> reads from this PC (fakes in tests).</summary>
        public sealed class LacerteMCPDataPathInputs
        {
            public Func<string?, LacertMCP.Server.Session.LacerteDataPathScan> Scan { get; set; } = r => LacertMCP.Server.Session.LacerteDataPaths.ScanThisPc(r);
            public Func<char, string?> DriveRemote { get; set; } = LacertMCP.Server.Session.NetworkPaths.DriveRemote;
            public Func<string, (bool Ok, string? Error)> Reach { get; set; } = p => LacertMCP.Server.Session.LacerteDataPaths.Reach(p, TimeSpan.FromSeconds(10));
            public Func<string, (DateTime? NewestUtc, string? Error)> Newest { get; set; } = p => LacertMCP.Server.Session.LacerteDataPaths.FolderNewest(p, TimeSpan.FromSeconds(10));
            public bool LacerteInstalled { get; set; } = Directory.Exists(LacertMCP.Server.Session.LacerteDataPaths.ProgramRoot);
        }

        internal static ProbeResult? ProbeLacerteDataPath(int? year)
        {
            try
            {
                var installJson = CliTaxYear.InstallJsonPath();
                var root = DataRootCommand.CurrentRoot(installJson, Environment.GetEnvironmentVariable, out var source);
                var launcher = LacertMCP.Server.Startup.LauncherPatch.DefaultLauncherPath();
                Dictionary<string, string>? launcherEnv = null;
                if (File.Exists(launcher))
                {
                    launcherEnv = LacertMCP.Server.Startup.LauncherPatch.EnvValues(File.ReadAllText(launcher));
                    // The server gets its root from the launcher; say so when install.json disagrees.
                    if (launcherEnv.TryGetValue(LacertMCP.Server.Session.TaxYearDefault.DataRootEnvVar, out var fromLauncher)
                        && !string.IsNullOrWhiteSpace(fromLauncher)
                        && !string.Equals(fromLauncher.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    {
                        source = "the Startup launcher; install.json says " + root;
                        root = fromLauncher;
                    }
                }
                return ProbeLacerteDataPath(root, source, File.Exists(installJson), launcherEnv, new LacerteMCPDataPathInputs(), year);
            }
            catch (Exception ex)
            {
                return new ProbeResult("Lacerte data path", ProbeStatus.Warn, "could not be checked: " + ex.Message);
            }
        }

        /// <summary>
        /// Round 7 — "Lacerte open on this PC". The v0.2.16 run found that with
        /// Lacerte open, reads of the data folder on the file server waited until
        /// Lacerte closed. When Lacerte runs here, a one-row read of the
        /// Individual folder Lacerte uses (15 s at most) says whether reads work
        /// right now.
        /// </summary>
        private static IEnumerable<ProbeResult> ProbeLacerteOpenAndCliSignIn(int? year)
        {
            var rows = new List<ProbeResult>();
            try
            {
                var running = LacertMCP.Server.Session.LacerteProcesses.Running();
                string? folder = null;
                if (year != null)
                {
                    var root = ConfiguredDataRoot(out _) ?? Environment.GetEnvironmentVariable("LACERTE_DATA_ROOT");
                    folder = LacertMCP.Server.Session.LacerteDataPaths.ScanThisPc(root).InUse(year.Value, 'I')?.Folder;
                }
                // One read, shared by both rows (run on first use).
                LockCheckCommand.ReadProbe? done = null;
                Func<LockCheckCommand.ReadProbe>? read = folder == null || year == null
                    ? null
                    : () => done ??= LockCheckCommand.OneRowRead(folder, 'I', year.Value, TimeSpan.FromSeconds(LacerteOpenReadSeconds));
                rows.Add(LacerteOpenRow(running, folder, read));
                rows.Add(CliSignInRow(folder, read,
                    () => LacertMCP.Server.Odbc.CliSignInState.Read(LacertMCP.Server.Odbc.CliSignInState.DefaultPath()),
                    LacertMCP.Server.Odbc.SignInWindows.IntuitSignInWindows, DateTime.UtcNow));
            }
            catch (Exception ex)
            {
                rows.Add(new ProbeResult(LacerteOpenRowName, ProbeStatus.Warn, "could not be checked: " + ex.Message));
            }
            return rows;
        }

        /// <summary>Round 25 — the field dictionary: does it load, is it encrypted, is there a copy that survives this PC.</summary>
        internal static ProbeResult ProbeFieldDictionary(DictionaryCommand.Place place)
        {
            const string name = "Field dictionary";
            try
            {
                var h = LacertMCP.Server.Schema.FieldDictionaryHealth.Check(place.Dictionary().Dir, place.InstallRoot(), place.AppDataDir);
                return new ProbeResult(name, h.Status == "ok" ? ProbeStatus.Pass : h.Status == "warn" ? ProbeStatus.Warn : ProbeStatus.Fail, h.Summary, h.Fix);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return new ProbeResult(name, ProbeStatus.Warn, "could not be checked: " + ex.Message);
            }
        }

        /// <summary>
        /// Round 13 — "CLI sign-in (lacerte-mcp)": on the office PC the control page said
        /// "Signed in" while lacerte-mcp's own reads needed `lacerte-mcp login`. With a
        /// data folder to read, a one-row read under the sign-in watch decides (a sign-in
        /// window it causes is closed); without one, the last recorded outcome is shown.
        /// </summary>
        internal static ProbeResult CliSignInRow(string? folder, Func<LockCheckCommand.ReadProbe>? read,
            Func<LacertMCP.Server.Odbc.CliSignInState.Entry?> recorded,
            Func<IReadOnlyList<LacertMCP.Server.Odbc.SignInWindows.WindowInfo>> openNow, DateTime nowUtc)
        {
            const string Name = LacertMCP.Server.Odbc.CliSignInState.RowName;
            const string Login = "In a normal PowerShell window on this PC run `lacerte-mcp login` and finish the Intuit window (since v0.2.26 it checks with a read, brings Intuit's Sign In window to the front and waits while you finish it), then run doctor again.";
            if (folder != null && read != null)
            {
                var r = read();
                var secs = r.Seconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
                if (r.Answered) return new ProbeResult(Name, ProbeStatus.Pass, "signed in: a one-row read of " + folder + " answered in " + secs + " s");
                if (r.NotSignedIn != null)
                {
                    return new ProbeResult(Name, ProbeStatus.Warn,
                        "not signed in: " + r.NotSignedIn + " The server's sign-in does not carry over to lacerte-mcp commands (detail-restore, map-diff snapshot, lock-check), and neither does signing in inside Lacerte: run `lacerte-mcp login`.",
                        Login);
                }
                if (r.Error != null) return new ProbeResult(Name, ProbeStatus.Warn, "unknown: the one-row read of " + folder + " failed: " + r.Error);
                return new ProbeResult(Name, ProbeStatus.Warn,
                    "unknown: the one-row read of " + folder + " got no answer in " + LacerteOpenReadSeconds + " s and no sign-in window opened (see \"" + LacerteOpenRowName + "\").");
            }
            var (status, summary, fix) = LacertMCP.Server.Odbc.CliSignInState.Describe(recorded(), nowUtc, openNow());
            return new ProbeResult(Name, status == "ok" ? ProbeStatus.Pass : ProbeStatus.Warn,
                "no data folder to try a read on; " + summary, fix);
        }

        internal const string LacerteOpenRowName = "Lacerte open on this PC";
        internal const int LacerteOpenReadSeconds = 15;

        internal static ProbeResult LacerteOpenRow(IReadOnlyList<string> running, string? folder, Func<LockCheckCommand.ReadProbe>? read)
        {
            if (running.Count == 0) return new ProbeResult(LacerteOpenRowName, ProbeStatus.Pass, "no");
            var who = "yes (" + string.Join(", ", running) + ")";
            if (folder == null || read == null)
            {
                return new ProbeResult(LacerteOpenRowName, ProbeStatus.Pass, who + "; no Individual data folder found in Lacerte's settings to try a read on");
            }
            var r = read();
            var secs = r.Seconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
            if (r.Answered)
            {
                return new ProbeResult(LacerteOpenRowName, ProbeStatus.Pass, who + "; a one-row read of " + folder + " answered in " + secs + " s");
            }
            if (r.NotSignedIn != null)
            {
                return new ProbeResult(LacerteOpenRowName, ProbeStatus.Pass,
                    who + "; whether Lacerte holds the data file is unknown: the one-row read stopped on a sign-in (see \"" +
                    LacertMCP.Server.Odbc.CliSignInState.RowName + "\")");
            }
            if (r.Error != null)
            {
                return new ProbeResult(LacerteOpenRowName, ProbeStatus.Warn, who + "; a one-row read of " + folder + " failed: " + r.Error);
            }
            return new ProbeResult(LacerteOpenRowName, ProbeStatus.Warn,
                who + "; a one-row read of " + folder + " got no answer in " + LacerteOpenReadSeconds + " s: Lacerte is holding the data file. " +
                "Reads of that folder wait until Lacerte lets go of it (the MCP answers 9207 DataHeldByLacerte after 15 s instead of waiting).",
                "Reads work again once Lacerte lets go of the file, at the latest when Lacerte closes on this PC. To find which state holds it, run " +
                "`lacerte-mcp lock-check` with Lacerte closed, at the client list, with a client open and just after a save. Never delete or edit Lacerte's files.");
        }

        /// <summary>
        /// Round 5 — "Endpoint access": how the HTTP MCP endpoint decides who may
        /// call it. There is no key or token: a tailnet device is identified by
        /// Tailscale (its node identity, which Tailscale authenticates) and needs a
        /// grant on the control page; the default is none (403). Loopback callers
        /// on this PC get write access.
        /// </summary>
        public static ProbeResult ProbeEndpointAccess(IReadOnlyList<LacertMCP.Server.Web.DeviceGrant> grants, int port)
        {
            const string Name = "Endpoint access";
            var granted = grants.Where(g => g.Parsed != LacertMCP.Server.Web.AccessLevel.None).ToList();
            var write = granted.Where(g => g.Parsed == LacertMCP.Server.Web.AccessLevel.Write).Select(g => string.IsNullOrWhiteSpace(g.Name) ? g.StableId : g.Name).ToList();
            var read = granted.Where(g => g.Parsed != LacertMCP.Server.Web.AccessLevel.Write).Select(g => string.IsNullOrWhiteSpace(g.Name) ? g.StableId : g.Name).ToList();
            var who = granted.Count == 0
                ? "no tailnet device has been granted access yet"
                : (write.Count > 0 ? "write: " + string.Join(", ", write) : string.Empty)
                  + (write.Count > 0 && read.Count > 0 ? "; " : string.Empty)
                  + (read.Count > 0 ? "read: " + string.Join(", ", read) : string.Empty);
            var detail = "no API key or token; a tailnet device must be granted access on the control page (identified by Tailscale; ungranted devices get 403); this PC itself has write access; " + who;
            var fix = "Also limit port " + port + " in the Tailscale ACL to the AI server's device (README: \"Tailscale ACL\").";
            return granted.Count > 2
                ? new ProbeResult(Name, ProbeStatus.Warn, detail + " (" + granted.Count + " devices)", "Remove grants that aren't needed (control page, Devices). " + fix)
                : new ProbeResult(Name, ProbeStatus.Pass, detail + ". " + fix);
        }

        private static ProbeResult? ProbeEndpointAccess()
        {
            try
            {
                var installJson = CliTaxYear.InstallJsonPath();
                if (!File.Exists(installJson)) return null; // no always-on HTTP server on this PC
                int port = LacertMCP.Cli.Update.LauncherService.DefaultPort;
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(installJson));
                    if (doc.RootElement.TryGetProperty("port", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.Number) port = p.GetInt32();
                }
                catch (Exception) { /* default port */ }
                return ProbeEndpointAccess(new LacertMCP.Server.Web.DeviceAccess().All, port);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static ProbeResult? ProbeStartupLauncher()
        {
            try
            {
                var installJson = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "install.json"));
                var serverDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "server"));
                return ProbeStartupLauncher(installJson, LacertMCP.Server.Startup.LauncherPatch.DefaultLauncherPath(), serverDir,
                    () => LacertMCP.Server.Startup.LauncherPatch.ReadStatus(LacertMCP.Server.Startup.LauncherPatch.DefaultStatusPath));
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static ProbeResult? ProbeAlwaysOnServer()
        {
            try
            {
                var installJson = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "install.json"));
                var launcher = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "LacertMCP.vbs");
                return ProbeAlwaysOnServerAnswer(installJson, launcher, port => Update.ServerHealth.Get(port),
                    () => LacertMCP.Server.Web.StartupFailure.Read(LacertMCP.Server.Web.StartupFailure.DefaultPath));
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Can a program on this PC load Lacerte's client-data component (the one
        /// the ODBC driver creates for every read)? Right after the Lacerte SDK is
        /// installed it cannot, until Windows is restarted; every read then fails
        /// after minutes with a driver error that looked like a missing table.
        /// Null when no such component is registered (nothing to check). The
        /// always-on server runs the same check on itself: see its row above.
        /// </summary>
        public static ProbeResult? ProbeDataAccess(LacertMCP.Server.Bridge.DataAccessProbe.Result r)
        {
            const string Name = "Lacerte data access";
            if (r == null || !r.Checked) return null;
            if (r.Ok) return new ProbeResult(Name, ProbeStatus.Pass, r.ProgId + " loads");
            return r.MissingModule
                ? new ProbeResult(Name, ProbeStatus.Fail,
                    r.ProgId + " can't load: a DLL it needs was not found (" + r.Error + ")",
                    LacertMCP.Server.Bridge.DataAccessProbe.RestartFix)
                : new ProbeResult(Name, ProbeStatus.Warn,
                    r.ProgId + " could not be created: " + r.Error,
                    "If reads fail, restart Windows and run `lacerte-mcp doctor` again; if they still fail, re-run the 64-bit Lacerte SDK installer.");
        }

        /// <summary>
        /// P15-031: Mirror the resolution logic in LacerteSessionManager.cs:131-135 so
        /// the doctor probe shows the operator which mode the server WOULD start in.
        /// Always Pass (informational) unless the env vars are in a conflicting state
        /// (both set, or LIVE=1 off-Windows) — those get Warn.
        /// </summary>
        private static ProbeResult ProbeOperatingMode(bool onWindows)
        {
            var sim = Environment.GetEnvironmentVariable("LACERTE_SIMULATION") == "1";
            var live = Environment.GetEnvironmentVariable("LACERTE_LIVE") == "1";
            // Mirrors LacerteSessionManager: Live only when (!sim && live && onWindows).
            var resolved = (!sim && live && onWindows) ? "Live" : "Simulation";

            // Warn cases.
            if (sim && live)
            {
                return new ProbeResult("Operating mode",
                    ProbeStatus.Warn,
                    $"resolved: {resolved} — BOTH LACERTE_LIVE=1 AND LACERTE_SIMULATION=1 set; simulation wins silently. Clear one to make intent explicit.");
            }
            if (live && !onWindows)
            {
                return new ProbeResult("Operating mode",
                    ProbeStatus.Warn,
                    $"resolved: {resolved} — LACERTE_LIVE=1 but not on Windows; falling back to Simulation.");
            }
            // Normal cases.
            string detail = resolved switch
            {
                "Live" => "resolved: Live (LACERTE_LIVE=1 on Windows)",
                _ when !onWindows => $"resolved: Simulation (off-Windows default; platform={Environment.OSVersion.Platform})",
                _ when sim => "resolved: Simulation (LACERTE_SIMULATION=1)",
                _ => "resolved: Simulation for this console (default; set LACERTE_LIVE=1 on Windows to enable Live). An always-on server takes its mode from install.json, not from this console.",
            };
            return new ProbeResult("Operating mode", ProbeStatus.Pass, detail);
        }

        /// <summary>
        /// P15-031: env-presence + directory-exists pair. Yields ONE probe when the env
        /// var is unset (Warn) or TWO probes (presence Pass + directory-exists Pass/Fail)
        /// when set, so the operator can see both layers in the table.
        ///
        /// <para>
        /// P16-023: per-env-var <paramref name="unsetDetail"/> + <paramref name="unsetRemediation"/>
        /// so the DATA_PATH and DATA_ROOT warns can carry distinct guidance (the prior
        /// copy-pasted message told operators DATA_ROOT was settable via
        /// <c>lacerte_set_context</c>, which is false). When <paramref name="downgradeUnsetToPass"/>
        /// is true, the unset state is reported as <see cref="ProbeStatus.Pass"/> instead
        /// of <see cref="ProbeStatus.Warn"/> — used for DATA_PATH when DATA_ROOT is wired
        /// (discovery already covers the gap, so the unset warn is a false positive).
        /// </para>
        /// </summary>
        /// <summary>
        /// Round 6 — the data root the always-on server is started with: the
        /// Startup launcher's <c>LACERTE_DATA_ROOT</c>, else install.json's
        /// <c>dataRoot</c>; null when neither sets it.
        /// </summary>
        /// <summary>Round 7 — <see cref="ConfiguredDataRoot"/> for other commands (lock-check).</summary>
        internal static string? ConfiguredDataRootForCli(out string source) => ConfiguredDataRoot(out source);

        private static string? ConfiguredDataRoot(out string source)
        {
            try
            {
                var launcher = LacertMCP.Server.Startup.LauncherPatch.DefaultLauncherPath();
                if (!string.IsNullOrEmpty(launcher) && File.Exists(launcher))
                {
                    var env = LacertMCP.Server.Startup.LauncherPatch.EnvValues(File.ReadAllText(launcher));
                    if (env.TryGetValue(LacertMCP.Server.Session.TaxYearDefault.DataRootEnvVar, out var fromLauncher) && !string.IsNullOrWhiteSpace(fromLauncher))
                    {
                        source = "the Startup launcher, which starts the always-on server";
                        return fromLauncher;
                    }
                }
                CliTaxYear.ReadInstallJson(CliTaxYear.InstallJsonPath(), out _, out var fromInstall);
                if (!string.IsNullOrWhiteSpace(fromInstall))
                {
                    source = "install.json";
                    return fromInstall;
                }
            }
            catch (Exception)
            {
                // Unreadable: treated as not set.
            }
            source = string.Empty;
            return null;
        }

        /// <summary>
        /// Round 6 — "LACERTE_DATA_ROOT" rows: the value and where it comes from,
        /// then whether each folder in it (`;`-separated) can be opened.
        /// </summary>
        private static IEnumerable<ProbeResult> ProbeDataRootSetting(string? value, string source)
        {
            const string Name = "LACERTE_DATA_ROOT env";
            if (string.IsNullOrWhiteSpace(value))
            {
                yield return new ProbeResult(Name, ProbeStatus.Warn,
                    "not set; `lacerte_list_datapaths` will fall back to C:\\Lacerte",
                    "Run `lacerte-mcp data-root --from-lacerte` on the Lacerte PC (writes install.json and the Startup launcher), or set LACERTE_DATA_ROOT in the MCP client config. NOTE: this is NOT settable via lacerte_set_context — that tool only writes the current per-session DATA_PATH.");
                yield break;
            }
            yield return new ProbeResult(Name, ProbeStatus.Pass, value + " (from " + source + ")");
            foreach (var root in LacertMCP.Server.Session.DataRoots.Split(value))
            {
                ProbeResult dirResult;
                try
                {
                    var (ok, error) = LacertMCP.Server.Session.LacerteDataPaths.Reach(root, TimeSpan.FromSeconds(10));
                    dirResult = ok
                        ? new ProbeResult("LACERTE_DATA_ROOT directory", ProbeStatus.Pass, root + " opens")
                        : new ProbeResult("LACERTE_DATA_ROOT directory", ProbeStatus.Fail, root + " can't be opened: " + error,
                            "Check the folder exists and this Windows user can open it (for a file server: that it is on). `lacerte-mcp data-root` shows where Lacerte keeps its data.");
                }
                catch (Exception ex)
                {
                    dirResult = new ProbeResult("LACERTE_DATA_ROOT directory", ProbeStatus.Fail, root + ": probe threw: " + ex.Message,
                        "Verify the path is accessible and the user has read permission.");
                }
                yield return dirResult;
            }
        }

        private static IEnumerable<ProbeResult> ProbeDataPathEnv(
            string envVar,
            string? val,
            string unsetDetail,
            string? unsetRemediation,
            bool downgradeUnsetToPass)
        {
            if (string.IsNullOrEmpty(val))
            {
                yield return new ProbeResult($"{envVar} env",
                    downgradeUnsetToPass ? ProbeStatus.Pass : ProbeStatus.Warn,
                    unsetDetail,
                    unsetRemediation);
                yield break;
            }

            yield return new ProbeResult($"{envVar} env",
                ProbeStatus.Pass,
                val!);

            // Compute the directory probe in a try/catch (C# disallows yield inside
            // try-with-catch — so build the result first, then yield it).
            ProbeResult dirResult;
            try
            {
                if (Directory.Exists(val))
                {
                    dirResult = new ProbeResult($"{envVar} directory",
                        ProbeStatus.Pass,
                        "exists on disk");
                }
                else
                {
                    dirResult = new ProbeResult($"{envVar} directory",
                        ProbeStatus.Fail,
                        $"path does not exist on disk: {val}",
                        $"Correct the {envVar} env var, or run `lacerte_set_context` with a valid path.");
                }
            }
            catch (Exception ex)
            {
                dirResult = new ProbeResult($"{envVar} directory",
                    ProbeStatus.Fail,
                    "probe threw: " + ex.Message,
                    "Verify the path is accessible and the user has read permission.");
            }
            yield return dirResult;
        }

        /// <summary>
        /// P15-031 / P15-034: enumerate FieldAccessMap base shards + per-year overlays
        /// next to the running assembly. Without base shards every write returns Unknown
        /// access (the loader silently degrades to "no entry" — the operator deserves a
        /// direct signal).
        ///
        /// <para>
        /// The directory is resolved by <see cref="SchemaDirResolver"/> — the same tree
        /// <c>field-access set/list</c> edit: in the release layout the server's
        /// <c>..\server\Schema\FieldAccessMap</c> (what the MCP server actually reads),
        /// in a dev checkout the server's build output (what the dev server reads).
        /// Files are validated with the loader's own parse path (R7-40).
        /// </para>
        ///
        /// <para>
        /// Severity is <b>Warn</b> when there are no shards, every shard is empty, or only
        /// the shipped SDK-PDF baseline is present (most fields still 9012). A shard or
        /// overlay the loader cannot load is <b>Fail</b> (see <see cref="ProbeFieldAccessMapShardsAt"/>).
        /// The detail reports counts AND the resolved root path so an operator can paste
        /// it into a bug report.
        /// </para>
        /// </summary>
        private static ProbeResult ProbeFieldAccessMapShards()
        {
            try
            {
                return ProbeFieldAccessMapShardsAt(SchemaDirResolver.Resolve().Root);
            }
            catch (Exception ex)
            {
                return new ProbeResult("FieldAccessMap shards",
                    ProbeStatus.Fail,
                    "probe threw: " + ex.Message,
                    "Investigate the Schema/FieldAccessMap/ directory accessibility.");
            }
        }

        /// <summary>
        /// Pure, path-injectable shard probe (public for tests). Inspects
        /// <c>{root}/base/*.json</c> + <c>{root}/overlays/ty*-not-supported.json</c> —
        /// <paramref name="root"/> is the same <see cref="SchemaDirResolver"/>-resolved
        /// tree <c>field-access set/list</c> edit (in the release layout, the server's
        /// tree; in a dev checkout, the server's build output — see SchemaDirResolver).
        ///
        /// <para>Severity model (consistent with the rest of doctor: Fail = real defect,
        /// Warn = known/advisory gap):</para>
        /// <list type="bullet">
        ///   <item><description><b>Fail</b> — any base shard is not parseable JSON. The
        ///   loader silently degrades that module to "no entries", so every write to it
        ///   returns 9012 with no other signal.</description></item>
        ///   <item><description><b>Warn</b> — no shard files, OR every shard parses but
        ///   holds zero entries (the v1 shipped-empty state: every WriteField returns
        ///   9012 UnknownFieldAccess until populated).</description></item>
        ///   <item><description><b>Warn</b> — (R7) only the shipped SDK-PDF baseline
        ///   entries (source "sdk-pdf") are present; most fields still return 9012.</description></item>
        ///   <item><description><b>Pass</b> — at least one entry beyond the SDK-PDF baseline.</description></item>
        /// </list>
        /// </summary>
        public static ProbeResult ProbeFieldAccessMapShardsAt(string root)
        {
            const string Name = "FieldAccessMap shards";
            var baseDir = Path.Combine(root, "base");
            var overlayDir = Path.Combine(root, "overlays");

            var shardFiles = Directory.Exists(baseDir)
                ? Directory.GetFiles(baseDir, "*.json", SearchOption.TopDirectoryOnly)
                : new string[0];
            var overlays = Directory.Exists(overlayDir)
                ? Directory.GetFiles(overlayDir, "ty*-not-supported.json", SearchOption.TopDirectoryOnly).Length
                : 0;

            if (shardFiles.Length == 0)
            {
                return new ProbeResult(Name,
                    ProbeStatus.Warn,
                    $"0 module shards under {baseDir} (every WriteField returns 9012 UnknownFieldAccess until populated); overlays={overlays}",
                    null);
            }

            var malformed = new List<string>();
            var totalEntries = 0;
            // R7 — entries beyond the shipped SDK-PDF baseline (source != "sdk-pdf":
            // operator `field-access set`, dumper introspection, manual edits).
            var nonBaselineEntries = 0;
            // R7-40 — validate with the LOADER's own parse path
            // (FieldAccessMapLoader.ValidateShardFile / ValidateOverlayFile), so
            // doctor and the server agree by construction: wrong-typed fields,
            // null entries, bad / missing access, numeric enums — whatever the
            // loader accepts is OK here and whatever it drops is a Fail.
            foreach (var file in shardFiles.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var map = LacertMCP.Server.Schema.FieldAccessMapLoader.ValidateShardFile(file, out var err);
                if (map == null)
                {
                    malformed.Add($"base/{Path.GetFileName(file)} ({err})");
                    continue;
                }
                totalEntries += map.Count;
                foreach (var kv in map)
                {
                    if (!string.Equals(kv.Value.Source, "sdk-pdf", StringComparison.OrdinalIgnoreCase)) nonBaselineEntries++;
                }
            }
            var ignoredOverlays = new List<string>();
            if (Directory.Exists(overlayDir))
            {
                foreach (var file in Directory.GetFiles(overlayDir, "*.json", SearchOption.TopDirectoryOnly)
                             .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    var fname = Path.GetFileName(file);
                    if (!LacertMCP.Server.Schema.FieldAccessMapLoader.IsLoadedOverlayFileName(fname))
                    {
                        ignoredOverlays.Add(fname);
                        continue;
                    }
                    if (LacertMCP.Server.Schema.FieldAccessMapLoader.ValidateOverlayFile(file, out var oerr) == null)
                    {
                        malformed.Add($"overlays/{fname} ({oerr})");
                    }
                }
            }

            if (malformed.Count > 0)
            {
                return new ProbeResult(Name,
                    ProbeStatus.Fail,
                    $"{malformed.Count} file(s) under {root} cannot be loaded — the server ignores each such shard / overlay entirely (base shard → every field of that module is Unknown; overlay → that year's overrides are dropped): {string.Join("; ", malformed)}",
                    "Fix the reported entry (every entry needs a valid \"access\" value and correctly-typed fields) or restore the file from the release zip / git, then call lacerte_reload_schema on a running server.");
            }

            if (ignoredOverlays.Count > 0)
            {
                return new ProbeResult(Name,
                    ProbeStatus.Warn,
                    $"overlay file(s) the server never reads (only ty{{yy}}-not-supported.json is loaded): {string.Join(", ", ignoredOverlays)}",
                    "Rename the overlay to ty<yy>-not-supported.json (one file per tax year) or remove it.");
            }

            if (totalEntries == 0)
            {
                return new ProbeResult(Name,
                    ProbeStatus.Warn,
                    $"{shardFiles.Length} module shard(s) under {root} but all are empty (0 entries) — every WriteField returns 9012 UnknownFieldAccess until populated; overlays={overlays}",
                    null);
            }

            if (nonBaselineEntries == 0)
            {
                // R7 — only the documented SDK-PDF rows (a handful of globals +
                // structural ReadOnly rows) are present: ordinary fields such as
                // C1_15 still return 9012 UnknownFieldAccess. Green here would
                // mislead the operator.
                return new ProbeResult(Name,
                    ProbeStatus.Warn,
                    $"only the SDK-PDF baseline is present ({totalEntries} documented entries across {shardFiles.Length} module shard(s), {overlays} overlay(s) under {root}) — most fields still return 9012 UnknownFieldAccess until catalogued",
                    "Catalogue the fields you write with `lacerte-mcp field-access set --module <X> --table <N> --field <F> --access <...>` after confirming each on the Lacerte box (the FieldAccessDumper's --live introspection is not implemented yet), then call lacerte_reload_schema.");
            }

            return new ProbeResult(Name,
                ProbeStatus.Pass,
                $"{totalEntries} entr{(totalEntries == 1 ? "y" : "ies")} ({nonBaselineEntries} beyond the SDK-PDF baseline) across {shardFiles.Length} module shard(s), {overlays} overlay(s) under {root}");
        }

        /// <summary>
        /// P15-031: distinguish "no AppID persisted" from "AppID stored but the value
        /// is not a parseable GUID". The plain AppIdStore.Get() collapses both into
        /// null, which would mislead an operator who DID run register but hit a
        /// corruption — they'd see "not persisted" and re-mint, masking the bug.
        ///
        /// <para>
        /// R6-05: the P16-058 Win32NT-Live "register is a Phase 9 stub" branches are
        /// deleted per their own PHASE-9-CLEANUP note — <c>lacerte-mcp register</c>
        /// now actually runs <c>ITPRegistration.Register()</c> (via
        /// <c>Bridge/Registration.cs</c>), so the canonical Absent remediation is
        /// simply "run register" and the Ok branch is a plain Pass again.
        /// </para>
        /// </summary>
        private static ProbeResult ProbeAppId()
        {
            var diag = AppIdStore.GetDiagnostic(out var id, out var raw);

            switch (diag)
            {
                case AppIdStore.AppIdDiagnostic.Ok:
                    return new ProbeResult("AppID GUID",
                        ProbeStatus.Pass,
                        $"persisted ({AppIdStore.Mask(id)}) via {(AppIdStore.UsesCredentialManager ? "Credential Manager" : "file")}");
                case AppIdStore.AppIdDiagnostic.ParseFailed:
                    return new ProbeResult("AppID GUID",
                        ProbeStatus.Fail,
                        $"persisted value is not a valid GUID (length={raw?.Length ?? 0})",
                        "Run `lacerte-mcp unregister --confirm` followed by `lacerte-mcp register` to re-mint a fresh AppID.");
                case AppIdStore.AppIdDiagnostic.Absent:
                default:
                    return new ProbeResult("AppID GUID",
                        ProbeStatus.Fail,
                        "not persisted",
                        "Run `lacerte-mcp register` to mint and store one (the Intuit consent ceremony runs as part of it on Windows + Lacerte).");
            }
        }
    }
}
