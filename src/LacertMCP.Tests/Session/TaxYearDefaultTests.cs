using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using LacertMCP.Server.Errors;
using LacertMCP.Server.Session;
using Xunit;

namespace LacertMCP.Tests.Session
{
    /// <summary>
    /// The one rule for which tax year a Lacerte sign-in asks for
    /// (<see cref="TaxYearDefault"/>), shared by the server and the CLI. Before it,
    /// the CLI asked for last calendar year and the server for the current one.
    /// </summary>
    public sealed class TaxYearDefaultTests : IDisposable
    {
        private static readonly DateTime Dec2026 = new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc);
        private readonly string _root;

        public TaxYearDefaultTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "lacerte-mcp-taxyear-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, recursive: true); } catch { /* best-effort */ }
        }

        private void Folder(params string[] parts)
            => Directory.CreateDirectory(Path.Combine(_root, Path.Combine(parts)));

        /// <summary>The office PC's layout: TY24 and TY25 installed, a planner folder, and next year's data folders only.</summary>
        private void OfficePcLayout()
        {
            Folder("24tax", "OPTION24"); Folder("24tax", "Setup24"); Folder("24tax", "IDATA");
            Folder("25tax", "OPTION25"); Folder("25tax", "Setup25"); Folder("25tax", "IDATA");
            Folder("25taxpln", "OPTION25");
            Folder("26TAX", "CData"); Folder("26TAX", "NData"); Folder("26TAX", "PData"); Folder("26TAX", "SData");
        }

        [Theory]
        [InlineData("2025", 2025)]
        [InlineData(" 2027 ", 2027)]
        [InlineData("2018", 2018)]
        public void Parse_AcceptsYearsFrom2018ToNextYear(string raw, int expected)
            => Assert.Equal(expected, TaxYearDefault.Parse(raw, Dec2026));

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("abc")]
        [InlineData("2017")]
        [InlineData("2028")]
        public void Parse_IgnoresAnythingElse(string? raw)
            => Assert.Null(TaxYearDefault.Parse(raw, Dec2026));

        [Fact]
        public void InstalledYears_CountsOnlyYearFoldersThatHoldTheProgramsOwnFolders()
        {
            OfficePcLayout();
            Folder("17tax", "OPTION17");   // before the SDK's 2018 floor
            Folder("Backup", "OPTION25");  // not a year folder

            // 26TAX has data folders only (no 2026 program); 25taxpln is the Tax Planner.
            Assert.Equal(new[] { 2025, 2024 }, TaxYearDefault.InstalledYears(_root));
        }

        [Fact]
        public void InstalledYears_SetupFolderAloneCounts()
        {
            Folder("23Tax", "Setup23");
            Assert.Equal(new[] { 2023 }, TaxYearDefault.InstalledYears(_root));
        }

        [Fact]
        public void InstalledYears_MissingOrEmptyRoot_IsEmpty()
        {
            Assert.Empty(TaxYearDefault.InstalledYears(Path.Combine(_root, "nope")));
            Assert.Empty(TaxYearDefault.InstalledYears(null));
            Assert.Empty(TaxYearDefault.InstalledYears(_root));
        }

        [Fact]
        public void Resolve_NamedYearWinsAndIsTheOnlyCandidate()
        {
            OfficePcLayout();
            var c = TaxYearDefault.Resolve(2024, "2026", _root, Dec2026);
            Assert.Equal(new[] { 2024 }, c.Candidates);
            Assert.True(c.IsExplicit);
        }

        [Fact]
        public void Resolve_ConfiguredYearBeatsDetection()
        {
            OfficePcLayout();
            var c = TaxYearDefault.Resolve(null, "2024", _root, Dec2026);
            Assert.Equal(new[] { 2024 }, c.Candidates);
            Assert.True(c.IsExplicit);
            Assert.Equal(TaxYearDefault.EnvVar, c.Source);
        }

        [Fact]
        public void Resolve_NothingConfigured_NewestInstalledYearFirst()
        {
            OfficePcLayout();
            var c = TaxYearDefault.Resolve(null, null, _root, Dec2026);
            Assert.Equal(2025, c.Year);
            Assert.Equal(new[] { 2025, 2024 }, c.Candidates);
            Assert.False(c.IsExplicit);
            Assert.Contains(_root, c.Source);
        }

        [Fact]
        public void Resolve_InvalidConfiguredYear_IsIgnored()
        {
            OfficePcLayout();
            Assert.Equal(2025, TaxYearDefault.Resolve(null, "20255", _root, Dec2026).Year);
        }

        [Fact]
        public void Resolve_NoInstalledYearFound_LastCalendarYearThenThisOne()
        {
            var c = TaxYearDefault.Resolve(null, null, _root, Dec2026);
            Assert.Equal(new[] { 2025, 2026 }, c.Candidates);
            Assert.False(c.IsExplicit);
            Assert.Contains("no installed Lacerte year was found", c.Source);
        }

        [Fact]
        public void Resolve_OffersAtMostThreeDetectedYears()
        {
            foreach (var yy in new[] { "21", "22", "23", "24", "25" }) Folder(yy + "tax", "OPTION" + yy);
            Assert.Equal(new[] { 2025, 2024, 2023 }, TaxYearDefault.Resolve(null, null, _root, Dec2026).Candidates);
        }

        [Fact]
        public void SignIn_SkipsAYearLacerteSaysIsNotSetUp()
        {
            var choice = new TaxYearChoice(new[] { 2026, 2025, 2024 }, false, "detected");
            var asked = new List<int>();
            var r = TaxYearDefault.SignIn(choice, y =>
            {
                asked.Add(y);
                return y == 2026 ? StatusCodes.LacerteTaxSetupRequired : StatusCodes.AccessGranted;
            });

            Assert.Equal(StatusCodes.AccessGranted, r.Status);
            Assert.Equal(2025, r.Year);
            Assert.Equal(new[] { 2026, 2025 }, asked);
            Assert.Equal(new[] { 2026, 2025 }, r.Tried);
        }

        [Fact]
        public void SignIn_StopsAtAnyOtherAnswer()
        {
            var choice = new TaxYearChoice(new[] { 2025, 2024 }, false, "detected");
            var asked = new List<int>();
            var r = TaxYearDefault.SignIn(choice, y => { asked.Add(y); return StatusCodes.NotSignedIn; });

            // Not signed in is not about the year: asking again would open a second sign-in window.
            Assert.Equal(StatusCodes.NotSignedIn, r.Status);
            Assert.Equal(new[] { 2025 }, asked);
        }

        [Fact]
        public void SignIn_NamedYear_IsAskedOnce()
        {
            var choice = TaxYearDefault.Resolve(2026, null, _root, Dec2026);
            var calls = 0;
            var r = TaxYearDefault.SignIn(choice, _ => { calls++; return StatusCodes.LacerteTaxSetupRequired; });

            Assert.Equal(1, calls);
            Assert.Equal(StatusCodes.LacerteTaxSetupRequired, r.Status);
            Assert.Equal(2026, r.Year);
        }

        [Fact]
        public void SignIn_EveryYearNeedsSetup_ReportsTheFirstAndListsAll()
        {
            var choice = new TaxYearChoice(new[] { 2026, 2025 }, false, "the Lacerte years installed under C:\\Lacerte, newest first");
            var r = TaxYearDefault.SignIn(choice, _ => StatusCodes.LacerteTaxSetupRequired);

            Assert.Equal(StatusCodes.LacerteTaxSetupRequired, r.Status);
            Assert.Equal(2026, r.Year);
            Assert.Equal("Tried tax years 2026, then 2025 (the Lacerte years installed under C:\\Lacerte, newest first).", r.TriedNote);
        }

        [Fact]
        public async Task SignInAsync_FollowsTheSameRule()
        {
            var choice = new TaxYearChoice(new[] { 2026, 2025 }, false, "detected");
            var r = await TaxYearDefault.SignInAsync(choice,
                y => Task.FromResult(y == 2026 ? StatusCodes.LacerteTaxSetupRequired : StatusCodes.AccessGranted));

            Assert.Equal(2025, r.Year);
            Assert.Equal(new[] { 2026, 2025 }, r.Tried);
        }

        [Fact]
        public void TriedNote_OneYear()
            => Assert.Equal("Tried tax year 2026 (LACERTE_DEFAULT_TAX_YEAR).",
                TaxYearDefault.TriedNote(new[] { 2026 }, TaxYearDefault.EnvVar));

        [Fact]
        public void SetupRequiredText_IsAboutTheYear_AndSaysHowToChooseOne()
        {
            var info = StatusCodes.GetStatusInfo(StatusCodes.LacerteTaxSetupRequired);
            Assert.Contains("tax year", info.UserMessage);
            Assert.Contains("--tax-year", info.Remediation);
            Assert.Contains(TaxYearDefault.EnvVar, info.Remediation);
            Assert.DoesNotContain("TY18+", info.Remediation);
        }
    }
}
