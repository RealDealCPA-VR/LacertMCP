using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Text;

namespace LacertMCP.Server.Web
{
    /// <summary>
    /// Why the always-on server could not start listening, written where
    /// <c>lacerte-mcp doctor</c> can read it.
    ///
    /// <para>
    /// First live install (2026-12-07): <c>HttpListener.Start()</c> threw on every
    /// launch. The server runs hidden, so the only trace was the exception type in
    /// the Windows event log (no error code, no message) and a launcher that
    /// restarted it every 15 seconds. The server now stays up, retries, and
    /// records the Windows error code, the message and the addresses it tried.
    /// </para>
    /// </summary>
    public static class StartupFailure
    {
        public const string FileName = "startup-error.txt";

        /// <summary>The file in the server's data folder (<c>%APPDATA%\lacerte-mcp</c> unless overridden).</summary>
        public static string DefaultPath => Path.Combine(WebPaths.DataDir, FileName);

        /// <summary>One <c>HttpListener.Start()</c> that failed.</summary>
        public sealed class Attempt
        {
            public Attempt(IReadOnlyList<string> prefixes, int? errorCode, string exceptionType, string message)
            {
                Prefixes = prefixes;
                ErrorCode = errorCode;
                ExceptionType = exceptionType;
                Message = message;
            }

            public IReadOnlyList<string> Prefixes { get; }
            /// <summary>The Windows error code (<c>HttpListenerException.ErrorCode</c>); null for another exception type.</summary>
            public int? ErrorCode { get; }
            public string ExceptionType { get; }
            public string Message { get; }

            public string Line => "Tried " + string.Join(", ", Prefixes) + " -> " + ExceptionType
                + (ErrorCode.HasValue ? " code " + ErrorCode.Value.ToString(CultureInfo.InvariantCulture) : string.Empty)
                + ": " + Message;
        }

        /// <summary>The attempts alone: what changes when the cause changes (no timestamp).</summary>
        public static string Signature(IReadOnlyList<Attempt> attempts)
        {
            var sb = new StringBuilder();
            foreach (var a in attempts) sb.Append(a.Line).Append('\n');
            return sb.ToString();
        }

        public static string Describe(int port, IReadOnlyList<Attempt> attempts, DateTime utcNow, string build, string runningAs)
        {
            var sb = new StringBuilder();
            sb.Append("Lacerte MCP server could not start listening on port ").Append(port.ToString(CultureInfo.InvariantCulture)).Append('.').AppendLine();
            sb.Append("When: ").Append(utcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append("Z | Build: ").Append(build)
              .Append(" | Running as: ").Append(runningAs).AppendLine();
            var hints = new List<string>();
            foreach (var a in attempts)
            {
                sb.AppendLine(a.Line);
                var hint = Hint(a.ErrorCode, port);
                if (hint != null && !hints.Contains(hint)) hints.Add(hint);
            }
            foreach (var h in hints) sb.Append("What this usually means: ").AppendLine(h);
            if (hints.Count == 0) sb.AppendLine("This error code has no known cause yet. Send this text to the developer.");
            sb.AppendLine("The server is still running and tries again every 30 seconds.");
            return sb.ToString();
        }

        /// <summary>What a Windows error code from HTTP.sys usually means here; null when unknown.</summary>
        public static string? Hint(int? errorCode, int port)
        {
            var p = port.ToString(CultureInfo.InvariantCulture);
            switch (errorCode)
            {
                case 5:
                    return "code 5 (access denied): Windows would not let this user listen on that address. Windows grants only the exact address a URL reservation names: "
                        + "with http://+:" + p + "/ reserved, http://localhost:" + p + "/ and http://127.0.0.1:" + p + "/ are refused even for the same user, so those two lines are expected on an installed PC. "
                        + "If http://+:" + p + "/ is refused as well, no reservation for it belongs to this user. `netsh http show urlacl` lists every reservation: look for port " + p
                        + " and compare its user with \"Running as\" above. Running install-http.ps1 again as Administrator re-creates it for the signed-in user.";
                case 183:
                    return "code 183 (conflicts with an existing registration): another program, or another copy of the Lacerte MCP server, already has this address "
                        + "(`netsh http show servicestate view=requestq` lists who).";
                case 32:
                    return "code 32 (in use): another program is using port " + p + ", or Windows has set the port aside "
                        + "(`netsh int ipv4 show excludedportrange protocol=tcp`). Run install-http.ps1 again with another -Port.";
                default:
                    return null;
            }
        }

        /// <summary><c>DOMAIN\user</c>, with "(elevated)" when the process has administrator rights.</summary>
        public static string RunningAs()
        {
            try
            {
                using var id = WindowsIdentity.GetCurrent();
                var elevated = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                return id.Name + (elevated ? " (elevated)" : " (not elevated)");
            }
            catch (Exception)
            {
                return Environment.UserName;
            }
        }

        /// <summary>Best effort: a failure to record must never be the reason the server stops.</summary>
        public static void Write(string? path, string text)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                var dir = Path.GetDirectoryName(path!);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir!);
                File.WriteAllText(path!, text, new UTF8Encoding(false));
            }
            catch (Exception)
            {
                // nothing else to do: the same text went to the log
            }
        }

        public static void Clear(string? path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                if (File.Exists(path!)) File.Delete(path!);
            }
            catch (Exception)
            {
                // best effort
            }
        }

        /// <summary>The recorded failure, or null when there is none (or it can't be read).</summary>
        public static string? Read(string? path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                if (!File.Exists(path!)) return null;
                var text = File.ReadAllText(path!).Trim();
                if (text.Length == 0) return null;
                return text.Length > 4000 ? text.Substring(0, 4000) : text;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
