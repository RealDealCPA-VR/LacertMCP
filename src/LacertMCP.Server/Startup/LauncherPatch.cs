using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Globalization;
using System.Text.RegularExpressions;

namespace LacertMCP.Server.Startup
{
    /// <summary>
    /// Brings a Startup-folder launcher (<c>LacertMCP.vbs</c>) written by an older
    /// installer up to date without re-running the installer (which needs an
    /// Administrator console): the sign-in tax year
    /// (<c>LACERTE_DEFAULT_TAX_YEAR</c>) and a working directory (without one the
    /// server starts in <c>C:\WINDOWS\system32</c>). Only adds lines that are
    /// missing; a value someone set is never changed.
    ///
    /// <para>
    /// The updater and <c>lacerte-mcp setup</c> run it, but an update is run by
    /// the CLI already installed, so the updates up to v0.2.13 were run by CLIs
    /// that did not have it and the office PC's launcher stayed as it was. Since
    /// v0.2.14 the always-on server also patches its own launcher when it starts
    /// (<see cref="PatchOwnLauncher"/>), and records in
    /// <see cref="StatusFileName"/> why it could not, for <c>lacerte-mcp doctor</c>.
    /// </para>
    /// </summary>
    public static class LauncherPatch
    {
        public const string LauncherFileName = "LacertMCP.vbs";

        /// <summary>Written next to <c>startup-error.txt</c> when the server could not patch its launcher; removed once it could.</summary>
        public const string StatusFileName = "launcher-patch.txt";

        public const string ServerExeName = "LacertMCP.Server.exe";

        private static readonly Regex EnvLine = new Regex(@"^\s*env\(""(LACERTE_[A-Z_]+)""\)\s*=\s*""([^""]*)""\s*$", RegexOptions.Compiled);
        private static readonly Regex EnvObject = new Regex(@"^\s*Set\s+env\s*=\s*sh\.Environment\(", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex CurrentDir = new Regex(@"^\s*sh\.CurrentDirectory\s*=", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>The launcher's <c>env("LACERTE_…") = "…"</c> values.</summary>
        public static Dictionary<string, string> EnvValues(string text)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in SplitLines(text))
            {
                var m = EnvLine.Match(line);
                if (m.Success) values[m.Groups[1].Value] = m.Groups[2].Value;
            }
            return values;
        }

        /// <summary>
        /// Returns the launcher text with the missing lines added, and what was
        /// added in <paramref name="changes"/> (empty = nothing to do).
        /// </summary>
        /// <param name="taxYear">The newest installed Lacerte year, or null when none was found.</param>
        /// <param name="workingDir">The install folder (never a path with a double quote).</param>
        public static string Apply(string text, int? taxYear, string? workingDir, out List<string> changes)
        {
            changes = new List<string>();
            if (string.IsNullOrEmpty(text)) return text;
            var newline = text.Contains("\r\n") ? "\r\n" : "\n";
            var lines = SplitLines(text).ToList();
            var env = EnvValues(text);

            var lastEnv = lines.FindLastIndex(l => EnvLine.IsMatch(l));
            var envObject = lines.FindIndex(l => EnvObject.IsMatch(l));
            // Not a launcher this installer wrote: leave it alone.
            if (lastEnv < 0 || envObject < 0) return text;

            var simulation = env.TryGetValue("LACERTE_SIMULATION", out var sim) && sim == "1";
            if (taxYear.HasValue && !simulation && !env.ContainsKey("LACERTE_DEFAULT_TAX_YEAR"))
            {
                lines.Insert(lastEnv + 1, "env(\"LACERTE_DEFAULT_TAX_YEAR\") = \"" + taxYear.Value + "\"");
                changes.Add("sign-in tax year " + taxYear.Value + " (LACERTE_DEFAULT_TAX_YEAR)");
            }
            // Round 5: a network data root needs LACERTE_ALLOW_UNC=1, or every
            // lacerte_set_context under it is refused (installers before round 5
            // wrote a UNC root without it only when the root was typed as UNC).
            if (env.TryGetValue(Session.TaxYearDefault.DataRootEnvVar, out var root) && Session.DataRoots.AnyUnc(root)
                && !(env.TryGetValue(AllowUncEnvVar, out var allow) && allow == "1"))
            {
                lines.RemoveAll(l => IsEnvLine(l, AllowUncEnvVar)); // a "0" or a typo
                var rootLine = lines.FindIndex(l => IsEnvLine(l, Session.TaxYearDefault.DataRootEnvVar));
                lines.Insert(rootLine + 1, "env(\"" + AllowUncEnvVar + "\") = \"1\"");
                changes.Add("LACERTE_ALLOW_UNC=1 for the network data root " + root);
            }
            if (!string.IsNullOrEmpty(workingDir) && workingDir!.IndexOf('"') < 0 && !lines.Any(l => CurrentDir.IsMatch(l)))
            {
                lines.Insert(envObject + 1, "sh.CurrentDirectory = \"" + workingDir + "\"");
                changes.Add("working directory " + workingDir);
            }
            return changes.Count == 0 ? text : string.Join(newline, lines);
        }

        public const string AllowUncEnvVar = "LACERTE_ALLOW_UNC";

        private static bool IsEnvLine(string line, string name)
        {
            var m = EnvLine.Match(line);
            return m.Success && string.Equals(m.Groups[1].Value, name, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The launcher text with <c>LACERTE_DATA_ROOT</c> set to <paramref name="dataRoot"/>,
        /// and <c>LACERTE_ALLOW_UNC=1</c> present exactly when that root is a network
        /// (UNC) path. Returns <paramref name="text"/> unchanged (and no changes) for a
        /// launcher this installer did not write, or a root containing a double quote.
        /// </summary>
        public static string WithDataRoot(string text, string dataRoot, out List<string> changes)
        {
            changes = new List<string>();
            if (string.IsNullOrEmpty(text) || string.IsNullOrWhiteSpace(dataRoot) || dataRoot.IndexOf('"') >= 0) return text;
            var newline = text.Contains("\r\n") ? "\r\n" : "\n";
            var lines = SplitLines(text).ToList();
            var lastEnv = lines.FindLastIndex(l => EnvLine.IsMatch(l));
            if (lastEnv < 0 || lines.FindIndex(l => EnvObject.IsMatch(l)) < 0) return text;

            var env = EnvValues(text);
            var rootName = Session.TaxYearDefault.DataRootEnvVar;
            var rootLine = "env(\"" + rootName + "\") = \"" + dataRoot + "\"";
            var at = lines.FindIndex(l => IsEnvLine(l, rootName));
            if (at >= 0)
            {
                if (!string.Equals(env[rootName], dataRoot, StringComparison.Ordinal))
                {
                    lines[at] = rootLine;
                    changes.Add("data root " + dataRoot + " (was " + env[rootName] + ")");
                }
            }
            else
            {
                lines.Insert(lastEnv + 1, rootLine);
                at = lastEnv + 1;
                changes.Add("data root " + dataRoot);
            }

            var unc = Session.DataRoots.AnyUnc(dataRoot); // round 6: any of several roots
            var hasAllow = env.TryGetValue(AllowUncEnvVar, out var allow) && allow == "1";
            if (unc && !hasAllow)
            {
                lines.RemoveAll(l => IsEnvLine(l, AllowUncEnvVar));
                at = lines.FindIndex(l => IsEnvLine(l, rootName));
                lines.Insert(at + 1, "env(\"" + AllowUncEnvVar + "\") = \"1\"");
                changes.Add("LACERTE_ALLOW_UNC=1 (network paths, only under the data root)");
            }
            else if (!unc && env.ContainsKey(AllowUncEnvVar))
            {
                lines.RemoveAll(l => IsEnvLine(l, AllowUncEnvVar));
                changes.Add("removed LACERTE_ALLOW_UNC (no data root is a network path)");
            }
            return changes.Count == 0 ? text : string.Join(newline, lines);
        }

        /// <summary>
        /// Patches the launcher file in place (UTF-16, as the installer writes it).
        /// Returns what was added; never throws (a launcher that can't be read or
        /// written is left as it is and the reason is returned in <paramref name="error"/>).
        /// </summary>
        public static List<string> ApplyToFile(string launcherPath, int? taxYear, string? workingDir, out string? error)
        {
            error = null;
            try
            {
                var text = File.ReadAllText(launcherPath); // detects the BOM
                var patched = Apply(text, taxYear, workingDir, out var changes);
                if (changes.Count > 0) File.WriteAllText(launcherPath, patched, Encoding.Unicode);
                return changes;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return new List<string>();
            }
        }

        /// <summary>Where the server records why it could not patch its launcher (<c>%APPDATA%\lacerte-mcp</c> unless overridden).</summary>
        public static string DefaultStatusPath => Path.Combine(Web.WebPaths.DataDir, StatusFileName);

        /// <summary>
        /// Program.cs, HTTP mode: patch this server's own launcher on a background
        /// thread (it reads the data root's folders) and say what happened on
        /// stderr. Windows only. Never throws.
        /// </summary>
        public static void PatchOwnLauncherInBackground(TextWriter log)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var serverDir = AppDomain.CurrentDomain.BaseDirectory;
                    var outcome = PatchOwnLauncher(DefaultLauncherPath(), Path.Combine(serverDir, ServerExeName),
                        InstallRootFor(serverDir), DefaultStatusPath, DateTime.UtcNow, Diagnostics.BuildInfo.Version);
                    if (outcome.Added.Count > 0)
                    {
                        log.WriteLine("[startup] Startup launcher: added " + string.Join("; ", outcome.Added) + " (used from the next Windows sign-in).");
                    }
                    else if (outcome.Error != null)
                    {
                        log.WriteLine("[startup] Startup launcher: " + outcome.Error + " (recorded in " + DefaultStatusPath + ").");
                    }
                }
                catch (Exception)
                {
                    // Never a reason for the server not to start.
                }
            });
        }

        /// <summary>The Startup-folder launcher for this Windows user.</summary>
        public static string DefaultLauncherPath()
            => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), LauncherFileName);

        /// <summary>Does this launcher start the server at <paramref name="serverExePath"/>?</summary>
        public static bool Launches(string text, string serverExePath)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(serverExePath)) return false;
            string full;
            try { full = Path.GetFullPath(serverExePath); }
            catch (Exception) { return false; }
            return text.IndexOf(full, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>The newest Lacerte year installed under the launcher's own data root, or null.</summary>
        public static int? NewestInstalledYear(string text)
        {
            try
            {
                EnvValues(text).TryGetValue(Session.TaxYearDefault.DataRootEnvVar, out var dataRoot);
                var installed = Session.TaxYearDefault.InstalledYearsFor(dataRoot);
                return installed.Count > 0 ? installed[0] : (int?)null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>What a current installer would add to this launcher (empty = up to date).</summary>
        public static List<string> MissingLines(string text, string? workingDir)
        {
            Apply(text, NewestInstalledYear(text), workingDir, out var changes);
            return changes;
        }

        /// <summary>The install folder for a server in <paramref name="serverDir"/>: its parent when that holds install.json, else null.</summary>
        public static string? InstallRootFor(string serverDir)
        {
            try
            {
                var parent = Path.GetDirectoryName(Path.GetFullPath(serverDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                return !string.IsNullOrEmpty(parent) && File.Exists(Path.Combine(parent!, "install.json")) ? parent : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>What <see cref="PatchOwnLauncher"/> did.</summary>
        public sealed class Outcome
        {
            /// <summary>Lines added (empty when there was nothing to add or they could not be written).</summary>
            public List<string> Added { get; } = new List<string>();
            /// <summary>Lines that are still missing because the launcher could not be written.</summary>
            public List<string> StillMissing { get; } = new List<string>();
            public string? Error { get; set; }
            /// <summary>Why nothing was looked at (no launcher, or it starts another copy of the server).</summary>
            public string? Skipped { get; set; }
        }

        /// <summary>
        /// The always-on server brings its own Startup launcher up to date: only a
        /// launcher that starts THIS server exe is touched. When it cannot be
        /// written, the reason and what is missing go to <paramref name="statusPath"/>;
        /// once it is up to date that file is removed. Never throws. The new lines
        /// take effect the next time the launcher starts (Windows sign-in); the
        /// running server already finds its year and working folder by itself.
        /// </summary>
        public static Outcome PatchOwnLauncher(string launcherPath, string serverExePath, string? installRoot, string? statusPath, DateTime utcNow, string build)
        {
            var outcome = new Outcome();
            try
            {
                if (string.IsNullOrEmpty(launcherPath) || !File.Exists(launcherPath))
                {
                    outcome.Skipped = "no Startup launcher";
                    return outcome;
                }
                string text;
                try
                {
                    text = File.ReadAllText(launcherPath);
                }
                catch (Exception ex)
                {
                    outcome.Error = "could not read it: " + ex.Message;
                    WriteStatus(statusPath, launcherPath, outcome, utcNow, build);
                    return outcome;
                }
                if (!Launches(text, serverExePath))
                {
                    outcome.Skipped = "the launcher starts another copy of the server";
                    return outcome;
                }
                var missing = MissingLines(text, installRoot);
                if (missing.Count == 0)
                {
                    DeleteStatus(statusPath);
                    return outcome;
                }
                var added = ApplyToFile(launcherPath, NewestInstalledYear(text), installRoot, out var error);
                if (error != null)
                {
                    outcome.Error = "could not write it: " + error;
                    outcome.StillMissing.AddRange(missing);
                    WriteStatus(statusPath, launcherPath, outcome, utcNow, build);
                    return outcome;
                }
                outcome.Added.AddRange(added);
                DeleteStatus(statusPath);
                return outcome;
            }
            catch (Exception ex)
            {
                outcome.Error = ex.GetType().Name + ": " + ex.Message;
                return outcome;
            }
        }

        /// <summary>The recorded reason the server could not patch its launcher, or null.</summary>
        public static string? ReadStatus(string? statusPath)
        {
            try
            {
                return !string.IsNullOrEmpty(statusPath) && File.Exists(statusPath) ? File.ReadAllText(statusPath) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void WriteStatus(string? statusPath, string launcherPath, Outcome outcome, DateTime utcNow, string build)
        {
            if (string.IsNullOrEmpty(statusPath)) return;
            try
            {
                var dir = Path.GetDirectoryName(statusPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir!);
                var text = "The server could not update its Startup launcher " + launcherPath + ": " + outcome.Error + "\n"
                    + (outcome.StillMissing.Count > 0 ? "Missing: " + string.Join("; ", outcome.StillMissing) + "\n" : string.Empty)
                    + "When: " + utcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "Z | Build: " + build + "\n";
                File.WriteAllText(statusPath, text, new UTF8Encoding(false));
            }
            catch (Exception)
            {
                // Best effort: the doctor row still shows what is missing.
            }
        }

        private static void DeleteStatus(string? statusPath)
        {
            try
            {
                if (!string.IsNullOrEmpty(statusPath) && File.Exists(statusPath)) File.Delete(statusPath);
            }
            catch (Exception)
            {
                // Best effort.
            }
        }

        private static IEnumerable<string> SplitLines(string text)
            => text.Replace("\r\n", "\n").Split('\n');
    }
}
