using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace TypeTrail {
    public sealed class Entry {
        public string Id = Guid.NewGuid().ToString("N");
        public string Text;
        public string Source;
        public DateTime Created = DateTime.Now;
        public DateTime Updated = DateTime.Now;
        public bool PreviousVersion;
        public bool InputOnly;
        public bool Truncated;
        public List<Revision> Versions = new List<Revision>();
        // Copy only the mutable state. No new ID or timestamp for an old row.
        internal Entry CopyForPanelSave() {
            var copy = (Entry)MemberwiseClone();
            copy.Versions = null;
            if (Versions != null && Versions.Count != 0) {
                copy.Versions = new List<Revision>(Versions.Count);
                foreach (var v in Versions)
                    copy.Versions.Add(v == null ? null : new Revision { Text = v.Text, Saved = v.Saved });
            }
            return copy;
        }
        public bool IsCleared { get { return String.IsNullOrEmpty(Text) && Versions != null && Versions.Any(v => v != null && !String.IsNullOrEmpty(v.Text)); } }
        public bool HasContent { get { return !String.IsNullOrEmpty(Text) || IsCleared; } }
        // One revision per distinct body. Revisiting a version must refresh
        // its existing metadata before the eight-version limit is applied.
        internal Revision PriorVersion() {
            if (Versions == null) Versions = new List<Revision>();
            var version = Versions.FirstOrDefault(v => v != null && v.Text == Text);
            if (version == null) version = new Revision { Text = Text };
            Versions.RemoveAll(v => v == null || v.Text == Text);
            version.Origin = null;
            version.Saved = Updated;
            Versions.Insert(0, version);
            return version;
        }
        public List<Revision> GetDisplayVersions() {
            // A prefix can be an independent draft. Keep every searchable snapshot
            // reachable, with a stable order for equal times. Leave storage untouched.
            if (Versions == null) return new List<Revision>();
            return Versions.Where(v => v != null && !String.IsNullOrEmpty(v.Text))
                .OrderByDescending(v => v.Saved).ToList();
        }
        public int CharacterCount { get { return (Text ?? "").Length + (Versions == null ? 0 : Versions.Where(v => v != null).Sum(v => (v.Text ?? "").Length)); } }
        public string Preview {
            get {
                if (IsCleared) return L.T("已清空");
                if (String.IsNullOrEmpty(Text)) return "";
                // WPF measures a wrapping TextBlock beyond its two visible lines.
                // Bound only the card preview. Search and detail use the full text.
                const int limit = 192;
                string value = Text.Trim();
                if (value.Length > limit) {
                    // Include one scalar of lookahead, then discard its entire
                    // cluster. This also handles a pair straddling the limit.
                    int lookahead = limit + 1;
                    if (lookahead < value.Length && Char.IsHighSurrogate(value[limit]) &&
                        Char.IsLowSurrogate(value[lookahead])) lookahead++;
                    int end = GraphemeText.LastStart(value.Substring(0, lookahead));
                    value = value.Substring(0, end) + "…";
                }
                return value.Replace('\r', ' ').Replace('\n', ' ');
            }
        }
        public string TimeLabel { get { return Updated.Date == DateTime.Today ? Updated.ToString("HH:mm") : Updated.ToString("MM/dd HH:mm"); } }
        public string Meta { get { return L.Display(Source) + "  ·  " + TimeLabel + (PreviousVersion ? L.T("  ·  修改前") : ""); } }
    }
    public sealed class Revision {
        public string Text;
        public DateTime Saved;
        // Transient identity only. A shortened revision must not keep the
        // original body alive, or look like an independent, shorter draft.
        internal sealed class ClipOrigin { internal bool WasTruncated; }
        internal ClipOrigin Origin;
    }
}
