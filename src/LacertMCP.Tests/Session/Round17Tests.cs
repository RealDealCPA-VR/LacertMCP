using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Odbc;
using LacertMCP.Server.Session;
using LacertMCP.Server.Tools;
using LacertMCP.Tests.Tools;
using ModelContextProtocol.Protocol;
using Xunit;

namespace LacertMCP.Tests.Session
{
    /// <summary>
    /// Round 17 — from Run 21 on the office PC (v0.2.26):
    /// <list type="bullet">
    ///   <item><description>the server's read made Lacerte's driver open an Intuit "Sign In" window behind Lacerte and answered 9207 "Lacerte is holding the data file" after 15 s; it now answers 9208 DataSignInRequired, naming the window, which it leaves open and brings to the front;</description></item>
    ///   <item><description><c>series</c> / <c>code</c> / <c>prefix</c> / <c>suffix</c> sent as JSON numbers gave only "An error occurred invoking …"; whole numbers are now taken as their digits, and other wrong types get a 9017 naming the argument.</description></item>
    /// </list>
    /// </summary>
    public sealed class Round17Tests
    {
        private static readonly IReadOnlyList<string> LacerteOpen = new[] { "W25TAX (pid 42)" };

        private static SignInWindows.WindowInfo Win(long handle, uint pid = 4410)
            => new SignInWindows.WindowInfo(new IntPtr(handle), "Sign In", "AccountServer", pid);

        private sealed class Windows
        {
            private readonly object _gate = new object();
            private readonly List<SignInWindows.WindowInfo> _open = new List<SignInWindows.WindowInfo>();
            public readonly List<SignInWindows.WindowInfo> Raised = new List<SignInWindows.WindowInfo>();
            public bool FrontAnswer = true;

            public void Open(SignInWindows.WindowInfo w) { lock (_gate) _open.Add(w); }
            public IReadOnlyList<SignInWindows.WindowInfo> Now() { lock (_gate) return _open.ToList(); }
            public bool Raise(SignInWindows.WindowInfo w) { lock (_gate) Raised.Add(w); return FrontAnswer; }
        }

        private static LacerteSessionManager Live(FakeDetailDb db, Windows windows)
        {
            var mgr = LiveDetailWriteHarness.NewLive();
            mgr.LiveReaderFactory = db.Factory;
            mgr.SignInWindowsNow = windows.Now;
            mgr.BringSignInToFront = windows.Raise;
            mgr.SignInPoll = TimeSpan.FromMilliseconds(20);
            return mgr;
        }

        // ---- the server's read and Intuit's Sign In window -----------------------------------------

        [Fact]
        public async Task ASignInWindowOpensDuringTheHeldCheck_Is9208AtOnce_NamesIt_AndBringsItToTheFront()
        {
            var db = new FakeDetailDb();
            var windows = new Windows();
            using var mgr = Live(db, windows);
            mgr.LacerteRunning = () => LacerteOpen;
            mgr.HeldCheckTimeout = TimeSpan.FromSeconds(15);
            using var release = new ManualResetEventSlim(false);
            db.FailReads = () =>
            {
                windows.Open(Win(1));   // the driver asks AccountServer for a sign-in, then waits on it
                release.Wait(TimeSpan.FromSeconds(15));
                return null;
            };

            var sw = Stopwatch.StartNew();
            var ex = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.ListClients());
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), "reported when the window opened, not after the 15 s check");
            Assert.Equal(SyntheticStatusCodes.DataSignInRequired, ex.StatusCode);
            Assert.Equal("\"Sign In\" (AccountServer, pid 4410)", ex.Context!["signInWindows"]);
            Assert.Equal(true, ex.Context["broughtToFront"]);
            var reason = (string)ex.Context["reason"]!;
            Assert.StartsWith("Lacerte's data driver is waiting on an Intuit sign-in. A one-row check read waited", reason);
            Assert.Contains("brought to the front", reason);
            Assert.Contains("this is not Lacerte holding the file", reason);
            Assert.Equal(new[] { Win(1).Handle }, windows.Raised.Select(w => w.Handle));

            // The read still waits on the window: the next call says so at once, without a new read.
            var sqlBefore = db.Sql.Count;
            var again = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.ListClients());
            Assert.Equal(SyntheticStatusCodes.DataSignInRequired, again.StatusCode);
            Assert.Contains("An earlier read of this folder has been waiting", (string)again.Context!["reason"]!);
            Assert.Equal(sqlBefore, db.Sql.Count);

            // The operator finishes the window: the same read works.
            release.Set();
            db.FailReads = null;
            await mgr.ListClients();
        }

        [Fact]
        public async Task ASignInWindowDuringTheRead_WithLacerteClosed_Is9208_NotATimeout()
        {
            var db = new FakeDetailDb();
            var windows = new Windows { FrontAnswer = false };
            using var mgr = Live(db, windows);
            mgr.LacerteRunning = () => Array.Empty<string>();
            mgr.LiveReadTimeout = TimeSpan.FromSeconds(30);
            using var release = new ManualResetEventSlim(false);
            db.FailReads = () => { windows.Open(Win(2)); release.Wait(TimeSpan.FromSeconds(15)); return null; };

            var ex = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.ListClients());
            Assert.Equal(SyntheticStatusCodes.DataSignInRequired, ex.StatusCode);
            Assert.Equal(false, ex.Context!["broughtToFront"]);
            Assert.Contains("look on the taskbar for \"Sign In\"", (string)ex.Context["reason"]!);
            Assert.StartsWith("Lacerte's data driver is waiting on an Intuit sign-in. The read waited", (string)ex.Context["reason"]!);
            release.Set();
        }

        [Fact]
        public async Task AWindowAlreadyOpen_WhenTheCheckRunsOut_Is9208_NotHeld()
        {
            // Open before the read (e.g. from the server's own sign-in): not new, but the read waits on it.
            var db = new FakeDetailDb();
            var windows = new Windows();
            windows.Open(Win(3));
            using var mgr = Live(db, windows);
            mgr.LacerteRunning = () => LacerteOpen;
            mgr.HeldCheckTimeout = TimeSpan.FromMilliseconds(200);
            using var release = new ManualResetEventSlim(false);
            db.FailReads = () => { release.Wait(TimeSpan.FromSeconds(15)); return null; };

            var ex = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.ListClients());
            Assert.Equal(SyntheticStatusCodes.DataSignInRequired, ex.StatusCode);
            Assert.Equal("\"Sign In\" (AccountServer, pid 4410)", ex.Context!["signInWindows"]);
            release.Set();
        }

        [Fact]
        public async Task AWindowAlreadyOpen_ButTheReadAnswers_ReadsWork()
        {
            var db = new FakeDetailDb();
            var windows = new Windows();
            windows.Open(Win(4));
            using var mgr = Live(db, windows);
            mgr.LacerteRunning = () => LacerteOpen;
            mgr.HeldCheckTimeout = TimeSpan.FromSeconds(5);

            await mgr.ListClients();
            Assert.Empty(windows.Raised);
        }

        [Fact]
        public async Task NoWindow_AHangingRead_IsStill9207()
        {
            var db = new FakeDetailDb();
            var windows = new Windows();
            using var mgr = Live(db, windows);
            mgr.LacerteRunning = () => LacerteOpen;
            mgr.HeldCheckTimeout = TimeSpan.FromMilliseconds(200);
            using var release = new ManualResetEventSlim(false);
            db.FailReads = () => { release.Wait(TimeSpan.FromSeconds(15)); return null; };

            var ex = await Assert.ThrowsAsync<LacerteSDKError>(() => mgr.ListClients());
            Assert.Equal(SyntheticStatusCodes.DataHeldByLacerte, ex.StatusCode);
            Assert.Empty(windows.Raised);
            release.Set();
        }

        [Fact]
        public void StatusCode9208_SaysItIsASignIn_AndWhatToDo()
        {
            Assert.Equal(9208, SyntheticStatusCodes.DataSignInRequired);
            var info = SyntheticStatusCodes.StatusTable[SyntheticStatusCodes.DataSignInRequired];
            Assert.Equal("DataSignInRequired", info.Name);
            Assert.Contains("not Lacerte holding the file", info.UserMessage);
            Assert.Contains("lacerte-mcp login", info.Remediation!);
            Assert.Contains("Don't retry in a loop", info.Remediation!);
        }

        // ---- argument types ---------------------------------------------------------------------------

        private static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement.Clone();

        private static readonly JsonElement Schema = Json(
            "{\"type\":\"object\",\"properties\":{" +
            "\"series\":{\"type\":\"string\"},\"code\":{\"type\":\"string\"},\"amount\":{\"type\":[\"number\",\"null\"]}," +
            "\"replaceIndex\":{\"type\":[\"integer\",\"null\"]},\"dryRun\":{\"type\":\"boolean\"},\"loose\":{}}}");

        private static IEnumerable<KeyValuePair<string, JsonElement>> Args(string json)
            => Json(json).EnumerateObject().Select(p => new KeyValuePair<string, JsonElement>(p.Name, p.Value.Clone())).ToList();

        [Fact]
        public void WholeNumbersForText_AreTakenAsTheirDigits_NumericTextForNumbers_AsNumbers()
        {
            var (coerced, wrong) = ToolArgumentCheck.CheckTypes(Schema,
                Args("{\"series\":11,\"code\":-7,\"amount\":\"54321.50\",\"replaceIndex\":\"0\",\"dryRun\":true,\"loose\":5}"));
            Assert.Empty(wrong);
            Assert.NotNull(coerced);
            Assert.Equal("11", coerced!["series"].GetString());
            Assert.Equal("-7", coerced["code"].GetString());
            Assert.Equal(54321.50m, coerced["amount"].GetDecimal());
            Assert.Equal(0, coerced["replaceIndex"].GetInt32());
            Assert.False(coerced.ContainsKey("dryRun"));
            Assert.False(coerced.ContainsKey("loose"));
        }

        [Fact]
        public void MatchingTypes_ChangeNothing()
        {
            var (coerced, wrong) = ToolArgumentCheck.CheckTypes(Schema,
                Args("{\"series\":\"11\",\"amount\":12,\"replaceIndex\":null,\"dryRun\":false,\"unknown\":1}"));
            Assert.Null(coerced);
            Assert.Empty(wrong);
        }

        [Fact]
        public void OtherWrongTypes_AreNamed()
        {
            var (_, wrong) = ToolArgumentCheck.CheckTypes(Schema,
                Args("{\"series\":1.5,\"dryRun\":\"true\",\"amount\":\"1,234\",\"replaceIndex\":2.5,\"code\":[1]}"));
            var byName = wrong.ToDictionary(w => w.Argument);
            Assert.Equal(5, wrong.Count);
            Assert.Equal(("string", "number"), (byName["series"].Expected, byName["series"].Got));
            Assert.Equal(("boolean", "string"), (byName["dryRun"].Expected, byName["dryRun"].Got));   // a switch is never guessed
            Assert.Equal(("number or null", "string"), (byName["amount"].Expected, byName["amount"].Got));
            Assert.Equal(("integer or null", "number"), (byName["replaceIndex"].Expected, byName["replaceIndex"].Got));
            Assert.Equal(("string", "array"), (byName["code"].Expected, byName["code"].Got));
        }

        [Fact]
        public async Task TypeRefusal_Is9017_NamingTheArgumentAndBothTypes()
        {
            var json = await ToolArgumentCheck.TypeRefusal("lacerte_detail_write",
                new[] { new ToolArgumentCheck.WrongType("dryRun", "boolean", "string") });
            var root = Json(json);
            Assert.False(root.GetProperty("success").GetBoolean());
            Assert.Equal(SyntheticStatusCodes.InvalidArgument, root.GetProperty("statusCode").GetInt32());
            var ctx = root.GetProperty("context");
            var w = ctx.GetProperty("wrongTypes").EnumerateArray().Single();
            Assert.Equal("dryRun", w.GetProperty("argument").GetString());
            Assert.Equal("boolean", w.GetProperty("expected").GetString());
            Assert.Equal("string", w.GetProperty("got").GetString());
            Assert.StartsWith("lacerte_detail_write: 'dryRun' must be a boolean (got a string). Nothing was run or written.", ctx.GetProperty("reason").GetString());
        }

        private static JsonElement Envelope(CallToolResult r)
            => JsonDocument.Parse(((TextContentBlock)r.Content.Single()).Text).RootElement;

        [Fact]
        public async Task OverTheWire_NumbersForSeriesCodePrefixSuffix_Work_AndAWrongSwitchIsNamed()
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var (client, host, session) = await ToolArgumentCheckTests.StartAsync(cts.Token);
            try
            {
                var before = (await session.ReadDetail("1001")).Count;
                var args = new Dictionary<string, object?>
                {
                    ["clientNumber"] = "1001",
                    ["series"] = 11,
                    ["code"] = 1,
                    ["prefix"] = 2,
                    ["suffix"] = 1000,
                    ["amount"] = 1,
                    ["description"] = "MCP 6.5",
                    ["dryRun"] = true,
                };
                var r = await client.CallToolAsync("lacerte_detail_write", args, cancellationToken: cts.Token);
                var ok = Envelope(r);
                Assert.True(ok.GetProperty("success").GetBoolean(), ok.ToString());
                Assert.True(ok.GetProperty("result").GetProperty("dryRun").GetBoolean());
                Assert.Equal(before, (await session.ReadDetail("1001")).Count);

                args["dryRun"] = "true";
                var refused = Envelope(await client.CallToolAsync("lacerte_detail_write", args, cancellationToken: cts.Token));
                Assert.False(refused.GetProperty("success").GetBoolean(), refused.ToString());
                Assert.Equal(SyntheticStatusCodes.InvalidArgument, refused.GetProperty("statusCode").GetInt32());
                Assert.Contains("'dryRun' must be a boolean (got a string)", refused.GetProperty("context").GetProperty("reason").GetString());
                Assert.Equal(before, (await session.ReadDetail("1001")).Count);
            }
            finally
            {
                await host.StopAsync(CancellationToken.None);
                host.Dispose();
                session.Dispose();
            }
        }
    }
}
