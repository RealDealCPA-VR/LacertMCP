using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace LacertMCP.Server.Schema
{
    /// <summary>
    /// Round 25 — where the field dictionary is kept. The default is the release's own folder,
    /// <c>server\Schema\FieldDictionary</c>, in the user profile. The operator can name another
    /// one; the release's entries are then merged into it and nothing recorded stays in the
    /// profile. In order:
    /// <list type="number">
    /// <item><c>LACERTE_DICTIONARY_DIR</c>, for a server an MCP host starts itself;</item>
    /// <item><c>dictionaryDir</c> in the install's <c>install.json</c>
    /// (<c>lacerte-mcp dictionary location --set</c>, or <c>install-http.ps1 -DictionaryDir</c>).
    /// The server and lacerte-mcp both read it there, so they can't disagree.</item>
    /// </list>
    /// A named folder that can't be reached grants nothing: there is no silent return to
    /// another copy, which could hold older mappings.
    /// </summary>
    public static class FieldDictionaryLocation
    {
        public const string EnvVar = "LACERTE_DICTIONARY_DIR";
        public const string InstallJsonKey = "dictionaryDir";

        /// <summary>
        /// The folder for the server tree that holds <paramref name="accessMapRoot"/>
        /// (<c>...\server\Schema\FieldAccessMap</c>).
        /// </summary>
        /// <param name="accessMapRoot">The tree's <c>Schema\FieldAccessMap</c> folder.</param>
        /// <param name="env">Null: only an install (not a source checkout or a folder named on the command line) follows the variable.</param>
        public static string For(string accessMapRoot, Func<string, string?>? env = null)
        {
            var schemaDir = Path.GetDirectoryName(Path.GetFullPath(accessMapRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var shipped = Path.Combine(string.IsNullOrEmpty(schemaDir) ? accessMapRoot : schemaDir!, FieldDictionaryLoader.FolderName);
            var installRoot = InstallRootOf(shipped);
            var named = env != null ? env(EnvVar) : installRoot != null ? Environment.GetEnvironmentVariable(EnvVar) : null;
            if (string.IsNullOrWhiteSpace(named) && installRoot != null) named = ReadInstallJson(Path.Combine(installRoot, "install.json"));
            return string.IsNullOrWhiteSpace(named) ? shipped : Normalize(named!);
        }

        /// <summary>The folder the operator named for the install in <paramref name="installRoot"/>, or null for the release's own.</summary>
        public static string? Named(string installRoot, Func<string, string?>? env = null)
        {
            var named = (env ?? Environment.GetEnvironmentVariable)(EnvVar);
            if (string.IsNullOrWhiteSpace(named)) named = ReadInstallJson(Path.Combine(installRoot, "install.json"));
            return string.IsNullOrWhiteSpace(named) ? null : Normalize(named!);
        }

        /// <summary>The release's own folder in <paramref name="installRoot"/>.</summary>
        public static string Shipped(string installRoot) => Path.Combine(installRoot, "server", "Schema", FieldDictionaryLoader.FolderName);

        /// <summary>The install whose release folder <paramref name="dir"/> is: the folder above <c>server\</c> with an <c>install.json</c> or the release's <c>cli\</c>. Else null.</summary>
        public static string? InstallRootOf(string dir)
        {
            try
            {
                var schema = new DirectoryInfo(Path.GetFullPath(dir)).Parent;
                var server = schema?.Parent;
                var root = server?.Parent;
                if (root == null || !string.Equals(schema!.Name, "Schema", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(server!.Name, "server", StringComparison.OrdinalIgnoreCase)) return null;
                return File.Exists(Path.Combine(root.FullName, "install.json")) || File.Exists(Path.Combine(root.FullName, "cli", "lacerte-mcp.exe"))
                    ? root.FullName
                    : null;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>True for an install's own dictionary folder and for the one the operator named: what is kept there is encrypted.</summary>
        internal static bool IsInstalled(string dir)
        {
            if (InstallRootOf(dir) != null) return true;
            var env = Environment.GetEnvironmentVariable(EnvVar);
            if (!string.IsNullOrWhiteSpace(env) && Same(Normalize(env!), dir)) return true;
            // The install this program (server\ or cli\) runs from.
            var named = ReadInstallJson(Path.Combine(AppContext.BaseDirectory, "..", "install.json"));
            return !string.IsNullOrWhiteSpace(named) && Same(Normalize(named!), dir);
        }

        public static bool Same(string a, string b)
        {
            static string Norm(string p) => Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            try { return string.Equals(Norm(a), Norm(b), StringComparison.OrdinalIgnoreCase); }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { return false; }
        }

        private static string Normalize(string dir)
        {
            var expanded = Environment.ExpandEnvironmentVariables(dir.Trim().Trim('"'));
            // A relative path would depend on where the program was started; it is used as
            // written, isn't found, and the loader says so.
            try { return Path.IsPathRooted(expanded) ? Path.GetFullPath(expanded) : expanded; }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { return expanded; }
        }

        /// <summary><c>dictionaryDir</c> from an <c>install.json</c>; null when it has none or can't be read.</summary>
        public static string? ReadInstallJson(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
                foreach (var p in doc.RootElement.EnumerateObject())
                {
                    if (string.Equals(p.Name, InstallJsonKey, StringComparison.OrdinalIgnoreCase))
                        return p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null;
                }
                return null;
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>Sets (or with null removes) <c>dictionaryDir</c>, keeping every other setting (UTF-8 with BOM, as the installer reads it).</summary>
        public static void WriteInstallJson(string path, string? dir)
        {
            var text = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in doc.RootElement.EnumerateObject())
                    {
                        if (!string.Equals(p.Name, InstallJsonKey, StringComparison.OrdinalIgnoreCase)) p.WriteTo(w);
                    }
                }
                if (dir != null) w.WriteString(InstallJsonKey, dir);
                w.WriteEndObject();
            }
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, Encoding.UTF8.GetString(ms.ToArray()), new UTF8Encoding(true));
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
    }
}
