using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LacertMCP.Cli.Commands;
using LacertMCP.Server.Odbc;
using LacertMCP.Server.Session;
using LacertMCP.Server.Web;
using Xunit;

namespace LacertMCP.Tests.Cli
{
    /// <summary>
    /// Round 12 — from the v0.2.21 run on the office PC:
    /// the undo DELETE matched no row (exact Amount, <c>= ''</c> on blank text);
    /// the CLI waited forever on an Intuit sign-in window the ODBC driver opened;
    /// the server's sign-in dropped when Lacerte was closed;
    /// re-running an old unzipped installer would downgrade the install.
    /// </summary>
    public sealed class Round12Tests
    {
        // ---- the DELETE ------------------------------------------------------------------------

        private static DetailRow PcW2 => new DetailRow("11", "2", "3", "1000", "US", "", "Source", "Taxpayer", "", 2345.67, "MCP TEST");

        [Fact]
        public void Delete_ForThePcsSecondW2_MatchesWithinHalfACent_AndBlankOrNull()
        {
            Assert.Equal(
                "DELETE FROM [ZZTEST3-Detail] WHERE Series = 11 AND Prefix = 2 AND Code = 3 AND Suffix = 1000 AND StateAbbr = 'US' "
                + "AND (CityAbbr = '' OR CityAbbr IS NULL) AND Source = 'Source' AND TSJ = 'Taxpayer' "
                + "AND Amount >= 2345.665 AND Amount <= 2345.675 AND Description = 'MCP TEST'",
                DetailRowWriter.BuildDeleteSql("ZZTEST3", PcW2));
            Assert.StartsWith("SELECT COUNT(*) FROM [ZZTEST3-Detail] WHERE Series = 11 AND Prefix = 2", DetailRowWriter.BuildCountSql("ZZTEST3", PcW2));
        }

        [Theory]
        [InlineData(2345.67)]
        [InlineData(52000.5)]
        [InlineData(-0.01)]
        [InlineData(0.004)]
        [InlineData(0)]
        [InlineData(1234567.89)]
        [InlineData(0.123456789012)]
        public void Delete_RoundTripsThroughTheWorkersParser(double amount)
        {
            var row = PcW2 with { Amount = amount };
            var sql = DetailRowWriter.BuildDeleteSql("ZZTEST3", row);

            Assert.True(DetailRowWriter.TryParseDeleteSql(sql, out var key, out var parsed), sql);
            Assert.Equal("ZZTEST3", key);
            Assert.Equal(sql, DetailRowWriter.BuildDeleteSql(key, parsed!));
            Assert.True(DetailWriteWorker.IsAllowedDelete(sql));
        }

        private const string Head =
            "DELETE FROM [SMIT-Detail] WHERE Series = 11 AND Code = 1 AND Suffix = 1000 AND (StateAbbr = '' OR StateAbbr IS NULL) "
            + "AND (CityAbbr = '' OR CityAbbr IS NULL) AND Source = 'Source' AND TSJ = 'Taxpayer'";

        [Theory]
        [InlineData(Head + " AND Description = 'x' OR 1 = 1")]
        [InlineData(Head + " AND Description = 'x'; DELETE FROM [SMIT-Detail]")]
        [InlineData(Head + " AND Amount >= 52000 AND Amount <= 52001 AND Description = 'x'")]              // wider than half a cent
        [InlineData(Head + " AND Amount <= 52000.505 AND Amount >= 52000.495 AND Description = 'x'")]      // bounds swapped
        [InlineData(Head + " AND Amount >= 52000.495 AND Description = 'x'")]                              // one bound
        [InlineData(Head + " AND Amount >= 52000.495 AND Amount >= 52000.495 AND Description = 'x'")]
        [InlineData(Head + " AND Amount = 52000.5 AND Amount >= 52000.495 AND Amount <= 52000.505 AND Description = 'x'")]
        [InlineData("DELETE FROM [SMIT-Detail] WHERE Series = 11 AND Code = 1 AND Suffix = 1000 AND (StateAbbr = '' OR 1 = 1) AND (CityAbbr = '' OR CityAbbr IS NULL) AND Source = 'Source' AND TSJ = 'Taxpayer' AND Description = 'x'")]
        [InlineData("DELETE FROM [SMIT-Detail] WHERE Series = 11 AND Code = 1 AND Suffix = 1000 AND (StateAbbr = '' OR CityAbbr IS NULL) AND (CityAbbr = '' OR CityAbbr IS NULL) AND Source = 'Source' AND TSJ = 'Taxpayer' AND Description = 'x'")]
        [InlineData("DELETE FROM [SMIT-Detail] WHERE Series = 11 AND Code = 1 AND Suffix = 1000 AND (StateAbbr = '' OR StateAbbr IS NULL AND (CityAbbr = '' OR CityAbbr IS NULL) AND Source = 'Source' AND TSJ = 'Taxpayer' AND Description = 'x'")]
        [InlineData("DELETE FROM [SMIT-Detail] WHERE Series = 11 AND Code = 1 AND Suffix = 1000 AND (StateAbbr = 'CA' OR StateAbbr IS NULL) AND (CityAbbr = '' OR CityAbbr IS NULL) AND Source = 'Source' AND TSJ = 'Taxpayer' AND Description = 'x'")]
        [InlineData("DELETE FROM [SMIT-Detail] WHERE Series = 11 AND Code = 1 AND Suffix = 1000 AND (StateAbbr = '' OR StateAbbr IS NULL) AND (CityAbbr = '' OR CityAbbr IS NULL) AND (Source = '' OR Source IS NULL) AND TSJ = 'Taxpayer' AND (Description = '' OR Description IS NULL) OR 1 = 1")]
        public void Worker_RefusesAnythingButTheNewCanonicalDelete(string sql)
        {
            Assert.False(DetailWriteWorker.IsAllowedDelete(sql), sql);
        }

        [Fact]
        public void Worker_AcceptsTheCanonicalDelete_AndBlankDescription()
        {
            Assert.True(DetailWriteWorker.IsAllowedDelete(Head + " AND Amount >= 52000.495 AND Amount <= 52000.505 AND Description = 'x'"));
            Assert.True(DetailWriteWorker.IsAllowedDelete(Head + " AND (Description = '' OR Description IS NULL)"));
        }

        [Fact]
        public void Worker_NotSignedInAnswer_SaysWhatHappenedAndWhatToDo()
        {
            var text = DetailWriteWorker.NotSignedInError("\"Intuit Sign In\" (this process)", "connecting");
            Assert.StartsWith("Not signed in: a sign-in window opened (\"Intuit Sign In\" (this process)) while the worker waited on the Lacerte ODBC driver", text);
            Assert.Contains("(its last step: connecting)", text);
            Assert.Contains("lacerte-mcp login", text);
            Assert.Equal("NotSignedIn", DetailWriteWorker.ErrorTypeNotSignedIn);
        }

        // ---- the CLI never waits on a sign-in window -------------------------------------------

        private sealed class FakeSource : ISnapshotQuerySource
        {
            public Func<string, IReadOnlyList<IReadOnlyDictionary<string, object?>>> OnQuery = _ => new List<IReadOnlyDictionary<string, object?>>();
            public bool Disposed;
            public IReadOnlyList<IReadOnlyDictionary<string, object?>> Query(string sql) => OnQuery(sql);
            public void Dispose() => Disposed = true;
        }

        private sealed class EndCalled : Exception
        {
            public EndCalled(int code) : base("end " + code) { Code = code; }
            public int Code { get; }
        }

        private static (OdbcReadGuard Guard, StringWriter Err, List<int> Ends) NewGuard(Func<string?> window, TimeSpan? deadline = null)
        {
            var err = new StringWriter();
            var ends = new List<int>();
            var guard = new OdbcReadGuard
            {
                OwnWindow = window,
                SignInLikeWindows = () => new[] { "\"Intuit Sign In\" (lacerte-mcp, pid 42)" },
                IntuitWindows = () => Array.Empty<SignInWindows.WindowInfo>(),
                Record = null,
                Deadline = deadline,
                Poll = TimeSpan.FromMilliseconds(20),
                Stderr = err,
                End = code => ends.Add(code),
            };
            return (guard, err, ends);
        }

        [Fact]
        public void Guard_AReadThatAnswers_ReturnsItsRows_AndItsErrorsAsThemselves()
        {
            var (guard, err, ends) = NewGuard(() => null, TimeSpan.FromSeconds(30));
            var inner = new FakeSource();
            inner.OnQuery = sql => new List<IReadOnlyDictionary<string, object?>> { new Dictionary<string, object?> { ["sql"] = sql } };
            using (var source = OdbcReadGuard.Wrap(inner, guard))
            {
                Assert.Equal("SELECT 1", source.Query("SELECT 1").Single()["sql"]);
                Assert.Empty(((ISnapshotColumnWidths)source).TextColumnWidths("SELECT 1"));
                inner.OnQuery = _ => throw new InvalidDataException("driver said no");
                Assert.Equal("driver said no", Assert.Throws<InvalidDataException>(() => source.Query("SELECT 2")).Message);
            }
            Assert.True(inner.Disposed);
            Assert.Empty(ends);
            Assert.Equal(string.Empty, err.ToString());
        }

        [Fact]
        public void Guard_TheDriverOpensAWindow_StopsAtOnce_NotSignedIn()
        {
            using var release = new ManualResetEventSlim(false);
            int polls = 0;
            var (guard, err, ends) = NewGuard(() => Interlocked.Increment(ref polls) >= 3 ? "Intuit Sign In" : null);
            var inner = new FakeSource { OnQuery = _ => { release.Wait(TimeSpan.FromSeconds(30)); return new List<IReadOnlyDictionary<string, object?>>(); } };

            var ex = Assert.Throws<OperationCanceledException>(() => OdbcReadGuard.Wrap(inner, guard).Query("SELECT * FROM [ZZTEST3-Detail]"));
            release.Set();

            Assert.Equal(new[] { OdbcReadGuard.ExitNotSignedIn }, ends);
            var text = err.ToString();
            Assert.StartsWith("STOPPED: not signed in. A sign-in window opened (\"Intuit Sign In\" (this process)) instead of the read answering", text);
            Assert.Contains("lacerte-mcp login", text);
            Assert.Contains("`detail-restore plan`", text);
            Assert.Contains("not signed in", ex.Message);
        }

        [Fact]
        public void Guard_NoAnswerInTime_Stops_AndNamesTheSignInWindowsOpen()
        {
            using var release = new ManualResetEventSlim(false);
            var (guard, err, ends) = NewGuard(() => null, TimeSpan.FromMilliseconds(150));
            var inner = new FakeSource { OnQuery = _ => { release.Wait(TimeSpan.FromSeconds(30)); return new List<IReadOnlyDictionary<string, object?>>(); } };

            Assert.Throws<OperationCanceledException>(() => OdbcReadGuard.Wrap(inner, guard).Query("SELECT 1"));
            release.Set();

            Assert.Equal(new[] { OdbcReadGuard.ExitReadTimedOut }, ends);
            Assert.Contains("did not answer within 0 s (LACERTE_CLI_READ_SECONDS sets the limit; 0 = none)", err.ToString());
            Assert.Contains("A sign-in window is open on this PC: \"Intuit Sign In\" (lacerte-mcp, pid 42)", err.ToString());
        }

        [Theory]
        [InlineData(null, 120)]
        [InlineData("", 120)]
        [InlineData("abc", 120)]
        [InlineData("-5", 120)]
        [InlineData("0", -1)]
        [InlineData("3", 10)]
        [InlineData("300", 300)]
        [InlineData("99999", 3600)]
        public void Guard_ReadLimit_FromTheEnvironment(string? value, int seconds)
        {
            var d = OdbcReadGuard.DeadlineFrom(value);
            if (seconds < 0) Assert.Null(d);
            else Assert.Equal(TimeSpan.FromSeconds(seconds), d);
        }

        [Fact]
        public void SignInWindows_TitleHeuristic_AndThisTestProcessShowsNoWindow()
        {
            Assert.True(SignInWindows.LooksLikeSignIn("Intuit Sign In"));
            Assert.True(SignInWindows.LooksLikeSignIn("Sign-in to Lacerte"));
            Assert.False(SignInWindows.LooksLikeSignIn("Lacerte 2025 - Client List"));
            Assert.False(SignInWindows.LooksLikeSignIn(null));
            Assert.Null(SignInWindows.OwnVisibleWindow());
        }

        // ---- the server notes Lacerte opening and closing --------------------------------------

        [Fact]
        public void Activity_LacerteOpenedClosedRestarted()
        {
            var none = Array.Empty<string>();
            var w25 = new[] { "W25TAX (pid 100)" };
            Assert.Null(HttpServer.LacerteChange(null, none));
            Assert.Equal(("Lacerte is open on this PC", "W25TAX (pid 100)"), HttpServer.LacerteChange(null, w25));
            Assert.Equal(("Lacerte opened on this PC", "W25TAX (pid 100)"), HttpServer.LacerteChange(none, w25));
            Assert.Equal(("Lacerte closed on this PC", "was W25TAX (pid 100) (seen within 30 s)"), HttpServer.LacerteChange(w25, none));
            Assert.Equal(("Lacerte restarted on this PC", "was W25TAX (pid 100), now W25TAX (pid 200)"), HttpServer.LacerteChange(w25, new[] { "W25TAX (pid 200)" }));
            Assert.Null(HttpServer.LacerteChange(w25, new[] { "W25TAX (pid 100)" }));
        }

        // ---- the installer refuses to downgrade ------------------------------------------------

        private static string Installer()
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            {
                var candidate = Path.Combine(d.FullName, "scripts", "install-http.ps1");
                if (File.Exists(candidate)) return File.ReadAllText(candidate);
            }
            throw new FileNotFoundException("scripts/install-http.ps1");
        }

        [Fact]
        public void Installer_RefusesAnOlderReleaseThanTheInstall_BeforeStoppingAnything()
        {
            var script = Installer();
            Assert.Contains("[switch]$AllowDowngrade,", script);
            int guard = script.IndexOf("if ($haveVersion -and $thisVersion -and $thisVersion -lt $haveVersion)", StringComparison.Ordinal);
            int stop = script.IndexOf("Write-Host '==> Stopping any running copy'", StringComparison.Ordinal);
            Assert.True(guard > 0 && stop > guard, "the downgrade check must come before anything is stopped or copied");
            Assert.Contains("running it would put the older version back. Nothing was changed.", script);
            Assert.Contains("& \"<that folder>\\install-http.ps1\" -LiveDetailWrites:$false", script);
        }
    }
}
