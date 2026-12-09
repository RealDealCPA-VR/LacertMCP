using System;
using System.IO;
using System.Text.Json;
using LacertMCP.Server.Session;

namespace LacertMCP.Cli.Commands
{
    /// <summary>
    /// The tax year <c>register</c> / <c>login</c> sign in for: the server's rule
    /// (<see cref="TaxYearDefault"/>) plus what only the CLI has to look up. The
    /// always-on server gets its settings from the Startup launcher's environment,
    /// which a console doesn't share, so the CLI reads the same values from
    /// <c>install.json</c> (written by <c>install-http.ps1</c>) and ends up on the
    /// year the server uses.
    /// </summary>
    public static class CliTaxYear
    {
        public const string OptionSource = "--tax-year";

        /// <summary>A year the operator typed.</summary>
        public static TaxYearChoice Explicit(int year) => new TaxYearChoice(new[] { year }, true, OptionSource);

        public static string InstallJsonPath()
            => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "install.json"));

        public static TaxYearChoice Resolve(int? optionYear)
            => Resolve(optionYear, Environment.GetEnvironmentVariable, InstallJsonPath(), DateTime.UtcNow);

        public static TaxYearChoice Resolve(int? optionYear, Func<string, string?> env, string? installJsonPath, DateTime utcNow)
        {
            if (optionYear.HasValue) return Explicit(optionYear.Value);

            var envYear = env(TaxYearDefault.EnvVar);
            var dataRoot = env(TaxYearDefault.DataRootEnvVar);
            ReadInstallJson(installJsonPath, out var installYear, out var installRoot);

            if (TaxYearDefault.Parse(envYear, utcNow) == null && installYear.HasValue
                && TaxYearDefault.Parse(installYear.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), utcNow) != null)
            {
                return new TaxYearChoice(new[] { installYear.Value }, true,
                    "the always-on server's " + TaxYearDefault.EnvVar + ", from install.json");
            }
            return TaxYearDefault.Resolve(null, envYear, string.IsNullOrWhiteSpace(dataRoot) ? installRoot : dataRoot, utcNow);
        }

        /// <summary><c>defaultTaxYear</c> and <c>dataRoot</c> from install.json; both null when there is none.</summary>
        public static void ReadInstallJson(string? path, out int? defaultTaxYear, out string? dataRoot)
        {
            defaultTaxYear = null;
            dataRoot = null;
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                using var doc = JsonDocument.Parse(File.ReadAllText(path!));
                var rootEl = doc.RootElement;
                if (rootEl.ValueKind != JsonValueKind.Object) return;
                if (rootEl.TryGetProperty("defaultTaxYear", out var y) && y.ValueKind == JsonValueKind.Number && y.TryGetInt32(out var year)) defaultTaxYear = year;
                if (rootEl.TryGetProperty("dataRoot", out var r) && r.ValueKind == JsonValueKind.String) dataRoot = r.GetString();
            }
            catch (Exception)
            {
                // an unreadable install.json is the same as none
            }
        }
    }
}
