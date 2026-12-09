using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace LacertMCP.Cli.Update
{
    /// <summary>
    /// Brings a Startup-folder launcher (<c>LacertMCP.vbs</c>) written by an older
    /// installer up to date without re-running the installer (which needs an
    /// Administrator console): the sign-in tax year
    /// (<c>LACERTE_DEFAULT_TAX_YEAR</c>) and a working directory (without one the
    /// server starts in <c>C:\WINDOWS\system32</c>). Only adds lines that are
    /// missing; a value someone set is never changed.
    /// </summary>
    public static class LauncherPatch
    {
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
            if (!string.IsNullOrEmpty(workingDir) && workingDir!.IndexOf('"') < 0 && !lines.Any(l => CurrentDir.IsMatch(l)))
            {
                lines.Insert(envObject + 1, "sh.CurrentDirectory = \"" + workingDir + "\"");
                changes.Add("working directory " + workingDir);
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

        private static IEnumerable<string> SplitLines(string text)
            => text.Replace("\r\n", "\n").Split('\n');
    }
}
