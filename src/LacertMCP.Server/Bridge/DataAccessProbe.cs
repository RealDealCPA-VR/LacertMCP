using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LacertMCP.Server.Bridge
{
    /// <summary>
    /// Can THIS process load Lacerte's client-data component
    /// (<c>ClientDataAccess.ClientDataAccess.&lt;year&gt;</c>)? The ODBC driver
    /// creates it for every read.
    ///
    /// <para>
    /// First real-data run (2026-12): the SDK installer adds its folder to the
    /// machine PATH, and programs already running (Explorer, so everything it
    /// starts, so this server) keep the old PATH until Windows restarts. Until
    /// then the component cannot load its own DLLs and every read fails after
    /// minutes with <c>[CLIDSI] (90) … COM class factory … 8007007e</c>, which
    /// looked like a missing table. The fix is a restart of Windows; this probe
    /// lets <c>/healthz</c> and <c>lacerte-mcp doctor</c> say so.
    /// </para>
    /// </summary>
    public static class DataAccessProbe
    {
        public const string ProgIdPrefix = "ClientDataAccess.ClientDataAccess";

        /// <summary>HRESULT_FROM_WIN32(ERROR_MOD_NOT_FOUND): a DLL the component needs was not found.</summary>
        public const int ModuleNotFound = unchecked((int)0x8007007E);

        public const string RestartFix =
            "Restart Windows after installing the Lacerte SDK. The SDK installer adds its folder to PATH, and programs that were already running (this server included) don't see it until Windows restarts.";

        public sealed class Result
        {
            /// <summary>False when there was nothing to try (not Windows, or no such component registered).</summary>
            public bool Checked { get; set; }
            public bool Ok { get; set; }
            public string? ProgId { get; set; }
            public string? Error { get; set; }
            /// <summary>The failure is the "DLL not found" one a restart of Windows fixes.</summary>
            public bool MissingModule { get; set; }
        }

        /// <summary>
        /// Which registered component to try for a tax year. The year's form in the
        /// name is not documented, so: a name ending in the year (2025) or its last
        /// two digits (25) wins; else the one with the highest number; else the first.
        /// </summary>
        public static string? Pick(IEnumerable<string> progIds, int? year)
        {
            var all = (progIds ?? Enumerable.Empty<string>())
                .Where(p => p != null && p.StartsWith(ProgIdPrefix, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (all.Count == 0) return null;
            int? Suffix(string p)
            {
                var tail = p.Substring(p.LastIndexOf('.') + 1);
                return int.TryParse(tail, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : (int?)null;
            }
            if (year.HasValue)
            {
                var exact = all.FirstOrDefault(p => Suffix(p) == year.Value) ?? all.FirstOrDefault(p => Suffix(p) == year.Value % 100);
                if (exact != null) return exact;
            }
            return all.Where(p => Suffix(p).HasValue).OrderByDescending(p => Suffix(p)!.Value).FirstOrDefault()
                   ?? all.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).First();
        }

        /// <summary>
        /// The ClientDataAccess components registered on this PC (empty off
        /// Windows). The names are looked up one by one (the bare name, and one
        /// per tax year as 2025 and as 25): listing every class in the registry
        /// took over a second in some processes, and this runs on every
        /// <c>/healthz</c> until it has succeeded.
        /// </summary>
        public static IReadOnlyList<string> RegisteredProgIds()
            => RegisteredProgIds(DateTime.UtcNow.Year + 1, name =>
            {
                using var key = Registry.ClassesRoot.OpenSubKey(name);
                return key != null;
            });

        internal static IReadOnlyList<string> RegisteredProgIds(int lastYear, Func<string, bool> exists)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return Array.Empty<string>();
            var found = new List<string>();
            void Try(string name)
            {
                try { if (exists(name)) found.Add(name); }
                catch (Exception) { /* unreadable key: as good as absent */ }
            }
            for (int year = lastYear; year >= Session.TaxYearDefault.Floor; year--)
            {
                Try(ProgIdPrefix + "." + year.ToString(CultureInfo.InvariantCulture));
                Try(ProgIdPrefix + "." + (year % 100).ToString("00", CultureInfo.InvariantCulture));
            }
            Try(ProgIdPrefix);
            return found;
        }

        /// <summary>True when an error text is the driver's "component could not load" failure.</summary>
        public static bool IsLoadFailure(string? message)
        {
            if (string.IsNullOrEmpty(message)) return false;
            return message!.IndexOf("8007007e", StringComparison.OrdinalIgnoreCase) >= 0
                   || (message.IndexOf("COM class factory", StringComparison.OrdinalIgnoreCase) >= 0
                       && message.IndexOf("CLIDSI", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>Creates the component in this process and lets it go again. Never throws.</summary>
        public static Result TryCreate(int? year) => TryCreate(year, RegisteredProgIds(), Create);

        internal static Result TryCreate(int? year, IEnumerable<string> progIds, Action<string> create)
        {
            var progId = Pick(progIds, year);
            if (progId == null) return new Result { Checked = false };
            try
            {
                create(progId);
                return new Result { Checked = true, Ok = true, ProgId = progId };
            }
            catch (Exception ex)
            {
                var hr = (ex.InnerException ?? ex).HResult;
                var text = ex.Message + (ex.InnerException != null ? " " + ex.InnerException.Message : string.Empty);
                return new Result
                {
                    Checked = true,
                    Ok = false,
                    ProgId = progId,
                    Error = text.Trim(),
                    MissingModule = hr == ModuleNotFound || ex.HResult == ModuleNotFound || IsLoadFailure(text)
                        || ex is System.IO.FileNotFoundException || ex.InnerException is System.IO.FileNotFoundException,
                };
            }
        }

        private static void Create(string progId)
        {
            var type = Type.GetTypeFromProgID(progId, throwOnError: true)!;
            object? o = null;
            try
            {
                o = Activator.CreateInstance(type);
            }
            finally
            {
                if (o != null && Marshal.IsComObject(o))
                {
                    try { Marshal.FinalReleaseComObject(o); } catch (Exception) { /* best effort */ }
                }
                else
                {
                    (o as IDisposable)?.Dispose();
                }
            }
        }
    }
}
