using System;
using System.Collections.Generic;

namespace LacertMCP.Server.Bridge
{
    /// <summary>
    /// The COM name of the one directly-creatable Lacerte SDK class.
    ///
    /// <para>
    /// First live run (2026-12-07, Lacerte SDK 64-bit 1.0.505.0): the MSI
    /// registers the .NET full type name <c>LacerteSDK.Access.LacerteAccess</c>
    /// (CLSID {50E77414-BD76-4F14-AC12-2DB7BE5971D2}). The Developer
    /// Instructions write it VB-style as <c>LacerteSDK_Access.LacerteAccess</c>,
    /// which is not registered, so every live lookup failed. The registered
    /// name is tried first; the documented spelling stays as a fallback for an
    /// SDK build that registers it that way.
    /// </para>
    /// </summary>
    public static class SdkProgIds
    {
        /// <summary>The name the SDK MSI registers.</summary>
        public const string LacerteAccess = "LacerteSDK.Access.LacerteAccess";

        /// <summary>The spelling in the SDK Developer Instructions (not registered by 1.0.505.0).</summary>
        public const string LacerteAccessDocumented = "LacerteSDK_Access.LacerteAccess";

        /// <summary>Names tried, in order.</summary>
        public static readonly IReadOnlyList<string> LacerteAccessCandidates =
            new[] { LacerteAccess, LacerteAccessDocumented };

        /// <summary>"A or B", for messages.</summary>
        public static string CandidatesText => string.Join(" or ", LacerteAccessCandidates);

        /// <summary>
        /// The COM type for LacerteAccess, or null when none of the candidate
        /// names is registered. <paramref name="progId"/> is the name that resolved.
        /// </summary>
        public static Type? ResolveLacerteAccess(out string? progId)
            => ResolveLacerteAccess(Type.GetTypeFromProgID, out progId);

        /// <summary>Same, with the registry lookup supplied (tests).</summary>
        public static Type? ResolveLacerteAccess(Func<string, Type?> lookup, out string? progId)
        {
            if (lookup == null) throw new ArgumentNullException(nameof(lookup));
            foreach (var candidate in LacerteAccessCandidates)
            {
                Type? t;
                try { t = lookup(candidate); }
                catch (Exception) { t = null; }
                if (t != null)
                {
                    progId = candidate;
                    return t;
                }
            }
            progId = null;
            return null;
        }

        /// <summary>True when the SDK's COM class is registered under any candidate name.</summary>
        public static bool IsRegistered() => ResolveLacerteAccess(out _) != null;
    }
}
