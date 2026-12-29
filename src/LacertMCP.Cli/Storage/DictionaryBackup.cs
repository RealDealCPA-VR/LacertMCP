using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LacertMCP.Cli.Storage
{
    /// <summary>
    /// Round 25 — a copy of the dictionaries that can be read on another PC, with a password.
    /// Windows DPAPI ties the installed files to one account on one PC: when that PC dies, or its
    /// Windows profile is replaced, they can't be opened by anybody. This is the way back.
    ///
    /// <para>
    /// The files are zipped, encrypted with AES-256 (CBC) and authenticated with HMAC-SHA256 over
    /// everything the file says; both keys come from the password through PBKDF2 with a random
    /// salt. A wrong password and a changed file look the same.
    /// </para>
    /// </summary>
    public static class DictionaryBackup
    {
        public const string Format = "lacerte-mcp/dictionary-backup/1";
        public const string Extension = ".lacerte-dictionary";
        public const int MinPasswordLength = 12;
        internal const int Iterations = 600_000;
        private const int MaxIterations = 10_000_000;

        public static bool IsBackup(string path)
        {
            if (!File.Exists(path)) return false;
            using var fs = File.OpenRead(path);
            var head = new byte[200];
            var n = fs.Read(head, 0, head.Length);
            return Encoding.UTF8.GetString(head, 0, n).IndexOf("\"" + Format + "\"", StringComparison.Ordinal) >= 0;
        }

        public static byte[] Create(IReadOnlyDictionary<string, byte[]> files, string password)
        {
            byte[] zip;
            using (var ms = new MemoryStream())
            {
                using (var z = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                {
                    foreach (var f in files.OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase))
                    {
                        using var s = z.CreateEntry(f.Key, CompressionLevel.Optimal).Open();
                        s.Write(f.Value, 0, f.Value.Length);
                    }
                }
                zip = ms.ToArray();
            }

            var salt = Random(16);
            var iv = Random(16);
            var (encKey, macKey) = Keys(password, salt, Iterations);
            byte[] data;
            using (var aes = NewAes(encKey, iv))
            using (var enc = aes.CreateEncryptor()) data = enc.TransformFinalBlock(zip, 0, zip.Length);
            Array.Clear(zip, 0, zip.Length);

            using var o = new MemoryStream();
            using (var w = new Utf8JsonWriter(o, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
            {
                w.WriteStartObject();
                w.WriteString("format", Format);
                w.WriteString("about", "Lacerte MCP field dictionaries, encrypted with a password. Bring them back with: lacerte-mcp dictionary import --from <this file>");
                w.WriteNumber("iterations", Iterations);
                w.WriteBase64String("salt", salt);
                w.WriteBase64String("iv", iv);
                w.WriteBase64String("mac", Mac(macKey, Iterations, salt, iv, data));
                w.WriteBase64String("data", data);
                w.WriteEndObject();
            }
            return o.ToArray();
        }

        /// <summary>The files in a backup. Null when the password is wrong or the file was changed.</summary>
        /// <exception cref="InvalidDataException">It isn't a backup this version can read.</exception>
        public static IReadOnlyDictionary<string, byte[]>? Open(byte[] backup, string password)
        {
            int iterations;
            byte[] salt, iv, mac, data;
            try
            {
                using var doc = JsonDocument.Parse(backup);
                var r = doc.RootElement;
                if (r.GetProperty("format").GetString() != Format) throw new InvalidDataException("it isn't a dictionary backup this version can read.");
                iterations = r.GetProperty("iterations").GetInt32();
                salt = r.GetProperty("salt").GetBytesFromBase64();
                iv = r.GetProperty("iv").GetBytesFromBase64();
                mac = r.GetProperty("mac").GetBytesFromBase64();
                data = r.GetProperty("data").GetBytesFromBase64();
            }
            catch (Exception ex) when (ex is JsonException || ex is KeyNotFoundException || ex is InvalidOperationException || ex is FormatException)
            {
                throw new InvalidDataException("it is cut short or damaged.", ex);
            }
            if (iterations < 1 || iterations > MaxIterations || iv.Length != 16 || salt.Length < 8) throw new InvalidDataException("it is damaged.");

            var (encKey, macKey) = Keys(password, salt, iterations);
            if (!SameBytes(mac, Mac(macKey, iterations, salt, iv, data))) return null;
            byte[] zip;
            using (var aes = NewAes(encKey, iv))
            using (var dec = aes.CreateDecryptor()) zip = dec.TransformFinalBlock(data, 0, data.Length);

            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            using (var z = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
            {
                foreach (var e in z.Entries)
                {
                    using var s = e.Open();
                    using var ms = new MemoryStream();
                    s.CopyTo(ms);
                    files[Path.GetFileName(e.FullName)] = ms.ToArray();
                }
            }
            return files;
        }

        private static Aes NewAes(byte[] key, byte[] iv)
        {
            var aes = Aes.Create();
            aes.KeySize = 256;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            aes.Key = key;
            aes.IV = iv;
            return aes;
        }

        private static (byte[] Enc, byte[] Mac) Keys(string password, byte[] salt, int iterations)
        {
            // Typed on different keyboards, an accented letter can arrive as one character or two.
            using var kdf = new Rfc2898DeriveBytes(password.Normalize(NormalizationForm.FormC), salt, iterations, HashAlgorithmName.SHA256);
            using var h = new HMACSHA256(kdf.GetBytes(32));
            return (h.ComputeHash(Encoding.ASCII.GetBytes("encrypt")), h.ComputeHash(Encoding.ASCII.GetBytes("authenticate")));
        }

        private static byte[] Mac(byte[] key, int iterations, byte[] salt, byte[] iv, byte[] data)
        {
            using var h = new HMACSHA256(key);
            // Fixed-length parts first, so no two inputs read the same.
            var head = Encoding.ASCII.GetBytes(Format + "|" + iterations + "|" + salt.Length + "|" + iv.Length + "|");
            return h.ComputeHash(head.Concat(salt).Concat(iv).Concat(data).ToArray());
        }

        private static bool SameBytes(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            var diff = 0;
            for (var i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        private static byte[] Random(int n)
        {
            var b = new byte[n];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            return b;
        }
    }
}
