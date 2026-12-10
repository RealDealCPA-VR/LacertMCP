using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace LacertMCP.Server.Session
{
    /// <summary>
    /// Round 7 — is Lacerte running on this PC? The v0.2.16 run found that with
    /// Lacerte 2025 open, every read of the data folder on the file server waited
    /// until Lacerte closed (a direct COUNT(*) took 530 s). Earlier the same
    /// morning reads worked with Lacerte open, so what makes Lacerte hold the file
    /// is not known yet; <c>lacerte-mcp lock-check</c> records it.
    /// Lacerte's program is taken to be <c>W{YY}TAX.EXE</c> (from its own
    /// <c>w{YY}tax.ini</c>; not confirmed on the PC yet). Only processes on this
    /// PC are seen: Lacerte open on another workstation is not.
    /// </summary>
    public static class LacerteProcesses
    {
        private static readonly Regex ProgramName = new Regex(@"^w\d{2}tax$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>True for Lacerte's program name (<c>W25TAX</c>, without <c>.exe</c>).</summary>
        public static bool IsLacerteProgram(string? processName)
            => !string.IsNullOrEmpty(processName) && ProgramName.IsMatch(processName!.Trim());

        /// <summary>"W25TAX (pid 1234)" for every Lacerte program running on this PC; empty when none or the list can't be read.</summary>
        public static IReadOnlyList<string> Running()
        {
            var found = new List<string>();
            Process[] all;
            try
            {
                all = Process.GetProcesses();
            }
            catch (Exception)
            {
                return found;
            }
            foreach (var p in all)
            {
                try
                {
                    if (IsLacerteProgram(p.ProcessName)) found.Add(p.ProcessName.ToUpperInvariant() + " (pid " + p.Id.ToString(CultureInfo.InvariantCulture) + ")");
                }
                catch (Exception)
                {
                    // gone already
                }
                finally
                {
                    p.Dispose();
                }
            }
            found.Sort(StringComparer.Ordinal);
            return found;
        }

        private static readonly object CacheGate = new object();
        private static IReadOnlyList<string> _cached = Array.Empty<string>();
        private static DateTime _cachedAtUtc = DateTime.MinValue;

        /// <summary><see cref="Running"/>, re-read at most every 5 s (every live read asks).</summary>
        public static IReadOnlyList<string> RunningCached()
        {
            lock (CacheGate)
            {
                var now = DateTime.UtcNow;
                if (now - _cachedAtUtc >= TimeSpan.FromSeconds(5))
                {
                    _cached = Running();
                    _cachedAtUtc = now;
                }
                return _cached;
            }
        }
    }
}
