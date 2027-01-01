using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace TypeTrail {
    internal static partial class HistoryRecoveryTests {
        static string ExportText(HistoryExport document) {
            using (var writer = new StringWriter()) {
                document.Write(writer);
                return writer.ToString();
            }
        }
        static Entry ExportEntry(string text, DateTime updated) {
            var result = Draft(text);
            result.Created = updated.AddHours(-1);
            result.Updated = updated;
            return result;
        }
        static void ExportPolicyMatrix(DateTime day) {
            foreach (string lang in new[]{"zh","en"}) {
                L.Language = lang;
                bool valid = true;
                // All combinations of current/earlier card, cleared, confirmed,
                // include revisions, incomplete history and truncated contents.
                for (int m = 0; m < 64; m++) {
                    bool earlier = (m & 1) != 0, cleared = (m & 2) != 0, confirmed = (m & 4) != 0;
                    bool include = (m & 8) != 0, partial = (m & 16) != 0, truncated = (m & 32) != 0;
                    var e = ExportEntry(cleared ? "" : "BODY_TOKEN", day);
                    e.InputOnly = confirmed;
                    e.PreviousVersion = earlier;
                    e.Truncated = truncated;
                    e.Versions.Add(null);
                    e.Versions.Add(new Revision { Text = "OLD_TOKEN", Saved = day.AddDays(-2) });
                    var doc = new HistoryExport(new[]{e}, day, day, include, partial, day);
                    string result = ExportText(doc);
                    bool shown = confirmed && (include || !earlier);
                    valid &= doc.Count == (shown ? 1 : 0) &&
                        result.Contains("BODY_TOKEN") == (shown && !cleared) &&
                        result.Contains("OLD_TOKEN") == (shown && include) &&
                        result.Contains(L.T("修改前片段")) == (shown && earlier) &&
                        result.Contains(L.T("当前内容")) == (shown && !earlier) &&
                        result.Contains(L.T("当前内容 · 已清空")) == (shown && !earlier && cleared) &&
                        result.Contains(L.T("部分内容")) == (shown && truncated) &&
                        result.Contains(L.T("旧历史尚不可用，本文件仅包含本次会话可用的记录。")) == partial &&
                        !result.Contains("正在恢复") && e.Versions.Count == 2;
                }
                Check(valid, "64 combinations of earlier fragments, revisions and export flags " + lang);
                var prior = ExportEntry("OLD_FRAGMENT", day);
                prior.PreviousVersion = true;
                prior.Versions = null;
                var only = new HistoryExport(new[]{prior}, day, day, false, false, day);
                Check(only.Count == 0 && !ExportText(only).Contains("OLD_FRAGMENT"),
                    "current-only export excludes a stand-alone earlier fragment " + lang);
                string retained = ExportText(new HistoryExport(new[]{prior}, day, day, true, false, day));
                Check(retained.Contains(L.T("修改前片段")) && retained.Contains("OLD_FRAGMENT") && !retained.Contains(L.T("当前内容")),
                    "earlier fragment has a single unambiguous label " + lang);
            }
        }
        static void ExportFeature(string folder) {
            L.Language = "en";
            DateTime day = new DateTime(2026,12,28);
            var early = ExportEntry("outside previous day", day.AddTicks(-1));
            var first = ExportEntry("start midnight", day);
            first.Created = day.AddYears(-1);
            first.Versions.Add(new Revision { Text = "cross-day version", Saved = day.AddDays(-1) });
            first.Versions.Add(new Revision { Text = "cross", Saved = day.AddDays(-2) });
            var last = ExportEntry("final tick", day.AddDays(1).AddTicks(-1));
            var future = ExportEntry("outside next day", day.AddDays(1));
            var cleared = ExportEntry("", day.AddHours(1));
            cleared.Versions.Add(new Revision { Text = "cleared old draft", Saved = day });
            cleared.Truncated = true;
            var excluded = ExportEntry("legacy unowned text", day);
            excluded.InputOnly = false;
            var rows = new List<Entry> {last, early, future, first, cleared, excluded, null};
            var document = new HistoryExport(rows, day, day, true, false, day);
            string text = ExportText(document);
            Check(document.Count == 3 && text.Contains("start midnight") && text.Contains("final tick") &&
                  !text.Contains("outside") && !text.Contains("legacy unowned"), "export includes both local day boundaries and confirmed input only");
            Check(text.IndexOf("start midnight",StringComparison.Ordinal) < text.IndexOf("cleared old draft",StringComparison.Ordinal) &&
                  text.IndexOf("cleared old draft",StringComparison.Ordinal) < text.IndexOf("final tick",StringComparison.Ordinal),
                  "export sorts records from earliest to latest update");
            Check(text.Contains("cross-day version") && text.Contains("--- Earlier version") &&
                  text.Contains("2026-12-27") && text.Contains("cross\r\n"),
                  "all retained revisions export with their own dates, including hidden prefixes");
            Check(text.Contains("Current version · Cleared") && text.Contains("Partial text") &&
                  text.Contains("cleared old draft"), "cleared and truncated drafts are identified");
            Check(text.Contains("Last updated date") && text.Contains("Their timestamps may precede"),
                  "export explains updated-date and cross-day revision semantics");
            var currentOnly = new HistoryExport(rows, day, day, false, false, day);
            Check(currentOnly.Count == 3 && !ExportText(currentOnly).Contains("cleared old draft") &&
                  !ExportText(currentOnly).Contains("cross-day version"), "current-only export omits revisions without losing cleared state");
            Check(new HistoryExport(rows, null, null, true, false, day).Count == 5 &&
                  new HistoryExport(rows, day.AddDays(10), day.AddDays(10), true, false, day).Count == 0,
                  "all dates and no matches are distinct export results");
            Check(document.FileName == "TypeTrail-2026-12-28.txt" &&
                  new HistoryExport(rows,null,null,true,false,day).FileName == "TypeTrail-all.txt",
                  "export file names describe their range");
            var yearEnd = new DateTime(2026,12,31);
            Check(new HistoryExport(new[]{ExportEntry("year end",yearEnd),ExportEntry("new year",yearEnd.AddDays(1))},
                yearEnd,yearEnd.AddDays(1),true,false,day).Count == 2, "custom range includes both days across year boundaries");
            bool rejected = false;
            try { new HistoryExport(rows,day,day.AddDays(-1),true,false,day); }
            catch(ArgumentException) { rejected = true; }
            Check(rejected, "reversed date range is rejected");
            rejected = false;
            try { new HistoryExport(rows,day,null,true,false,day); }
            catch(ArgumentException) { rejected = true; }
            Check(rejected, "a missing endpoint never falls back to all dates");
            var utc = ExportEntry("UTC timestamp", new DateTime(2026,12,28,0,0,0,DateTimeKind.Local).ToUniversalTime());
            Check(new HistoryExport(new[]{utc},day,day,true,false,day).Count == 1, "UTC entries are assigned to their local calendar day");
            // Snapshot remains unchanged while the live list, fields and
            // revisions change during a file picker's nested event loop.
            first.Text = "later mutation";
            first.Source = "later source";
            first.Versions[0].Text = "later revision";
            first.Versions.Clear();
            rows.Clear();
            Check(ExportText(document) == text && document.Count == 3, "file picker snapshot cannot change with live history");
            Check(ExportText(new HistoryExport(new[]{cleared},day,day,true,true,day)).Contains("Older history is unavailable"),
                  "partial history exports are explicitly labelled");
            string path = Path.Combine(folder,"synthetic-export.txt");
            Func<string,bool> allow = delegate { return true; };
            bool asked = false;
            Check(document.Save(path, delegate { asked = true; return false; }) && !asked,
                "a genuinely new file is saved without requesting overwrite consent");
            byte[] bytes = File.ReadAllBytes(path);
            Check(bytes.Length > 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF &&
                  File.ReadAllText(path,Encoding.UTF8) == text, "export file is UTF-8 with BOM and preserves all text");
            File.WriteAllText(path,"existing synthetic file");
            bool locked = false;
            int prompts = 0;
            bool saved = document.Save(path, delegate(string chosen) {
                prompts++;
                if (chosen != Path.GetFullPath(path)) throw new Exception("Unexpected confirmation path");
                try {
                    using (File.Open(chosen, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) {}
                } catch (IOException) { locked = true; }
                return false;
            });
            Check(!saved && prompts == 1 && locked && File.ReadAllText(path) == "existing synthetic file" &&
                Directory.GetFiles(folder,".typetrail-export-*.tmp").Length == 0,
                "a file appearing after selection is locked while asking and preserved when declined");
            File.WriteAllText(path,"existing synthetic file");
            rejected = false;
            try { document.Save(path, delegate { throw new IOException("cancelled operation"); }); }
            catch (IOException) { rejected = true; }
            Check(rejected && File.ReadAllText(path) == "existing synthetic file" &&
                Directory.GetFiles(folder,".typetrail-export-*.tmp").Length == 0,
                "confirmation failure releases the destination and leaves no plaintext temporary file");
            using (var held = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None)) {
                rejected = false;
                try { document.Save(path, allow); } catch(IOException) {rejected=true;}
                Check(rejected,"locked destination rejects atomic replacement");
            }
            Check(File.ReadAllText(path) == "existing synthetic file" &&
                  Directory.GetFiles(folder,".typetrail-export-*.tmp").Length == 0,
                  "failed export keeps the previous target and removes its temporary file");
            rejected = false;
            try { document.Save(path); } catch(IOException) {rejected=true;}
            Check(rejected && File.ReadAllText(path) == "existing synthetic file",
                  "a new-file export refuses to overwrite an unexpectedly appearing destination");
            var invalid = new HistoryExport(new[]{ExportEntry("incomplete \uD800",day)},day,day,true,false,day);
            rejected = false;
            try {invalid.Save(path, allow);}catch(EncoderFallbackException){rejected=true;}
            Check(rejected && File.ReadAllText(path) == "existing synthetic file" &&
                  Directory.GetFiles(folder,".typetrail-export-*.tmp").Length == 0,
                  "incomplete characters fail visibly instead of replacing the old file");
            document.Save(path, allow);
            Check(File.ReadAllText(path,Encoding.UTF8)==text, "a completed export atomically replaces a chosen existing file");
            var good = ExportEntry("current-only token",day);
            good.Versions.Add(new Revision{Text="invalid old \uD800", Saved=day});
            var standalone = ExportEntry("invalid fragment \uDC00",day);
            standalone.PreviousVersion = true;
            var safe = new HistoryExport(new[]{good, standalone},day,day,false,false,day);
            Check(safe.Save(path,allow) && safe.Count==1 && File.ReadAllText(path).Contains("current-only token") &&
                !File.ReadAllText(path).Contains("invalid"), "excluded incomplete earlier text cannot break current-only export");
            rejected = false;
            try { document.Save(Path.ChangeExtension(path,".csv"), allow); } catch(ArgumentException) { rejected = true; }
            Check(rejected && !File.Exists(Path.ChangeExtension(path,".csv")), "non-text extension is refused before file creation");
            var original = ExportEntry("已清空\r\n中文 e\u0301 👩‍💻",day);
            Check(ExportText(new HistoryExport(new[]{original},day,day,true,false,day)).Contains(original.Text),
                  "localization never translates or normalizes user text");
            ExportPolicyMatrix(day);
            ExportPanel(folder);
        }
        static void ExportPanel(string folder) {
            OfflineView(folder, new List<Entry>{ExportEntry("synthetic today's draft", DateTime.Today.AddHours(1))},
                        50000, (c,panel) => {
                foreach(string language in new[]{"zh","en"}) {
                    Call(c,"ChangeLanguage",language);
                    var menu=(ContextMenu)Call(c,"CreateExportMenu");
                    Check(menu.Items.Count==7 && !menu.IsOpen && Convert.ToString(((MenuItem)menu.Items[2]).Header)==L.T("导出今天"),
                          "export menu offers quick days and custom range in "+language);
                    menu.ApplyTemplate();
                    menu.Measure(new Size(Double.PositiveInfinity,Double.PositiveInfinity));
                    menu.Arrange(new Rect(menu.DesiredSize));
                    var warnings=menu.Items.OfType<MenuItem>().Take(2).Select(item=>item.Header as TextBlock).ToArray();
                    Check(warnings.Length==2 && warnings.All(t=>t!=null && t.ActualWidth>0 && t.ActualHeight>0 &&
                        t.TextWrapping==TextWrapping.Wrap && System.Windows.Media.VisualTreeHelper.GetClip(t)==null &&
                        t.TranslatePoint(new Point(t.ActualWidth,t.ActualHeight),menu).X<=menu.ActualWidth) &&
                        warnings[0].Text==L.T("按更新时间筛选，忽略当前搜索") &&
                        warnings[1].Text==L.T("包含全部旧稿（旧稿可能跨日）"),
                        "both export scope warnings render without clipping " + language);
                    Call(c,"OpenExportPanel");
                    var start=(DatePicker)panel.FindName("ExportStart");
                    var end=(DatePicker)panel.FindName("ExportEnd");
                    Check(start.SelectedDate==DateTime.Today && end.SelectedDate==DateTime.Today &&
                          ((CheckBox)panel.FindName("ExportVersions")).IsChecked==true, "custom export defaults to today and retained revisions "+language);
                    start.SelectedDate=DateTime.Today.AddDays(1);
                    end.SelectedDate=DateTime.Today;
                    Call(c,"ExportCustomDates");
                    Check(((TextBlock)panel.FindName("ExportStatus")).Text==L.T("请选择有效的起止日期，结束日期不能早于开始日期。"),
                          "invalid custom range stays in the panel without a file dialog "+language);
                    start.SelectedDate=null;
                    Call(c,"ExportCustomDates");
                    Check(((Border)panel.FindName("ExportOverlay")).Visibility==Visibility.Visible, "empty dates never export all "+language);
                    start.SelectedDate=DateTime.Today;
                    start.Text="2026-02-30";
                    Check(!start.SelectedDate.HasValue || Object.Equals(start.Tag,true),
                          "invalid typed date cannot silently reuse a previous date "+language);
                    Call(c,"ExportCustomDates");
                    Check(((TextBlock)panel.FindName("ExportStatus")).Text==L.T("请选择有效的起止日期，结束日期不能早于开始日期。"),
                          "invalid typed dates cannot open a file dialog "+language);
                    start.SelectedDate=DateTime.Today.AddDays(-1);
                    Check(!Object.Equals(start.Tag,true), "a valid calendar selection clears date validation "+language);
                    var status=(TextBlock)panel.FindName("ExportStatus");
                    Check(status.Text=="", "corrected valid range removes a stale error "+language);
                    var content=(FrameworkElement)panel.Content;
                    content.Measure(new Size(660,440));
                    content.Arrange(new Rect(0,0,660,440));
                    bool clocksRejected=true;
                    foreach (var clock in new[]{"12:34","00:00","23:59:59"}) {
                        start.Text=clock;
                        clocksRejected &= !(bool)Call(c,"ExportDatesValid") && !start.SelectedDate.HasValue;
                        start.SelectedDate=DateTime.Today;
                        clocksRejected &= (bool)Call(c,"ExportDatesValid") && status.Text=="";
                    }
                    Check(clocksRejected,"time-only edits including midnight cannot silently select today "+language);
                    start.Text="2024-02-29";
                    end.Text="2024-02-28";
                    Call(c,"ExportCustomDates");
                    Check(status.Text!="" && !(bool)Call(c,"ExportDatesValid"),"reversed leap day remains invalid "+language);
                    end.Text="2024-02-29";
                    Check(start.SelectedDate==new DateTime(2024,2,29) && end.SelectedDate==start.SelectedDate &&
                        status.Text=="" && (bool)Call(c,"ExportDatesValid"),"valid typed leap day corrects the end date "+language);
                    Check(!(bool)Call(c,"ConfirmExportReplacement",Path.Combine(folder,"dummy.txt")),
                        "offline confirmation fails closed without a dialog "+language);
                    var save=(Button)panel.FindName("ExportSaveButton");
                    Check(save.ActualWidth>0 && save.ActualHeight>0 &&
                          save.TranslatePoint(new Point(save.ActualWidth,save.ActualHeight),content).X <=660 &&
                          save.TranslatePoint(new Point(0,save.ActualHeight),content).Y <=440,
                          "custom export fits the minimum window "+language);
                    Call(c,"CloseExportPanel");
                    Check(((Border)panel.FindName("ExportOverlay")).Visibility==Visibility.Collapsed, "closing export returns to history "+language);
                }
                var disk=Field<DiskStore>(c,"disk");
                Check(!(bool)Call(c,"ExportPathAllowed",Path.Combine(disk.Folder,"settings.json")) &&
                      !(bool)Call(c,"ExportPathAllowed",Path.Combine(disk.Folder,"subfolder","export.txt")) &&
                      (bool)Call(c,"ExportPathAllowed",Path.Combine(Path.GetDirectoryName(disk.Folder),"chosen-export.txt")),
                      "save destination cannot overwrite the live profile or non-text files");
                Call(c,"OpenExportPanel");
                Call(c,"BeginExport",DateTime.Today.AddYears(1),DateTime.Today.AddYears(1),true);
                Check(((TextBlock)panel.FindName("ExportStatus")).Text==L.T("所选日期没有可导出的记录。"),
                      "no matching records reports an empty export without opening a file dialog");
                Check(!panel.IsVisible, "export tests never display private history or a file dialog");
            });
        }
    }
}
