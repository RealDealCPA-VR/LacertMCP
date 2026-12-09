using System;
using System.IO;

namespace LacertMCP.Server.Startup
{
    /// <summary>
    /// Moves the process out of a Windows folder at startup.
    ///
    /// <para>
    /// The Startup-folder launcher (and some MCP hosts) start the server with the
    /// working directory <c>C:\WINDOWS\system32</c>. Relative paths then land
    /// there: the wire log's default <c>./logs</c> resolved to
    /// <c>C:\WINDOWS\system32\logs</c> on the first real-data run, where the
    /// server cannot write. The install folder (the one holding
    /// <c>install.json</c>, normally <c>%LOCALAPPDATA%\LacertMCP</c>) is used
    /// instead, or the program's own folder when there is no install.
    /// </para>
    /// </summary>
    public static class WorkingDirectory
    {
        /// <summary>The directory to switch to, or null to stay where the process is.</summary>
        public static string? Choose(string? current, string? windowsDir, string baseDir)
        {
            if (string.IsNullOrEmpty(windowsDir) || string.IsNullOrEmpty(baseDir)) return null;
            if (!string.IsNullOrEmpty(current) && !IsUnder(current!, windowsDir!)) return null;
            string programDir;
            try { programDir = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
            catch (Exception) { return null; }
            var parent = Path.GetDirectoryName(programDir);
            var target = !string.IsNullOrEmpty(parent) && File.Exists(Path.Combine(parent!, "install.json")) ? parent! : programDir;
            return IsUnder(target, windowsDir!) ? null : target;
        }

        private static bool IsUnder(string path, string root)
        {
            try
            {
                var p = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                var r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                return p.StartsWith(r, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Applies <see cref="Choose"/> to this process. Never throws.</summary>
        public static void Fix()
        {
            try
            {
                string? current = null;
                try { current = Directory.GetCurrentDirectory(); } catch (Exception) { /* a deleted folder: move */ }
                var target = Choose(current, Environment.GetFolderPath(Environment.SpecialFolder.Windows), AppDomain.CurrentDomain.BaseDirectory);
                if (target != null && Directory.Exists(target)) Directory.SetCurrentDirectory(target);
            }
            catch (Exception)
            {
                // Staying put is no worse than before.
            }
        }
    }
}
