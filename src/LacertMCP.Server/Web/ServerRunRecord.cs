using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LacertMCP.Server.Web
{
    /// <summary>
    /// Round 7 — why the always-on server stopped. The v0.2.16 run saw the server
    /// restart on its own at 12:02 with nothing in the activity log to say why.
    /// <list type="bullet">
    ///   <item><description>The server keeps <c>server-run.json</c> in its data folder
    ///     (pid, version, started, last seen every maintenance pass, and how it
    ///     ended).</description></item>
    ///   <item><description>When it stops in a way it can see (asked to stop, Windows
    ///     signing out or shutting down, Ctrl+C, a crash), the reason goes to the
    ///     activity log and the run file.</description></item>
    ///   <item><description>A program that stops it on purpose (<c>lacerte-mcp update</c>,
    ///     <c>data-root</c>, the installer) first leaves <c>stop-request.json</c>
    ///     saying why: a killed process can't record anything itself.</description></item>
    ///   <item><description>At the next start, a run that never recorded its end is
    ///     reported in the activity log, with the stop note when there is one.</description></item>
    /// </list>
    /// </summary>
    public sealed class ServerRunRecord
    {
        public const string RunFileName = "server-run.json";
        public const string StopNoteFileName = "stop-request.json";

        private readonly string _dir;
        private readonly object _gate = new object();
        private RunState? _current;
        private DateTime _lastAliveWriteUtc = DateTime.MinValue;

        public ServerRunRecord(string dir)
        {
            _dir = dir;
        }

        internal string RunPath => Path.Combine(_dir, RunFileName);

        internal string StopNotePath => Path.Combine(_dir, StopNoteFileName);

        /// <summary>A reason an exit hook saw before the host stops (Windows signing out, Ctrl+C).</summary>
        public string? PendingReason { get; set; }

        internal sealed class RunState
        {
            [JsonPropertyName("pid")] public int Pid { get; set; }
            [JsonPropertyName("version")] public string Version { get; set; } = string.Empty;
            [JsonPropertyName("startedUtc")] public DateTime StartedUtc { get; set; }
            /// <summary>Round 9 — the startup banner's settings (liveDetailWrites=, requireApproval=, …).</summary>
            [JsonPropertyName("settings")] public string? Settings { get; set; }
            [JsonPropertyName("lastSeenUtc")] public DateTime LastSeenUtc { get; set; }
            [JsonPropertyName("endedUtc")] public DateTime? EndedUtc { get; set; }
            [JsonPropertyName("endReason")] public string? EndReason { get; set; }
            /// <summary>The end is already in the activity log.</summary>
            [JsonPropertyName("endLogged")] public bool EndLogged { get; set; }
        }

        internal sealed class StopNote
        {
            [JsonPropertyName("reason")] public string Reason { get; set; } = string.Empty;
            [JsonPropertyName("atUtc")] public DateTime AtUtc { get; set; }
            [JsonPropertyName("by")] public string? By { get; set; }
        }

        /// <summary>
        /// Called by a program about to stop the server on purpose (it is then
        /// killed, so it can't say why itself). Best effort; never throws.
        /// </summary>
        public static void NoteStopRequest(string reason, string? dir = null, DateTime? nowUtc = null)
        {
            try
            {
                var folder = dir ?? WebPaths.DataDir;
                Directory.CreateDirectory(folder);
                var note = new StopNote
                {
                    Reason = reason,
                    AtUtc = nowUtc ?? DateTime.UtcNow,
                    By = SafeProcessName(),
                };
                WriteAtomically(Path.Combine(folder, StopNoteFileName), JsonSerializer.Serialize(note));
            }
            catch (Exception)
            {
                // The stop goes ahead either way.
            }
        }

        /// <summary>
        /// Starts this run's record. Returns what the activity log should say about
        /// the previous run (title, detail), or null when there is nothing to add.
        /// </summary>
        public (string Title, string Detail)? Begin(int pid, string version, DateTime nowUtc, string? settings = null)
        {
            lock (_gate)
            {
                var previous = Read<RunState>(RunPath);
                var note = Read<StopNote>(StopNotePath);
                TryDelete(StopNotePath);
                (string, string)? message = null;
                if (previous != null && (previous.EndedUtc == null || !previous.EndLogged))
                {
                    message = Describe(previous, note);
                }
                _current = new RunState { Pid = pid, Version = version, StartedUtc = nowUtc, LastSeenUtc = nowUtc, Settings = settings };
                _lastAliveWriteUtc = nowUtc;
                Save();
                return message;
            }
        }

        internal static (string Title, string Detail) Describe(RunState previous, StopNote? note)
        {
            var run = $"the previous server run (pid {previous.Pid}, version {previous.Version}, started {Local(previous.StartedUtc)})";
            if (previous.EndedUtc != null)
            {
                return ("The server had stopped: " + (previous.EndReason ?? "reason not recorded"),
                        Capital(run) + " ended at " + Local(previous.EndedUtc.Value) + ".");
            }
            // A note from before this run started is about an older run.
            if (note != null && note.AtUtc >= previous.StartedUtc.AddMinutes(-1))
            {
                return ("The server had been stopped by " + note.Reason,
                        Capital(run) + " was stopped at " + Local(note.AtUtc) + (string.IsNullOrEmpty(note.By) ? "" : " by " + note.By) +
                        "; last seen running at " + Local(previous.LastSeenUtc) + ".");
            }
            return ("The server had stopped without recording why",
                    Capital(run) + " was last seen running at " + Local(previous.LastSeenUtc) + " (it checks in every 30 s) and did not record an end. " +
                    "Something ended it from outside (Task Manager, a script, a sign-out or shutdown that did not wait for it), or it crashed too hard to record it. " +
                    "The Startup launcher starts it again 15 s after it exits.");
        }

        /// <summary>Notes that the server is still running (at most every 25 s).</summary>
        public void Alive(DateTime nowUtc)
        {
            lock (_gate)
            {
                if (_current == null || _current.EndedUtc != null || nowUtc - _lastAliveWriteUtc < TimeSpan.FromSeconds(25)) return;
                _current.LastSeenUtc = nowUtc;
                _lastAliveWriteUtc = nowUtc;
                Save();
            }
        }

        /// <summary>
        /// Records how this run ended. True the first time (the caller then writes
        /// the activity entry when <paramref name="logged"/>); false once an end is
        /// already recorded.
        /// </summary>
        public bool End(string reason, DateTime nowUtc, bool logged = true)
        {
            lock (_gate)
            {
                if (_current == null || _current.EndedUtc != null) return false;
                _current.EndedUtc = nowUtc;
                _current.LastSeenUtc = nowUtc;
                _current.EndReason = reason;
                _current.EndLogged = logged;
                Save();
                return true;
            }
        }

        private void Save()
        {
            try
            {
                Directory.CreateDirectory(_dir);
                WriteAtomically(RunPath, JsonSerializer.Serialize(_current));
            }
            catch (Exception)
            {
                // Best effort: a run record never stops the server.
            }
        }

        private static T? Read<T>(string path) where T : class
        {
            try
            {
                return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { /* best effort */ }
        }

        private static void WriteAtomically(string path, string text)
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }

        private static string Local(DateTime utc)
            => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);

        private static string? SafeProcessName()
        {
            try
            {
                using var p = System.Diagnostics.Process.GetCurrentProcess();
                return p.ProcessName + " (pid " + p.Id.ToString(CultureInfo.InvariantCulture) + ")";
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
