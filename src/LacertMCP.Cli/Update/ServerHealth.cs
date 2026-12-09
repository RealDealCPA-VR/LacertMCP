using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;

namespace LacertMCP.Cli.Update
{
    /// <summary>One row of the always-on server's <c>/healthz</c> answer.</summary>
    public sealed class HealthRow
    {
        public string Name { get; set; } = string.Empty;
        /// <summary>"ok", "warn" or "bad".</summary>
        public string Status { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public string? Fix { get; set; }
    }

    /// <summary>What <c>http://localhost:port/healthz</c> said.</summary>
    public sealed class HealthzAnswer
    {
        /// <summary>Something answered on the port (any HTTP status).</summary>
        public bool Answered { get; set; }
        public int Status { get; set; }
        public List<HealthRow> Checks { get; } = new List<HealthRow>();
        /// <summary>200: every check passes (warnings allowed).</summary>
        public bool Ready => Answered && Status == 200;
        public IEnumerable<HealthRow> Failing => Checks.Where(c => c.Status == "bad");

        public static HealthzAnswer None() => new HealthzAnswer();

        /// <summary>"Lacerte sign-in: No live Intuit sign-in. …" for each failing check.</summary>
        public string DescribeFailing()
        {
            var bad = Failing.ToList();
            if (bad.Count == 0) return "HTTP " + Status;
            return string.Join(" | ", bad.Select(c => c.Name + ": " + c.Summary));
        }

        public string? FixForFailing()
        {
            var fixes = Failing.Where(c => !string.IsNullOrWhiteSpace(c.Fix)).Select(c => c.Fix!.Trim()).Distinct().ToList();
            return fixes.Count == 0 ? null : string.Join(" ", fixes);
        }

        /// <summary>Reads the JSON body of a /healthz answer (anything unreadable leaves no checks).</summary>
        public static HealthzAnswer Parse(int status, string? body)
        {
            var answer = new HealthzAnswer { Answered = true, Status = status };
            if (string.IsNullOrWhiteSpace(body)) return answer;
            try
            {
                using var doc = JsonDocument.Parse(body!);
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("checks", out var checks) && checks.ValueKind == JsonValueKind.Array)
                {
                    foreach (var c in checks.EnumerateArray())
                    {
                        if (c.ValueKind != JsonValueKind.Object) continue;
                        string S(string name) => c.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
                        var fix = S("fix");
                        answer.Checks.Add(new HealthRow { Name = S("name"), Status = S("status"), Summary = S("summary"), Fix = fix.Length == 0 ? null : fix });
                    }
                }
            }
            catch (JsonException)
            {
                // Not this server's JSON: answered, nothing more to say.
            }
            return answer;
        }
    }

    /// <summary>Talks to the always-on server on this PC (loopback only, which the server treats as the operator).</summary>
    public static class ServerHealth
    {
        public const int DefaultPort = 8767;

        /// <summary>The port from <c>install.json</c> (default 8767).</summary>
        public static int Port(string? installJsonPath)
        {
            try
            {
                if (!string.IsNullOrEmpty(installJsonPath) && File.Exists(installJsonPath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(installJsonPath!));
                    if (doc.RootElement.TryGetProperty("port", out var p) && p.ValueKind == JsonValueKind.Number
                        && p.TryGetInt32(out var port) && port > 0 && port < 65536) return port;
                }
            }
            catch (Exception)
            {
                // fall through to the default
            }
            return DefaultPort;
        }

        /// <summary>GET /healthz. A 503 with the server's JSON is an answer, not a failure.</summary>
        public static HealthzAnswer Get(int port, int timeoutMs = 10000)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("http://localhost:" + port + "/healthz");
                req.Method = "GET";
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.Proxy = null;
                using var res = (HttpWebResponse)req.GetResponse();
                return HealthzAnswer.Parse((int)res.StatusCode, ReadBody(res));
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse res)
            {
                using (res) return HealthzAnswer.Parse((int)res.StatusCode, ReadBody(res));
            }
            catch (Exception)
            {
                return HealthzAnswer.None();
            }
        }

        /// <summary>
        /// Asks the running server to sign in again now (what the control page's
        /// Reconnect does). Used after <c>lacerte-mcp login</c>: the server's own
        /// sign-in gave up while there was no live Intuit ticket.
        /// </summary>
        public static (bool Answered, bool Ok, string? Message) Reconnect(int port, int timeoutMs = 90000)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("http://localhost:" + port + "/api/reconnect");
                req.Method = "POST";
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.Proxy = null;
                req.ContentType = "application/json";
                req.Headers["X-Lacerte-Admin"] = "1";
                var body = Encoding.UTF8.GetBytes("{}");
                req.ContentLength = body.Length;
                using (var s = req.GetRequestStream()) s.Write(body, 0, body.Length);
                using var res = (HttpWebResponse)req.GetResponse();
                return ParseReconnect(ReadBody(res));
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse res)
            {
                using (res) return (true, false, "HTTP " + (int)res.StatusCode + " " + ReadBody(res));
            }
            catch (Exception)
            {
                return (false, false, null);
            }
        }

        internal static (bool Answered, bool Ok, string? Message) ParseReconnect(string? body)
        {
            try
            {
                using var doc = JsonDocument.Parse(body ?? string.Empty);
                var ok = doc.RootElement.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
                var message = doc.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
                return (true, ok, message);
            }
            catch (JsonException)
            {
                return (true, false, null);
            }
        }

        private static string ReadBody(HttpWebResponse res)
        {
            try
            {
                using var stream = res.GetResponseStream();
                if (stream == null) return string.Empty;
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return reader.ReadToEnd();
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }
    }
}
