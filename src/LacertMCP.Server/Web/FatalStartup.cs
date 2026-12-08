using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using LacertMCP.Server.Diagnostics;

namespace LacertMCP.Server.Web
{
    /// <summary>
    /// Keeps a fatal error in the always-on server from becoming a crash loop.
    ///
    /// <para>
    /// The Startup launcher restarts the server 15 seconds after it exits. On the
    /// first live install an unhandled exception at startup therefore produced a
    /// crash (and a Windows Error Reporting entry) about every 20 seconds, around
    /// 1,000 in a day, with nothing recorded but the exception type. Launchers
    /// already installed keep that 15-second loop, so the server itself has to
    /// slow it down: an error that stops the host is written to
    /// <see cref="StartupFailure.DefaultPath"/> (where <c>lacerte-mcp doctor</c>
    /// reads it), and the process then waits before exiting cleanly.
    /// </para>
    /// </summary>
    public static class FatalStartup
    {
        /// <summary>How long a failed server waits before it exits and the launcher starts the next one.</summary>
        public static readonly TimeSpan HoldBeforeExit = TimeSpan.FromMinutes(10);

        /// <summary>Exit code after a recorded fatal error (not a crash: no unhandled exception reaches Windows).</summary>
        public const int ExitCode = 1;

        /// <summary>
        /// Runs <paramref name="run"/>. On an exception: writes it to
        /// <paramref name="failureFile"/> and <paramref name="err"/>, waits
        /// <paramref name="hold"/>, and returns <see cref="ExitCode"/>. Returns 0
        /// when <paramref name="run"/> completes.
        /// </summary>
        public static async Task<int> RunGuardedAsync(Func<Task> run, string? failureFile, TimeSpan hold, TextWriter err)
        {
            try
            {
                await run().ConfigureAwait(false);
                return 0;
            }
            catch (OperationCanceledException)
            {
                return 0; // a normal stop
            }
            catch (Exception ex)
            {
                var text = Describe(ex, DateTime.UtcNow, BuildInfo.Version, hold);
                try { err.WriteLine(text); } catch { /* no console when hidden */ }
                StartupFailure.Write(failureFile, text);
                if (hold > TimeSpan.Zero)
                {
                    await Task.Delay(hold).ConfigureAwait(false);
                }
                return ExitCode;
            }
        }

        public static string Describe(Exception ex, DateTime utcNow, string build, TimeSpan hold)
        {
            return "Lacerte MCP server stopped on an error it could not recover from." + Environment.NewLine
                + "When: " + utcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "Z | Build: " + build
                + " | Running as: " + StartupFailure.RunningAs() + Environment.NewLine
                + ex.GetType().FullName + ": " + ex.Message + Environment.NewLine
                + "It will be started again in about " + ((int)Math.Ceiling(hold.TotalMinutes)).ToString(CultureInfo.InvariantCulture)
                + " minute(s). Send this text to the developer." + Environment.NewLine
                + ex;
        }
    }
}
