using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace TypeTrail {
    internal sealed partial class Controller {
        void OpenExportMenu() {
            var button = Find<Button>("ExportButton");
            var menu = CreateExportMenu();
            button.ContextMenu = menu;
            menu.IsOpen = true;
        }
        ContextMenu CreateExportMenu() {
            var button = Find<Button>("ExportButton");
            var menu = new ContextMenu {
                Style = (Style)window.Resources["LanguageMenu"],
                Width = L.English ? 364 : 260,
                PlacementTarget = button, Placement = PlacementMode.Bottom
            };
            menu.Resources.MergedDictionaries.Add(window.Resources);
            foreach (string note in new[] { "按更新时间筛选，忽略当前搜索", "包含全部旧稿（旧稿可能跨日）" }) {
                menu.Items.Add(new MenuItem {
                    Header = new TextBlock { Text = L.T(note), TextWrapping = TextWrapping.Wrap },
                    Style = (Style)window.Resources["LanguageMenuItem"], IsEnabled = false
                });
            }
            Action<string, Action> add = delegate(string label, Action action) {
                var item = new MenuItem { Header = L.T(label), Style = (Style)window.Resources["LanguageMenuItem"] };
                item.Click += delegate { action(); };
                menu.Items.Add(item);
            };
            add("导出今天", delegate { ExportDay(0); });
            add("导出昨天", delegate { ExportDay(-1); });
            add("导出全部", delegate { BeginExport(null, null, true); });
            menu.Items.Add(new Separator());
            add("自定义日期范围…", OpenExportPanel);
            return menu;
        }
        void ExportDay(int offset) {
            DateTime day = DateTime.Today.AddDays(offset);
            BeginExport(day, day, true);
        }
        const string ExportDateError = "请选择有效的起止日期，结束日期不能早于开始日期。";
        bool ExportDatesValid() {
            var start = Find<DatePicker>("ExportStart");
            var end = Find<DatePicker>("ExportEnd");
            return !Object.Equals(start.Tag, true) && !Object.Equals(end.Tag, true) &&
                start.SelectedDate.HasValue && end.SelectedDate.HasValue &&
                start.SelectedDate.Value.Date <= end.SelectedDate.Value.Date;
        }
        void InvalidExportDate(DatePicker picker) {
            picker.SelectedDate = null;
            picker.Text = "";
            picker.Tag = true;
            Find<TextBlock>("ExportStatus").Text = L.T(ExportDateError);
        }
        void CheckExportEditor(DatePicker picker, DatePickerTextBox editor) {
            // DatePicker can silently expand a time such as "00:00" to today.
            // Inspect the user's text before LostFocus or Enter normalizes it.
            if (editor == null) return;
            DateTime normal, withoutToday;
            if (DateTime.TryParse(editor.Text, CultureInfo.CurrentCulture, DateTimeStyles.None, out normal) &&
                DateTime.TryParse(editor.Text, CultureInfo.CurrentCulture, DateTimeStyles.NoCurrentDateDefault, out withoutToday) &&
                normal.Date != withoutToday.Date) InvalidExportDate(picker);
        }
        void BindExportDate(DatePicker picker) {
            // Programmatic edits and accessibility clients can also commit
            // text without moving keyboard focus into the editor.
            picker.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(delegate(object sender, TextChangedEventArgs e) {
                var editor = e.OriginalSource as DatePickerTextBox;
                if (editor != null && !editor.IsKeyboardFocusWithin) CheckExportEditor(picker, editor);
            }), true);
            picker.PreviewLostKeyboardFocus += delegate(object sender, KeyboardFocusChangedEventArgs e) {
                CheckExportEditor(picker, e.OldFocus as DatePickerTextBox);
            };
            picker.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.Key == Key.Enter) CheckExportEditor(picker, e.OriginalSource as DatePickerTextBox);
            };
            picker.DateValidationError += delegate(object sender, DatePickerDateValidationErrorEventArgs e) {
                e.ThrowException = false;
                InvalidExportDate(picker);
            };
            picker.SelectedDateChanged += delegate {
                if (!picker.SelectedDate.HasValue) return;
                if (picker.SelectedDate.Value.TimeOfDay != TimeSpan.Zero) {
                    InvalidExportDate(picker);
                    return;
                }
                picker.Tag = null;
                if (ExportDatesValid()) Find<TextBlock>("ExportStatus").Text = "";
            };
        }
        void OpenExportPanel() {
            CloseSettings();
            Find<DatePicker>("ExportStart").Tag = null;
            Find<DatePicker>("ExportEnd").Tag = null;
            Find<DatePicker>("ExportStart").SelectedDate = DateTime.Today;
            Find<DatePicker>("ExportEnd").SelectedDate = DateTime.Today;
            Find<CheckBox>("ExportVersions").IsChecked = true;
            Find<TextBlock>("ExportStatus").Text = "";
            Find<Border>("ExportOverlay").Visibility = Visibility.Visible;
            Find<DatePicker>("ExportStart").Focus();
        }
        void CloseExportPanel() {
            Find<Border>("ExportOverlay").Visibility = Visibility.Collapsed;
            Find<Button>("ExportButton").Focus();
        }
        void ExportCustomDates() {
            var start = Find<DatePicker>("ExportStart");
            var end = Find<DatePicker>("ExportEnd");
            // Reading the controls after focus leaves the editors commits valid
            // date input. Empty/invalid values must not fall back to all dates.
            if (!ExportDatesValid()) {
                Find<TextBlock>("ExportStatus").Text = L.T(ExportDateError);
                return;
            }
            Find<TextBlock>("ExportStatus").Text = "";
            BeginExport(start.SelectedDate, end.SelectedDate, Find<CheckBox>("ExportVersions").IsChecked == true);
        }
        void ExportNotice(string message) {
            if (Find<Border>("ExportOverlay").Visibility == Visibility.Visible)
                Find<TextBlock>("ExportStatus").Text = message;
            else Notify(message);
        }
        bool ExportPathAllowed(string path) {
            string folder = Path.GetFullPath(disk.Folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(path);
            return Path.GetExtension(full).Equals(".txt", StringComparison.OrdinalIgnoreCase) &&
                !full.StartsWith(folder, StringComparison.OrdinalIgnoreCase);
        }
        bool ConfirmExportReplacement(string path) {
            return liveCapture && window != null && window.IsVisible &&
                MessageBox.Show(window, L.T("此文件已存在。是否用导出的明文记录替换它？") +
                    Environment.NewLine + Environment.NewLine + path, L.T("导出记录 · 明文文本"),
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        }
        void BeginExport(DateTime? start, DateTime? end, bool versions) {
            // Export only available records. Never decrypt a different profile
            // or read input on the user's behalf.
            bool partial = disk.HistoryReadPending || historyRestoreCancelled;
            var snapshot = new HistoryExport(history.Entries, start, end, versions, partial, DateTime.Now);
            if (snapshot.Count == 0) {
                ExportNotice(L.T(partial ? "本次会话在所选日期没有记录，旧历史尚不可用。" : "所选日期没有可导出的记录。"));
                return;
            }
            if (!liveCapture) return;
            var dialog = new Microsoft.Win32.SaveFileDialog {
                Title = L.T("导出记录 · 明文文本"),
                FileName = snapshot.FileName,
                DefaultExt = ".txt", Filter = L.T("文本文件 (*.txt)|*.txt"),
                AddExtension = true, OverwritePrompt = true, CheckPathExists = true
            };
            if (partial) dialog.Title = L.T("仅导出本次会话 · 明文文本");
            if (dialog.ShowDialog(window) != true) return;
            try {
                if (!ExportPathAllowed(dialog.FileName)) {
                    ExportNotice(L.T("请保存为 .txt 文件，并选择拾字数据目录以外的位置。"));
                    return;
                }
                if (!snapshot.Save(dialog.FileName, ConfirmExportReplacement)) return;
                if (Find<Border>("ExportOverlay").Visibility == Visibility.Visible) CloseExportPanel();
                Notify(L.T("已导出记录，共 ") + snapshot.Count + L.T(" 条。"));
            } catch (EncoderFallbackException) {
                ExportNotice(L.T("导出失败：记录含有不完整字符，已有文件和原记录未改动。"));
            } catch (Exception error) {
                if (!(error is IOException) && !(error is UnauthorizedAccessException) && !(error is ArgumentException))
                    throw;
                ExportNotice(L.T("导出失败，请检查文件是否被占用及目录权限。原记录仍保留。"));
            }
        }
    }
}
