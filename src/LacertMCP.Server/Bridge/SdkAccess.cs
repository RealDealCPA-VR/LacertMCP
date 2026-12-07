using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using LacertMCP.Server.Errors;

namespace LacertMCP.Server.Bridge
{
    /// <summary>
    /// R7-SRC — single entry point for the Lacerte SDK COM object graph, per
    /// the Intuit "Lacerte Software Development Kit Developer Instructions"
    /// (static.developer.intuit.com/resources/Lacerte_SDK_Developer_Instructions.pdf):
    ///
    /// <list type="bullet">
    ///   <item><description>The ONLY directly-creatable class is
    ///     <c>LacerteAccess</c>. The SDK MSI registers it for COM as
    ///     <c>LacerteSDK.Access.LacerteAccess</c>; the Developer Instructions write it
    ///     <c>LacerteSDK_Access.LacerteAccess</c> (see <see cref="SdkProgIds"/>).</description></item>
    ///   <item><description>Every other object comes from an
    ///     <c>ILacerteAccess</c> factory method: <c>CreateTPRegister</c>
    ///     (ITPRegistration), <c>CreateDBFReader</c> (IDBFReader),
    ///     <c>CreateDBFWriter</c> (IDBFWriter), <c>CreateClient</c> (IClient),
    ///     <c>CreateClientList</c> (IClientList).</description></item>
    /// </list>
    ///
    /// The bridge previously activated undocumented ProgIDs
    /// (<c>TPRegistration</c> / <c>.DBFReader</c> /
    /// <c>.DBFWriter</c>), which the SDK does not register — every live
    /// register / read / write would have failed with "ProgID not registered".
    /// </summary>
    internal static class SdkAccess
    {
        // The name the SDK MSI registers (dotted). The documented underscore
        // spelling is tried as a fallback; see SdkProgIds.
        internal const string LacerteAccessProgId = SdkProgIds.LacerteAccess;

        /// <summary>
        /// A LacerteAccess RCW plus one object obtained from it. Dispose
        /// releases both (child first) — P14-004 per-call RCW release.
        /// </summary>
        internal sealed class Handle : IDisposable
        {
            public object Access { get; }
            public object Target { get; }

            public Handle(object access, object target)
            {
                Access = access;
                Target = target;
            }

            public void Dispose()
            {
                Release(Target);
                if (!ReferenceEquals(Target, Access)) Release(Access);
            }
        }

        /// <summary>Creates the SDK's <c>LacerteAccess</c> under whichever COM name is registered.</summary>
        internal static object CreateLacerteAccess(string op)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
            {
                throw new LacerteSDKError(SyntheticStatusCodes.BridgeUnavailable,
                    new Dictionary<string, object?>
                    {
                        ["op"] = op,
                        ["reason"] = "The Lacerte SDK requires Windows.",
                        ["platform"] = Environment.OSVersion.Platform.ToString(),
                    });
            }
            try
            {
                var t = SdkProgIds.ResolveLacerteAccess(out var progId);
                if (t == null)
                {
                    throw new LacerteSDKError(SyntheticStatusCodes.BridgeUnavailable,
                        new Dictionary<string, object?>
                        {
                            ["op"] = op,
                            ["reason"] = "The Lacerte SDK COM class (" + SdkProgIds.CandidatesText + ") is not registered. Install the 64-bit Lacerte SDK and run `lacerte-mcp doctor`.",
                        });
                }
                var instance = Activator.CreateInstance(t);
                if (instance == null)
                {
                    throw new LacerteSDKError(SyntheticStatusCodes.BridgeUnavailable,
                        new Dictionary<string, object?>
                        {
                            ["op"] = op,
                            ["reason"] = "Activator.CreateInstance returned null for " + progId + ".",
                        });
                }
                return instance;
            }
            catch (LacerteSDKError) { throw; }
            catch (Exception ex)
            {
                throw new LacerteSDKError(SyntheticStatusCodes.BridgeUnavailable,
                    new Dictionary<string, object?> { ["op"] = op, ["reason"] = ex.Message }, ex);
            }
        }

        /// <summary>
        /// Creates LacerteAccess and invokes one of its documented factory
        /// methods (CreateTPRegister / CreateDBFReader / CreateDBFWriter).
        /// </summary>
        internal static Handle Acquire(string op, string factoryMethod)
        {
            var access = CreateLacerteAccess(op);
            try
            {
                object? target = factoryMethod switch
                {
                    "CreateTPRegister" or "CreateDBFReader" or "CreateDBFWriter" => SdkInvoke.Call(access, factoryMethod),
                    _ => throw new ArgumentOutOfRangeException(nameof(factoryMethod), factoryMethod, "Unknown ILacerteAccess factory."),
                };
                if (target == null)
                {
                    throw new LacerteSDKError(SyntheticStatusCodes.BridgeUnavailable,
                        new Dictionary<string, object?>
                        {
                            ["op"] = op,
                            ["reason"] = "ILacerteAccess." + factoryMethod + "() returned null.",
                        });
                }
                return new Handle(access, target);
            }
            catch (LacerteSDKError)
            {
                Release(access);
                throw;
            }
            catch (Exception ex)
            {
                Release(access);
                throw new LacerteSDKError(SyntheticStatusCodes.BridgeUnavailable,
                    new Dictionary<string, object?>
                    {
                        ["op"] = op,
                        ["factory"] = factoryMethod,
                        ["reason"] = ex.Message,
                    }, ex);
            }
        }

        internal static void Release(object? rcw)
        {
            if (rcw == null) return;
            try
            {
                if (Marshal.IsComObject(rcw)) Marshal.ReleaseComObject(rcw);
            }
            catch (Exception) { /* best-effort */ }
        }

        /// <summary>
        /// R7-SRC — the SDK's write parameters are typed <c>String</c>
        /// ("6. String – Value (Value to be written)" for both
        /// WriteToDBFDatabase and UpdateTaxReturn). Late-bound IDispatch does
        /// not coerce a boxed double/bool/JsonElement into a String parameter,
        /// so render scalars invariantly here. null → empty string.
        /// </summary>
        internal static string ToSdkValueString(object? value)
        {
            switch (value)
            {
                case null: return string.Empty;
                case string s: return s;
                case bool b: return b ? "True" : "False";
                case double d: return d.ToString("R", CultureInfo.InvariantCulture);
                case float f: return f.ToString("R", CultureInfo.InvariantCulture);
                case decimal m: return m.ToString(CultureInfo.InvariantCulture);
                case IFormattable fmt: return fmt.ToString(null, CultureInfo.InvariantCulture);
                case JsonElement je:
                    switch (je.ValueKind)
                    {
                        case JsonValueKind.String: return je.GetString() ?? string.Empty;
                        case JsonValueKind.Null:
                        case JsonValueKind.Undefined: return string.Empty;
                        case JsonValueKind.True: return "True";
                        case JsonValueKind.False: return "False";
                        default: return je.GetRawText();
                    }
                default: return value.ToString() ?? string.Empty;
            }
        }

        /// <summary>
        /// R7-SRC — <c>TPSDKStatus</c> is documented as an enum whose first
        /// member is <c>ConsentDenied = 0</c>, followed (in order) by
        /// AccessGranted, VersionBlocked, NotSignedIn, LacerteTaxSetupRequired
        /// — C# enum semantics make those 1..4. The server namespaces them at
        /// 200..204 (StatusCodes) to avoid colliding with TAPIStatus 0..4, so
        /// the raw COM value must be translated; comparing the raw value with
        /// StatusCodes.AccessGranted (201) meant a successful live
        /// registration was never recognised.
        /// </summary>
        internal static int MapTpsdkStatus(object? raw)
        {
            // A managed SDK object returns the TPSDKStatus enum itself: go by
            // the member's name, which doesn't depend on its numeric value.
            if (raw is Enum e)
            {
                switch (e.ToString())
                {
                    case "ConsentDenied": return StatusCodes.ConsentDenied;
                    case "AccessGranted": return StatusCodes.ConsentDenied + 1;
                    case "VersionBlocked": return StatusCodes.ConsentDenied + 2;
                    case "NotSignedIn": return StatusCodes.ConsentDenied + 3;
                    case "LacerteTaxSetupRequired": return StatusCodes.ConsentDenied + 4;
                }
            }
            return MapTpsdkStatus(SdkInvoke.ToInt(raw, "ITPRegistration.Register"));
        }

        internal static int MapTpsdkStatus(int raw)
        {
            if (raw >= 0 && raw <= 4) return StatusCodes.ConsentDenied + raw;
            // Already namespaced (defensive) or an unknown future member:
            // surface it unchanged so the caller's "not AccessGranted" path runs.
            return raw;
        }
    }
}
