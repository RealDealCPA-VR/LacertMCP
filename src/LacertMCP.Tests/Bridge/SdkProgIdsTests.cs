using System;
using System.Collections.Generic;
using LacertMCP.Server.Bridge;
using Xunit;

namespace LacertMCP.Tests.Bridge
{
    /// <summary>
    /// The SDK MSI (64-bit 1.0.505.0) registers <c>LacerteSDK.Access.LacerteAccess</c>;
    /// the Developer Instructions spell it <c>LacerteSDK_Access.LacerteAccess</c>.
    /// </summary>
    public class SdkProgIdsTests
    {
        [Fact]
        public void Candidates_RegisteredNameFirst_ThenTheDocumentedSpelling()
        {
            Assert.Equal(new[] { "LacerteSDK.Access.LacerteAccess", "LacerteSDK_Access.LacerteAccess" }, SdkProgIds.LacerteAccessCandidates);
            Assert.Equal("LacerteSDK.Access.LacerteAccess", SdkAccess.LacerteAccessProgId);
        }

        [Fact]
        public void Resolve_PrefersTheRegisteredName()
        {
            var asked = new List<string>();
            var t = SdkProgIds.ResolveLacerteAccess(n => { asked.Add(n); return typeof(object); }, out var progId);
            Assert.NotNull(t);
            Assert.Equal(SdkProgIds.LacerteAccess, progId);
            Assert.Equal(new[] { SdkProgIds.LacerteAccess }, asked);
        }

        [Fact]
        public void Resolve_FallsBackToTheDocumentedSpelling()
        {
            var t = SdkProgIds.ResolveLacerteAccess(n => n == SdkProgIds.LacerteAccessDocumented ? typeof(string) : null, out var progId);
            Assert.Equal(typeof(string), t);
            Assert.Equal(SdkProgIds.LacerteAccessDocumented, progId);
        }

        [Fact]
        public void Resolve_NothingRegistered_IsNull()
        {
            Assert.Null(SdkProgIds.ResolveLacerteAccess(_ => null, out var progId));
            Assert.Null(progId);
        }

        [Fact]
        public void Resolve_LookupThatThrows_CountsAsNotRegistered()
        {
            var t = SdkProgIds.ResolveLacerteAccess(
                n => n == SdkProgIds.LacerteAccess ? throw new InvalidOperationException("registry") : typeof(int),
                out var progId);
            Assert.Equal(typeof(int), t);
            Assert.Equal(SdkProgIds.LacerteAccessDocumented, progId);
        }
    }
}
