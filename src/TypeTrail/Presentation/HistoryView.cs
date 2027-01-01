using System;
using System.Collections.Generic;
using System.Linq;

namespace TypeTrail {
    // Visibility depends on the records already in memory. A pending disk read
    // changes the status message, never the set of records the user can inspect.
    internal static class HistoryView {
        internal enum UndoResult { Restored, AlreadyPresent, InsufficientSpace }

        // Reversing a delete must never trim another card or part of the draft.
        // Settings and available space may have changed while the undo was pending.
        internal static UndoResult RestoreDeleted(History history, Entry deleted) {
            int position = 0;
            int available = history.Limit;
            for (int i = 0; i < history.Entries.Count; i++) {
                Entry item = history.Entries[i];
                if (item == deleted || (!String.IsNullOrEmpty(deleted.Id) && item.Id == deleted.Id))
                    return UndoResult.AlreadyPresent;
                // A clock change can leave a newer record behind an older one.
                // Keep existing order and restore after every newer or equal time.
                if (item.Updated >= deleted.Updated) position = i + 1;
                available -= item.CharacterCount;
            }
            if (deleted.CharacterCount > available) return UndoResult.InsufficientSpace;
            history.Entries.Insert(position, deleted);
            return UndoResult.Restored;
        }

        // Equivalence is for search only. Never rewrite the stored draft, the
        // display string or selection offsets. Old data may contain lone UTF-16
        // units, so malformed strings still support direct ordinal matching.
        static string SearchForm(string value) {
            if (value.IndexOf('\r') >= 0) value = value.Replace("\r\n", "\n").Replace('\r', '\n');
            // ASCII and the basic CJK unified block are already NFC. A single
            // other character sends the entire string through the full normalizer.
            for (int i = 0; i < value.Length; i++) {
                char c = value[i];
                if (c <= 0x7f || (c >= '\u4e00' && c <= '\u9fff')) continue;
                try { return value.Normalize(); }
                catch (ArgumentException) { return value; }
            }
            return value;
        }
        static bool Contains(string value, string query, string normalized) {
            if (String.IsNullOrEmpty(value)) return false;
            if (value.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            string form = SearchForm(value);
            if (ReferenceEquals(form, value) && ReferenceEquals(query, normalized)) return false;
            return form.IndexOf(normalized, StringComparison.OrdinalIgnoreCase) >= 0;
        }
        static bool Matches(Entry entry, string query, string normalized, Dictionary<string,bool> sources) {
            string source = entry.Source;
            if (!String.IsNullOrEmpty(source)) {
                bool match;
                if (!sources.TryGetValue(source, out match)) {
                    string label = L.Display(source);
                    match = Contains(source, query, normalized) ||
                        (label != source && Contains(label, query, normalized));
                    if (sources.Count < 128) sources.Add(source, match);
                }
                if (match) return true;
            }
            if (Contains(entry.Text, query, normalized)) return true;
            var versions = entry.Versions;
            if (versions != null)
                for (int i = 0; i < versions.Count; i++) {
                    var v = versions[i];
                    if (v != null && Contains(v.Text, query, normalized)) return true;
                }
            return false;
        }

        internal static List<Entry> Filter(IEnumerable<Entry> entries, string query) {
            if (String.IsNullOrEmpty(query)) return entries.ToList();
            string normalized = SearchForm(query);
            // Names often repeat thousands of times. Scope the small lookup to
            // one pass so language changes and edits take effect immediately.
            var sources = new Dictionary<string,bool>(StringComparer.Ordinal);
            var result = new List<Entry>();
            foreach (var entry in entries)
                if (Matches(entry, query, normalized, sources)) result.Add(entry);
            return result;
        }

        // Match Entry.CharacterCount, counting the stored revisions even if
        // the list is filtered. Avoid a LINQ iterator per record on every refresh.
        internal static int CountCharacters(List<Entry> entries) {
            int total = 0;
            checked {
                for (int i = 0; i < entries.Count; i++) {
                    var entry = entries[i];
                    total += (entry.Text ?? "").Length;
                    var versions = entry.Versions;
                    if (versions == null) continue;
                    for (int j = 0; j < versions.Count; j++) {
                        var revision = versions[j];
                        if (revision != null) total += (revision.Text ?? "").Length;
                    }
                }
            }
            return total;
        }

        // Index zero is the current draft. Re-evaluate automatic selections
        // when content changes. A manual choice is handled by the caller.
        internal static int MatchVersion(Entry entry, List<Revision> versions, string query) {
            if (String.IsNullOrEmpty(query)) return 0;
            string normalized = SearchForm(query);
            if (Contains(entry.Text, query, normalized)) return 0;
            return versions.FindIndex(v => Contains(v.Text, query, normalized)) + 1;
        }
    }
}
