using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace TypeTrail {
    // A user-requested snapshot, separate from the encrypted on-disk archive.
    internal sealed class HistoryExport {
        readonly List<Entry> records;
        readonly DateTime? first, last;
        readonly DateTime exportedAt;
        readonly bool includeVersions, incomplete;
        readonly string language;
        internal int Count { get { return records.Count; } }

        static DateTime Local(DateTime value) {
            return value.Kind == DateTimeKind.Utc ? value.ToLocalTime() : value;
        }
        static string Time(DateTime value) {
            return Local(value).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }
        static string Day(DateTime value) {
            return value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        string T(string value) {
            string translated;
            bool english = language == "en";
            return english && L.Strings.TryGetValue(value, out translated) ? translated : value;
        }
        internal HistoryExport(IEnumerable<Entry> source, DateTime? start, DateTime? end,
                               bool versions, bool partialHistory, DateTime now) {
            if (start.HasValue != end.HasValue || (start.HasValue && start.Value.Date > end.Value.Date))
                throw new ArgumentException("Invalid date range");
            first = start.HasValue ? (DateTime?)start.Value.Date : null;
            last = end.HasValue ? (DateTime?)end.Value.Date : null;
            includeVersions = versions;
            incomplete = partialHistory;
            exportedAt = now;
            language = L.English ? "en" : "zh";
            records = new List<Entry>();
            foreach (var entry in source) {
                if (entry == null || !entry.InputOnly || !entry.HasContent) continue;
                // Earlier material can live on its own card as well as inside
                // the revisions of a current card. Honour the choice for both.
                if (!versions && entry.PreviousVersion) continue;
                DateTime updated = Local(entry.Updated);
                if (first.HasValue && (updated.Date < first.Value || updated.Date > last.Value)) continue;
                // Strings are immutable; every mutable list and record is copied
                // before a file picker can pump the dispatcher.
                records.Add(new Entry {
                    Id = entry.Id, Source = entry.Source, Text = entry.Text ?? "",
                    Created = entry.Created, Updated = entry.Updated, InputOnly = entry.InputOnly,
                    PreviousVersion = entry.PreviousVersion, Truncated = entry.Truncated,
                    Versions = !versions ? null : entry.GetDisplayVersions()
                        .Select(v => new Revision { Text = v.Text, Saved = v.Saved }).ToList()
                });
            }
            records = records.OrderBy(e => Local(e.Updated)).ThenBy(e => Local(e.Created))
                .ThenBy(e => e.Id, StringComparer.Ordinal).ToList();
        }

        internal string FileName {
            get {
                string range = !first.HasValue ? "all" : first == last ? Day(first.Value) :
                    Day(first.Value) + "_to_" + Day(last.Value);
                return "TypeTrail-" + range + ".txt";
            }
        }
        internal void Write(TextWriter writer) {
            writer.WriteLine(T("拾字 · 记录导出"));
            writer.WriteLine(T("导出时间") + "  " + Time(exportedAt));
            writer.WriteLine(T("日期范围") + "  " + (first.HasValue ? Day(first.Value) + " — " + Day(last.Value) : T("全部日期")));
            writer.WriteLine(T("筛选依据") + "  " + T("记录最后更新时间（本地日期，含起止日）"));
            writer.WriteLine(T("记录数") + "  " + Count.ToString(CultureInfo.InvariantCulture));
            writer.WriteLine(T("导出范围不受搜索框影响。"));
            if (includeVersions) writer.WriteLine(T("包含保留的修改前版本，版本时间可能早于所选日期。"));
            if (incomplete) writer.WriteLine(T("旧历史尚不可用，本文件仅包含本次会话可用的记录。"));
            writer.WriteLine();
            int number = 0;
            foreach (var entry in records) {
                writer.WriteLine("========== " + (++number).ToString(CultureInfo.InvariantCulture) + " ==========");
                writer.WriteLine(T("应用") + "  " + (entry.Source ?? ""));
                writer.WriteLine(T("创建时间") + "  " + Time(entry.Created));
                writer.WriteLine(T("最后更新") + "  " + Time(entry.Updated));
                if (entry.Truncated) writer.WriteLine(T("部分内容"));
                // HasContent was checked before omitting any revisions, so an
                // empty current body here is a cleared card even in that mode.
                writer.WriteLine(T(entry.PreviousVersion ? "修改前片段" :
                    entry.Text.Length == 0 ? "当前内容 · 已清空" : "当前内容"));
                writer.Write(entry.Text);
                writer.WriteLine();
                if (includeVersions) {
                    foreach (var revision in entry.Versions) {
                        writer.WriteLine("--- " + T("修改前版本") + "  " + Time(revision.Saved) + " ---");
                        writer.Write(revision.Text);
                        writer.WriteLine();
                    }
                }
                writer.WriteLine();
            }
        }
        internal bool Save(string path, Func<string, bool> confirmOverwrite = null) {
            if (!Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Text export requires .txt");
            string full = Path.GetFullPath(path);
            string temp = Path.Combine(Path.GetDirectoryName(full), ".typetrail-export-" + Guid.NewGuid().ToString("N") + ".tmp");
            bool owned = false;
            FileStream original = null;
            try {
                // A picker returning OK is not proof that the user saw an
                // overwrite prompt. Hold this particular file against changes
                // while obtaining fresh consent and preparing the replacement.
                if (confirmOverwrite != null && File.Exists(full)) {
                    original = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (!confirmOverwrite(full)) return false;
                }
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(true, true), 4096, true)) {
                    owned = true;
                    Write(writer);
                    writer.Flush();
                    stream.Flush(true);
                }
                if (original != null) {
                    // Replace requires delete sharing, so release only at the
                    // last moment. Never retry as an unconditional overwrite.
                    original.Dispose();
                    original = null;
                    File.Replace(temp, full, null);
                } else File.Move(temp, full);
                return true;
            } finally {
                if (original != null) original.Dispose();
                // This path is unique to this export. Never delete the target
                // or another attempt's temporary file after a failed write.
                if (owned && File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}
