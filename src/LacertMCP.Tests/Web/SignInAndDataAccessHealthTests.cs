using System;
using System.Collections.Generic;
using LacertMCP.Server.Bridge;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Odbc;
using LacertMCP.Server.Startup;
using LacertMCP.Server.Web;
using Xunit;

namespace LacertMCP.Tests.Web
{
    /// <summary>
    /// Round 3 (first real-data run, TY2025): what the server says while it is not
    /// signed in, when it starts <c>lacerte-mcp login</c> itself, and how it reports
    /// a Lacerte data component that can't load until Windows is restarted.
    /// </summary>
    public class SignInAndDataAccessHealthTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

        // ---------------------------------------------------------------
        // The "Lacerte sign-in" health row
        // ---------------------------------------------------------------

        [Fact]
        public void SignInRow_WhileAnAttemptRuns_SaysSigningIn_AndWhenItGivesUp()
        {
            var row = HttpServer.SignInCheck(Now.AddSeconds(-12), timedOut: false, lastResult: null, TimeSpan.FromSeconds(60), Now);
            Assert.Equal("bad", row.Status);
            Assert.Contains("Signing in to Lacerte (12 s so far; given up on at 60 s)", row.Summary);
            Assert.Contains("lacerte-mcp login", row.Fix);
        }

        [Fact]
        public void SignInRow_AfterTheSdkDidNotAnswer_SaysNoLiveSignIn_RunLogin()
        {
            var row = HttpServer.SignInCheck(null, timedOut: true, StartupRegistration.NoLiveSignIn, TimeSpan.FromSeconds(60), Now);
            Assert.Equal("bad", row.Status);
            Assert.StartsWith("No live Intuit sign-in", row.Summary);
            Assert.Contains("run `lacerte-mcp login`", row.Fix);
        }

        [Fact]
        public void SignInRow_AfterARefusal_KeepsTheSdkAnswer()
        {
            var row = HttpServer.SignInCheck(null, timedOut: false, "Lacerte did not grant access: LacerteTaxSetupRequired. Tried tax year 2026.", TimeSpan.FromSeconds(60), Now);
            Assert.StartsWith("Not signed in", row.Summary);
            Assert.Contains("Tried tax year 2026", row.Fix);
        }

        // ---------------------------------------------------------------
        // The server starting `lacerte-mcp login` itself
        // ---------------------------------------------------------------

        private static HttpServer.AutoSignIn Due(bool live = true, bool enabled = true, bool signedIn = false, double? minutesLeft = null,
            bool everSignedIn = false, bool timedOut = false, bool inProgress = false, bool loginRunning = false, DateTime? lastLaunch = null)
            => HttpServer.AutoSignInDue(live, enabled, signedIn, minutesLeft, everSignedIn, timedOut, inProgress, loginRunning, lastLaunch, Now);

        [Fact]
        public void AutoSignIn_NoLiveTicket_OpensTheSignIn_AtMostEvery30Minutes()
        {
            Assert.Equal(HttpServer.AutoSignIn.SignIn, Due(timedOut: true));
            Assert.Equal(HttpServer.AutoSignIn.None, Due(timedOut: true, lastLaunch: Now.AddMinutes(-10)));
            Assert.Equal(HttpServer.AutoSignIn.SignIn, Due(timedOut: true, lastLaunch: Now.AddMinutes(-31)));
        }

        [Fact]
        public void AutoSignIn_TwentyFourHoursRanOut_OpensTheSignIn()
            => Assert.Equal(HttpServer.AutoSignIn.SignIn, Due(signedIn: false, everSignedIn: true, minutesLeft: 0));

        [Fact]
        public void AutoSignIn_UnderFourHoursLeft_Refreshes_AtMostHourly()
        {
            Assert.Equal(HttpServer.AutoSignIn.None, Due(signedIn: true, everSignedIn: true, minutesLeft: 600));
            Assert.Equal(HttpServer.AutoSignIn.Refresh, Due(signedIn: true, everSignedIn: true, minutesLeft: 239));
            Assert.Equal(HttpServer.AutoSignIn.None, Due(signedIn: true, everSignedIn: true, minutesLeft: 239, lastLaunch: Now.AddMinutes(-20)));
            Assert.Equal(HttpServer.AutoSignIn.Refresh, Due(signedIn: true, everSignedIn: true, minutesLeft: 100, lastLaunch: Now.AddMinutes(-61)));
        }

        [Fact]
        public void AutoSignIn_NeverForAFailureASignInCannotFix_OrWhileOneIsUnderWay()
        {
            // Refused for another reason (no AppID, tax year not set up): a login window would not help.
            Assert.Equal(HttpServer.AutoSignIn.None, Due(signedIn: false, timedOut: false, everSignedIn: false));
            Assert.Equal(HttpServer.AutoSignIn.None, Due(timedOut: true, inProgress: true));
            Assert.Equal(HttpServer.AutoSignIn.None, Due(timedOut: true, loginRunning: true));
            Assert.Equal(HttpServer.AutoSignIn.None, Due(timedOut: true, enabled: false));
            Assert.Equal(HttpServer.AutoSignIn.None, Due(timedOut: true, live: false));
        }

        // ---------------------------------------------------------------
        // Lacerte's data component (needs a restart of Windows after the SDK install)
        // ---------------------------------------------------------------

        [Theory]
        [InlineData(2025, "ClientDataAccess.ClientDataAccess.2025")]
        [InlineData(2024, "ClientDataAccess.ClientDataAccess.2024")]
        [InlineData(2030, "ClientDataAccess.ClientDataAccess.2025")]   // not registered: the newest
        [InlineData(null, "ClientDataAccess.ClientDataAccess.2025")]
        public void DataComponent_IsPickedForTheSignInYear(int? year, string expected)
            => Assert.Equal(expected, DataAccessProbe.Pick(new[]
            {
                "ClientDataAccess.ClientDataAccess.2024", "ClientDataAccess.ClientDataAccess.2025", "Something.Else.2026",
            }, year));

        [Fact]
        public void DataComponent_TwoDigitYearNames_AreMatchedToo()
            => Assert.Equal("ClientDataAccess.ClientDataAccess.25",
                DataAccessProbe.Pick(new[] { "ClientDataAccess.ClientDataAccess.24", "ClientDataAccess.ClientDataAccess.25" }, 2025));

        [Fact]
        public void DataComponent_Names_AreLookedUpDirectly_NewestYearFirst()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
            var asked = new List<string>();
            var found = DataAccessProbe.RegisteredProgIds(2026, name =>
            {
                asked.Add(name);
                return name.EndsWith(".2025", StringComparison.Ordinal) || name.EndsWith(".24", StringComparison.Ordinal);
            });

            Assert.Equal(new[] { "ClientDataAccess.ClientDataAccess.2025", "ClientDataAccess.ClientDataAccess.24" }, found);
            Assert.Equal("ClientDataAccess.ClientDataAccess.2026", asked[0]);
            Assert.Contains("ClientDataAccess.ClientDataAccess", asked);          // the bare name too
            Assert.True(asked.Count < 30, "a handful of lookups, never a listing of the whole registry");
        }

        [Fact]
        public void DataComponent_NoneRegistered_IsNotChecked_AndAddsNoHealthRow()
        {
            var r = DataAccessProbe.TryCreate(2025, Array.Empty<string>(), _ => throw new InvalidOperationException("must not be called"));
            Assert.False(r.Checked);
            Assert.Null(HttpServer.DataAccessCheck(r));
        }

        [Fact]
        public void DataComponent_ThatLoads_IsOk()
        {
            var created = new List<string>();
            var r = DataAccessProbe.TryCreate(2025, new[] { "ClientDataAccess.ClientDataAccess.2025" }, created.Add);
            Assert.True(r.Ok);
            Assert.Equal(new[] { "ClientDataAccess.ClientDataAccess.2025" }, created);
            Assert.Equal("ok", HttpServer.DataAccessCheck(r)!.Status);
        }

        [Fact]
        public void DataComponent_MissingDll_IsBad_AndSaysRestartWindows()
        {
            var r = DataAccessProbe.TryCreate(2025, new[] { "ClientDataAccess.ClientDataAccess.2025" },
                _ => throw new System.IO.FileNotFoundException(
                    "Retrieving the COM class factory for component with CLSID {999EBD1D-0000-0000-0000-000000000000} failed due to the following error: 8007007e The specified module could not be found."));
            Assert.True(r.Checked);
            Assert.False(r.Ok);
            Assert.True(r.MissingModule);

            var row = HttpServer.DataAccessCheck(r)!;
            Assert.Equal("bad", row.Status);
            Assert.Contains("can't load in this server", row.Summary);
            Assert.StartsWith("Restart Windows after installing the Lacerte SDK", row.Fix);
        }

        [Fact]
        public void DataComponent_OtherFailure_IsAWarning_NotARestartClaim()
        {
            var r = DataAccessProbe.TryCreate(2025, new[] { "ClientDataAccess.ClientDataAccess.2025" },
                _ => throw new InvalidCastException("No such interface supported"));
            Assert.False(r.MissingModule);
            var row = HttpServer.DataAccessCheck(r)!;
            Assert.Equal("warn", row.Status);
            Assert.Contains("No such interface supported", row.Summary);
        }

        // ---------------------------------------------------------------
        // The driver's error is its own status, never "no such table"
        // ---------------------------------------------------------------

        [Theory]
        [InlineData("42S02")]
        [InlineData("HY000")]
        [InlineData("")]
        public void DriverLoadFailure_IsItsOwnStatus_WhateverTheSqlState(string sqlState)
        {
            const string message = "[CLIDSI] (90) Error occurred while retrieving data: Retrieving the COM class factory for component with CLSID {999EBD1D-0000-0000-0000-000000000000} failed due to the following error: 8007007e";
            var mapped = OdbcErrorMapper.MapSqlState(sqlState, message);
            Assert.Equal(SyntheticStatusCodes.DataDriverNotLoaded, mapped.StatusCode);

            // What an agent is told: the name, and to have Windows restarted (not "no such table").
            var error = new LacerteSDKError(mapped.StatusCode);
            Assert.Equal("DataDriverNotLoaded", error.StatusName);
            Assert.Contains("restart Windows", error.Remediation);
        }

        [Fact]
        public void MissingTable_IsStillDBNotSupported()
            => Assert.Equal(StatusCodes.DBNotSupported, OdbcErrorMapper.MapSqlState("42S02", "[CLIDSI] Table not found: DATA2-Subclient Info").StatusCode);

        // ---------------------------------------------------------------
        // Working directory
        // ---------------------------------------------------------------

        [Fact]
        public void WorkingDirectory_UnderWindows_MovesToTheInstallFolder()
        {
            var temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lacerte-mcp-cwd-" + Guid.NewGuid().ToString("N"));
            var server = System.IO.Path.Combine(temp, "server");
            System.IO.Directory.CreateDirectory(server);
            try
            {
                // No install.json: the program's own folder.
                Assert.Equal(server, WorkingDirectory.Choose(@"C:\WINDOWS\system32", @"C:\WINDOWS", server + @"\"));
                // An installed copy: the folder that holds install.json (and logs\).
                System.IO.File.WriteAllText(System.IO.Path.Combine(temp, "install.json"), "{}");
                Assert.Equal(temp, WorkingDirectory.Choose(@"C:\Windows\System32", @"C:\WINDOWS", server));
                // Anywhere else: stay.
                Assert.Null(WorkingDirectory.Choose(@"D:\work", @"C:\WINDOWS", server));
                Assert.Null(WorkingDirectory.Choose(@"C:\WINDOWSX\dir", @"C:\WINDOWS", server));
            }
            finally
            {
                try { System.IO.Directory.Delete(temp, recursive: true); } catch { }
            }
        }
    }
}
