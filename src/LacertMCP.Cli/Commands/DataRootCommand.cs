using System;
using System.Collections.Generic;
using System.CommandLine;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using LacertMCP.Cli.Update;
using LacertMCP.Server.Session;

namespace LacertMCP.Cli.Commands
{
    /// <summary>
    /// <c>lacerte-mcp data-root</c> (round 5)
    ///
    /// <para>
    /// Shows the always-on server's data root next to the data folders Lacerte's
    /// own configuration names (its option files on this PC), and whether they
    /// agree. <c>--from-lacerte</c> or <c>--set &lt;folder&gt;</c> changes the data
    /// root: stored as a network (UNC) path when the folder is on a mapped drive,
    /// with <c>LACERTE_ALLOW_UNC=1</c> for a network root, in install.json and the
    /// Startup launcher; then the server is restarted so it takes effect. Run it in
    /// a normal (not Administrator) PowerShell as the Windows user who uses Lacerte.
    /// </para>
    ///
    /// <para>
    /// <c>--lacerte-root</c> and <c>--to-unc &lt;path&gt;</c> print one line for
    /// <c>install-http.ps1</c>. The MCP never writes Lacerte's files.
    /// </para>
    /// </summary>
    public static class DataRootCommand
    {
        public sealed class Deps
        {
            public Func<string?, LacerteDataPathScan> Scan { get; set; } = root => LacerteDataPaths.ScanThisPc(root);
            public Func<char, string?> DriveRemote { get; set; } = NetworkPaths.DriveRemote;
            public Func<string, (DateTime? NewestUtc, string? Error)> Newest { get; set; } = p => LacerteDataPaths.FolderNewest(p, TimeSpan.FromSeconds(10));
            public Func<string, (bool Ok, string? Error)> Reach { get; set; } = p => LacerteDataPaths.Reach(p, TimeSpan.FromSeconds(10));
            public Func<string, int> CountFolders { get; set; } = r => LacertMCP.Server.Tools.SessionTools.DiscoverDatapaths(r).Count;
            public Func<string, string?> Env { get; set; } = Environment.GetEnvironmentVariable;
            public Func<string, ServiceInfo?> FindService { get; set; } = serverDir => new LauncherService().Find(serverDir);
            public Action<ServiceInfo, string> StopService { get; set; } = (s, dir) => new LauncherService { StopReason = "lacerte-mcp data-root (a new data root)" }.Stop(s, dir);
            public Action<ServiceInfo> StartService { get; set; } = s => new LauncherService().Start(s);
            public Func<ServiceInfo, bool> WaitAnswering { get; set; } = s => new LauncherService().WaitHealthyAsync(s, TimeSpan.FromSeconds(60), CancellationToken.None).GetAwaiter().GetResult();
            public Func<int?> SignInYear { get; set; } = () =>
            {
                try { return CliTaxYear.Resolve(null).Year; }
                catch (Exception) { return null; }
            };
        }

        public static Command Build()
        {
            var cmd = new Command("data-root",
                "Show the server's data root and the data folders Lacerte's own settings name, and whether they agree. " +
                "--from-lacerte or --set <folder> changes the data root (network paths are stored as \\\\server\\share) and restarts the server.");
            var fromLacerteOpt = new Option<bool>("--from-lacerte", () => false,
                "Set the data root(s) to the folder(s) Lacerte keeps each return type's data in (the folders holding its {YY}TAX folders), then restart the server.");
            var setOpt = new Option<string?>("--set", () => null,
                "Set the data root to this folder (the one holding the {YY}TAX folders; several separated by ;), then restart the server.");
            var taxYearOpt = new Option<int?>("--tax-year", () => null,
                "Which year's Lacerte settings to use. Default: the sign-in tax year (`lacerte-mcp default-year`), else the newest year found.");
            var noRestartOpt = new Option<bool>("--no-restart", () => false,
                "Change the settings only; the server keeps its old data root until it next starts.");
            var lacerteRootOpt = new Option<bool>("--lacerte-root", () => false,
                "Print only the folder(s) Lacerte keeps its data in (`;`-separated when return types are in different places; \\\\server\\share for a mapped drive); exit 1 when it can't be told.");
            var toUncOpt = new Option<string?>("--to-unc", () => null,
                "Print this path with a mapped drive letter replaced by its \\\\server\\share.");
            var verboseOpt = new Option<bool>("--verbose", () => false, "Also list every Lacerte file read and every place a path was found.");
            foreach (var o in new Option[] { fromLacerteOpt, setOpt, taxYearOpt, noRestartOpt, lacerteRootOpt, toUncOpt, verboseOpt }) cmd.AddOption(o);
            cmd.SetHandler(context =>
            {
                var r = context.ParseResult;
                var options = new Options
                {
                    FromLacerte = r.GetValueForOption(fromLacerteOpt),
                    Set = r.GetValueForOption(setOpt),
                    TaxYear = r.GetValueForOption(taxYearOpt),
                    NoRestart = r.GetValueForOption(noRestartOpt),
                    LacerteRoot = r.GetValueForOption(lacerteRootOpt),
                    ToUnc = r.GetValueForOption(toUncOpt),
                    Verbose = r.GetValueForOption(verboseOpt),
                };
                var install = ReleaseInstaller.Detect(null, AppContext.BaseDirectory);
                context.ExitCode = Run(options, install, CliTaxYear.InstallJsonPath(), new Deps(), Console.Out, Console.Error);
            });
            return cmd;
        }

        public sealed class Options
        {
            public bool FromLacerte { get; set; }
            public string? Set { get; set; }
            public int? TaxYear { get; set; }
            public bool NoRestart { get; set; }
            public bool LacerteRoot { get; set; }
            public string? ToUnc { get; set; }
            public bool Verbose { get; set; }
        }

        public static int Run(Options o, InstallInfo install, string? installJsonPath, Deps deps, TextWriter stdout, TextWriter stderr)
        {
            if (o == null) throw new ArgumentNullException(nameof(o));
            if (deps == null) throw new ArgumentNullException(nameof(deps));

            if (!string.IsNullOrWhiteSpace(o.ToUnc))
            {
                // Round 6: a list of roots (`;`) converts each one.
                var parts = DataRoots.Split(o.ToUnc);
                stdout.WriteLine(parts.Count > 1
                    ? DataRoots.Join(parts.Select(p => NetworkPaths.Normalize(p, deps.DriveRemote)))
                    : NetworkPaths.Normalize(o.ToUnc!, deps.DriveRemote));
                return 0;
            }

            var current = CurrentRoot(installJsonPath, deps, out var currentSource);
            var year = o.TaxYear ?? deps.SignInYear();

            if (o.LacerteRoot)
            {
                var found = LacerteDataPaths.RootsFromLacerte(deps.Scan(current), year, deps.DriveRemote, out var reason);
                if (found == null || found.Count == 0)
                {
                    stderr.WriteLine(reason.Length > 0 ? reason : "Lacerte's settings name no data folder.");
                    return 1;
                }
                stdout.WriteLine(DataRoots.Join(found));
                return 0;
            }

            if (o.FromLacerte && !string.IsNullOrWhiteSpace(o.Set))
            {
                stderr.WriteLine("Use either --from-lacerte or --set, not both.");
                return 2;
            }

            if (o.FromLacerte)
            {
                var scan = deps.Scan(current);
                var found = LacerteDataPaths.RootsFromLacerte(scan, year, deps.DriveRemote, out var reason);
                if (found == null || found.Count == 0)
                {
                    stderr.WriteLine("Can't tell where Lacerte keeps its data: " + (reason.Length > 0 ? reason : "its settings name no data folder."));
                    stderr.WriteLine("Check Lacerte's data path for each return type (Settings > Options > Setup) and run `lacerte-mcp data-root --set <the folder(s) that hold the {YY}TAX folders, separated by ;>`.");
                    return 1;
                }
                var y = scan.BestYear(year)!.Value;
                var inUse = scan.InUse(y);
                if (found.Count == 1)
                {
                    stdout.WriteLine("Lacerte " + y + " keeps its data under " + found[0] + ".");
                }
                else
                {
                    // Round 6: Lacerte's Data Path is set per return type, so a firm can
                    // keep Individual on a file server and the rest on C:\. The server
                    // needs every one of those roots; lacerte_set_context then accepts
                    // only the folder Lacerte uses for each type and year.
                    stdout.WriteLine("Lacerte " + y + " keeps its return types in more than one place (each type's Data Path is its own setting):");
                    foreach (var root in found)
                    {
                        var types = inUse.Where(m => string.Equals(NetworkPaths.Normalize(m.Chosen.Root ?? string.Empty, deps.DriveRemote), root, StringComparison.OrdinalIgnoreCase))
                            .Select(m => LacerteDataPaths.ModuleName(m.Module)).ToList();
                        stdout.WriteLine("  " + root + ": " + string.Join(", ", types));
                    }
                    stdout.WriteLine("Setting the data roots to all of them. The server opens only the folder Lacerte uses for each return type and year; the copies of the same type in the other place are refused.");
                }
                return SetRoot(DataRoots.Join(found), current, install, installJsonPath, !o.NoRestart, deps, stdout, stderr);
            }

            if (!string.IsNullOrWhiteSpace(o.Set))
            {
                return SetRoot(o.Set!, current, install, installJsonPath, !o.NoRestart, deps, stdout, stderr);
            }

            return Show(current, currentSource, year, o.Verbose, deps, stdout);
        }

        /// <summary>The always-on server's data root: install.json, else LACERTE_DATA_ROOT in this console, else C:\Lacerte.</summary>
        public static string CurrentRoot(string? installJsonPath, Deps deps, out string source)
            => CurrentRoot(installJsonPath, deps.Env, out source);

        public static string CurrentRoot(string? installJsonPath, Func<string, string?> envLookup, out string source)
        {
            CliTaxYear.ReadInstallJson(installJsonPath, out _, out var installRoot);
            if (!string.IsNullOrWhiteSpace(installRoot))
            {
                source = "install.json, used by the always-on server";
                return installRoot!.Trim();
            }
            var env = envLookup(TaxYearDefault.DataRootEnvVar);
            if (!string.IsNullOrWhiteSpace(env))
            {
                source = "LACERTE_DATA_ROOT in this console";
                return env!.Trim();
            }
            source = "the default; nothing sets it";
            return TaxYearDefault.DefaultDataRoot;
        }

        private static int Show(string current, string source, int? year, bool verbose, Deps deps, TextWriter stdout)
        {
            var roots = DataRoots.Split(current);
            stdout.WriteLine("The MCP's " + (roots.Count > 1 ? "data roots" : "data root") + ": " + current + "  (" + source + ")");
            foreach (var root in roots)
            {
                var unc = NetworkPaths.Normalize(root, deps.DriveRemote);
                if (!string.Equals(unc, root, StringComparison.OrdinalIgnoreCase) && NetworkPaths.IsUnc(unc))
                {
                    var asUnc = DataRoots.Join(roots.Select(r => NetworkPaths.Normalize(r, deps.DriveRemote)));
                    stdout.WriteLine("  " + root.Substring(0, 2) + " is a mapped network drive; as a network path that is " + unc
                        + ". A drive letter may not be connected when the server starts at logon: `lacerte-mcp data-root --set \"" + asUnc + "\"` stores the network path.");
                }
            }

            var scan = deps.Scan(current);
            stdout.WriteLine();
            stdout.WriteLine("The folder Lacerte uses for each return type, from Lacerte's own settings on this PC:");
            if (!scan.Found)
            {
                stdout.WriteLine("  none found (looked in " + string.Join(", ", scan.LookedIn.Distinct(StringComparer.OrdinalIgnoreCase)) + ").");
            }
            foreach (var y in scan.Years)
            {
                foreach (var m in scan.InUse(y))
                {
                    stdout.WriteLine("  " + y + "  " + LacerteDataPaths.ModuleName(m.Module).PadRight(12) + " " + m.Folder);
                    stdout.WriteLine("        " + Origin(m.Chosen, verbose));
                    foreach (var c in m.Conflicts)
                    {
                        stdout.WriteLine("        ALSO " + c.Effective + "  " + Origin(c, verbose) + " (just as strong: two users' settings disagree)");
                    }
                    foreach (var other in m.Overridden.Where(x => verbose || !x.IsHistory))
                    {
                        stdout.WriteLine("        not used: " + other.Effective + "  " + Origin(other, verbose));
                    }
                }
                if (verbose)
                {
                    var historyOnly = scan.ForYear(y).Where(p => p.IsHistory && scan.InUse(y, p.Module) == null).ToList();
                    foreach (var h in historyOnly)
                    {
                        stdout.WriteLine("  " + y + "  " + LacerteDataPaths.ModuleName(h.Module).PadRight(12) + " (history only) " + h.Effective + "  " + Origin(h, true));
                    }
                }
            }
            if (verbose && scan.FilesRead.Count > 0)
            {
                stdout.WriteLine("  Files read: " + string.Join(", ", scan.FilesRead));
            }

            var verdict = LacerteDataPaths.Judge(current, scan, year, deps.Newest, deps.DriveRemote);
            stdout.WriteLine();
            var label = verdict.Status switch
            {
                "ok" => "OK",
                "warn" => "CHECK",
                "bad" => "WRONG FOLDER",
                _ => "NOT CHECKED",
            };
            stdout.WriteLine(label + ": " + verdict.Summary);
            if (verdict.Status != "ok" && !string.IsNullOrEmpty(verdict.Fix)) stdout.WriteLine("  -> " + verdict.Fix);
            stdout.WriteLine();
            stdout.WriteLine("Note: Lacerte's option-file layout is not documented by Intuit. A user's option file (OPT###) wins over OPMaster (defaults for new users); history lists never count. If the folders above are not the ones Lacerte shows under Settings > Options > Setup (Data Path, per return type), say so; `--verbose` lists the files read.");
            return verdict.Status == "bad" ? 1 : 0;
        }

        private static string Origin(ConfiguredDataPath p, bool verbose)
        {
            var written = !string.Equals(p.Configured, p.Effective, StringComparison.OrdinalIgnoreCase) ? "written as " + p.Configured + "; " : string.Empty;
            var sources = verbose ? string.Join("; ", p.Sources) : (p.Sources.Count > 0 ? p.Sources[0] : "?") + (p.Sources.Count > 1 ? " and " + (p.Sources.Count - 1) + " more" : string.Empty);
            return written + LacerteDataPaths.RankName(p.Rank) + ": " + sources;
        }

        private static int SetRoot(string target, string current, InstallInfo install, string? installJsonPath, bool restart,
            Deps deps, TextWriter stdout, TextWriter stderr)
        {
            // Round 6: one folder, or several separated by `;` (Lacerte keeps each
            // return type wherever its own Data Path setting says).
            var parts = DataRoots.Split(target);
            if (parts.Count == 0)
            {
                stderr.WriteLine("No folder given.");
                return 2;
            }
            var roots = new List<string>();
            foreach (var part in parts)
            {
                var one = NetworkPaths.Normalize(part, deps.DriveRemote);
                if (one.IndexOf('"') >= 0 || !(NetworkPaths.IsUnc(one) || (one.Length >= 3 && char.IsLetter(one[0]) && one[1] == ':' && one[2] == '\\')))
                {
                    stderr.WriteLine("Not a full folder path: " + part + " (give a drive path like D:\\Lacerte or a network path like \\\\server\\share\\Lacerte).");
                    return 2;
                }
                if (NetworkPaths.IsUnc(one) && !NetworkPaths.IsUnc(part))
                {
                    stdout.WriteLine(part + " is on a mapped network drive; storing the network path " + one + ".");
                }
                if (!roots.Any(r => string.Equals(r, one, StringComparison.OrdinalIgnoreCase))) roots.Add(one);
            }

            foreach (var one in roots)
            {
                var (ok, error) = deps.Reach(one);
                if (!ok)
                {
                    stderr.WriteLine("Can't open " + one + " from here: " + error + ". Nothing was changed.");
                    return 1;
                }
                int count;
                try { count = deps.CountFolders(one); }
                catch (Exception) { count = 0; }
                if (count == 0)
                {
                    stderr.WriteLine("No Lacerte data folders ({YY}TAX\\{Module}DATA) under " + one + ", so it is not a folder that holds Lacerte's year folders. Nothing was changed.");
                    return 1;
                }
            }
            var root = DataRoots.Join(roots);
            var unc = roots.Any(NetworkPaths.IsUnc);

            if (string.IsNullOrEmpty(installJsonPath) || !File.Exists(installJsonPath))
            {
                stderr.WriteLine("This PC has no always-on install (no " + (installJsonPath ?? "install.json") + "), so there is nothing to change here.");
                stderr.WriteLine("For an MCP host that starts the server itself, set LACERTE_DATA_ROOT=" + root
                    + (unc ? " and LACERTE_ALLOW_UNC=1" : string.Empty) + " in its config.");
                return 1;
            }

            try
            {
                WriteInstallJsonDataRoot(installJsonPath!, root);
                stdout.WriteLine("install.json: data root " + root + ".");
            }
            catch (Exception ex)
            {
                stderr.WriteLine("Couldn't update " + installJsonPath + ": " + ex.Message + ". Nothing was changed.");
                return 1;
            }

            ServiceInfo? service = null;
            try { service = install.Layout == InstallLayout.Release ? deps.FindService(install.ServerDir) : null; }
            catch (Exception) { service = null; }
            if (service == null)
            {
                stdout.WriteLine("No Startup launcher was found for this install, so only install.json changed. Re-run install-http.ps1 (as Administrator) to write the launcher.");
                return 0;
            }

            List<string> changes;
            try
            {
                var text = File.ReadAllText(service.LauncherPath);
                var patched = LacertMCP.Server.Startup.LauncherPatch.WithDataRoot(text, root, out changes);
                if (changes.Count > 0) File.WriteAllText(service.LauncherPath, patched, Encoding.Unicode);
            }
            catch (Exception ex)
            {
                stderr.WriteLine("Couldn't update the Startup launcher " + service.LauncherPath + ": " + ex.Message + ".");
                stderr.WriteLine("install.json has the new data root; re-run install-http.ps1 (as Administrator) to write the launcher.");
                return 1;
            }
            foreach (var c in changes) stdout.WriteLine("Startup launcher: " + c + ".");
            if (changes.Count == 0)
            {
                stdout.WriteLine("The Startup launcher already has this data root.");
                return 0;
            }

            if (!restart)
            {
                stdout.WriteLine("Not restarted (--no-restart): the server uses the new data root the next time it starts (at the next Windows sign-in, or `lacerte-mcp update`).");
                return 0;
            }

            // The launcher sets the server's environment once, when it starts, so the
            // launcher loop itself must restart, not just the server (as `update` does).
            stdout.WriteLine("Restarting the server so it uses the new data root.");
            try
            {
                deps.StopService(service, install.ServerDir);
                deps.StartService(service);
            }
            catch (Exception ex)
            {
                stderr.WriteLine("Couldn't restart the server: " + ex.Message);
                stderr.WriteLine("Sign out of Windows and back in (the Startup launcher starts it with the new data root), or run `lacerte-mcp doctor`.");
                return 1;
            }
            if (!deps.WaitAnswering(service))
            {
                stderr.WriteLine("The server did not answer on http://localhost:" + service.Port + "/healthz within 60 s. Run `lacerte-mcp doctor`.");
                return 1;
            }
            stdout.WriteLine("The server is running with the new data root. Run `lacerte-mcp setup` to check it is signed in and ready.");
            return 0;
        }

        /// <summary>Rewrites install.json's <c>dataRoot</c>, keeping every other setting (UTF-8 with BOM, as the installer reads it).</summary>
        public static void WriteInstallJsonDataRoot(string path, string dataRoot)
        {
            var text = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                var wrote = false;
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in doc.RootElement.EnumerateObject())
                    {
                        if (string.Equals(p.Name, "dataRoot", StringComparison.OrdinalIgnoreCase))
                        {
                            w.WriteString("dataRoot", dataRoot);
                            wrote = true;
                        }
                        else
                        {
                            p.WriteTo(w);
                        }
                    }
                }
                if (!wrote) w.WriteString("dataRoot", dataRoot);
                w.WriteEndObject();
            }
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, Encoding.UTF8.GetString(ms.ToArray()), new UTF8Encoding(true));
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
    }
}
