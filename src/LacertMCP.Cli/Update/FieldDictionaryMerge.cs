using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using LacertMCP.Server.Schema;

namespace LacertMCP.Cli.Update
{
    /// <summary>Outcome of merging this PC's field dictionaries into a release's.</summary>
    public sealed class FieldDictionaryMergeResult
    {
        public FieldDictionaryMergeResult(int kept, int superseded, IReadOnlyList<string> conflicts, IReadOnlyList<string> unreadable,
            IReadOnlyList<string>? sideFiles = null, IReadOnlyList<string>? unpinned = null)
        {
            SideFiles = sideFiles ?? Array.Empty<string>();
            Unpinned = unpinned ?? Array.Empty<string>();
            Kept = kept;
            Superseded = superseded;
            Conflicts = conflicts;
            Unreadable = unreadable;
        }

        /// <summary>Entries recorded on this PC carried into the new release.</summary>
        public int Kept { get; }

        /// <summary>Entries the release now ships under the same id (the release's copy wins).</summary>
        public int Superseded { get; }

        /// <summary>This PC's entries dropped because the release maps the same cell under another id.</summary>
        public IReadOnlyList<string> Conflicts { get; }

        /// <summary>Files holding this PC's conflicting entries for review (not loaded by the server).</summary>
        public IReadOnlyList<string> SideFiles { get; }

        /// <summary>Installed dictionary files that didn't load (the release's copy is taken).</summary>
        public IReadOnlyList<string> Unreadable { get; }

        /// <summary>
        /// Round 9 — this PC's map-diff detail entries whose Prefix was dropped
        /// ("1040.w2.wages (was Prefix 1)"): the Prefix is the form's instance number.
        /// </summary>
        public IReadOnlyList<string> Unpinned { get; }

        public IReadOnlyList<string> Describe()
        {
            var lines = new List<string>();
            if (Kept > 0) lines.Add($"Kept {Kept} field-dictionary entr{(Kept == 1 ? "y" : "ies")} recorded on this PC.");
            if (Superseded > 0) lines.Add($"{Superseded} of this PC's dictionary entr{(Superseded == 1 ? "y is" : "ies are")} now shipped by the release (the release's copy is used).");
            foreach (var c in Conflicts) lines.Add("Conflict, the release's mapping is used: " + c + ".");
            if (Unpinned.Count > 0)
                lines.Add($"Now for every instance of the form: {string.Join(", ", Unpinned)}. In Lacerte the Prefix is the form's instance number (Prefix 2 is a second W-2), and `map-diff record` before v0.2.19 kept the one typed.");
            foreach (var f in SideFiles) lines.Add("This PC's conflicting entries are kept for review (not loaded) in " + f + "; to keep one, fix it and record it again.");
            foreach (var u in Unreadable) lines.Add("This PC's " + u + " was not a valid field dictionary; took the release's copy.");
            return lines;
        }
    }

    /// <summary>
    /// Carries field-dictionary entries recorded on this PC with
    /// <c>lacerte-mcp map-diff record</c> into a new release's
    /// <c>Schema\FieldDictionary</c>, so an update or installer re-run never
    /// discards verified mappings. Per module, by entry id: the release's entries
    /// are kept as shipped; an installed entry with an id the release doesn't have
    /// is added; an installed entry whose id the release also has is superseded
    /// (the release's copy is a reviewed version of the same mapping); an installed
    /// entry that maps the same cell as a release entry under a different id, for
    /// overlapping years, is dropped and reported (the loader would reject the
    /// file otherwise). Every merged file is re-validated with the server's own
    /// loader before it is written; nothing is written if any release file is invalid.
    /// </summary>
    public static class FieldDictionaryMerge
    {
        public static FieldDictionaryMergeResult Merge(string installedDir, string releaseDir)
        {
            int kept = 0, superseded = 0;
            var sideFiles = new List<string>();
            var conflicts = new List<string>();
            var unreadable = new List<string>();
            var unpinned = new List<string>();
            var plans = new List<(string Path, string Json)>();
            if (!Directory.Exists(installedDir)) return new FieldDictionaryMergeResult(0, 0, conflicts, unreadable);

            foreach (var installedPath in Directory.EnumerateFiles(installedDir, "*.json").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(installedPath);
                var module = ModuleFor(name);
                if (module == null) continue;

                var installed = FieldDictionaryLoader.ValidateFile(installedPath, module, out _);
                if (installed == null)
                {
                    unreadable.Add(name);
                    continue;
                }
                if (installed.Entries.Count == 0) continue;

                var releasePath = Path.Combine(releaseDir, name);
                IReadOnlyList<FieldDictionaryEntry> release = Array.Empty<FieldDictionaryEntry>();
                if (File.Exists(releasePath))
                {
                    release = (FieldDictionaryLoader.ValidateFile(releasePath, module, out var releaseError)
                               ?? throw new UpdateException($"The release's field dictionary {name} is invalid ({releaseError}).")).Entries;
                }

                var merged = new List<FieldDictionaryEntry>(release);
                // Ids compare case-insensitively, like the loader's duplicate check.
                var releaseById = new Dictionary<string, FieldDictionaryEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in release) releaseById[r.Id] = r;
                // Round 19: by target and by id, so a Phase B file of about 13,000
                // entries isn't scanned once per entry.
                var releaseByTarget = new Dictionary<string, List<FieldDictionaryEntry>>(StringComparer.Ordinal);
                foreach (var r in release)
                {
                    if (!releaseByTarget.TryGetValue(r.TargetKey, out var list)) releaseByTarget[r.TargetKey] = list = new List<FieldDictionaryEntry>(1);
                    list.Add(r);
                }
                bool ReleaseMaps(FieldDictionaryEntry x)
                    => releaseByTarget.TryGetValue(x.TargetKey, out var same) && same.Any(r => FieldDictionaryLoader.YearsOverlap(r, x));
                var writtenById = new Dictionary<string, FieldDictionaryEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var w in installed.AsWritten)
                {
                    if (!writtenById.ContainsKey(w.Id)) writtenById[w.Id] = w;
                }
                var added = 0;
                var sideCopies = new List<FieldDictionaryEntry>();
                foreach (var e in installed.Entries)
                {
                    if (releaseById.TryGetValue(e.Id, out var shipped))
                    {
                        if (shipped.TargetKey == e.TargetKey && shipped.TaxYears.OrderBy(y => y).SequenceEqual(e.TaxYears.OrderBy(y => y)))
                        {
                            superseded++;   // the release ships this same mapping
                        }
                        else
                        {
                            // Same id, different cell or years (e.g. corrected here
                            // with `record --replace`): don't silently take either.
                            // The release's copy is used; this PC's is kept aside.
                            conflicts.Add($"{e.Id} ({name}: this PC maps {e.TargetKey} for {YearsText(e)}, the release maps {shipped.TargetKey} for {YearsText(shipped)})");
                            sideCopies.Add(e);
                        }
                        continue;
                    }
                    if (ReleaseMaps(e))
                    {
                        // Round 10 — a recorded entry the loader read for every instance
                        // clashes with a release entry that already maps every instance:
                        // keep this PC's entry as written, limited to its Prefix (the
                        // loader keeps a Prefix when two entries share the row).
                        writtenById.TryGetValue(e.Id, out var written);
                        if (written != null && written.Prefix.HasValue && !e.Prefix.HasValue
                            && !ReleaseMaps(written))
                        {
                            merged.Add(written);
                            added++;
                            continue;
                        }
                        conflicts.Add($"{e.Id} ({name}: the release maps the same cell under another id)");
                        sideCopies.Add(e);
                        continue;
                    }
                    merged.Add(e);
                    // Round 10 — the loader already read a recorded entry's Prefix as
                    // unset; say so, since the file written now drops it.
                    unpinned.AddRange(installed.UnpinnedOnLoad.Where(u => u.StartsWith(e.Id + " (", StringComparison.OrdinalIgnoreCase)));
                    added++;
                }
                if (sideCopies.Count > 0)
                {
                    // Not loaded by the server (wrong file name on purpose): the
                    // operator's entries, kept for review instead of being lost.
                    var sidePath = Path.Combine(releaseDir, Path.GetFileNameWithoutExtension(name) + ".this-pc-conflicts.json.txt");
                    plans.Add((sidePath, FieldDictionaryLoader.Serialize(module.Value, sideCopies)));
                    sideFiles.Add(sidePath);
                }
                if (added == 0) continue;

                var json = FieldDictionaryLoader.Serialize(module.Value, merged);
                // Same parser the server uses: never write a file it would reject.
                FieldDictionaryLoader.Parse(json, module.Value);
                plans.Add((releasePath, json));
                kept += added;
            }

            foreach (var (path, json) in plans)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            return new FieldDictionaryMergeResult(kept, superseded, conflicts, unreadable, sideFiles, unpinned);
        }



        private static string YearsText(FieldDictionaryEntry e)
            => e.TaxYears.Count == 0 ? "all years" : "TY" + string.Join("/", e.TaxYears.OrderBy(y => y));

        private static char? ModuleFor(string fileName)
        {
            var basename = Path.GetFileNameWithoutExtension(fileName);
            foreach (var m in Modules.All)
            {
                if (string.Equals(Modules.FileBasenameFor(m.Char), basename, StringComparison.OrdinalIgnoreCase)) return m.Char;
            }
            return null;
        }
    }
}
