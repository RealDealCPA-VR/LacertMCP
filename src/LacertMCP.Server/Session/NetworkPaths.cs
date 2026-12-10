using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LacertMCP.Server.Session
{
    /// <summary>
    /// Mapped drive letters and UNC paths. Lacerte on a network is often set up
    /// with a drive letter (<c>B:\Tax Data\25TAX\IDATA</c>, B: being
    /// <c>\\FileSrv\Office Files</c>). A drive letter belongs to one Windows
    /// logon and is reconnected lazily after logon, so the server and the
    /// installer store and compare the UNC form.
    /// </summary>
    public static class NetworkPaths
    {
        public static bool IsUnc(string? path)
            => path != null && (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal));

        /// <summary>
        /// The share a drive letter is mapped to for this Windows user
        /// (<c>\\server\share</c>), or null. Asks Windows first; a remembered
        /// mapping that is not connected yet (at logon) or that an elevated
        /// console can't see is read from <c>HKCU\Network\&lt;letter&gt;\RemotePath</c>.
        /// Never throws.
        /// </summary>
        public static string? DriveRemote(char letter)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT || !char.IsLetter(letter)) return null;
            var drive = char.ToUpperInvariant(letter) + ":";
            try
            {
                var buffer = new StringBuilder(1024);
                var length = buffer.Capacity;
                var rc = WNetGetConnection(drive, buffer, ref length);
                // 1201 ERROR_CONNECTION_UNAVAIL: remembered but not connected; the name is still returned.
                if ((rc == 0 || rc == 1201) && IsUnc(buffer.ToString())) return buffer.ToString();
            }
            catch (Exception)
            {
                // fall through to the registry
            }
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Network\" + char.ToUpperInvariant(letter)))
                {
                    var remote = key?.GetValue("RemotePath") as string;
                    if (IsUnc(remote)) return remote;
                }
            }
            catch (Exception)
            {
                // no mapping we can read
            }
            return null;
        }

        /// <summary>The UNC form of a path on a mapped drive; any other path is returned unchanged.</summary>
        public static string ToUnc(string path) => ToUnc(path, DriveRemote);

        public static string ToUnc(string path, Func<char, string?> driveRemote)
        {
            if (string.IsNullOrEmpty(path) || path.Length < 2 || path[1] != ':' || !char.IsLetter(path[0])) return path;
            if (path.Length > 2 && path[2] != '\\' && path[2] != '/') return path; // drive-relative: not ours to fix
            string? remote;
            try { remote = driveRemote(char.ToUpperInvariant(path[0])); }
            catch (Exception) { remote = null; }
            if (string.IsNullOrWhiteSpace(remote) || !IsUnc(remote)) return path;
            var rest = path.Length > 3 ? path.Substring(3).Replace('/', '\\') : string.Empty;
            var share = remote!.Replace('/', '\\').TrimEnd('\\');
            return rest.Length == 0 ? share : share + "\\" + rest;
        }

        /// <summary>UNC form, backslashes, no trailing separator (a drive root keeps its <c>\</c>).</summary>
        public static string Normalize(string path) => Normalize(path, DriveRemote);

        public static string Normalize(string path, Func<char, string?> driveRemote)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            var p = ToUnc(path.Trim().Trim('"'), driveRemote).Replace('/', '\\');
            while (p.Length > 3 && p.EndsWith("\\", StringComparison.Ordinal)) p = p.Substring(0, p.Length - 1);
            if (p.Length == 2 && p[1] == ':') p += "\\";
            return p;
        }

        /// <summary>Is <paramref name="path"/> the folder <paramref name="root"/> or below it (case-insensitive, both in UNC form)?</summary>
        public static bool IsUnder(string path, string root) => IsUnder(path, root, DriveRemote);

        public static bool IsUnder(string path, string root, Func<char, string?> driveRemote)
        {
            var p = Normalize(path, driveRemote);
            var r = Normalize(root, driveRemote);
            if (p.Length == 0 || r.Length == 0) return false;
            if (string.Equals(p, r, StringComparison.OrdinalIgnoreCase)) return true;
            var withSep = r.EndsWith("\\", StringComparison.Ordinal) ? r : r + "\\";
            return p.StartsWith(withSep, StringComparison.OrdinalIgnoreCase);
        }

        [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
        private static extern int WNetGetConnection(string localName, StringBuilder remoteName, ref int length);
    }
}
