using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LacertMCP.Server.Errors;

namespace LacertMCP.Server.Session
{
    /// <summary>Which tax year a Lacerte sign-in is asked for, and why.</summary>
    public sealed class TaxYearChoice
    {
        public TaxYearChoice(IReadOnlyList<int> candidates, bool isExplicit, string source)
        {
            if (candidates == null || candidates.Count == 0) throw new ArgumentException("At least one year is needed.", nameof(candidates));
            Candidates = candidates;
            IsExplicit = isExplicit;
            Source = source;
        }

        /// <summary>The year to ask for first.</summary>
        public int Year => Candidates[0];

        /// <summary>
        /// Years to ask for, in order. One entry when the year was chosen by a
        /// person or by configuration (<see cref="IsExplicit"/>); otherwise the
        /// detected years, newest first, so the SDK can rule out one that is not
        /// really installed.
        /// </summary>
        public IReadOnlyList<int> Candidates { get; }

        /// <summary>True when a person or configuration named the year: it is then the only one tried.</summary>
        public bool IsExplicit { get; }

        /// <summary>Where the year came from, in words fit for a message.</summary>
        public string Source { get; }
    }

    /// <summary>The outcome of asking the SDK to sign in, one candidate year at a time.</summary>
    public sealed class TaxYearSignIn
    {
        public TaxYearSignIn(int status, int year, IReadOnlyList<int> tried, string source)
        {
            Status = status;
            Year = year;
            Tried = tried;
            Source = source;
        }

        public int Status { get; }
        /// <summary>The year the returned status belongs to.</summary>
        public int Year { get; }
        public IReadOnlyList<int> Tried { get; }
        public string Source { get; }

        /// <summary>"Tried tax year 2026 (the current calendar year)." / "Tried tax years 2026, then 2025 (…)."</summary>
        public string TriedNote => TaxYearDefault.TriedNote(Tried, Source);
    }

    /// <summary>
    /// The one rule for which tax year a sign-in (<c>ITPRegistration.Register</c>)
    /// is asked for, shared by the server and the CLI.
    ///
    /// <para>
    /// Before 2026-12-09 <c>lacerte-mcp register</c> / <c>login</c> defaulted to
    /// last calendar year and the server to the current one, so the two asked
    /// Lacerte for different years, and a "Lacerte setup required" answer did not
    /// say which year it was about.
    /// </para>
    ///
    /// <para>Order:</para>
    /// <list type="number">
    ///   <item><description>the year the caller named (<c>--tax-year</c>, the active session context);</description></item>
    ///   <item><description><c>LACERTE_DEFAULT_TAX_YEAR</c> (the installer writes it for the always-on server);</description></item>
    ///   <item><description>the newest Lacerte year installed under the data root: a
    ///     <c>{YY}Tax</c> folder that holds that year's <c>OPTION{YY}</c> or
    ///     <c>Setup{YY}</c> folder. A <c>{YY}Tax</c> folder with data folders only
    ///     (next year's, created before that program is installed) does not count;</description></item>
    ///   <item><description>last calendar year, then this one.</description></item>
    /// </list>
    /// For 3 and 4 the SDK has the last word: when it answers
    /// <c>LacerteTaxSetupRequired</c> for a year, the next candidate is tried
    /// (<see cref="SignIn"/>).
    /// </summary>
    public static class TaxYearDefault
    {
        public const string EnvVar = "LACERTE_DEFAULT_TAX_YEAR";
        public const string DataRootEnvVar = "LACERTE_DATA_ROOT";
        public const string DefaultDataRoot = @"C:\Lacerte";
        public const int Floor = 2018;

        /// <summary>How many detected years are offered to the SDK before giving up.</summary>
        public const int MaxCandidates = 3;

        private static readonly Regex YearFolder = new Regex(@"^(\d{2})tax$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>A configured default year, or null when unset or outside [2018, next year].</summary>
        public static int? Parse(string? raw, DateTime utcNow)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            return int.TryParse(raw!.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var y)
                   && y >= Floor && y <= utcNow.Year + 1
                ? y
                : (int?)null;
        }

        /// <summary>
        /// Tax years whose Lacerte program is installed under <paramref name="dataRoot"/>,
        /// newest first. Never throws; an unreadable or missing root gives an empty list.
        /// </summary>
        public static IReadOnlyList<int> InstalledYears(string? dataRoot)
        {
            var years = new List<int>();
            if (string.IsNullOrWhiteSpace(dataRoot)) return years;
            string[] dirs;
            try
            {
                if (!Directory.Exists(dataRoot)) return years;
                dirs = Directory.GetDirectories(dataRoot!);
            }
            catch (Exception)
            {
                return years;
            }

            foreach (var dir in dirs)
            {
                var m = YearFolder.Match(Path.GetFileName(dir) ?? string.Empty);
                if (!m.Success) continue;
                var yy = m.Groups[1].Value;
                var year = 2000 + int.Parse(yy, CultureInfo.InvariantCulture);
                if (year < Floor) continue;
                try
                {
                    // Directory.Exists is case-insensitive on Windows (OPTION25 / Option25).
                    if (Directory.Exists(Path.Combine(dir, "OPTION" + yy)) || Directory.Exists(Path.Combine(dir, "Setup" + yy)))
                    {
                        if (!years.Contains(year)) years.Add(year);
                    }
                }
                catch (Exception)
                {
                    // an unreadable year folder is not an installed year
                }
            }
            years.Sort((a, b) => b.CompareTo(a));
            return years;
        }

        /// <summary>The data root: <paramref name="configured"/> when set, else <c>C:\Lacerte</c>.</summary>
        public static string DataRoot(string? configured)
            => string.IsNullOrWhiteSpace(configured) ? DefaultDataRoot : configured!.Trim();

        /// <summary>
        /// Where the Lacerte program itself is installed on this PC. On a network
        /// setup the data root is a share that may hold only data folders, while
        /// each year's program (<c>OPTION{YY}</c> / <c>Setup{YY}</c>) stays here.
        /// </summary>
        public const string ProgramRoot = DefaultDataRoot;

        /// <summary>
        /// Installed years for the configured data root (null = <c>C:\Lacerte</c>),
        /// newest first: those under the data root, else those under the program
        /// folder <c>C:\Lacerte</c>. <paramref name="foundUnder"/> says which folder they came from.
        /// </summary>
        public static IReadOnlyList<int> InstalledYearsFor(string? configuredRoot, out string foundUnder)
            => InstalledYearsFor(configuredRoot, ProgramRoot, out foundUnder);

        public static IReadOnlyList<int> InstalledYearsFor(string? configuredRoot, string programRoot, out string foundUnder)
        {
            var root = DataRoot(configuredRoot);
            foundUnder = root;
            // Round 6: the data root may name several folders (`;`); the first that
            // holds an installed year wins, then the program folder.
            var roots = DataRoots.Split(root);
            if (roots.Count == 0) roots = new[] { root };
            IReadOnlyList<int> years = Array.Empty<int>();
            foreach (var one in roots)
            {
                years = InstalledYears(one);
                if (years.Count > 0)
                {
                    foundUnder = one;
                    return years;
                }
            }
            if (roots.Any(r => string.Equals(r.TrimEnd('\\'), programRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))) return years;
            var program = InstalledYears(programRoot);
            if (program.Count > 0) foundUnder = programRoot;
            return program;
        }

        public static IReadOnlyList<int> InstalledYearsFor(string? configuredRoot) => InstalledYearsFor(configuredRoot, out _);

        public static TaxYearChoice Resolve(int? explicitYear, string? envValue, string? dataRoot, DateTime utcNow)
            => Resolve(explicitYear, "the year that was asked for", envValue, dataRoot, utcNow);

        /// <param name="explicitYear">A year named by the caller; wins over everything.</param>
        /// <param name="explicitSource">How to describe <paramref name="explicitYear"/> in a message.</param>
        /// <param name="envValue">The raw <c>LACERTE_DEFAULT_TAX_YEAR</c> value (invalid values are ignored).</param>
        /// <param name="dataRoot">Where to look for installed years (null = <c>C:\Lacerte</c>).</param>
        public static TaxYearChoice Resolve(int? explicitYear, string explicitSource, string? envValue, string? dataRoot, DateTime utcNow)
        {
            if (explicitYear.HasValue)
            {
                return new TaxYearChoice(new[] { explicitYear.Value }, true, explicitSource);
            }

            var configured = Parse(envValue, utcNow);
            if (configured.HasValue)
            {
                return new TaxYearChoice(new[] { configured.Value }, true, EnvVar);
            }

            var root = DataRoot(dataRoot);
            var installed = InstalledYearsFor(dataRoot, out var foundUnder);
            if (installed.Count > 0)
            {
                return new TaxYearChoice(installed.Take(MaxCandidates).ToList(), false,
                    installed.Count == 1
                        ? "the Lacerte year installed under " + foundUnder
                        : "the Lacerte years installed under " + foundUnder + ", newest first");
            }

            return new TaxYearChoice(new[] { utcNow.Year - 1, utcNow.Year }, false,
                "no installed Lacerte year was found under " + root + ", so last calendar year, then this one");
        }

        /// <summary>
        /// Asks the SDK to sign in for each candidate year in turn and stops at
        /// the first answer other than <c>LacerteTaxSetupRequired</c> (the SDK's
        /// "that year's Lacerte is not installed or not set up"). An explicit
        /// choice has one candidate, so it is asked once.
        /// </summary>
        /// <param name="register">Calls <c>Register</c> for one year and returns the mapped status.</param>
        public static TaxYearSignIn SignIn(TaxYearChoice choice, Func<int, int> register)
        {
            if (choice == null) throw new ArgumentNullException(nameof(choice));
            if (register == null) throw new ArgumentNullException(nameof(register));

            var tried = new List<int>();
            int status = StatusCodes.LacerteTaxSetupRequired;
            foreach (var year in choice.Candidates)
            {
                tried.Add(year);
                status = register(year);
                if (status != StatusCodes.LacerteTaxSetupRequired)
                {
                    return new TaxYearSignIn(status, year, tried, choice.Source);
                }
            }
            // Every candidate needs setup: report the first (newest) one.
            return new TaxYearSignIn(status, tried[0], tried, choice.Source);
        }

        /// <summary><see cref="SignIn"/> for a sign-in call that is asynchronous (the server's, with its retry wrapper).</summary>
        public static async Task<TaxYearSignIn> SignInAsync(TaxYearChoice choice, Func<int, Task<int>> register)
        {
            if (choice == null) throw new ArgumentNullException(nameof(choice));
            if (register == null) throw new ArgumentNullException(nameof(register));

            var tried = new List<int>();
            int status = StatusCodes.LacerteTaxSetupRequired;
            foreach (var year in choice.Candidates)
            {
                tried.Add(year);
                status = await register(year).ConfigureAwait(false);
                if (status != StatusCodes.LacerteTaxSetupRequired)
                {
                    return new TaxYearSignIn(status, year, tried, choice.Source);
                }
            }
            return new TaxYearSignIn(status, tried[0], tried, choice.Source);
        }

        /// <summary>"Tried tax year 2026 (LACERTE_DEFAULT_TAX_YEAR)." / "Tried tax years 2026, then 2025 (…)."</summary>
        public static string TriedNote(IReadOnlyList<int> tried, string source)
        {
            if (tried == null || tried.Count == 0) return string.Empty;
            var years = string.Join(", then ", tried.Select(y => y.ToString(CultureInfo.InvariantCulture)));
            return "Tried tax year" + (tried.Count > 1 ? "s " : " ") + years + " (" + source + ").";
        }
    }
}
