using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;

namespace TypeTrail {
    // No hooks, worker, tray icon, clipboard, real profile or visible window.
    internal static partial class HistoryRecoveryTests {
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        static int count, failures;
        static void Check(bool ok, string name) {
            count++;
            Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
            if (!ok) failures++;
        }
        static object Call(Controller c, string name, params object[] args) {
            return typeof(Controller).GetMethod(name, Private).Invoke(c, args);
        }
        static T Field<T>(Controller c, string name) {
            return (T)typeof(Controller).GetField(name, Private).GetValue(c);
        }
        static void Set(Controller c, string name, object value) {
            typeof(Controller).GetField(name, Private).SetValue(c, value);
        }
        static Entry Draft(string current, params string[] versions) {
            var e = new Entry { Text = current, InputOnly = true, Source = "记事本" };
            foreach (string v in versions) e.Versions.Add(new Revision { Text = v, Saved = DateTime.Now });
            return e;
        }
        static void CommittedDrafts() {
            var h = new History { Limit = 5000 };
            var edits = new DirectInputHistory(h);
            ulong tick = 1;
            Action<string,string> write = (field,text) => edits.Apply(new CommittedInput {
                Kind=1, FieldIdentity=field, Tick=tick++, Text=text, InputSerial=1 }, "Draft");
            Action select = () => edits.Apply(new CommittedInput {
                Kind=3, FieldIdentity="A", Tick=tick++, Flags=65536u|(65u<<17)|(1u<<25) }, "Draft");
            Action erase = () => edits.Apply(new CommittedInput {
                Kind=2, FieldIdentity="A", Tick=tick++ }, "Draft");
            Action reset = () => { h.Clear(); edits.Reset(); };
            write("A", new string(' ',4097)); erase(); write("A","文\r"); tick+=700; write("A","\n尾");
            Check(h.Entries.Single().Text==new string(' ',4096)+"文\n尾",
                  "edited indentation and a split CRLF survive a delayed chunk");
            reset(); write("A",new string(' ',5001)); select(); write("A","文");
            Check(h.Entries.Single().Text=="文" && !h.Entries[0].Truncated,
                  "replacing an entire clipped indent starts a complete draft");
            reset(); write("A","甲\r"); write("B","\n乙"); write("A","\n丙");
            Check(h.Entries[0].Text=="甲\n丙" && h.Entries[1].Text=="\n乙",
                  "split CRLF belongs to a single field");
            string a=new string('甲',2500), b=new string('乙',2500);
            reset(); write("B",b); write("A",a); select(); write("A",a);
            Check(h.Entries.Count==2 && h.Entries[1].Text==b && h.Entries[0].Versions.Count==0,
                  "an identical selection replacement cannot displace a different draft");
            erase();
            Check(h.Entries[0].Text==a.Substring(1), "identical replacement collapses the selection");
            reset(); write("A",new string('甲',4000)); erase(); select(); write("A","新");
            Check(h.Entries[0].Versions.Single().Text.Length==4000,
                  "replacement can free space for a complete pre-deletion draft");
            foreach(bool partial in new[]{false,true}) {
                reset(); write("A",a); h.Entries[0].Truncated=partial; select(); erase();
                write("B",b); write("B","乙"); write("B","乙"); write("A","新");
                var top=h.Entries[0];
                Check(top.Versions.Count==1 && top.Versions[0].Text==a && top.Truncated==partial &&
                      h.Entries.Count==2 && h.Entries[1].Text.Length==2499 && h.Characters==5000,
                      "a twice shortened version is replaced exactly once, prior partial="+partial);
            }
            reset(); write("A","甲乙"); var entry=h.Entries[0];
            entry.Versions.Add(new Revision{Text="乙",Saved=entry.Updated});
            select(); erase(); write("B",new string('丙',4999)); write("A","新");
            Check(entry.Versions.Select(v=>v.Text).SequenceEqual(new[]{"甲乙","乙"}),
                  "a separate same-time suffix is not a clipping artifact");
            reset(); write("A","旧稿"); var old=h.Entries[0]; var saved=old.Updated;
            select(); write("A","e"+new string('\u0301',5000));
            var previous=h.Entries.Single();
            Check(previous!=old && previous.PreviousVersion && previous.Truncated && !previous.IsCleared &&
                  previous.Text=="旧稿" && previous.Updated==saved,
                  "an oversized final grapheme does not erase a readable previous draft");
            write("A","新");
            Check(h.Entries.Count==2 && previous.Text=="旧稿" && h.Entries[0].Text=="新",
                  "further edits cannot overwrite a detached previous draft");
            reset(); write("A","旧稿"); write("A",new string('\u0301',5000));
            Check(h.Entries.Single().PreviousVersion && h.Entries[0].Text=="旧稿",
                  "appending an oversized cluster keeps the previous draft even without a selection");
            reset(); write("A",a); select(); erase(); write("B",b+"乙"); write("A","e"+new string('\u0301',5000));
            Check(h.Entries.Count==2 && h.Entries[0].Text==a && h.Entries[0].Versions.Count==0 &&
                  h.Entries[1].Text==b && h.Entries[0].Truncated,
                  "detaching a previous draft also removes only its own derived suffix");
        }
        static void Budget() {
            string longDraft = new string('草', 11998) + "结尾";
            var large = Draft("", longDraft);
            var h = new History { Limit = 10000, Entries = new List<Entry> { large } };
            h.Trim();
            Check(h.Entries.Count == 1 && large.IsCleared && large.Truncated &&
                  large.Versions.Count == 1 && large.Versions[0].Text == longDraft.Substring(2000),
                  "a cleared long draft keeps its recoverable tail when the limit is lowered");
            var round = HistoryArchiveCodec.Decode(HistoryArchiveCodec.Encode(h.Entries));
            Check(round.Count == 1 && round[0].IsCleared && round[0].Truncated &&
                  round[0].Versions[0].Text.EndsWith("结尾"), "partial cleared draft survives archive round trip");
            var newer = Draft(new string('新', 9996));
            var cleared = Draft("", "甲乙丙丁戊己");
            h.Entries = new List<Entry> { newer, cleared };
            h.Trim();
            Check(h.Characters == 10000 && h.Entries.Count == 2 && cleared.Versions[0].Text == "丙丁戊己",
                  "a cleared card at the rolling boundary uses the remaining budget");
            h.Trim();
            Check(h.Characters == 10000 && h.Entries.Count == 2, "trimming is idempotent");
            foreach (var cluster in new [] {"e\u0301", "👨‍👩‍👧‍👦", "🇨🇳", "👍🏽", "✈️"}) {
                var e = Draft("A" + cluster + "尾");
                h.Limit = 2;
                h.Entries = new List<Entry> {e};
                h.Trim();
                Check(e.Text == "尾" && e.Truncated, "budget never starts in a grapheme of size " + cluster.Length);
            }
            h.Limit = 8;
            h.Entries = new List<Entry> {Draft("当前", "过去", "最早"), Draft("其他"), Draft("忽略")};
            h.Trim();
            Check(h.Characters == 8 && h.Entries.Count == 2 && h.Entries[0].Versions.Count == 2,
                  "whole revisions and newest cards retain their order");
            var original = Draft("", "草稿草稿草稿");
            Revision snapshot = original.Versions[0];
            h.Limit = 4;
            h.Entries = new List<Entry> {original};
            h.Trim();
            Check(snapshot.Text == "草稿草稿草稿" && original.Versions.Count == 1 &&
                  snapshot != original.Versions[0] && snapshot.Saved == original.Versions[0].Saved,
                  "shortening a card does not mutate a referenced snapshot");
            var olderFits = Draft("", "长长长长长", "短稿");
            h.Entries = new List<Entry> {olderFits};
            h.Trim();
            Check(olderFits.Versions.Count == 1 && olderFits.Versions[0].Text == "短稿" && !olderFits.Truncated,
                  "a complete revision has priority over an incomplete suffix");
            h.Limit = 1;
            h.Entries = new List<Entry> {Draft("", "A🇨🇳"), Draft("后")};
            h.Trim();
            Check(h.Entries.Count == 1 && h.Entries[0].Text == "后",
                  "a partial grapheme does not use the last budget unit");
            var complex = Draft("e\u0301", "甲");
            h.Entries = new List<Entry> {complex, Draft("乙")};
            h.Trim();
            Check(!complex.IsCleared && complex.Text == "e\u0301" && h.Entries.Count == 1 && h.Entries[0].Text == "乙",
                  "budget clipping never masquerades as a user-cleared draft");
            var many = Draft("ok", Enumerable.Range(0, 12).Select(x => x.ToString()).ToArray());
            h.Limit = 10000;
            h.Entries = new List<Entry> {many};
            h.Trim();
            Check(many.Versions.Count == 8 && many.Versions.Last().Text == "7", "eight-revision limit is unchanged");
            bool valid = true;
            string[] units = {"A", "国", "e\u0301", "🇨🇳", "👩‍💻", "✈️", "👍🏽", "9"};
            var rng = new Random(102);
            for (int n = 0; n < 250; n++) {
                var words = Enumerable.Range(0, 30).Select(i => units[rng.Next(units.Length)]).ToList();
                string full = String.Concat(words);
                h.Limit = rng.Next(1, full.Length);
                string expected = "";
                for (int i = words.Count-1; i >= 0 && expected.Length + words[i].Length <= h.Limit; i--)
                    expected = words[i] + expected;
                h.Entries = new List<Entry> {n % 2 == 0 ? Draft(full) : Draft("", full)};
                h.Trim();
                h.Trim();
                var result = h.Entries.FirstOrDefault();
                string actual = result == null ? "" : (result.IsCleared ? result.Versions[0].Text : result.Text);
                valid &= expected == actual && h.Characters <= h.Limit;
            }
            Check(valid, "250 generated suffix cases keep complete graphemes and respect the budget");
        }
        static void Panel(string folder) {
            var disk = new DiskStore(folder);
            disk.SaveSettings(new Settings { Paused = true, FirstRun = false, Language = "en", HistoryFormat = 3 });
            var old = Draft("older restored text");
            if (!disk.SaveHistory(new List<Entry> { old })) throw new Exception("Seed failed: " + disk.Error);
            string path = Path.Combine(folder,"history.dat");
            var beforeCompact = new DiskStore(folder);
            using (var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) {
                Check(!beforeCompact.SaveHistory(new List<Entry> {old}) && beforeCompact.Error != null,
                      "a failed pre-compact backup blocks the save");
            }
            Check(beforeCompact.SaveHistory(new List<Entry> {old}) && beforeCompact.Error == null,
                  "a successful retry clears the stale backup error");
            byte[] original = File.ReadAllBytes(path);
            Controller c = null;
            Window panel = null;
            try {
                using (var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) {
                    c = new Controller(folder, ProfileIdentity.Key(folder), false, true, false);
                    Check(Field<DiskStore>(c, "disk").HistoryReadPending, "locked original enters recovery mode");
                    Call(c, "EnsureWindow");
                    panel = Field<Window>(c, "window");
                    var fresh = Draft("fresh synthetic draft", "previous synthetic draft");
                    Field<History>(c, "history").Entries.Add(fresh);
                    Set(c, "dirty", true);
                    Call(c, "RefreshList");
                    var list = (ListBox)panel.FindName("HistoryList");
                    var query = (TextBox)panel.FindName("SearchBox");
                    var text = (TextBox)panel.FindName("DetailText");
                    Check(list.Items.Count == 1 && text.Text == fresh.Text && !panel.IsVisible,
                          "pending restore leaves new in-memory records readable");
                    query.Text = "previous";
                    Check(list.Items.Count == 1 && text.Text == fresh.Versions[0].Text,
                          "pending restore also supports draft search");
                    query.Text = "missing";
                    Check(((TextBlock)panel.FindName("EmptyTitle")).Text == "No matches in this session",
                          "empty search during recovery is labelled as session-only");
                    query.Text = "";
                    Call(c, "SaveHistory");
                    Check(Field<bool>(c,"dirty"), "failed save remains pending");
                }
                Check(File.ReadAllBytes(path).SequenceEqual(original), "unreadable file is untouched");
                Call(c, "RetryHistoryLoad");
                var merged = new DiskStore(folder).LoadHistory();
                Check(merged.Count == 2 && merged.Any(x => x.Id == old.Id) && merged.Any(x => x.Text == "fresh synthetic draft"),
                      "restored and recent entries are merged once and saved");
                var search = (TextBox)panel.FindName("SearchBox");
                var detail = (TextBox)panel.FindName("DetailText");
                var history = (ListBox)panel.FindName("HistoryList");
                search.Text = "notepad";
                Check(history.Items.Count == 2, "search matches the displayed English app label");
                search.Text = "记事本";
                Check(history.Items.Count == 2, "search still recognizes stored app labels");
                search.Text = "previous";
                Check(detail.Text == "previous synthetic draft", "search jumps to the matching revision");
                search.Text = "fresh";
                Check(detail.Text == "fresh synthetic draft", "changed search returns to matching current content");
                var choices = (ComboBox)panel.FindName("VersionCombo");
                choices.SelectedIndex = 1;
                Call(c, "RefreshList");
                Check(detail.Text == "previous synthetic draft", "a background refresh respects a manual version choice");
                search.Text = "unmatched";
                Check(history.Items.Count == 0 && detail.Text == "", "no result clears stale detail text");
                Check(!((Button)panel.FindName("CopyButton")).IsEnabled && !((Button)panel.FindName("CopySelectionButton")).IsEnabled &&
                      choices.Items.Count == 0, "no selection disables both copy actions and clears versions");
                search.Text = "";
                Check(history.Items.Count == 2, "clearing filter shows all entries");
                using (var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) {
                    Set(c, "dirty", true);
                    Call(c, "SaveHistory");
                    Call(c, "RefreshList");
                    Check(Field<bool>(c,"dirty") && ((TextBlock)panel.FindName("StatusText")).Text.Contains("not saved"),
                          "a write failure stays visible after list refresh");
                }
                Call(c, "SaveHistory");
                Check(!Field<bool>(c,"dirty") && !((TextBlock)panel.FindName("StatusText")).Text.Contains("not saved"),
                      "successful retry clears the unsaved message");
                search.Text = "fresh";
                var selected = (Entry)history.SelectedItem;
                selected.Versions.Insert(0, new Revision { Text = selected.Text, Saved = DateTime.Now });
                selected.Text = "updated synthetic draft";
                Call(c, "RefreshList");
                Check(detail.Text == "fresh synthetic draft", "automatic search follows a match moved into revisions");
                search.Text = "";
                Call(c, "OpenSettings");
                Call(c, "ClearHistory");
                Call(c, "CloseSettings");
                Call(c, "OpenSettings");
                Check(Field<DateTime>(c,"clearArmed") == DateTime.MinValue && history.Items.Count == 2 &&
                      File.Exists(path), "reopening settings resets clear confirmation");
                Call(c, "CloseSettings");
                Set(c, "clearArmed", DateTime.MinValue);
                CheckCurrentStatus(c, panel, path);
                Call(c, "ReportIncomplete", true);
                using (var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) {
                    Call(c, "ClearHistory");
                    Call(c, "ClearHistory");
                    Check(history.Items.Count == 0 && detail.Text == "" && Field<History>(c, "history").Entries.Count == 0,
                          "a failed disk clear leaves no stale visible or copyable text");
                    Check(((TextBlock)panel.FindName("StatusText")).Text.Contains("still on disk"),
                          "a sharing violation is clearly reported after clearing memory");
                    Check(Field<string>(c, "captureState") == "idle", "clear drops the previous partial state");
                }
                Call(c, "ClearHistory");
                Check(File.Exists(path), "a retry requires a new confirmation");
                Call(c, "ClearHistory");
                Check(!File.Exists(path) && !Field<bool>(c, "historyRestoreCancelled"), "confirmed retry clears the test file");
            } finally {
                if (c != null) {
                    if (panel != null) { Set(c, "closingPanel", true); panel.Close(); }
                    c.Dispose();
                }
            }
        }
        static void CheckCurrentStatus(Controller c, Window panel, string path) {
            if (Field<bool>(c, "liveCapture") || !Field<Settings>(c, "settings").Paused)
                throw new InvalidOperationException("Expected paused offline fixture");
            var button = (Button)panel.FindName("PauseButton");
            var status = (TextBlock)panel.FindName("StatusText");
            var original = Field<History>(c, "history").Entries.Select(e => e.Text).ToArray();
            Call(c, "TogglePause");
            Check(panel.FindName("IncompleteNotice") == null && Field<object>(c, "worker") == null,
                  "one live status with no historical badge or worker");
            var sample = new Sample { Source = "Alpha", Status = "ok", FocusSerial = Field<long>(c, "focusSerial") };
            Call(c, "ReportIncomplete", false);
            Call(c, "RefreshCaptureIndicator");
            Check(Convert.ToString(button.Content).Contains("Recording issue") &&
                  status.Text.Contains("events were missed") && status.Text == Convert.ToString(button.ToolTip),
                  "the current missing-event warning stays visible");
            Call(c, "Receive", new Sample { Source = "Stale", Status = "ok", FocusSerial = sample.FocusSerial - 1 });
            Call(c, "RefreshList");
            Check(status.Text.Contains("events were missed"), "a response from a stale focus cannot clear a current warning");
            Call(c, "Receive", sample);
            Call(c, "RefreshList");
            Check(Convert.ToString(button.Content) == "●  Recording" && status.Text == "Alpha · Recording available" &&
                  Convert.ToString(button.ToolTip) == status.Text && Convert.ToString(status.ToolTip) == status.Text,
                  "successful input status clears a warning on the very next list refresh");
            sample.Source = "Beta";
            Call(c, "Receive", sample);
            Call(c, "UpdateUsage");
            Call(c, "RefreshCaptureIndicator");
            Check(status.Text == "Beta · Recording available" && Convert.ToString(button.ToolTip) == status.Text,
                  "same-state app changes update the button and footer together before the next tick");
            var native = Field<NativeCapture>(c, "nativeCapture");
            var flushWarning = typeof(NativeCapture).GetField("flushWarning", Private);
            flushWarning.SetValue(native, "diagnostic");
            Call(c, "RefreshCaptureIndicator");
            Check(Convert.ToString(button.ToolTip) == status.Text && Convert.ToString(status.ToolTip).EndsWith("\ndiagnostic"),
                  "a separate live diagnostic remains available without replacing the active field status");
            flushWarning.SetValue(native, null);
            Call(c, "RefreshCaptureIndicator");
            Check(Convert.ToString(status.ToolTip) == status.Text, "a cleared channel warning leaves no stale tooltip");
            Call(c, "ReportIncomplete", true);
            Call(c, "ChangeLanguage", "zh");
            Check(Convert.ToString(button.Content) == "●  录入异常" &&
                  status.Text == "输入边界未确认，记录可能不完整" && Convert.ToString(button.ToolTip) == status.Text,
                  "a fresh unconfirmed field is shown in the current language");
            Call(c, "TogglePause");
            Check(Convert.ToString(button.Content).Contains("已暂停") && status.Text.Contains("记录已暂停") &&
                  !Convert.ToString(button.ToolTip).Contains("输入边界"), "pause displaces a current warning");
            Call(c, "TogglePause");
            Check(Convert.ToString(button.Content) == "●  等待输入" && status.Text == "等待输入",
                  "resume starts in a neutral state until a new input status is available");
            sample.FocusSerial = Field<long>(c, "focusSerial");
            sample.Status = "protected";
            Call(c, "Receive", sample);
            Call(c, "RefreshCaptureIndicator");
            Check(Convert.ToString(button.Content) == "●  已跳过" && status.Text.Contains("已跳过"), "protected fields still show as skipped");
            sample.Status = "ok";
            sample.CommitOverflow = true;
            Call(c, "Receive", sample);
            Call(c, "RefreshList");
            Check(status.Text.Contains("输入事件遗漏") && Convert.ToString(button.Content) == "●  录入异常",
                  "an overflow in the current sample overrides its otherwise healthy status");
            sample.CommitOverflow = false;
            Call(c, "Receive", sample);
            Call(c, "RefreshCaptureIndicator");
            Check(Convert.ToString(button.Content) == "●  正在记录" && status.Text == "Beta · 输入框可记录" &&
                  Convert.ToString(button.ToolTip) == status.Text, "current Chinese status recovers without a click");
            Call(c, "ChangeLanguage", "en");
            using (var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) {
                Set(c, "dirty", true);
                Call(c, "SaveHistory");
                Call(c, "ReportIncomplete", true);
                Call(c, "RefreshCaptureIndicator");
                Call(c, "Receive", sample);
                Call(c, "RefreshCaptureIndicator");
                Check(status.Text.Contains("not saved") && Convert.ToString(button.Content) == "●  Recording",
                      "input recovery cannot clear an active disk failure");
            }
            Call(c, "SaveHistory");
            Check(status.Text == "Beta · Recording available" && original.SequenceEqual(Field<History>(c, "history").Entries.Select(e => e.Text)),
                  "successful save restores the live status with all drafts intact");
            Call(c, "TogglePause");
        }
        static void ClearWhileRestoring(string folder) {
            var disk = new DiskStore(folder);
            disk.SaveSettings(new Settings { Paused = true, FirstRun = false, Language = "en", HistoryFormat = 3 });
            if (!disk.SaveHistory(new List<Entry> { Draft("protected original") })) throw new Exception(disk.Error);
            var path = Path.Combine(folder, "history.dat");
            byte[] original = File.ReadAllBytes(path);
            Controller c = null;
            Window panel = null;
            try {
                using (var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) {
                    c = new Controller(folder, ProfileIdentity.Key(folder), false, true, false);
                    Call(c, "EnsureWindow");
                    panel = Field<Window>(c, "window");
                    Call(c, "ClearHistory");
                    Call(c, "ClearHistory");
                }
                var h = Field<History>(c, "history");
                h.Entries.Add(Draft("temporary example"));
                Set(c, "dirty", true);
                Call(c, "RetryHistoryLoad");
                Call(c, "SaveHistory");
                Call(c, "RefreshList");
                Check(h.Entries.Count == 1 && Field<bool>(c,"dirty") && File.ReadAllBytes(path).SequenceEqual(original),
                      "failed clear during recovery neither resurrects nor overwrites the old file");
                Check(((TextBox)panel.FindName("DetailText")).Text == "temporary example" &&
                      ((TextBlock)panel.FindName("StatusText")).Text.Contains("Copy unsaved drafts"),
                      "after a blocked clear, recent work is accessible with an unsaved draft warning");
                Call(c, "ClearHistory");
                Call(c, "ClearHistory");
                Check(!File.Exists(path) && !Field<DiskStore>(c, "disk").HistoryReadPending && h.Entries.Count == 0,
                      "confirmed clear after the lock is released removes the recovery block");
            } finally {
                if (c != null) {
                    if (panel != null) { Set(c, "closingPanel", true); panel.Close(); }
                    c.Dispose();
                }
            }
        }
        static void IsolatedTest(DirectoryInfo folder, string name, Action<string> test) {
            var specific = folder.CreateSubdirectory(name);
            try { test(specific.FullName); }
            finally {
                foreach (var file in specific.GetFiles()) file.Delete();
                specific.Delete();
            }
        }
        [STAThread]
        public static int Main() {
            try {
                Budget();
                CommittedDrafts();
                var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
                    "TypeTrail-profile-" + Guid.NewGuid().ToString("N")));
                try {
                    Panel(folder.FullName);
                    ClearWhileRestoring(folder.FullName);
                    EditorRoundTrips(folder.FullName);
                    SearchAndSelection(folder.FullName);
                    CapacityAndErrors(folder.FullName);
                    ExportFeature(folder.FullName);
                    Check(!Directory.GetFiles(folder.FullName, ".typetrail-export-*.tmp").Any(),
                        "complete export operations leave no temporary plaintext in the destination");
                    IsolatedTest(folder, "release", ReleaseAudit);
                    IsolatedTest(folder, "panel", PanelAudit);
                    IsolatedTest(folder, "history", HistoryAudit);
                    IsolatedTest(folder, "storage", PersistenceAudit);
                    IsolatedTest(folder, "paused-panel", PausedPanelTests);
                    IsolatedTest(folder, "safety-panel", PanelSafetyTests);
                    IsolatedTest(folder, "long-panel", LongPanelTests);
                    if (Environment.GetEnvironmentVariable("TYPETRAIL_TEST_SOAK") == "1")
                        IsolatedTest(folder, "endurance", PanelSoak);
                }
                finally {
                    foreach (var file in folder.GetFiles()) file.Delete();
                    folder.Delete();
                }
            } catch(Exception ex) { Console.Error.WriteLine(ex); return 2; }
            Console.WriteLine("Passed {0}/{1}", count - failures, count);
            return failures == 0 ? 0 : 1;
        }
    }
}
