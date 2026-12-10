using System;
using System.Collections.Generic;
using System.Linq;

namespace LacertMCP.Server.Session
{
    /// <summary>
    /// Round 6 — <c>LACERTE_DATA_ROOT</c> may name more than one folder, separated
    /// by <c>;</c> (like PATH). Lacerte can keep one return type's data on a file
    /// server and the others on the local disk (each type's Data Path is its own
    /// setting), so the server needs every folder that holds a <c>{YY}TAX</c>
    /// folder Lacerte uses. Order is kept; the first root is the main one.
    /// </summary>
    public static class DataRoots
    {
        public const char Separator = ';';

        /// <summary>The roots in <paramref name="raw"/>: trimmed, no trailing separator (a drive root keeps its <c>\</c>), blanks and repeats dropped.</summary>
        public static IReadOnlyList<string> Split(string? raw)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(raw)) return list;
            foreach (var part in raw!.Split(Separator))
            {
                var p = part.Trim().Trim('"').Trim();
                if (p.Length == 0) continue;
                if (p.Length > 3 || !(p.Length == 3 && p[1] == ':')) p = p.TrimEnd('\\', '/');
                if (p.Length == 2 && p[1] == ':') p += "\\";
                if (p.Length == 0) continue;
                if (list.Any(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase))) continue;
                list.Add(p);
            }
            return list;
        }

        /// <summary>The roots as one setting value.</summary>
        public static string Join(IEnumerable<string> roots)
            => string.Join(Separator.ToString(), Split(string.Join(Separator.ToString(), roots ?? Enumerable.Empty<string>())));

        /// <summary>The first (main) root, or null.</summary>
        public static string? First(string? raw)
        {
            var roots = Split(raw);
            return roots.Count > 0 ? roots[0] : null;
        }

        /// <summary>True when any root is a network (UNC) path.</summary>
        public static bool AnyUnc(string? raw) => Split(raw).Any(NetworkPaths.IsUnc);

        /// <summary>"root" or "roots", for messages.</summary>
        public static string Noun(string? raw) => Split(raw).Count > 1 ? "data roots" : "data root";

        /// <summary>The roots for a message: <c>A</c>, or <c>A and B</c>, or <c>A, B and C</c>.</summary>
        public static string Describe(string? raw)
        {
            var roots = Split(raw);
            if (roots.Count == 0) return "(none)";
            if (roots.Count == 1) return roots[0];
            return string.Join(", ", roots.Take(roots.Count - 1)) + " and " + roots[roots.Count - 1];
        }
    }
}
