using System;
using System.IO;
using System.Text;
using LacertMCP.Cli.Commands;
using LacertMCP.Server.Startup;
using Xunit;

namespace LacertMCP.Tests.Cli
{
    /// <summary>
    /// The always-on server patches its own Startup launcher (round 4): the
    /// updates up to v0.2.13 were run by CLIs without the patch, so the office
    /// PC's launcher kept the shape v0.2.8 wrote. Doctor's "Startup launcher"
    /// row says what is missing and why the server could not add it.
    /// </summary>
    public sealed class LauncherSelfPatchTests : IDisposable
    {
        private readonly string _root;
        private readonly string _serverDir;
        private readonly string _serverExe;
        private readonly string _dataRoot;
        private readonly string _launcher;
        private readonly string _status;

        public LauncherSelfPatchTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "lacerte-launcher-" + Guid.NewGuid().ToString("N"));
            _serverDir = Path.Combine(_root, "install", "server");
            _serverExe = Path.Combine(_serverDir, LauncherPatch.ServerExeName);
            _dataRoot = Path.Combine(_root, "Lacerte");
            _launcher = Path.Combine(_root, "Startup", LauncherPatch.LauncherFileName);
            _status = Path.Combine(_root, "appdata", LauncherPatch.StatusFileName);
            Directory.CreateDirectory(_serverDir);
            Directory.CreateDirectory(Path.GetDirectoryName(_launcher)!);
            Directory.CreateDirectory(Path.Combine(_dataRoot, "25Tax", "OPTION25"));
            Directory.CreateDirectory(Path.Combine(_dataRoot, "24Tax", "OPTION24"));
            File.WriteAllText(Path.Combine(_root, "install", "install.json"), "{\"port\":8767,\"simulation\":false}");
        }

        public void Dispose()
        {
            try
            {
                if (File.Exists(_launcher)) File.SetAttributes(_launcher, FileAttributes.Normal);
                Directory.Delete(_root, true);
            }
            catch (Exception)
            {
                // temp folder: best effort
            }
        }

        /// <summary>The shape install-http.ps1 has written since v0.2.8 (no tax year, no working folder).</summary>
        private string OldLauncher(string serverExe) =>
            "' Lacerte MCP launcher, added by install-http.ps1.\r\n" +
            "Set sh = CreateObject(\"WScript.Shell\")\r\n" +
            "Set env = sh.Environment(\"PROCESS\")\r\n" +
            "env(\"LACERTE_LIVE\") = \"1\"\r\n" +
            "env(\"LACERTE_HTTP_PORT\") = \"8767\"\r\n" +
            "env(\"LACERTE_DATA_ROOT\") = \"" + _dataRoot + "\"\r\n" +
            "fastExits = 0\r\n" +
            "Do\r\n" +
            "  sh.Run \"\"\"" + serverExe + "\"\" --http\", 0, True\r\n" +
            "Loop\r\n";

        private string InstallRoot => Path.Combine(_root, "install");

        [Fact]
        public void Server_PatchesItsOwnOldLauncher_AndClearsAnOldFailure()
        {
            File.WriteAllText(_launcher, OldLauncher(_serverExe), Encoding.Unicode);
            Directory.CreateDirectory(Path.GetDirectoryName(_status)!);
            File.WriteAllText(_status, "old failure");

            var outcome = LauncherPatch.PatchOwnLauncher(_launcher, _serverExe, LauncherPatch.InstallRootFor(_serverDir), _status, DateTime.UtcNow, "0.2.14");

            Assert.Null(outcome.Error);
            Assert.Equal(2, outcome.Added.Count);
            var text = File.ReadAllText(_launcher);
            Assert.Contains("env(\"LACERTE_DEFAULT_TAX_YEAR\") = \"2025\"", text);
            Assert.Contains("sh.CurrentDirectory = \"" + InstallRoot + "\"", text);
            Assert.False(File.Exists(_status));

            // Nothing left to add the next time.
            var again = LauncherPatch.PatchOwnLauncher(_launcher, _serverExe, InstallRoot, _status, DateTime.UtcNow, "0.2.14");
            Assert.Empty(again.Added);
            Assert.Null(again.Error);
        }

        [Fact]
        public void Server_LeavesALauncherForAnotherCopyAlone()
        {
            var other = Path.Combine(_root, "elsewhere", "server", LauncherPatch.ServerExeName);
            var original = OldLauncher(other);
            File.WriteAllText(_launcher, original, Encoding.Unicode);

            var outcome = LauncherPatch.PatchOwnLauncher(_launcher, _serverExe, InstallRoot, _status, DateTime.UtcNow, "0.2.14");

            Assert.NotNull(outcome.Skipped);
            Assert.Equal(original, File.ReadAllText(_launcher));
            Assert.False(File.Exists(_status));
        }

        [Fact]
        public void Server_RecordsWhyItCouldNotWrite_AndWhatIsMissing()
        {
            File.WriteAllText(_launcher, OldLauncher(_serverExe), Encoding.Unicode);
            File.SetAttributes(_launcher, FileAttributes.ReadOnly);

            var outcome = LauncherPatch.PatchOwnLauncher(_launcher, _serverExe, InstallRoot, _status, new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc), "0.2.14");

            Assert.StartsWith("could not write it:", outcome.Error);
            Assert.Equal(2, outcome.StillMissing.Count);
            var recorded = LauncherPatch.ReadStatus(_status);
            Assert.NotNull(recorded);
            Assert.Contains("could not update its Startup launcher", recorded);
            Assert.Contains("sign-in tax year 2025", recorded);
            Assert.Contains("working directory", recorded);
            Assert.Contains("Build: 0.2.14", recorded);
        }

        [Fact]
        public void Server_WithNoLauncher_DoesNothing()
        {
            var outcome = LauncherPatch.PatchOwnLauncher(_launcher, _serverExe, InstallRoot, _status, DateTime.UtcNow, "0.2.14");
            Assert.Equal("no Startup launcher", outcome.Skipped);
            Assert.False(File.Exists(_status));
        }

        // ---------------------------------------------------------------
        // Doctor's "Startup launcher" row
        // ---------------------------------------------------------------

        private string InstallJson => Path.Combine(InstallRoot, "install.json");

        [Fact]
        public void Doctor_OldLauncher_SaysWhatIsMissing_AndThatTheServerAddsIt()
        {
            File.WriteAllText(_launcher, OldLauncher(_serverExe), Encoding.Unicode);

            var row = DoctorCommand.ProbeStartupLauncher(InstallJson, _launcher, _serverDir, () => null);

            Assert.NotNull(row);
            Assert.Equal("Startup launcher", row!.Name);
            Assert.Equal(DoctorCommand.ProbeStatus.Warn, row.Status);
            Assert.Contains("missing sign-in tax year 2025 (LACERTE_DEFAULT_TAX_YEAR) and working directory", row.Detail);
            Assert.Contains("adds them itself the next time it starts", row.Detail);
            Assert.Contains("lacerte-mcp setup", row.Remediation);
        }

        [Fact]
        public void Doctor_OldLauncher_TheServersRecordedFailure_IsShown()
        {
            File.WriteAllText(_launcher, OldLauncher(_serverExe), Encoding.Unicode);

            var row = DoctorCommand.ProbeStartupLauncher(InstallJson, _launcher, _serverDir,
                () => "The server could not update its Startup launcher x: could not write it: Access to the path is denied.\nWhen: now\n");

            Assert.Equal(DoctorCommand.ProbeStatus.Warn, row!.Status);
            Assert.Contains("The server recorded why it could not add them: The server could not update its Startup launcher x: could not write it: Access to the path is denied. | When: now", row.Detail);
            Assert.Contains("blocks changes", row.Remediation);
        }

        [Fact]
        public void Doctor_PatchedLauncher_Passes()
        {
            File.WriteAllText(_launcher, OldLauncher(_serverExe), Encoding.Unicode);
            LauncherPatch.PatchOwnLauncher(_launcher, _serverExe, InstallRoot, _status, DateTime.UtcNow, "0.2.14");

            var row = DoctorCommand.ProbeStartupLauncher(InstallJson, _launcher, _serverDir, () => null);

            Assert.Equal(DoctorCommand.ProbeStatus.Pass, row!.Status);
            Assert.Contains("sign-in tax year 2025", row.Detail);
        }

        [Fact]
        public void Doctor_NoInstallOrNoLauncher_HasNoRow()
        {
            Assert.Null(DoctorCommand.ProbeStartupLauncher(Path.Combine(_root, "none.json"), _launcher, _serverDir, () => null));
            Assert.Null(DoctorCommand.ProbeStartupLauncher(InstallJson, _launcher, _serverDir, () => null));
        }

        [Fact]
        public void Doctor_LauncherForAnotherCopy_IsAWarning()
        {
            File.WriteAllText(_launcher, OldLauncher(Path.Combine(_root, "elsewhere", LauncherPatch.ServerExeName)), Encoding.Unicode);

            var row = DoctorCommand.ProbeStartupLauncher(InstallJson, _launcher, _serverDir, () => null);

            Assert.Equal(DoctorCommand.ProbeStatus.Warn, row!.Status);
            Assert.Contains("does not start this install's server", row.Detail);
        }
    }
}
