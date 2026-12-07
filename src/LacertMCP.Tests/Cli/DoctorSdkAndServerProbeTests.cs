using System;
using System.IO;
using LacertMCP.Cli.Commands;
using LacertMCP.Server.Bridge;
using Xunit;

namespace LacertMCP.Tests.Cli
{
    /// <summary>
    /// Doctor fixes from the first live run (2026-12-07): the COM class is looked
    /// up under the name the SDK really registers, the remediation no longer
    /// claims "SDK files present" when they are not, and an always-on install
    /// reports whether its server is answering and which mode it is set to.
    /// </summary>
    public class DoctorSdkAndServerProbeTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "lacertmcp-doctor-" + Guid.NewGuid().ToString("N"));

        public DoctorSdkAndServerProbeTests() => Directory.CreateDirectory(_dir);

        public void Dispose()
        {
            try { Directory.Delete(_dir, recursive: true); } catch (Exception) { /* best effort */ }
        }

        private string InstallJson(string body)
        {
            var path = Path.Combine(_dir, "install.json");
            File.WriteAllText(path, body);
            return path;
        }

        private string Launcher(bool exists)
        {
            var path = Path.Combine(_dir, "LacertMCP.vbs");
            if (exists) File.WriteAllText(path, "' launcher");
            return path;
        }

        [Fact]
        public void ProgId_RegisteredDottedName_Passes()
        {
            var r = DoctorCommand.ProbeLacerteComProgId(n => n == SdkProgIds.LacerteAccess ? typeof(object) : null, sdkFolderPresent: true);
            Assert.Equal(DoctorCommand.ProbeStatus.Pass, r.Status);
            Assert.Contains("LacerteSDK.Access.LacerteAccess", r.Detail);
        }

        [Fact]
        public void ProgId_OnlyDocumentedSpelling_StillPasses()
        {
            var r = DoctorCommand.ProbeLacerteComProgId(n => n == SdkProgIds.LacerteAccessDocumented ? typeof(object) : null, sdkFolderPresent: true);
            Assert.Equal(DoctorCommand.ProbeStatus.Pass, r.Status);
            Assert.Contains("LacerteSDK_Access.LacerteAccess", r.Detail);
        }

        [Fact]
        public void ProgId_Missing_SdkFolderAbsent_SaysNotInstalled()
        {
            var r = DoctorCommand.ProbeLacerteComProgId(_ => null, sdkFolderPresent: false);
            Assert.Equal(DoctorCommand.ProbeStatus.Fail, r.Status);
            Assert.Contains("LacerteSDK.Access.LacerteAccess", r.Detail);
            Assert.Contains("not installed", r.Remediation);
            Assert.DoesNotContain("folder is present", r.Remediation);
        }

        [Fact]
        public void ProgId_Missing_SdkFolderPresent_PointsAtSdkInspect()
        {
            var r = DoctorCommand.ProbeLacerteComProgId(_ => null, sdkFolderPresent: true);
            Assert.Equal(DoctorCommand.ProbeStatus.Fail, r.Status);
            Assert.Contains("sdk-inspect", r.Remediation);
            Assert.DoesNotContain("not installed", r.Remediation);
        }

        [Fact]
        public void AlwaysOn_NoInstallJson_IsNotReported()
        {
            Assert.Null(DoctorCommand.ProbeAlwaysOnServer(Path.Combine(_dir, "install.json"), Launcher(true), _ => true));
        }

        [Fact]
        public void AlwaysOn_Answering_PassesWithConfiguredModeAndPort()
        {
            int asked = 0;
            var r = DoctorCommand.ProbeAlwaysOnServer(
                InstallJson("{\"port\": 9911, \"simulation\": false, \"dataRoot\": \"C:\\\\Lacerte\"}"),
                Launcher(true),
                port => { asked = port; return true; });
            Assert.NotNull(r);
            Assert.Equal(DoctorCommand.ProbeStatus.Pass, r!.Status);
            Assert.Equal(9911, asked);
            Assert.Contains("9911", r.Detail);
            Assert.Contains("Live", r.Detail);
        }

        [Fact]
        public void AlwaysOn_SimulationInstall_SaysSimulation()
        {
            var r = DoctorCommand.ProbeAlwaysOnServer(InstallJson("{\"port\": 8767, \"simulation\": true}"), Launcher(true), _ => true);
            Assert.Contains("Simulation", r!.Detail);
        }

        [Fact]
        public void AlwaysOn_NotAnswering_LauncherPresent_SaysHowToStartIt()
        {
            var launcher = Launcher(true);
            var r = DoctorCommand.ProbeAlwaysOnServer(InstallJson("{\"port\": 8767, \"simulation\": false}"), launcher, _ => false);
            Assert.Equal(DoctorCommand.ProbeStatus.Warn, r!.Status);
            Assert.Contains("not answering", r.Detail);
            Assert.Contains("wscript.exe \"" + launcher + "\"", r.Remediation);
        }

        [Fact]
        public void AlwaysOn_NotAnswering_LauncherMissing_SaysReinstall()
        {
            var r = DoctorCommand.ProbeAlwaysOnServer(InstallJson("{\"port\": 8767, \"simulation\": false}"), Launcher(false), _ => false);
            Assert.Equal(DoctorCommand.ProbeStatus.Warn, r!.Status);
            Assert.Contains("launcher is missing", r.Detail);
            Assert.Contains("install-http.ps1", r.Remediation);
        }

        [Fact]
        public void AlwaysOn_HealthCheckThatThrows_CountsAsNotAnswering()
        {
            var r = DoctorCommand.ProbeAlwaysOnServer(InstallJson("{\"port\": 8767}"), Launcher(true), _ => throw new InvalidOperationException("net"));
            Assert.Equal(DoctorCommand.ProbeStatus.Warn, r!.Status);
        }

        [Fact]
        public void AlwaysOn_UnreadableInstallJson_Warns()
        {
            var r = DoctorCommand.ProbeAlwaysOnServer(InstallJson("{ not json"), Launcher(true), _ => true);
            Assert.Equal(DoctorCommand.ProbeStatus.Warn, r!.Status);
            Assert.Contains("install.json could not be read", r.Detail);
        }

        [Fact]
        public void SdkInspect_NamesBothComNames_AndNeverThrows()
        {
            var w = new StringWriter();
            var code = SdkInspectCommand.Run(w, factories: false);
            Assert.InRange(code, 0, 1);
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                var text = w.ToString();
                Assert.Contains("LacerteSDK.Access.LacerteAccess", text);
                Assert.Contains("LacerteSDK_Access.LacerteAccess", text);
                Assert.Contains("RESULT:", text);
            }
        }
    }
}
