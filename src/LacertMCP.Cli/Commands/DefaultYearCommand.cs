using System;
using System.CommandLine;
using System.Globalization;
using System.IO;
using LacertMCP.Server.Session;

namespace LacertMCP.Cli.Commands
{
    /// <summary>
    /// <c>lacerte-mcp default-year [--data-root &lt;path&gt;] [--installed]</c>
    ///
    /// <para>
    /// Shows the tax year <c>register</c>, <c>login</c> and the server sign in for
    /// when none is named, and where it comes from. <c>--installed</c> prints only
    /// the newest Lacerte year installed under the data root (exit 1 when none is
    /// found); <c>install-http.ps1</c> uses it to write
    /// <c>LACERTE_DEFAULT_TAX_YEAR</c> for the always-on server.
    /// </para>
    /// </summary>
    public static class DefaultYearCommand
    {
        public static Command Build()
        {
            var cmd = new Command("default-year",
                "Show the tax year sign-in uses when none is named (LACERTE_DEFAULT_TAX_YEAR, else the newest Lacerte year installed under the data root) and why.");
            var rootOpt = new Option<string?>("--data-root", () => null,
                "Where to look for installed Lacerte years. Default: LACERTE_DATA_ROOT, else install.json's data root, else C:\\Lacerte.");
            var installedOpt = new Option<bool>("--installed", () => false,
                "Print only the newest installed Lacerte year under the data root (nothing, and exit 1, when none is found).");
            cmd.AddOption(rootOpt);
            cmd.AddOption(installedOpt);
            cmd.SetHandler(context =>
            {
                var dataRoot = context.ParseResult.GetValueForOption(rootOpt);
                var installed = context.ParseResult.GetValueForOption(installedOpt);
                context.ExitCode = Run(dataRoot, installed, Console.Out);
            });
            return cmd;
        }

        public static int Run(string? dataRoot, bool installedOnly, TextWriter stdout)
        {
            if (installedOnly)
            {
                var root = dataRoot;
                if (string.IsNullOrWhiteSpace(root))
                {
                    root = Environment.GetEnvironmentVariable(TaxYearDefault.DataRootEnvVar);
                    if (string.IsNullOrWhiteSpace(root)) CliTaxYear.ReadInstallJson(CliTaxYear.InstallJsonPath(), out _, out root);
                }
                var years = TaxYearDefault.InstalledYears(TaxYearDefault.DataRoot(root));
                if (years.Count == 0) return 1;
                stdout.WriteLine(years[0].ToString(CultureInfo.InvariantCulture));
                return 0;
            }

            var choice = string.IsNullOrWhiteSpace(dataRoot)
                ? CliTaxYear.Resolve(null)
                : CliTaxYear.Resolve(null, name => name == TaxYearDefault.DataRootEnvVar ? dataRoot : Environment.GetEnvironmentVariable(name),
                    CliTaxYear.InstallJsonPath(), DateTime.UtcNow);
            stdout.WriteLine(choice.Year.ToString(CultureInfo.InvariantCulture) + " (" + choice.Source + ")");
            if (!choice.IsExplicit && choice.Candidates.Count > 1)
            {
                stdout.WriteLine("If Lacerte says that year isn't set up, sign-in tries: "
                    + string.Join(", ", System.Linq.Enumerable.Skip(choice.Candidates, 1)) + ".");
            }
            return 0;
        }
    }
}
