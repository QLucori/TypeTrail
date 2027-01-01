using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TypeTrail {
    internal static partial class HistoryRecoveryTests {
        // Deliberately local. TextBox.SelectedText edits only an unshown WPF
        // control. No real IME, simulated keys, other applications or clipboard.
        static void Insert(TextBox box, string value) {
            int start = box.SelectionStart;
            box.SelectedText = value;
            box.Select(start + value.Length, 0);
        }
        static void EditorRoundTrips(string folder) {
            var a = new TextBox { AcceptsReturn = true, IsUndoEnabled = true };
            var b = new TextBox { AcceptsReturn = true };
            var scope = new StackPanel();
            FocusManager.SetIsFocusScope(scope, true);
            scope.Children.Add(a);
            scope.Children.Add(b);
            scope.Measure(new Size(600,400)); scope.Arrange(new Rect(0,0,600,400));
            var rows = new List<Entry>();
            Action<string,TextBox,string> submit = (name,editor,expected) => {
                if (editor.Text != expected) Console.WriteLine("Diff " + name + " length=" + editor.Text.Length + " expected=" + expected.Length);
                Check(editor.Text == expected, name + " in local editor");
                rows.Add(Draft(editor.Text));
            };
            FocusManager.SetFocusedElement(scope, a);
            Insert(a, "nihao");
            a.SelectAll();
            Insert(a, "你好");
            Insert(a, "，TypeTrail 2026！");
            submit("preedit replaced by Chinese with English suffix", a, "你好，TypeTrail 2026！");
            Insert(a, "pin");
            a.Select(a.Text.Length - 3, 3);
            Insert(a, "");
            submit("cancelled preedit leaves the previous text", a, "你好，TypeTrail 2026！");
            FocusManager.SetFocusedElement(scope, b);
            Insert(b, "草稿二");
            FocusManager.SetFocusedElement(scope, a);
            using (a.DeclareChangeBlock()) { a.Select(3, 9); Insert(a, "拾字"); }
            submit("selection replacement after focus switches", a, "你好，拾字 2026！");
            Check(FocusManager.GetFocusedElement(scope) == a && b.Text == "草稿二",
                  "switching logical focus does not mix two local documents");
            Check(a.CanUndo && a.Undo(), "local editor accepted undo");
            submit("undo replacement", a, "你好，TypeTrail 2026！");
            Check(a.CanRedo && a.Redo(), "local editor accepted redo");
            submit("redo replacement", a, "你好，拾字 2026！");
            b.SelectAll();
            string block = "第一行\r\nSecond line\r\n含有 e\u0301、🇨🇳 和 👩‍💻";
            Insert(b, block);
            submit("multiline block insertion", b, block);
            b.SelectAll();
            Insert(b, "A" + new string('测', 11998) + "尾");
            submit("large insertion", b, "A" + new string('测', 11998) + "尾");
            a.Clear();
            using (a.DeclareChangeBlock()) {
                for (int i = 0; i < 128; i++) Insert(a,"哈哈");
            }
            submit("128 repeated identical pairs", a, new string('哈', 256));
            b.SelectAll();
            Insert(b, "前👨‍👩‍👧‍👦后");
            b.Select(1, "👨‍👩‍👧‍👦".Length);
            Insert(b, "👍🏽");
            submit("replace family emoji by skin-tone emoji", b, "前👍🏽后");
            // Only submitted, fully constructed drafts enter the history layer.
            var disk = new DiskStore(folder);
            Check(disk.SaveHistory(rows), "submitted drafts saved to a private test profile");
            var reloaded = new DiskStore(folder).LoadHistory();
            Check(reloaded.Count == rows.Count && rows.All(row => reloaded.Any(x => x.Id == row.Id &&
                  x.Text == row.Text && x.InputOnly)), "each submitted draft, including repeats, reopens byte-for-byte");
        }

        static void OfflineView(string folder, List<Entry> rows, int limit, Action<Controller,Window> run) {
            var disk = new DiskStore(folder);
            disk.SaveSettings(new Settings { Paused = true, FirstRun = false, Language = "zh",
                CharacterLimit = limit, HistoryFormat = 3 });
            if (!disk.SaveHistory(rows)) throw new Exception(disk.Error);
            using (var c = new Controller(folder, ProfileIdentity.Key(folder), false, true, false)) {
                Call(c, "ReportIncomplete", true);
                Set(c, "captureState", "ok");
                Set(c, "captureStatus", "ok");
                Call(c, "EnsureWindow");
                Window panel = Field<Window>(c, "window");
                try {
                    Call(c, "RefreshList");
                    run(c, panel);
                    Check(!panel.IsVisible, "test panel stayed hidden");
                } finally { Set(c, "closingPanel", true); panel.Close(); }
            }
        }

        static void SearchAndSelection(string folder) {
            var first = Draft("甲乙丙", "甲乙丙");
            var second = Draft("甲乙丙");
            first.Updated = second.Updated.AddSeconds(1);
            var rows = new List<Entry> {first, second, Draft("改稿", "cafe\u0301 旧稿"),
                Draft("原文 café"), Draft("行首\n换行后"), Draft("已有內容"), Draft("前缀\uD800末尾")};
            OfflineView(folder, rows, 50000, (c, panel) => {
                var query = (TextBox)panel.FindName("SearchBox");
                var detail = (TextBox)panel.FindName("DetailText");
                var list = (ListBox)panel.FindName("HistoryList");
                var versions = (ComboBox)panel.FindName("VersionCombo");
                var button = (Button)panel.FindName("CopySelectionButton");
                Check(panel.FindName("IncompleteNotice") == null &&
                      !((TextBlock)panel.FindName("StatusText")).Text.Contains("输入边界") &&
                      Convert.ToString(((Button)panel.FindName("PauseButton")).Content).Contains("已暂停"),
                      "a warning superseded before panel creation stays cleared when paused");
                foreach (string language in new[] {"zh","en"}) {
                    Call(c, "ChangeLanguage", language);
                    var content = (FrameworkElement)panel.Content;
                    content.Measure(new Size(660,440));
                    content.Arrange(new Rect(0,0,660,440));
                    var usage = (TextBlock)panel.FindName("UsageText");
                    var status = (TextBlock)panel.FindName("StatusText");
                    Check(status.ActualWidth > 40 && status.ActualHeight > 0 && usage.ActualWidth > 0 &&
                          status.TranslatePoint(new Point(status.ActualWidth,0),content).X <= usage.TranslatePoint(new Point(0,0),content).X &&
                          usage.TranslatePoint(new Point(usage.ActualWidth,0),content).X <= 660.5,
                          "narrow footer layout " + language);
                }
                query.Text = "甲乙丙";
                list.SelectedIndex = 0;
                detail.Select(1,1);
                Check(detail.SelectedText == "乙" && button.IsEnabled, "selection enabled on first draft");
                Call(c, "RefreshList");
                Check(detail.SelectedText == "乙", "ordinary refresh preserves intentional selection");
                list.SelectedIndex = 1;
                Check(detail.SelectionLength == 0 && !button.IsEnabled && detail.Text == "甲乙丙",
                      "switching identical records cannot silently copy a stale selection");
                list.SelectedIndex = 0;
                detail.Select(1,1);
                versions.SelectedIndex = 1;
                Check(detail.SelectionLength == 0 && !button.IsEnabled,
                      "switching identical revisions resets selection");
                query.Text = "CAFÉ";
                Check(list.Items.Count == 2, "precomposed query matches decomposed text and ignores case");
                query.Text = "cafe\u0301";
                Check(list.Items.Count == 2, "decomposed query matches precomposed text");
                query.Text = "café 旧稿";
                Check(list.Items.Count == 1 && versions.SelectedIndex == 1 && detail.Text == "cafe\u0301 旧稿",
                      "Unicode search locates a revision while preserving original text");
                query.Text = "行首\r\n换行后";
                Check(list.Items.Count == 1 && detail.Text == "行首\n换行后", "CRLF query matches LF text without rewriting it");
                query.Text = "前缀";
                Check(list.Items.Count == 1, "unpaired UTF-16 in one draft does not block all results");
                query.Text = "咖啡";
                Check(list.Items.Count == 0 && !button.IsEnabled, "an unrelated query has no result");
                query.Text = "已有";
                query.SelectAll();
                Insert(query, "内");
                Insert(query, "容");
                Check(list.Items.Count == 0, "distinct simplified and traditional characters remain distinct");
                query.SelectAll();
                Insert(query, "內容");
                Check(list.Items.Count == 1 && detail.Text == "已有內容", "editing the local search field selects its match");
            });
        }

        static void PrivacyFailures(string folder) {
            string config = Path.Combine(folder, "settings.json");
            string historyPath = Path.Combine(folder, "history.dat");
            string text = "local synthetic fixture";
            OfflineView(folder, new List<Entry> {Draft(text)}, 50000, (c, panel) => {
                var status = (TextBlock)panel.FindName("SettingsStatus");
                var prefs = Field<Settings>(c, "settings");
                var data = new DiskStore(folder);
                string exclusions = prefs.ExcludedApps;
                // Model an active setting without starting the keyboard monitor.
                // The offline constructor always has native capture disabled.
                prefs.Paused = false;
                Call(c,"OpenSettings");
                var box = (TextBox)panel.FindName("ExcludedBox");
                box.Text = exclusions + ", SyntheticPrivateEditor";
                byte[] original = File.ReadAllBytes(historyPath);
                using (var held = new FileStream(config, FileMode.Open, FileAccess.Read, FileShare.None))
                    Call(c, "SaveSettings");
                Check(prefs.Paused && status.Text.Contains("暂时无法保存") && status.Text.Contains("暂停") && prefs.ExcludedApps == exclusions,
                      "failed privacy change pauses the session and reports it");
                Check(File.ReadAllBytes(historyPath).SequenceEqual(original) &&
                      data.LoadSettings().ExcludedApps == exclusions, "failed exclusion update leaves original data intact");
                Check(!Field<bool>(c, "liveCapture"), "fixture never enables native capture");
                Call(c,"SaveSettings");
                var saved = data.LoadSettings();
                Check(prefs.Paused && saved.Paused && saved.ExcludedApps.Contains("SyntheticPrivateEditor"),
                      "retry applies privacy settings but does not silently resume");
            });
            OfflineView(folder, new List<Entry> {Draft(text)}, 50000, (c, panel) => {
                var data = new DiskStore(folder);
                var status = (TextBlock)panel.FindName("SettingsStatus");
                var footer = (TextBlock)panel.FindName("StatusText");
                Call(c, "OpenSettings");
                ((CheckBox)panel.FindName("RememberCheck")).IsChecked = false;
                using (var held = new FileStream(historyPath, FileMode.Open, FileAccess.Read, FileShare.None)) {
                    Call(c, "SaveSettings");
                    Check(!data.LoadSettings().RememberHistory && status.Text.Contains("旧文件"),
                          "locked history is distinguished from a preferences failure");
                    Call(c, "CloseSettings");
                    Call(c, "RefreshList");
                    Check(footer.Text.Contains("旧文件") && ((TextBox)panel.FindName("DetailText")).Text == text,
                          "persistent removal warning and user-visible in-memory text");
                }
                Call(c, "OpenSettings");
                Call(c, "SaveSettings");
                Check(!File.Exists(historyPath) && !footer.Text.Contains("旧文件") && !data.LoadSettings().RememberHistory,
                      "explicit cleanup retry removes only the temporary test history and clears warning");
            });
        }

        static void CapacityAndErrors(string folder) {
            string body = "首" + new string('测', 59998) + "尾";
            OfflineView(folder, new List<Entry> {Draft(body)}, 120000, (c, panel) => {
                Call(c,"OpenSettings");
                var combo = (ComboBox)panel.FindName("LimitCombo");
                Check((string)((ComboBoxItem)combo.SelectedItem).Tag == "120000", "custom capacity is selected in settings");
                combo.SelectedIndex = 0;
                Call(c,"CloseSettings");
                Call(c,"OpenSettings");
                Check((string)((ComboBoxItem)combo.SelectedItem).Tag == "120000", "cancelled capacity choice is not silently reused");
                Call(c,"SaveSettings");
                var disk = new DiskStore(folder);
                Check(disk.LoadSettings().CharacterLimit == 120000 && disk.LoadHistory().Single().Text == body,
                      "unchanged settings do not truncate a long draft");
            });
            PrivacyFailures(folder);
            foreach (bool disable in new[] {false,true}) {
                OfflineView(folder, new List<Entry> {Draft(body)}, 100000, (c, panel) => {
                    string path = Path.Combine(folder,"history.dat");
                    byte[] original = File.ReadAllBytes(path);
                    Call(c,"OpenSettings");
                    if (disable) ((CheckBox)panel.FindName("RememberCheck")).IsChecked = false;
                    else ((ComboBox)panel.FindName("LimitCombo")).SelectedIndex = 0;
                    using (var held = new FileStream(Path.Combine(folder,"settings.json"), FileMode.Open, FileAccess.Read, FileShare.None))
                        Call(c,"SaveSettings");
                    Check(File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(original),
                          "locked settings file prevents " + (disable ? "deletion" : "truncation") + " on disk");
                    var h = Field<History>(c,"history");
                    var s = Field<Settings>(c,"settings");
                    Check(s.RememberHistory && s.CharacterLimit == 100000 && h.Limit == 100000 && h.Entries.Single().Text == body,
                          "locked preferences preserve the previous in-memory state " + disable);
                    Check(((TextBlock)panel.FindName("SettingsStatus")).Text.Length > 0, "failed preference save is reported");
                    Call(c,"SaveSettings");
                    var disk = new DiskStore(folder);
                    var persisted = disk.LoadSettings();
                    Check(disable ? (!persisted.RememberHistory && !File.Exists(path)) :
                        (persisted.CharacterLimit == 10000 && disk.LoadHistory().Single().Text == body.Substring(50000)),
                        "successful retry applies the explicit capacity or retention request " + disable);
                });
            }
        }
    }
}
