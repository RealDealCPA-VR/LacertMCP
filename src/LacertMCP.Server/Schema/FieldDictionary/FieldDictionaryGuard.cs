using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace LacertMCP.Server.Schema
{
    /// <summary>
    /// Round 25 — encrypts the dictionary files an install holds in plain text.
    ///
    /// <para>
    /// A release ships plain files, and the update that brings this version is still run by the
    /// installed older lacerte-mcp, which only knows plain ones. So the server encrypts what it
    /// finds when it starts, in the account that will read it. It also covers the copies an
    /// update or the installer keeps in the install's <c>backups\</c>, and those
    /// <c>-Uninstall</c> saves: a plain copy beside an encrypted one protects nothing.
    /// </para>
    /// </summary>
    public static class FieldDictionaryGuard
    {
        /// <summary>
        /// Update backups newer than this are left alone for now: `lacerte-mcp update` puts one
        /// back when the new version doesn't answer, and the version it puts back may not read
        /// encrypted files. The running server encrypts them once they are older.
        /// </summary>
        public static readonly TimeSpan BackupGrace = TimeSpan.FromHours(1);

        public sealed class Report
        {
            public List<string> Encrypted { get; } = new List<string>();
            public List<string> Failed { get; } = new List<string>();
            /// <summary>When the update backups that had to wait (<see cref="BackupGrace"/>) can be encrypted; null when none waits.</summary>
            public DateTime? NextPassUtc { get; internal set; }
        }

        /// <summary>Encrypts every plain dictionary and review file in one folder.</summary>
        public static Report Protect(string dir, DictionaryProtection protection, Report? into = null)
        {
            var report = into ?? new Report();
            if (!Directory.Exists(dir)) return report;
            foreach (var path in FieldDictionaryStore.ModuleFiles(dir).Concat(FieldDictionaryStore.SideFiles(dir)).ToList())
            {
                try
                {
                    if (FieldDictionaryStore.ProtectFile(path, protection)) report.Encrypted.Add(path);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.Cryptography.CryptographicException)
                {
                    report.Failed.Add(path + ": " + ex.Message.Trim());
                }
            }
            return report;
        }

        /// <summary>
        /// The other folders of an install that hold copies of its dictionary: what the CLI and
        /// the dumper carry, the update backups, and what the installer set aside.
        /// </summary>
        /// <param name="installRoot">Holds <c>server\</c>, <c>cli\</c> and <c>backups\</c>.</param>
        /// <param name="appDataDir"><c>%APPDATA%\lacerte-mcp</c>, where <c>-Uninstall</c> saves the dictionary.</param>
        /// <param name="backupsBefore">Only update backups made before this moment (UTC); null for all.</param>
        public static IReadOnlyList<string> OtherCopies(string installRoot, string? appDataDir, DateTime? backupsBefore)
        {
            var dirs = new List<string>();
            void Tree(string root)
            {
                foreach (var part in new[] { "server", "cli", "dumper" }) dirs.Add(Path.Combine(root, part, "Schema", FieldDictionaryLoader.FolderName));
            }
            Tree(installRoot);
            var backups = Path.Combine(installRoot, "backups");
            if (Directory.Exists(backups))
            {
                foreach (var b in new DirectoryInfo(backups).EnumerateDirectories().OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
                {
                    if (b.Name.StartsWith("fielddictionary-", StringComparison.OrdinalIgnoreCase)) dirs.Add(b.FullName);
                    else if (!backupsBefore.HasValue || b.CreationTimeUtc < backupsBefore.Value) Tree(b.FullName);
                }
            }
            if (!string.IsNullOrEmpty(appDataDir) && Directory.Exists(appDataDir))
            {
                dirs.AddRange(Directory.EnumerateDirectories(appDataDir!, "fielddictionary-backup-*").OrderBy(d => d, StringComparer.OrdinalIgnoreCase));
            }
            return dirs.Where(Directory.Exists).ToList();
        }

        /// <summary>The plain dictionary and review files in these folders.</summary>
        public static IReadOnlyList<string> PlainFiles(IEnumerable<string> dirs)
        {
            var result = new List<string>();
            foreach (var dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    result.AddRange(FieldDictionaryStore.ModuleFiles(dir).Concat(FieldDictionaryStore.SideFiles(dir)).Where(f => !FieldDictionaryStore.IsProtected(f)));
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // A folder that can't be listed isn't one that is known to hold a plain copy.
                }
            }
            return result;
        }

        public static string AppDataDir()
            => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "lacerte-mcp");

        /// <summary>
        /// Encrypts the server's dictionary and an install's other copies. Nothing happens for a
        /// source checkout or a folder that isn't an install's or the operator's own.
        /// </summary>
        public static Report ProtectInstall(string dictionaryDir, string? installRoot, string? appDataDir, DateTime nowUtc)
        {
            var report = new Report();
            var protection = FieldDictionaryStore.ProtectionFor(dictionaryDir);
            if (protection == DictionaryProtection.None) return report;
            Protect(dictionaryDir, protection, report);
            if (installRoot != null)
            {
                foreach (var dir in OtherCopies(installRoot, appDataDir, nowUtc - BackupGrace)) Protect(dir, protection, report);
                report.NextPassUtc = WaitingUntil(Path.Combine(installRoot, "backups"), nowUtc);
            }
            return report;
        }

        private static DateTime? WaitingUntil(string backups, DateTime nowUtc)
        {
            if (!Directory.Exists(backups)) return null;
            DateTime? until = null;
            foreach (var b in new DirectoryInfo(backups).EnumerateDirectories())
            {
                if (b.Name.StartsWith("fielddictionary-", StringComparison.OrdinalIgnoreCase) || b.CreationTimeUtc < nowUtc - BackupGrace) continue;
                var parts = new[] { "server", "cli", "dumper" }.Select(p => Path.Combine(b.FullName, p, "Schema", FieldDictionaryLoader.FolderName));
                if (PlainFiles(parts.Where(Directory.Exists)).Count == 0) continue;
                var due = b.CreationTimeUtc + BackupGrace;
                if (until == null || due > until) until = due;
            }
            return until;
        }

        /// <summary>
        /// Runs <see cref="ProtectInstall"/> beside the server's start, and again when a new update
        /// backup may be encrypted: an always-on server can run for weeks before its next start.
        /// The loader reads plain and encrypted files alike meanwhile.
        /// </summary>
        public static void ProtectOwnInstallInBackground(TextWriter log)
        {
            new Thread(() =>
            {
                try
                {
                    var dir = FieldDictionaryLoader.GetRoot();
                    var parent = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
                    var installRoot = File.Exists(Path.Combine(parent, "install.json")) ? parent : FieldDictionaryLocation.InstallRootOf(dir);
                    RunPasses(now => ProtectInstall(dir, installRoot, AppDataDir(), now), () => DateTime.UtcNow, Thread.Sleep, log);
                }
                catch (Exception ex)
                {
                    log.WriteLine("[lacerte-mcp] WARNING: the field dictionary could not be encrypted: " + ex.Message);
                }
            }) { IsBackground = true, Name = "field-dictionary encryption" }.Start();
        }

        /// <summary>How soon a file that another program held is tried again.</summary>
        internal static readonly TimeSpan RetryBusyAfter = TimeSpan.FromMinutes(10);

        internal static void RunPasses(Func<DateTime, Report> pass, Func<DateTime> clock, Action<TimeSpan> wait, TextWriter log)
        {
            var said = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (true)
            {
                var report = pass(clock());
                if (report.Encrypted.Count > 0) log.WriteLine("[lacerte-mcp] Encrypted " + report.Encrypted.Count + " field-dictionary file(s) for this Windows account.");
                foreach (var f in report.Failed.Where(said.Add)) log.WriteLine("[lacerte-mcp] WARNING: a field-dictionary file is still in plain text; trying again later. " + f);
                if (report.Failed.Count > 0)
                {
                    wait(RetryBusyAfter);
                    continue;
                }
                if (report.NextPassUtc == null) return;
                // A folder's time can lie in the future (a changed clock): never wait longer than the grace, nor spin.
                var left = report.NextPassUtc.Value - clock() + TimeSpan.FromSeconds(5);
                wait(left < TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : left > BackupGrace ? BackupGrace : left);
            }
        }
    }
}
