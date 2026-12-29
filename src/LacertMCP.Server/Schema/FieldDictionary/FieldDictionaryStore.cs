using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace LacertMCP.Server.Schema
{
    /// <summary>How a dictionary file is kept on disk.</summary>
    public enum DictionaryProtection
    {
        /// <summary>Plain JSON (what a release ships and the repo holds).</summary>
        None,

        /// <summary>Encrypted with Windows DPAPI for one Windows account on one PC.</summary>
        User,

        /// <summary>Encrypted with Windows DPAPI for one PC: any account on it can read the file.</summary>
        Machine,
    }

    /// <summary>
    /// The file is encrypted and this Windows account on this PC can't decrypt it. It is a
    /// <see cref="JsonException"/> so every reader fails closed as for a damaged file, but it
    /// must never be handled as one: the content is probably fine, and somebody else's.
    /// </summary>
    public sealed class DictionaryLockedException : JsonException
    {
        public DictionaryLockedException(string message, Exception? inner = null) : base(message, inner) { }
    }

    /// <summary>
    /// Round 25 — reads and writes dictionary files, encrypted at rest with Windows DPAPI.
    /// Windows derives and keeps the key for the account (or the PC); none is in the repo,
    /// the settings or the file. The text exists decrypted in memory only.
    ///
    /// <para>
    /// The file keeps its name (<c>individual.json</c>) and is still JSON: an envelope whose
    /// first property names the format, so a person who opens it sees what it is and an older
    /// server rejects it (unknown property) and grants nothing. The payload is gzipped, then
    /// encrypted; DPAPI also authenticates it, so a changed file doesn't decrypt.
    /// </para>
    /// </summary>
    public static class FieldDictionaryStore
    {
        private const string FormatPrefix = "lacerte-mcp/encrypted-dictionary/";
        internal const string Format = FormatPrefix + "1";

        internal const string LockedMessage =
            "it is encrypted for another Windows account or another PC (or is damaged), so it can't be read here. " +
            "Use the Windows account that recorded it, or bring back a copy made with `lacerte-mcp dictionary export` (`lacerte-mcp dictionary import`)";

        // ---- reading ---------------------------------------------------------------------

        /// <summary>The file's content, decrypted when it is encrypted.</summary>
        /// <exception cref="DictionaryLockedException">It is encrypted and can't be decrypted here.</exception>
        public static byte[] Read(string path, out DictionaryProtection protection)
            => Unprotect(ReadBytes(path), out protection);

        /// <summary>
        /// While Windows swaps a file for its new version, its name is gone for an instant and
        /// opening it can fail. The server encrypts files right after its start, when they are
        /// first loaded, so a read that fails waits for the writer and tries once more.
        /// </summary>
        private static byte[] ReadBytes(string path)
        {
            try
            {
                return File.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                if (!Directory.Exists(Path.GetDirectoryName(Path.GetFullPath(path)))) throw;
                using (LockFile(path)) return File.ReadAllBytes(path);
            }
        }

        /// <summary><see cref="File.Exists"/>, but a file that is just being replaced exists.</summary>
        public static bool Exists(string path)
        {
            if (File.Exists(path)) return true;
            if (!Directory.Exists(Path.GetDirectoryName(Path.GetFullPath(path)))) return false;
            try
            {
                using (LockFile(path)) return File.Exists(path);
            }
            catch (IOException)
            {
                return true;   // still being written after 30 s: reading it says what is wrong
            }
        }

        /// <summary>As text, whatever byte order mark the file starts with.</summary>
        public static string ReadText(string path, out DictionaryProtection protection) => ToText(Read(path, out protection));

        internal static string ToText(byte[] content)
        {
            using var reader = new StreamReader(new MemoryStream(content), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }

        /// <summary>True when the file is an encrypted one (by any account). False when it is missing.</summary>
        public static bool IsProtected(string path)
        {
            if (!Exists(path)) return false;
            try
            {
                return StartsEncrypted(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                using (LockFile(path)) return File.Exists(path) && StartsEncrypted(path);
            }
        }

        private static bool StartsEncrypted(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var head = new byte[256];
            var n = 0;
            for (int read; n < head.Length && (read = fs.Read(head, n, head.Length - n)) > 0;) n += read;
            return IsProtected(head, n);
        }

        private static bool IsProtected(byte[] file, int length)
        {
            var head = Encoding.UTF8.GetString(file, 0, Math.Min(length, 256)).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            return head.StartsWith("{", StringComparison.Ordinal) && head.IndexOf("\"" + FormatPrefix, StringComparison.Ordinal) >= 0;
        }

        /// <summary>Returns <paramref name="file"/> itself when it isn't encrypted.</summary>
        public static byte[] Unprotect(byte[] file, out DictionaryProtection protection)
        {
            protection = DictionaryProtection.None;
            if (!IsProtected(file, file.Length)) return file;

            byte[] data;
            try
            {
                using var doc = JsonDocument.Parse(ToText(file));
                var format = doc.RootElement.GetProperty("format").GetString();
                if (format != Format)
                    throw new DictionaryLockedException("it is encrypted in the format " + format + ", which this version doesn't know (a newer version wrote it).");
                protection = doc.RootElement.GetProperty("scope").GetString() == "machine" ? DictionaryProtection.Machine : DictionaryProtection.User;
                data = Convert.FromBase64String(doc.RootElement.GetProperty("data").GetString() ?? string.Empty);
            }
            catch (Exception ex) when (ex is KeyNotFoundException || ex is InvalidOperationException || ex is FormatException
                                       || (ex is JsonException && !(ex is DictionaryLockedException)))
            {
                // Cut short or edited: what is left can't be decrypted either.
                throw new DictionaryLockedException(LockedMessage + ".", ex);
            }

            try
            {
                var packed = ProtectedData.Unprotect(data, null, Scope(protection));
                using var gz = new GZipStream(new MemoryStream(packed), CompressionMode.Decompress);
                using var plain = new MemoryStream();
                gz.CopyTo(plain);
                Array.Clear(packed, 0, packed.Length);
                return plain.ToArray();
            }
            catch (Exception ex) when (ex is CryptographicException || ex is InvalidDataException)
            {
                throw new DictionaryLockedException(LockedMessage + ".", ex);
            }
        }

        // ---- writing ---------------------------------------------------------------------

        /// <summary>The bytes to keep on disk for <paramref name="content"/>.</summary>
        public static byte[] Protect(byte[] content, DictionaryProtection protection)
        {
            if (protection == DictionaryProtection.None) return content;
            byte[] packed;
            using (var ms = new MemoryStream())
            {
                using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true)) gz.Write(content, 0, content.Length);
                packed = ms.ToArray();
            }
            var data = ProtectedData.Protect(packed, null, Scope(protection));
            Array.Clear(packed, 0, packed.Length);

            var whose = protection == DictionaryProtection.Machine ? "any Windows account on this PC" : "one Windows account on this PC";
            using (var ms = new MemoryStream())
            {
                using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
                {
                    w.WriteStartObject();
                    w.WriteString("format", Format);
                    w.WriteString("about", "A Lacerte MCP field dictionary, encrypted with Windows DPAPI: only " + whose + " can read it. Look at it or copy it elsewhere with: lacerte-mcp dictionary");
                    w.WriteString("scope", protection == DictionaryProtection.Machine ? "machine" : "user");
                    w.WriteBase64String("data", data);
                    w.WriteEndObject();
                }
                ms.WriteByte((byte)'\n');
                return ms.ToArray();
            }
        }

        private static DataProtectionScope Scope(DictionaryProtection p)
            => p == DictionaryProtection.Machine ? DataProtectionScope.LocalMachine : DataProtectionScope.CurrentUser;

        /// <summary>
        /// Encrypts one plain file in place. False when it already was. The encrypted copy is
        /// decrypted and compared before it takes the plain one's place.
        /// </summary>
        public static bool ProtectFile(string path, DictionaryProtection protection)
        {
            using (LockFile(path))
            {
                var file = File.ReadAllBytes(path);
                if (IsProtected(file, file.Length)) return false;
                var sealedBytes = Protect(file, protection);
                if (!Unprotect(sealedBytes, out _).SequenceEqual(file))
                    throw new IOException("the encrypted copy of " + Path.GetFileName(path) + " did not read back the same; the file was left as it was.");
                WriteAtomically(path, sealedBytes);
                return true;
            }
        }

        // ---- how a folder is kept --------------------------------------------------------

        /// <summary>The nine modules' files that exist in <paramref name="dir"/>.</summary>
        public static IEnumerable<string> ModuleFiles(string dir)
            => Modules.All.Select(m => FieldDictionaryLoader.FilePathFor(m.Char, dir)).Where(p => p != null && Exists(p)).Select(p => p!);

        /// <summary>The files an earlier merge set aside for review (<c>individual.this-pc-conflicts.json.txt</c>).</summary>
        public static IEnumerable<string> SideFiles(string dir)
            => Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.this-pc-*.json.txt") : Enumerable.Empty<string>();

        /// <summary>
        /// What a file written to <paramref name="dir"/> gets: what its files already have, else
        /// encrypted for the account when the folder is an install's or the one the operator
        /// chose. A source checkout, a build output or an unknown folder stays plain.
        /// </summary>
        public static DictionaryProtection ProtectionFor(string dir)
        {
            foreach (var f in ModuleFiles(dir))
            {
                if (!IsProtected(f)) continue;
                return ScopeOf(f);
            }
            return FieldDictionaryLocation.IsInstalled(dir) ? DictionaryProtection.User : DictionaryProtection.None;
        }

        /// <summary>The scope an encrypted file names (readable without decrypting it).</summary>
        private static DictionaryProtection ScopeOf(string path)
        {
            try
            {
                using var doc = JsonDocument.Parse(ToText(File.ReadAllBytes(path)));
                return doc.RootElement.TryGetProperty("scope", out var s) && s.GetString() == "machine" ? DictionaryProtection.Machine : DictionaryProtection.User;
            }
            catch (JsonException) { return DictionaryProtection.User; }
        }

        // ---- writing safely --------------------------------------------------------------

        /// <summary>
        /// Held while a file is read and written back, by every program on this PC that does it:
        /// a server encrypting a file at startup must not undo an entry `record` is adding.
        /// </summary>
        public static IDisposable LockFile(string path)
        {
            string name;
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant()));
                name = "Local\\LacertMCP-dictionary-" + string.Concat(hash.Take(12).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
            }
            var mutex = new Mutex(false, name);
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(30)))
                {
                    mutex.Dispose();
                    throw new IOException(Path.GetFileName(path) + " is being written by another Lacerte MCP program. Nothing was changed: try again.");
                }
            }
            catch (AbandonedMutexException)
            {
                // The holder ended half-way; files are replaced whole, so there is nothing to repair.
            }
            return new Held(mutex);
        }

        private sealed class Held : IDisposable
        {
            private Mutex? _mutex;
            public Held(Mutex mutex) => _mutex = mutex;

            public void Dispose()
            {
                var m = Interlocked.Exchange(ref _mutex, null);
                if (m == null) return;
                m.ReleaseMutex();
                m.Dispose();
            }
        }

        /// <summary>Round 10 — tries before a locked dictionary file is reported (about 3 s in all).</summary>
        public const int WriteAttempts = 5;

        /// <summary>Test seam (per test flow): replaces the dictionary file with the new copy.</summary>
        internal static readonly AsyncLocal<Action<string, string>?> ReplaceFileForTests = new AsyncLocal<Action<string, string>?>();

        /// <summary>Test seam (per test flow): the pause between tries, in milliseconds.</summary>
        internal static readonly AsyncLocal<Action<int>?> PauseForTests = new AsyncLocal<Action<int>?>();

        /// <summary>
        /// Writes a dictionary file through a temp file beside it. Round 10: on the PC the first
        /// `record --replace` failed with "Unable to remove the file to be replaced" (the running
        /// server reloading the file, or an antivirus scan, held it for a moment) and the second
        /// identical run worked, so a lock is retried <see cref="WriteAttempts"/> times with a
        /// growing pause before it is thrown.
        /// </summary>
        public static void WriteAtomically(string path, byte[] bytes)
        {
            var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            File.WriteAllBytes(tmp, bytes);
            try
            {
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        if (File.Exists(path))
                        {
                            var replace = ReplaceFileForTests.Value;
                            if (replace != null) replace(tmp, path);
                            else File.Replace(tmp, path, null);
                        }
                        else File.Move(tmp, path);
                        return;
                    }
                    catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < WriteAttempts)
                    {
                        var pause = PauseForTests.Value;
                        if (pause != null) pause(200 * attempt);
                        else Thread.Sleep(200 * attempt);
                    }
                }
            }
            finally
            {
                // Windows can fail a swap after removing the old file: the new one is then the only copy.
                try { if (File.Exists(tmp) && File.Exists(path)) File.Delete(tmp); } catch (Exception) { /* a leftover temp file holds what the file holds */ }
            }
        }
    }
}
