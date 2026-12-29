using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LacertMCP.Server.Schema;

namespace LacertMCP.Cli.Update
{
    /// <summary>Outcome of merging this PC's field dictionaries into a release's.</summary>
    public sealed class FieldDictionaryMergeResult
    {
        /// <summary>The most conflicts <see cref="Describe"/> lists one by one; all of them are in the side files.</summary>
        internal const int MaxListed = 10;

        public FieldDictionaryMergeResult(int kept, int superseded, IReadOnlyList<string> conflicts, IReadOnlyList<string> unreadable,
            IReadOnlyList<string>? sideFiles = null, IReadOnlyList<string>? unpinned = null, IReadOnlyList<string>? newerHere = null,
            int entriesBefore = 0, int entriesAfter = 0, IReadOnlyList<string>? locked = null)
        {
            Locked = locked ?? Array.Empty<string>();
            SideFiles = sideFiles ?? Array.Empty<string>();
            Unpinned = unpinned ?? Array.Empty<string>();
            NewerHere = newerHere ?? Array.Empty<string>();
            Kept = kept;
            Superseded = superseded;
            Conflicts = conflicts;
            Unreadable = unreadable;
            EntriesBefore = entriesBefore;
            EntriesAfter = entriesAfter;
        }

        /// <summary>Entries recorded on this PC, under ids the release doesn't have, carried into the new release.</summary>
        public int Kept { get; }

        /// <summary>Entries the release now ships with the same values (the release's copy is used).</summary>
        public int Superseded { get; }

        /// <summary>Round 24 — ids the release also ships, with other values, where this PC's copy is used: it was recorded on the same day or later.</summary>
        public IReadOnlyList<string> NewerHere { get; }

        /// <summary>This PC's entries set aside: the release maps the same cell under another id, or ships a later copy with other values.</summary>
        public IReadOnlyList<string> Conflicts { get; }

        /// <summary>Files holding this PC's entries for review (not loaded by the server).</summary>
        public IReadOnlyList<string> SideFiles { get; }

        /// <summary>Installed dictionary files that didn't load, with the reason and where the file is kept (the release's copy is taken).</summary>
        public IReadOnlyList<string> Unreadable { get; }

        /// <summary>
        /// Round 9 — this PC's map-diff detail entries whose Prefix was dropped
        /// ("1040.w2.wages (was Prefix 1)"): the Prefix is the form's instance number.
        /// </summary>
        public IReadOnlyList<string> Unpinned { get; }

        /// <summary>Round 25 — this PC's files that are encrypted for another account or PC: kept as they are, nothing merged into them.</summary>
        public IReadOnlyList<string> Locked { get; }

        /// <summary>Round 24 — entries in this PC's readable files before the merge.</summary>
        public int EntriesBefore { get; }

        /// <summary>Round 24 — entries over all modules after it.</summary>
        public int EntriesAfter { get; }

        public IReadOnlyList<string> Describe()
        {
            var lines = new List<string>();
            if (EntriesBefore > 0) lines.Add($"Field dictionary: {Count(EntriesBefore)} entries on this PC before, {Count(EntriesAfter)} now.");
            if (Kept > 0) lines.Add($"Kept {Kept} field-dictionary entr{(Kept == 1 ? "y" : "ies")} recorded on this PC.");
            if (NewerHere.Count > 0)
                lines.Add($"Kept this PC's copy of {NewerHere.Count} entr{(NewerHere.Count == 1 ? "y" : "ies")} the release ships with other values (recorded here on the same day or later): {Some(NewerHere)}.");
            if (Superseded > 0) lines.Add($"{Superseded} of this PC's dictionary entr{(Superseded == 1 ? "y is" : "ies are")} now shipped by the release (the release's copy is used).");
            foreach (var c in Conflicts.Take(MaxListed)) lines.Add("Conflict, the release's mapping is used: " + c + ".");
            if (Conflicts.Count > MaxListed) lines.Add($"... and {Conflicts.Count - MaxListed} more conflicts.");
            if (Unpinned.Count > 0)
                lines.Add($"Now for every instance of the form: {string.Join(", ", Unpinned)}. In Lacerte the Prefix is the form's instance number (Prefix 2 is a second W-2), and `map-diff record` before v0.2.19 kept the one typed.");
            // The name only: during an update the merge runs in a temporary folder.
            foreach (var f in SideFiles) lines.Add("This PC's conflicting entries are kept for review (not loaded) beside the dictionary as " + Path.GetFileName(f) + "; `lacerte-mcp dictionary export --plain` shows them. To keep one, record it again.");
            foreach (var u in Unreadable) lines.Add("WARNING: this PC's " + u);
            foreach (var l in Locked) lines.Add("WARNING: this PC's " + l);
            return lines;
        }

        private static string Count(int n) => n.ToString("N0", CultureInfo.InvariantCulture);

        private static string Some(IReadOnlyList<string> ids)
            => string.Join(", ", ids.Take(MaxListed)) + (ids.Count > MaxListed ? $" and {ids.Count - MaxListed} more" : string.Empty);
    }

    /// <summary>
    /// Carries field-dictionary entries recorded on this PC with
    /// <c>lacerte-mcp map-diff record</c> into a new release's
    /// <c>Schema\FieldDictionary</c>, so an update or installer re-run never
    /// discards verified mappings. Per module, by entry id:
    /// <list type="bullet">
    /// <item>an installed entry with an id the release doesn't have is added;</item>
    /// <item>an installed entry the release ships with the same values is superseded
    /// (the release's copy may add notes or properties);</item>
    /// <item>round 24: with other values, the copy recorded last is used, by the date in
    /// <c>verifiedOn</c>, and this PC's on the same day. Before, the release's always
    /// won, so an entry recorded again after its file was copied for shipping went
    /// back to the older version. Without two dates the release's copy is used;</item>
    /// <item>an installed entry that maps the same cell as a release entry under a
    /// different id, for overlapping years, can't be added (the loader would reject
    /// the file).</item>
    /// </list>
    /// An installed entry that isn't used and holds other values is reported and kept in
    /// a side file, and so is an installed file that doesn't load. Round 25: a file that is
    /// encrypted for another account isn't damaged; it stays the one in use, unmerged. What
    /// was encrypted is written encrypted, with its fingerprint entries, and side files too.
    /// Side files are carried from release to release. Every merged file is re-validated with the
    /// server's own loader before it is written; nothing is written if a release file
    /// to merge into is invalid.
    /// </summary>
    public static class FieldDictionaryMerge
    {
        /// <summary>What a side file's name holds; no loader reads a <c>.txt</c>.</summary>
        private const string SideMark = ".this-pc-";
        private const string SideExtension = ".json.txt";

        /// <param name="installedDir">This PC's files.</param>
        /// <param name="releaseDir">The release's; the merged ones are written here.</param>
        /// <param name="protectAs">Round 25 — how to keep files that are plain on both sides. By default they stay plain (the server encrypts an install's when it starts, in its own account).</param>
        /// <param name="mineIs">What the messages call <paramref name="installedDir"/>.</param>
        /// <param name="theirsIs">What they call <paramref name="releaseDir"/>.</param>
        public static FieldDictionaryMergeResult Merge(string installedDir, string releaseDir, DictionaryProtection protectAs = DictionaryProtection.None,
            string mineIs = "this PC", string theirsIs = "the release")
        {
            var locked = new List<string>();
            int kept = 0, superseded = 0, before = 0, after = 0;
            var sideFiles = new List<string>();
            var conflicts = new List<string>();
            var unreadable = new List<string>();
            var unpinned = new List<string>();
            var newerHere = new List<string>();
            var plans = new List<(string Path, byte[] Bytes)>();
            if (!Directory.Exists(installedDir)) return new FieldDictionaryMergeResult(0, 0, conflicts, unreadable);

            var folderProtection = protectAs;
            foreach (var f in FieldDictionaryStore.ModuleFiles(installedDir).Concat(FieldDictionaryStore.ModuleFiles(releaseDir)))
            {
                if (FieldDictionaryStore.IsProtected(f)) folderProtection = FieldDictionaryStore.ProtectionFor(Path.GetDirectoryName(f)!);
            }

            var sideNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CarrySideFiles(installedDir, releaseDir, plans, sideNames, folderProtection);

            foreach (var (module, basename) in Modules.All
                         .Select(m => (m.Char, Modules.FileBasenameFor(m.Char)))
                         .Where(m => m.Item2 != null)
                         .OrderBy(m => m.Item2, StringComparer.OrdinalIgnoreCase))
            {
                var name = basename + ".json";
                var installedPath = Path.Combine(installedDir, name);
                var releasePath = Path.Combine(releaseDir, name);

                string? installedError = null;
                var installedLocked = false;
                var installed = FieldDictionaryStore.Exists(installedPath)
                    ? FieldDictionaryLoader.ValidateFile(installedPath, module, out installedError, out installedLocked)
                    : null;
                if (installedLocked)
                {
                    // Somebody's good file, only not readable by this account: it stays in use.
                    var overPlain = !File.Exists(releasePath) || !FieldDictionaryStore.IsProtected(releasePath);
                    if (overPlain) plans.Add((releasePath, File.ReadAllBytes(installedPath)));
                    locked.Add(name + " was not merged: " + installedError!.TrimEnd('.') + ". " +
                               (overPlain ? "It was kept as it is; the release's entries for this module were not added." : "Nothing was taken from it."));
                    continue;
                }
                if (installedError != null)
                {
                    // One bad character makes the whole file unreadable: keep it, it may
                    // hold thousands of mappings. (A file that can't be read at all throws
                    // here, and nothing is changed.)
                    var sideName = FreeSideName(basename!, "unreadable", sideNames);
                    plans.Add((Path.Combine(releaseDir, sideName), FieldDictionaryStore.Protect(FieldDictionaryStore.Read(installedPath, out _), folderProtection)));
                    unreadable.Add(name + " is not a valid field dictionary (" + installedError.TrimEnd('.') + "), so its entries are NOT in use; the release's copy was taken. " +
                                   "Its content is kept unchanged beside the dictionary as " + sideName + ": get it with `lacerte-mcp dictionary export --plain --out <new folder>`, fix it, save it as " + name +
                                   " in a folder of its own, and run `lacerte-mcp dictionary import --from <that folder>`.");
                }
                if (installed == null || installed.Entries.Count == 0)
                {
                    if (File.Exists(releasePath)) after += FieldDictionaryLoader.ValidateFile(releasePath, module, out _)?.Entries.Count ?? 0;
                    continue;
                }
                before += installed.Entries.Count;

                IReadOnlyList<FieldDictionaryEntry> release = Array.Empty<FieldDictionaryEntry>();
                IReadOnlyList<FieldDictionaryEntry> releaseMarkers = Array.Empty<FieldDictionaryEntry>();
                var releaseProtection = DictionaryProtection.None;
                if (File.Exists(releasePath))
                {
                    var file = FieldDictionaryLoader.ValidateFile(releasePath, module, out var releaseError)
                               ?? throw new UpdateException($"The release's field dictionary {name} is invalid ({releaseError}).");
                    release = file.Entries;
                    releaseMarkers = file.Markers;
                    releaseProtection = file.Protection;
                }
                var protection = releaseProtection != DictionaryProtection.None ? releaseProtection
                    : installed.Protection != DictionaryProtection.None ? installed.Protection
                    : protectAs;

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

                // Round 24 — shipped ids where this PC's copy is used instead.
                var mine = new Dictionary<string, FieldDictionaryEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in installed.Entries)
                {
                    if (releaseById.TryGetValue(e.Id, out var shipped) && Differences(e, shipped).Count > 0 && RecordedSameDayOrLater(e, shipped)) mine[e.Id] = e;
                }
                bool ReleaseMaps(FieldDictionaryEntry x)
                    => releaseByTarget.TryGetValue(x.TargetKey, out var same)
                       && same.Any(r => !mine.ContainsKey(r.Id) && FieldDictionaryLoader.YearsOverlap(r, x));
                // This PC's copy can't be used where another shipped entry maps its cell. Giving
                // one back puts its shipped cell in use again, so look until nothing changes.
                for (var again = mine.Count > 0; again;)
                {
                    again = false;
                    foreach (var e in mine.Values.ToList())
                    {
                        if (!ReleaseMaps(e)) continue;
                        mine.Remove(e.Id);
                        again = true;
                    }
                }

                var merged = release.Select(r => mine.TryGetValue(r.Id, out var own) ? own : r).ToList();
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
                        var differences = Differences(e, shipped);
                        if (differences.Count == 0)
                        {
                            superseded++;   // the release ships this same mapping
                        }
                        else if (mine.ContainsKey(e.Id))
                        {
                            newerHere.Add(e.Id);
                        }
                        else
                        {
                            // The release's copy is used; this PC's is kept aside, never dropped silently.
                            conflicts.Add(e.Id + " (" + name + ": " + (differences.Contains("taxYears") || shipped.TargetKey != e.TargetKey
                                ? $"{mineIs} maps {e.TargetKey} for {YearsText(e)}, {theirsIs} maps {shipped.TargetKey} for {YearsText(shipped)}"
                                : mineIs + "'s " + string.Join(", ", differences) + " differ" + (differences.Count == 1 ? "s" : string.Empty) + " from " + theirsIs + "'s") + ")");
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
                        conflicts.Add($"{e.Id} ({name}: {theirsIs} maps the same cell under another id)");
                        sideCopies.Add(e);
                        continue;
                    }
                    merged.Add(e);
                    // Round 10 — the loader already read a recorded entry's Prefix as
                    // unset; say so, since the file written now drops it.
                    unpinned.AddRange(installed.UnpinnedOnLoad.Where(u => u.StartsWith(e.Id + " (", StringComparison.OrdinalIgnoreCase)));
                    added++;
                }
                after += merged.Count;
                if (sideCopies.Count > 0)
                {
                    // Not loaded by the server (wrong file name on purpose): the
                    // operator's entries, kept for review instead of being lost.
                    var sidePath = Path.Combine(releaseDir, FreeSideName(basename!, "conflicts", sideNames));
                    plans.Add((sidePath, FieldDictionaryLoader.ToFile(module, sideCopies, Array.Empty<FieldDictionaryEntry>(), protection)));
                    sideFiles.Add(sidePath);
                }
                var markers = MarkersThatStillFit(releaseMarkers, installed.Markers, merged);
                if (added == 0 && mine.Count == 0 && protection == releaseProtection && markers.Count == releaseMarkers.Count) continue;

                // Checked with the parser the server uses: never write a file it would reject.
                plans.Add((releasePath, FieldDictionaryLoader.ToFile(module, merged, markers, protection)));
                kept += added;
            }

            foreach (var (path, bytes) in plans)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, bytes);
            }
            return new FieldDictionaryMergeResult(kept, superseded, conflicts, unreadable, sideFiles, unpinned, newerHere, before, after, locked);
        }

        /// <summary>Round 25 — both files' fingerprint entries, without those a real mapping now has the id or the cell of.</summary>
        private static IReadOnlyList<FieldDictionaryEntry> MarkersThatStillFit(IReadOnlyList<FieldDictionaryEntry> first, IReadOnlyList<FieldDictionaryEntry> second, List<FieldDictionaryEntry> merged)
        {
            if (first.Count == 0 && second.Count == 0) return first;
            var ids = new HashSet<string>(merged.Select(e => e.Id), StringComparer.OrdinalIgnoreCase);
            var targets = new HashSet<string>(merged.Select(e => e.TargetKey), StringComparer.Ordinal);
            return first.Concat(second).Where(m => ids.Add(m.Id) && targets.Add(m.TargetKey)).ToList();
        }

        /// <summary>
        /// Round 25 — merges <paramref name="fromDir"/> into the dictionary in use, which is
        /// written only once everything has been merged and checked, each file in one step.
        /// </summary>
        public static FieldDictionaryMergeResult MergeIntoLive(string fromDir, string liveDir, DictionaryProtection protectAs, string mineIs, string theirsIs)
        {
            var staging = Path.Combine(Path.GetTempPath(), "lacerte-mcp-dictionary-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                Directory.CreateDirectory(liveDir);
                var live = FieldDictionaryStore.ModuleFiles(liveDir).Concat(FieldDictionaryStore.SideFiles(liveDir)).ToList();
                foreach (var f in live)
                {
                    // Never a plain copy in %TEMP% of what is about to be encrypted.
                    var bytes = File.ReadAllBytes(f);
                    FieldDictionaryStore.Unprotect(bytes, out var p);
                    File.WriteAllBytes(Path.Combine(staging, Path.GetFileName(f)), p == DictionaryProtection.None ? FieldDictionaryStore.Protect(bytes, protectAs) : bytes);
                }
                var result = Merge(fromDir, staging, protectAs, mineIs, theirsIs);
                foreach (var f in Directory.EnumerateFiles(staging).ToList())
                {
                    var path = Path.Combine(liveDir, Path.GetFileName(f));
                    var bytes = File.ReadAllBytes(f);
                    if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(bytes)) continue;
                    using (FieldDictionaryStore.LockFile(path)) FieldDictionaryStore.WriteAtomically(path, bytes);
                }
                return result;
            }
            finally
            {
                try { Directory.Delete(staging, recursive: true); } catch (Exception) { /* encrypted, or as plain as the folder it came from */ }
            }
        }

        /// <summary>
        /// The properties this PC's entry holds that the release's copy doesn't hold
        /// with the same value. Empty when the release's copy says everything this PC's
        /// does (it may say more). When and how it was verified doesn't count.
        /// </summary>
        private static IReadOnlyList<string> Differences(FieldDictionaryEntry mine, FieldDictionaryEntry shipped)
        {
            var theirs = shipped.ToOrderedProperties().ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            var result = new List<string>();
            foreach (var p in mine.ToOrderedProperties())
            {
                if (p.Key == "id" || p.Key == "verifiedOn" || p.Key == "source" || p.Key == "taxYears") continue;
                if (!theirs.TryGetValue(p.Key, out var value) || !Equals(value, p.Value)) result.Add(p.Key);
            }
            // A property only the release has changes nothing this PC recorded, except a
            // Prefix or Suffix: it limits the rows the mapping is for.
            if (shipped.Prefix.HasValue && !mine.Prefix.HasValue) result.Add("prefix");
            if (shipped.Suffix.HasValue && !mine.Suffix.HasValue) result.Add("suffix");
            // The release may cover more years than this PC's copy, not fewer (none listed = every year).
            if (shipped.TaxYears.Count > 0 && (mine.TaxYears.Count == 0 || mine.TaxYears.Except(shipped.TaxYears).Any())) result.Add("taxYears");
            return result;
        }

        private static readonly Regex DatePattern = new Regex(@"(?<!\d)\d{4}-\d{2}-\d{2}(?!\d)", RegexOptions.CultureInvariant);

        /// <summary>
        /// By the date <c>record</c> writes at the end of <c>verifiedOn</c> ("TY2025 on
        /// OFFICE-PC, 2026-12-20"). False when either has none: which is newer isn't known.
        /// </summary>
        private static bool RecordedSameDayOrLater(FieldDictionaryEntry mine, FieldDictionaryEntry shipped)
        {
            var here = RecordedOn(mine);
            var there = RecordedOn(shipped);
            return here.HasValue && there.HasValue && here.Value >= there.Value;
        }

        private static DateTime? RecordedOn(FieldDictionaryEntry e)
        {
            var dates = DatePattern.Matches(e.VerifiedOn);
            return dates.Count > 0 && DateTime.TryParseExact(dates[dates.Count - 1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                ? d
                : (DateTime?)null;
        }

        /// <summary>Copies the side files of earlier merges along; the swap would otherwise remove them.</summary>
        private static void CarrySideFiles(string installedDir, string releaseDir, List<(string Path, byte[] Bytes)> plans, HashSet<string> taken, DictionaryProtection protection)
        {
            if (Directory.Exists(releaseDir))
            {
                foreach (var f in Directory.EnumerateFiles(releaseDir, "*" + SideMark + "*" + SideExtension)) taken.Add(Path.GetFileName(f));
            }
            foreach (var f in Directory.EnumerateFiles(installedDir, "*" + SideMark + "*" + SideExtension).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(f);
                var bytes = File.ReadAllBytes(f);
                if (!FieldDictionaryStore.IsProtected(f)) bytes = FieldDictionaryStore.Protect(bytes, protection);
                if (taken.Contains(name))
                {
                    if (SameContent(File.ReadAllBytes(Path.Combine(releaseDir, name)), bytes)) continue;
                    var mark = name.IndexOf(SideMark, StringComparison.OrdinalIgnoreCase);
                    var kind = name.Substring(mark + SideMark.Length, name.Length - mark - SideMark.Length - SideExtension.Length);
                    name = FreeSideName(name.Substring(0, mark).Split('.')[0], kind, taken);
                }
                else
                {
                    taken.Add(name);
                }
                plans.Add((Path.Combine(releaseDir, name), bytes));
            }
        }

        /// <summary><c>individual.this-pc-conflicts.json.txt</c>, or <c>individual.2.this-pc-conflicts.json.txt</c> when an earlier merge left that one.</summary>
        private static string FreeSideName(string basename, string kind, HashSet<string> taken)
        {
            var name = basename + SideMark + kind + SideExtension;
            for (var n = 2; !taken.Add(name); n++) name = basename + "." + n.ToString(CultureInfo.InvariantCulture) + SideMark + kind + SideExtension;
            return name;
        }

        /// <summary>Encrypting the same text twice gives different bytes, so what they hold is compared.</summary>
        private static bool SameContent(byte[] a, byte[] b)
        {
            if (a.SequenceEqual(b)) return true;
            try { return FieldDictionaryStore.Unprotect(a, out _).SequenceEqual(FieldDictionaryStore.Unprotect(b, out _)); }
            catch (DictionaryLockedException) { return false; }
        }

        private static string YearsText(FieldDictionaryEntry e)
            => e.TaxYears.Count == 0 ? "all years" : "TY" + string.Join("/", e.TaxYears.OrderBy(y => y));
    }
}
