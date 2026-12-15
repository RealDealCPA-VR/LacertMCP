using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LacertMCP.Server.Odbc
{
    /// <summary>
    /// Round 13 — the sign-in of <c>lacerte-mcp</c> commands on this PC, kept apart
    /// from the server's. On the office PC <c>/healthz</c> said "Signed in (23 h
    /// left)" the whole time while the CLI's reads needed their own
    /// <c>lacerte-mcp login</c>: the server signs in in its own process, and a CLI
    /// command is another process whose Lacerte driver asks for a sign-in of its own.
    /// Each guarded CLI read records its outcome in
    /// <c>%APPDATA%\lacerte-mcp\cli-signin.json</c>; the control page, <c>/healthz</c>
    /// and <c>doctor</c> show it. Nothing here opens a window or reads Lacerte.
    /// <para>
    /// Round 16 — only reads are recorded. Until v0.2.25 <c>lacerte-mcp login</c> recorded
    /// "signed in" from the SDK's refresh alone, and on the office PC (Run 20) the row said
    /// "Signed in by `lacerte-mcp login`" (a login the server had started by itself) while
    /// every CLI read stopped with "not signed in". Since v0.2.26 <c>login</c> checks with a
    /// one-row read and records that read; an old "login-ok" entry is shown as unconfirmed.
    /// </para>
    /// </summary>
    public static class CliSignInState
    {
        public const string FileName = "cli-signin.json";

        public const string ReadOk = "read-ok";
        public const string NotSignedIn = "not-signed-in";
        public const string TimedOut = "timed-out";
        /// <summary>Written by v0.2.25 and older only (see the class remarks); shown as unconfirmed.</summary>
        public const string LoginOk = "login-ok";
        /// <summary>Written by v0.2.25 and older only.</summary>
        public const string LoginFailed = "login-failed";

        /// <summary>The row's name on the control page, in <c>/healthz</c> and in <c>doctor</c>.</summary>
        public const string RowName = "CLI sign-in (lacerte-mcp)";

        public sealed class Entry
        {
            [JsonPropertyName("state")] public string State { get; set; } = string.Empty;
            [JsonPropertyName("at")] public DateTime AtUtc { get; set; }
            [JsonPropertyName("command")] public string? Command { get; set; }
            [JsonPropertyName("detail")] public string? Detail { get; set; }
        }

        public static string DefaultPath()
            => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "lacerte-mcp", FileName);

        /// <summary>Records an outcome (replaces the last one). Never throws.</summary>
        public static void Record(string state, string? detail) => Write(DefaultPath(), new Entry
        {
            State = state,
            AtUtc = DateTime.UtcNow,
            Command = CurrentCommand(),
            Detail = detail,
        });

        public static void Write(string path, Entry entry)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(entry, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch (Exception)
            {
                // a record that can't be written never stops a command
            }
        }

        /// <summary>The last outcome, or null (none yet, or unreadable). Never throws.</summary>
        public static Entry? Read(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                var e = JsonSerializer.Deserialize<Entry>(File.ReadAllText(path));
                return e == null || string.IsNullOrEmpty(e.State) ? null : e;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>"detail-restore plan": the command words of this process's command line.</summary>
        public static string CurrentCommand()
        {
            try
            {
                var words = Environment.GetCommandLineArgs().Skip(1).TakeWhile(a => !a.StartsWith("-", StringComparison.Ordinal)).Take(2);
                var text = string.Join(" ", words);
                return text.Length > 0 ? text : "lacerte-mcp";
            }
            catch (Exception)
            {
                return "lacerte-mcp";
            }
        }

        /// <summary>
        /// The row: status (<c>ok</c> / <c>warn</c>, never <c>bad</c>: it must not turn
        /// <c>/healthz</c> into a 503), summary and fix. <paramref name="openNow"/> is
        /// the Intuit sign-in windows open on this desktop now.
        /// </summary>
        public static (string Status, string Summary, string? Fix) Describe(Entry? last, DateTime nowUtc,
            IReadOnlyList<SignInWindows.WindowInfo>? openNow)
        {
            const string Login = "In a normal PowerShell window on this PC run `lacerte-mcp login`: it checks with a read, brings Intuit's Sign In window to the front when Lacerte asks for one, and waits while you finish it.";
            if (openNow != null && openNow.Count > 0)
            {
                return ("warn",
                    "An Intuit sign-in window is open on this PC: " + SignInWindows.Describe(openNow) +
                    ". While one is open, lacerte-mcp commands that read Lacerte stop with \"not signed in\".",
                    "Finish the sign-in if it is the `lacerte-mcp login` you started; otherwise close those windows. Then: " + Login);
            }
            if (last == null)
            {
                return ("ok",
                    "Not recorded yet. The server's sign-in does not carry over to lacerte-mcp commands (detail-restore, map-diff snapshot); " +
                    "`lacerte-mcp detail-restore plan` shows it, and stops at once with \"not signed in\" when a login is needed.",
                    null);
            }
            var when = When(last.AtUtc, nowUtc);
            var by = string.IsNullOrEmpty(last.Command) ? string.Empty : " (" + last.Command + ")";
            var old = nowUtc - last.AtUtc > TimeSpan.FromHours(24);
            switch (last.State)
            {
                case ReadOk:
                    return ("ok", "A lacerte-mcp read worked " + when + by + "." +
                        (old ? " That was over 24 hours ago: the Intuit sign-in may have ended since." : string.Empty), null);
                case LoginOk:
                    // Round 16 — an SDK refresh alone; it did not show that reads work (Run 20).
                    return ("warn", "Not confirmed: the last record is a `lacerte-mcp login` " + when +
                        " from v0.2.25 or older, which refreshed the SDK's session without reading Lacerte. On the office PC reads still asked for a sign-in after one.",
                        Login);
                case NotSignedIn:
                    return ("warn", "Not signed in: a lacerte-mcp read stopped " + when + by + " because the Lacerte driver asked for a sign-in." +
                        (string.IsNullOrEmpty(last.Detail) ? string.Empty : " " + last.Detail), Login);
                case TimedOut:
                    return ("warn", "A lacerte-mcp read got no answer " + when + by + " and was stopped." +
                        (string.IsNullOrEmpty(last.Detail) ? string.Empty : " " + last.Detail),
                        "If it is the sign-in: " + Login + " If Lacerte has the client open, close the client.");
                case LoginFailed:
                    return ("warn", "`lacerte-mcp login` did not sign in " + when + "." +
                        (string.IsNullOrEmpty(last.Detail) ? string.Empty : " " + last.Detail), Login);
                default:
                    return ("ok", "Last recorded: " + last.State + " " + when + by + ".", null);
            }
        }

        private static string When(DateTime atUtc, DateTime nowUtc)
        {
            var local = atUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            var ago = nowUtc - atUtc;
            if (ago < TimeSpan.Zero) ago = TimeSpan.Zero;
            var rel = ago.TotalMinutes < 1 ? "just now"
                : ago.TotalHours < 1 ? ((int)ago.TotalMinutes).ToString(CultureInfo.InvariantCulture) + " min ago"
                : ((int)ago.TotalHours).ToString(CultureInfo.InvariantCulture) + " h ago";
            return "at " + local + " (" + rel + ")";
        }
    }
}
