using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Data.Odbc;
using System.Diagnostics;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace LacertMCP.Server.Odbc
{
    // =======================================================================
    // FP-2 — out-of-process detail-row INSERT.
    //
    // The INSERT never runs inside the long-lived MCP server: an ODBC driver
    // crash on INSERT (reported for the 32-bit LacerteDSIIDriver) would take
    // down every agent's connection and the in-memory Intuit sign-in. The
    // server spawns its own exe with --detail-write-worker, hands it ONE
    // request on stdin, reads ONE result line from stdout, and treats a
    // crash / hang / garbled output as a clean failure.
    //
    // JSON is (de)serialized with DataContractJsonSerializer (in-box on
    // net48) so the worker loads as few assemblies as possible before it
    // touches the driver.
    // =======================================================================

    /// <summary>Request the server writes to the worker's stdin.</summary>
    [DataContract]
    public sealed class DetailWriteRequest
    {
        [DataMember(Name = "connectionString", Order = 1)] public string? ConnectionString { get; set; }
        [DataMember(Name = "sql", Order = 2)] public string? Sql { get; set; }

        /// <summary>
        /// Request type. Absent (the server's detail write) = one detail-row
        /// INSERT. <see cref="DetailWriteWorker.OpDeleteDetailRow"/> = one
        /// detail-row DELETE exactly as <see cref="DetailRowWriter.BuildDeleteSql"/>
        /// builds it (<c>lacerte-mcp detail-restore apply</c> only). Anything
        /// else is refused.
        /// </summary>
        [DataMember(Name = "op", Order = 3, EmitDefaultValue = false)] public string? Op { get; set; }
    }

    /// <summary>Result line the worker writes to stdout.</summary>
    [DataContract]
    public sealed class DetailWriteResponse
    {
        [DataMember(Name = "ok", Order = 1)] public bool Ok { get; set; }
        [DataMember(Name = "rowsAffected", Order = 2, EmitDefaultValue = true)] public int? RowsAffected { get; set; }
        [DataMember(Name = "error", Order = 3, EmitDefaultValue = true)] public string? Error { get; set; }
        [DataMember(Name = "sqlState", Order = 4, EmitDefaultValue = true)] public string? SqlState { get; set; }
        [DataMember(Name = "errorType", Order = 5, EmitDefaultValue = true)] public string? ErrorType { get; set; }
    }

    /// <summary>How a worker run ended, from the server's side.</summary>
    public enum DetailWriteRunStatus
    {
        /// <summary>The worker ran the INSERT and reported success.</summary>
        Ok,
        /// <summary>The worker ran and reported an error (driver/SQL error, bad request). It exited cleanly.</summary>
        Failed,
        /// <summary>The worker exited without a result line (driver crash, unhandled fault, garbled stdout).</summary>
        Crashed,
        /// <summary>The worker did not finish within the timeout and was killed.</summary>
        TimedOut,
        /// <summary>The worker process could not be started (nothing ran).</summary>
        NotStarted,
    }

    /// <summary>Outcome of one worker run.</summary>
    public sealed class DetailWriteRunResult
    {
        public DetailWriteRunStatus Status { get; set; }
        public int? RowsAffected { get; set; }
        public string? Error { get; set; }
        public string? SqlState { get; set; }
        public string? ErrorType { get; set; }
        public int? ExitCode { get; set; }
        /// <summary>Tail of the worker's stderr (diagnostics only; may be empty).</summary>
        public string? Stderr { get; set; }

        /// <summary>Round 11 — how long the worker ran (start to exit, or to the timeout).</summary>
        public TimeSpan Elapsed { get; set; }

        /// <summary>
        /// Round 11 — the last step the worker reported on stderr ("connecting",
        /// "connected in 120 ms; running the statement", …): on a timeout it says
        /// whether the driver hung opening the connection or running the statement.
        /// </summary>
        public string? Progress { get; set; }
    }

    /// <summary>
    /// Seam for running one INSERT out of process. Production:
    /// <see cref="ProcessDetailWriteRunner"/>. Tests inject a fake so no
    /// process is ever spawned.
    /// </summary>
    public interface IDetailWriteRunner
    {
        DetailWriteRunResult Run(string connectionString, string sql, TimeSpan timeout);
    }

    /// <summary>
    /// Seam for running one detail-row DELETE out of process (restore only —
    /// the MCP server never deletes). Production: <see cref="ProcessDetailWriteRunner"/>.
    /// </summary>
    public interface IDetailDeleteRunner
    {
        DetailWriteRunResult RunDelete(string connectionString, string deleteSql, TimeSpan timeout);
    }

    /// <summary>
    /// Spawns <c>LacertMCP.Server.exe --detail-write-worker</c> (this assembly)
    /// with redirected streams and no window, writes the request, and maps the
    /// exit to a <see cref="DetailWriteRunResult"/>. Never throws for a worker
    /// failure — every failure becomes a status.
    /// </summary>
    public sealed class ProcessDetailWriteRunner : IDetailWriteRunner, IDetailDeleteRunner
    {
        private readonly string _exePath;

        public ProcessDetailWriteRunner() : this(DefaultExePath()) { }

        public ProcessDetailWriteRunner(string exePath)
        {
            _exePath = exePath ?? throw new ArgumentNullException(nameof(exePath));
        }

        public string ExePath => _exePath;

        /// <summary>
        /// Path of the server exe. Prefers the original location over a test
        /// runner's shadow copy (CodeBase), falling back to Location.
        /// </summary>
        public static string DefaultExePath()
        {
            var asm = typeof(ProcessDetailWriteRunner).Assembly;
            try
            {
#pragma warning disable SYSLIB0012 // CodeBase is the right API on net48 (shadow copies)
                var codeBase = asm.CodeBase;
#pragma warning restore SYSLIB0012
                if (!string.IsNullOrEmpty(codeBase))
                {
                    var local = new Uri(codeBase).LocalPath;
                    if (File.Exists(local)) return local;
                }
            }
            catch (Exception)
            {
                // fall through to Location
            }
            return asm.Location;
        }

        public DetailWriteRunResult Run(string connectionString, string sql, TimeSpan timeout)
            => RunRequest(new DetailWriteRequest { ConnectionString = connectionString, Sql = sql }, timeout);

        /// <summary>Runs one detail-row DELETE (restore) in the worker; same failure mapping as <see cref="Run"/>.</summary>
        public DetailWriteRunResult RunDelete(string connectionString, string deleteSql, TimeSpan timeout)
            => RunRequest(new DetailWriteRequest
            {
                ConnectionString = connectionString,
                Sql = deleteSql,
                Op = DetailWriteWorker.OpDeleteDetailRow,
            }, timeout);

        /// <summary>
        /// Round 11 — every worker run goes to the wire log (op DetailWorker.Insert /
        /// DetailWorker.Delete) with the statement's shape (<see cref="DetailRowWriter.MaskForLog"/>:
        /// client key, text and amount masked), the timeout, and the outcome; the
        /// wire log adds the time taken. The full SQL is never logged.
        /// </summary>
        private DetailWriteRunResult RunRequest(DetailWriteRequest request, TimeSpan timeout)
        {
            var op = request.Op == DetailWriteWorker.OpDeleteDetailRow ? "DetailWorker.Delete" : "DetailWorker.Insert";
            DetailWriteRunResult? full = null;
            try
            {
                LacertMCP.Server.Logging.WireLog.RecordSync(op,
                    new { sqlShape = DetailRowWriter.MaskForLog(request.Sql), timeoutSeconds = (int)Math.Round(timeout.TotalSeconds) },
                    () =>
                    {
                        full = RunCore(request, timeout);
                        return new
                        {
                            status = full.Status.ToString(),
                            rowsAffected = full.RowsAffected,
                            sqlState = full.SqlState,
                            exitCode = full.ExitCode,
                            elapsedMs = (long)full.Elapsed.TotalMilliseconds,
                            progress = full.Progress,
                        };
                    });
            }
            catch (Exception)
            {
                // Logging is best-effort; RunCore itself never throws.
            }
            return full ?? RunCore(request, timeout);
        }

        private DetailWriteRunResult RunCore(DetailWriteRequest request, TimeSpan timeout)
        {
            var clock = Stopwatch.StartNew();
            var result = RunProcess(request, timeout);
            result.Elapsed = clock.Elapsed;
            return result;
        }

        private DetailWriteRunResult RunProcess(DetailWriteRequest request, TimeSpan timeout)
        {
            if (!File.Exists(_exePath))
            {
                return new DetailWriteRunResult
                {
                    Status = DetailWriteRunStatus.NotStarted,
                    Error = "Worker executable not found: " + _exePath,
                };
            }

            var psi = new ProcessStartInfo(_exePath, DetailWriteWorker.WorkerSwitch)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
                WorkingDirectory = Path.GetDirectoryName(_exePath) ?? Environment.CurrentDirectory,
            };

            Process? proc = null;
            try
            {
                try
                {
                    proc = Process.Start(psi);
                }
                catch (Exception ex)
                {
                    return new DetailWriteRunResult
                    {
                        Status = DetailWriteRunStatus.NotStarted,
                        Error = ex.GetType().Name + ": " + ex.Message,
                    };
                }
                if (proc == null)
                {
                    return new DetailWriteRunResult { Status = DetailWriteRunStatus.NotStarted, Error = "Process.Start returned null." };
                }

                // Drain both pipes concurrently so a chatty stderr can't block the child.
                // The worker writes exactly one result line. Read just that line, so a
                // grandchild the driver may start (inheriting the pipe) can't hold
                // the read open and turn a successful INSERT into a "crash".
                Task<string> stdoutTask = proc.StandardOutput.ReadLineAsync();
                Task<string> stderrTask = proc.StandardError.ReadToEndAsync();

                try
                {
                    var payload = DetailWriteWorker.Serialize(request);
                    var stdin = proc.StandardInput.BaseStream;
                    stdin.Write(payload, 0, payload.Length);
                    stdin.Flush();
                    proc.StandardInput.Close();
                }
                catch (IOException)
                {
                    // The child died before reading stdin — the exit status
                    // below reports it as a crash.
                }

                bool exited = proc.WaitForExit((int)Math.Max(1, Math.Min(int.MaxValue, timeout.TotalMilliseconds)));
                if (!exited)
                {
                    try { proc.Kill(); } catch (Exception) { /* already gone */ }
                    try { proc.WaitForExit(5000); } catch (Exception) { /* best effort */ }
                    var stderrAtKill = SafeResult(stderrTask, 2000);
                    return new DetailWriteRunResult
                    {
                        Status = DetailWriteRunStatus.TimedOut,
                        Error = "The worker did not finish within " + timeout.TotalSeconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " s and was stopped.",
                        Stderr = Tail(stderrAtKill),
                        Progress = DetailWriteWorker.LastProgress(stderrAtKill),
                    };
                }
                proc.WaitForExit(); // flush async readers

                var stdout = SafeResult(stdoutTask, 5000);
                var stderrAll = SafeResult(stderrTask, 5000);
                var progress = DetailWriteWorker.LastProgress(stderrAll);
                var stderr = Tail(stderrAll);
                int exitCode = proc.ExitCode;
                var response = DetailWriteWorker.ParseResponse(stdout);
                if (response == null)
                {
                    return new DetailWriteRunResult
                    {
                        Status = DetailWriteRunStatus.Crashed,
                        ExitCode = exitCode,
                        Error = "The worker exited (code " + exitCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + ") without a result.",
                        Stderr = stderr,
                        Progress = progress,
                    };
                }
                return new DetailWriteRunResult
                {
                    Status = response.Ok ? DetailWriteRunStatus.Ok : DetailWriteRunStatus.Failed,
                    RowsAffected = response.RowsAffected,
                    Error = response.Error,
                    SqlState = response.SqlState,
                    ErrorType = response.ErrorType,
                    ExitCode = exitCode,
                    Stderr = stderr,
                    Progress = progress,
                };
            }
            finally
            {
                proc?.Dispose();
            }
        }

        private static string SafeResult(Task<string> t, int waitMs)
        {
            try
            {
                return t.Wait(waitMs) ? (t.Result ?? string.Empty) : string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private static string Tail(string s)
        {
            s = (s ?? string.Empty).Trim();
            return s.Length <= 500 ? s : s.Substring(s.Length - 500);
        }
    }

    /// <summary>
    /// The worker side: <c>LacertMCP.Server.exe --detail-write-worker</c>.
    /// Reads one <see cref="DetailWriteRequest"/> from stdin, runs it with
    /// <c>ExecuteNonQuery</c>, writes one <see cref="DetailWriteResponse"/>
    /// line to stdout and returns the exit code. Starts nothing else (no MCP
    /// host, no logging, no session). Two request types only: the server's
    /// detail-row INSERT (no <c>op</c>), and the restore CLI's detail-row
    /// DELETE (<c>op = deleteDetailRow</c>, exact <see cref="DetailRowWriter.BuildDeleteSql"/>
    /// shape). Everything else is refused with exit 2.
    /// </summary>
    public static class DetailWriteWorker
    {
        public const string WorkerSwitch = "--detail-write-worker";

        /// <summary>Exit code: INSERT ran.</summary>
        public const int ExitOk = 0;
        /// <summary>Exit code: the driver / SQL reported an error (result line written).</summary>
        public const int ExitFailed = 1;
        /// <summary>Exit code: the request was unreadable or not a detail INSERT (result line written).</summary>
        public const int ExitBadRequest = 2;

        /// <summary>
        /// <see cref="DetailWriteRequest.Op"/> for the restore DELETE. The SQL
        /// must be exactly <see cref="DetailRowWriter.BuildDeleteSql"/>'s output
        /// (re-parsed and rebuilt byte for byte); the INSERT allow-list is
        /// separate and unchanged.
        /// </summary>
        public const string OpDeleteDetailRow = "deleteDetailRow";

        // Only a single-row detail INSERT built by DetailRowWriter is accepted,
        // so the worker can't be used as a general SQL runner.
        private static readonly Regex AllowedSql = new Regex(
            "^INSERT INTO \\[[A-Z0-9]{1,8}-Detail\\] \\([A-Za-z, ]+\\) VALUES \\(",
            RegexOptions.CultureInvariant);

        /// <summary>
        /// True when <paramref name="sql"/> is one statement ending in ")": no
        /// ";" or comment marker outside a quoted string literal ('' escapes a quote).
        /// </summary>
        internal static bool IsSingleStatement(string sql)
        {
            if (string.IsNullOrEmpty(sql)) return false;
            bool inQuote = false;
            for (int i = 0; i < sql.Length; i++)
            {
                char c = sql[i];
                if (c == '\'')
                {
                    if (inQuote && i + 1 < sql.Length && sql[i + 1] == '\'') { i++; continue; }
                    inQuote = !inQuote;
                    continue;
                }
                if (inQuote) continue;
                if (c == ';') return false;
                if ((c == '-' && i + 1 < sql.Length && sql[i + 1] == '-') || (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')) return false;
            }
            return !inQuote && sql.TrimEnd().EndsWith(")", StringComparison.Ordinal);
        }

        /// <summary>
        /// The restore DELETE grammar: exactly what <see cref="DetailRowWriter.BuildDeleteSql"/>
        /// builds (single statement on <c>[&lt;KEY&gt;-Detail]</c>, Series/Code/Suffix/
        /// StateAbbr/CityAbbr/Source/TSJ/Description always present, Prefix/Amount
        /// when written, canonical literals, nothing after the last condition).
        /// </summary>
        internal static bool IsAllowedDelete(string sql)
            => !string.IsNullOrEmpty(sql)
               && sql.StartsWith("DELETE FROM [", StringComparison.Ordinal)
               && DetailRowWriter.TryParseDeleteSql(sql, out _, out _);

        /// <summary>Round 11 — prefix of the progress lines the worker writes to stderr.</summary>
        public const string ProgressPrefix = "[worker] ";

        /// <summary>The text of the last progress line in <paramref name="stderr"/>, or null.</summary>
        public static string? LastProgress(string? stderr)
        {
            if (string.IsNullOrEmpty(stderr)) return null;
            string? last = null;
            foreach (var raw in stderr!.Split('\n'))
            {
                var line = raw.Trim();
                if (line.StartsWith(ProgressPrefix, StringComparison.Ordinal)) last = line.Substring(ProgressPrefix.Length).Trim();
            }
            return last;
        }

        /// <summary>
        /// Round 11 — the request bytes without a leading UTF-8 byte order mark. On
        /// .NET Framework, Process.Start builds the child's stdin writer from the
        /// console's input code page and turns AutoFlush on, which writes that
        /// encoding's preamble at once: under code page 65001 (UTF-8) the pipe starts
        /// with EF BB BF before the request (seen on the PC: "Encountered unexpected
        /// character 'ï'"). net48's ProcessStartInfo has no StandardInputEncoding, so
        /// the worker skips it.
        /// </summary>
        internal static ArraySegment<byte> WithoutByteOrderMark(byte[] bytes)
        {
            int start = 0;
            while (bytes.Length - start >= 3 && bytes[start] == 0xEF && bytes[start + 1] == 0xBB && bytes[start + 2] == 0xBF) start += 3;
            return new ArraySegment<byte>(bytes, start, bytes.Length - start);
        }

        public static bool IsWorkerInvocation(string[]? args)
            => args != null && args.Length > 0 && string.Equals(args[0], WorkerSwitch, StringComparison.Ordinal);

        /// <summary>Process entry: real stdin/stdout and the real ODBC driver.</summary>
        public static int RunMain()
        {
            using var stdin = Console.OpenStandardInput();
            using var stdout = Console.OpenStandardOutput();
            // Round 12 — with no live Intuit sign-in the Lacerte driver opens a sign-in
            // window and waits on it: answer "not signed in" and end at once instead.
            // Round 13 — the window can belong to Intuit's AccountServer, not this
            // process; one that appeared while the worker ran is closed before it ends.
            using var watch = SignInWindows.Watch(new SignInWatch(), seen =>
            {
                if (Interlocked.CompareExchange(ref _responded, 1, 0) != 0) return;
                try
                {
                    var (closed, left) = SignInWindows.Close(seen.NewIntuitWindows, TimeSpan.FromSeconds(2));
                    WriteUnguarded(stdout, new DetailWriteResponse
                    {
                        Ok = false,
                        Error = NotSignedInError(seen.Describe(), Volatile.Read(ref _lastStep), SignInWindows.ClosedNote(closed, left)),
                        ErrorType = ErrorTypeNotSignedIn,
                    });
                    Console.Error.WriteLine(ProgressPrefix + "stopped: a sign-in window opened (" + seen.Describe() + ")");
                }
                catch (Exception)
                {
                    // the exit below still ends it
                }
                SignInWindows.TerminateThisProcess(ExitFailed);
            }, TimeSpan.FromMilliseconds(250));
            return Run(stdin, stdout, cs => new OdbcConnection(cs), Console.Error);
        }

        /// <summary>Round 12 — <see cref="DetailWriteResponse.ErrorType"/> when the driver opened a sign-in window.</summary>
        public const string ErrorTypeNotSignedIn = "NotSignedIn";

        private static int _responded;
        private static string? _lastStep;

        /// <summary>Round 12 — the worker's answer when the driver opened a window instead of running the statement.</summary>
        public static string NotSignedInError(string window, string? lastStep)
            => NotSignedInError(window, lastStep, null);

        /// <summary>Round 13 — with what happened to the window (<see cref="SignInWindows.ClosedNote"/>).</summary>
        public static string NotSignedInError(string window, string? lastStep, string? closedNote)
            => "Not signed in: a sign-in window opened (" + window + ") while the worker waited on the Lacerte ODBC driver, instead of the statement running, "
               + "which means lacerte-mcp on this PC has no live Lacerte (Intuit) sign-in. The worker stopped at once"
               + (string.IsNullOrEmpty(lastStep) ? "" : " (its last step: " + lastStep + ")")
               + (string.IsNullOrEmpty(closedNote) ? "" : "; it " + closedNote)
               + ". Sign in (`lacerte-mcp login` in a normal PowerShell window, finish the Intuit window), then run this again.";

        /// <summary>Testable core.</summary>
        public static int Run(Stream input, Stream output, Func<string, DbConnection> connectionFactory)
            => Run(input, output, connectionFactory, null);

        /// <summary>Testable core; <paramref name="progress"/> gets the "[worker] …" lines (stderr in production).</summary>
        public static int Run(Stream input, Stream output, Func<string, DbConnection> connectionFactory, TextWriter? progress)
        {
            void Report(string step)
            {
                Volatile.Write(ref _lastStep, step);
                try { progress?.WriteLine(ProgressPrefix + step); progress?.Flush(); }
                catch (Exception) { /* diagnostics only */ }
            }
            DetailWriteResponse response;
            int exit;
            DetailWriteRequest? request = null;
            try
            {
                using var ms = new MemoryStream();
                input.CopyTo(ms);
                var body = WithoutByteOrderMark(ms.ToArray());
                using var json = new MemoryStream(body.Array!, body.Offset, body.Count, writable: false);
                request = (DetailWriteRequest?)new DataContractJsonSerializer(typeof(DetailWriteRequest)).ReadObject(json);
            }
            catch (Exception ex)
            {
                response = new DetailWriteResponse { Ok = false, Error = "Unreadable request: " + ex.Message, ErrorType = ex.GetType().Name };
                Write(output, response);
                return ExitBadRequest;
            }

            if (request == null || string.IsNullOrWhiteSpace(request.ConnectionString) || string.IsNullOrEmpty(request.Sql))
            {
                Write(output, new DetailWriteResponse { Ok = false, Error = "Request must carry connectionString and sql.", ErrorType = "BadRequest" });
                return ExitBadRequest;
            }
            if (request.Op == null)
            {
                if (!AllowedSql.IsMatch(request.Sql) || !IsSingleStatement(request.Sql!))
                {
                    Write(output, new DetailWriteResponse { Ok = false, Error = "Only a detail-row INSERT is accepted.", ErrorType = "BadRequest" });
                    return ExitBadRequest;
                }
            }
            else if (string.Equals(request.Op, OpDeleteDetailRow, StringComparison.Ordinal))
            {
                if (!IsAllowedDelete(request.Sql!))
                {
                    Write(output, new DetailWriteResponse
                    {
                        Ok = false,
                        Error = "Only a single detail-row DELETE naming every written column (as lacerte-mcp detail-restore builds it) is accepted.",
                        ErrorType = "BadRequest",
                    });
                    return ExitBadRequest;
                }
            }
            else
            {
                Write(output, new DetailWriteResponse { Ok = false, Error = "Unknown request op.", ErrorType = "BadRequest" });
                return ExitBadRequest;
            }

            try
            {
                var clock = Stopwatch.StartNew();
                Report("connecting");
                using var conn = connectionFactory(request.ConnectionString!);
                conn.Open();
                var connectedMs = clock.ElapsedMilliseconds;
                Report("connected in " + connectedMs.ToString(System.Globalization.CultureInfo.InvariantCulture) + " ms; running the "
                    + (request.Op == null ? "INSERT" : "DELETE"));
                using var cmd = conn.CreateCommand();
                cmd.CommandText = request.Sql;
                int n = cmd.ExecuteNonQuery();
                Report("the " + (request.Op == null ? "INSERT" : "DELETE") + " finished in "
                    + (clock.ElapsedMilliseconds - connectedMs).ToString(System.Globalization.CultureInfo.InvariantCulture) + " ms");
                response = new DetailWriteResponse { Ok = true, RowsAffected = n };
                exit = ExitOk;
            }
            catch (OdbcException ex)
            {
                string? state = null;
                string message = ex.Message;
                try
                {
                    if (ex.Errors != null && ex.Errors.Count > 0)
                    {
                        state = ex.Errors[0]?.SQLState;
                        message = ex.Errors[0]?.Message ?? ex.Message;
                    }
                }
                catch (Exception) { /* keep ex.Message */ }
                response = new DetailWriteResponse { Ok = false, Error = message, SqlState = state, ErrorType = ex.GetType().Name };
                exit = ExitFailed;
            }
            catch (Exception ex)
            {
                response = new DetailWriteResponse { Ok = false, Error = ex.Message, ErrorType = ex.GetType().Name };
                exit = ExitFailed;
            }
            Write(output, response);
            return exit;
        }

        internal static byte[] Serialize<T>(T value)
        {
            using var ms = new MemoryStream();
            new DataContractJsonSerializer(typeof(T)).WriteObject(ms, value);
            return ms.ToArray();
        }

        private static void Write(Stream output, DetailWriteResponse response)
        {
            // The sign-in window watch (RunMain) answers only while nothing else has.
            Interlocked.Exchange(ref _responded, 1);
            WriteUnguarded(output, response);
        }

        private static void WriteUnguarded(Stream output, DetailWriteResponse response)
        {
            var bytes = Serialize(response);
            output.Write(bytes, 0, bytes.Length);
            output.WriteByte((byte)'\n');
            output.Flush();
        }

        /// <summary>
        /// The last stdout line that parses as a result object, or null. Lines
        /// before it (anything a driver might print) are ignored.
        /// </summary>
        public static DetailWriteResponse? ParseResponse(string? stdout)
        {
            if (string.IsNullOrWhiteSpace(stdout)) return null;
            var lines = stdout!.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                var line = lines[i].Trim();
                if (!line.StartsWith("{", StringComparison.Ordinal) || line.IndexOf("\"ok\"", StringComparison.Ordinal) < 0) continue;
                try
                {
                    using var ms = new MemoryStream(Encoding.UTF8.GetBytes(line));
                    var r = new DataContractJsonSerializer(typeof(DetailWriteResponse)).ReadObject(ms) as DetailWriteResponse;
                    if (r != null) return r;
                }
                catch (Exception)
                {
                    // not a result line
                }
            }
            return null;
        }
    }
}
