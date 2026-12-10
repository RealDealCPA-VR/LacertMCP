using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using LacertMCP.Server.Errors;

namespace LacertMCP.Server.Session
{
    /// <summary>
    /// Round 6 — "is this client open in Lacerte". While a client is open,
    /// Lacerte keeps an empty lock file next to the data, named
    /// <c>{client}.{module}L{last digit of the year}</c> (seen on the office PC:
    /// <c>ZZTEST3.IL5</c> in the 2025 Individual data folder while ZZTEST3 was
    /// open). A write then would race Lacerte's own save of the return, so
    /// writes are refused (dry run included, so a preview fails where the
    /// commit would). Only the one observed name pattern is checked; other
    /// Lacerte lock mechanisms are not known.
    /// </summary>
    public static class LacerteLock
    {
        /// <summary>The lock file's name for a client, module and year (e.g. <c>ZZTEST3.IL5</c>).</summary>
        public static string FileName(string clientNumber, char module, int taxYear)
            => (clientNumber ?? string.Empty).Trim().ToUpperInvariant() + "." + char.ToUpperInvariant(module) + "L"
               + (taxYear % 10).ToString(CultureInfo.InvariantCulture);

        /// <summary>The lock file's full path when it exists, else null. Never throws.</summary>
        public static string? Find(string dataPath, string clientNumber, char module, int taxYear, Func<string, bool> exists)
        {
            if (string.IsNullOrWhiteSpace(dataPath) || string.IsNullOrWhiteSpace(clientNumber)) return null;
            try
            {
                var path = Path.Combine(dataPath, FileName(clientNumber, module, taxYear));
                return exists(path) ? path : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Throws <c>9028 ClientOpenInLacerte</c> when the client's lock file is there.</summary>
        public static void AssertNotOpen(string dataPath, string clientNumber, char module, int taxYear, Func<string, bool> exists, string op)
        {
            var found = Find(dataPath, clientNumber, module, taxYear, exists);
            if (found == null) return;
            throw new LacerteSDKError(SyntheticStatusCodes.ClientOpenInLacerte, new Dictionary<string, object?>
            {
                ["clientNumber"] = clientNumber,
                ["lockFile"] = Path.GetFileName(found),
                ["op"] = op,
            });
        }
    }
}
