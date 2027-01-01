using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace TypeTrail {
    // One controller owns the state; this file contains its window responsibilities.
    internal sealed partial class Controller {
        T Find<T>(string name) where T : FrameworkElement { return (T)window.FindName(name); }
        static Brush Color(string color) { return new SolidColorBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString(color)); }
        // Reuse only immutable presentation resources for this controller.
        // A new reader creates a fresh tree, bindings and namescope on each open.
        System.Xaml.XamlNodeList panelMarkup;
        System.Windows.Media.Imaging.BitmapImage panelBrand;
        Window LoadPanelView() {
            if (panelMarkup == null) {
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("TypeTrail.Window.xaml"))
                using (var reader = new System.Xaml.XamlXmlReader(stream, XamlReader.GetWpfSchemaContext())) {
                    var nodes = new System.Xaml.XamlNodeList(reader.SchemaContext);
                    System.Xaml.XamlServices.Transform(reader, nodes.Writer);
                    panelMarkup = nodes;
                }
            }
            using (var reader = panelMarkup.GetReader()) return (Window)XamlReader.Load(reader);
        }
        bool unfinishedPanel;
        void EnsureWindow() {
            // A failed window setup may leave a live HWND if Closing was
            // cancelled. Finish closing it before admitting another panel.
            if (unfinishedPanel && window != null) {
                ClosePanelWindow();
                if (window != null) throw new InvalidOperationException("Incomplete history panel is still closing.");
            }
            if (window != null) return;
            unfinishedPanel = false;
            try { InitializePanelView(); }
            catch {
                unfinishedPanel = true;
                // Preserve the original UI initialization exception even if
                // WPF cannot finish tearing down the partial view yet.
                try { ClosePanelWindow(); }
                catch (InvalidOperationException) { }
                throw;
            }
        }
        void InitializePanelView() {
            window = LoadPanelView();
            L.Apply(window);
            Theme.Apply(window, settings.DarkMode);
            if (panelBrand == null) {
                using (Stream icon = Assembly.GetExecutingAssembly().GetManifestResourceStream("TypeTrail.Icon.png")) {
                    var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bitmap.StreamSource = icon;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    panelBrand = bitmap;
                }
            }
            Find<System.Windows.Controls.Image>("BrandImage").Source = panelBrand;
            window.Icon = panelBrand;
            new WindowInteropHelper(window).EnsureHandle();
            BindEvents(); UpdateThemeButton(); UpdateLanguageButton(); UpdatePause();
        }
        void BindEvents() {
            var owner = window;
            bool closeQueued = false;
            Find<Button>("CloseButton").Click += delegate {
                if (ReferenceEquals(owner, window) && !disposed) Hide();
            };
            Find<Grid>("DragArea").MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
                if (!(e.OriginalSource is System.Windows.Controls.Primitives.ButtonBase)) { try { window.DragMove(); } catch {} }
            };
            Find<Button>("PauseButton").Click += delegate { TogglePause(); };
            Find<Button>("SettingsButton").Click += delegate { OpenSettings(); };
            var languageButton = Find<Button>("LanguageButton");
            var languageMenu = new ContextMenu {
                Style = (Style)window.Resources["LanguageMenu"],
                PlacementTarget = languageButton,
                Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
                HorizontalOffset = 0, VerticalOffset = 3
            };
            languageMenu.Resources.MergedDictionaries.Add(window.Resources);
            string[] languageCodes = {"auto", "zh", "en"};
            string[] languageLabels = {"跟随系统 / System", "简体中文", "English"};
            for (int index = 0; index < languageCodes.Length; index++) {
                var choice = new MenuItem {Header=languageLabels[index], Tag=languageCodes[index], IsCheckable=true, Style=(Style)window.Resources["LanguageMenuItem"]};
                choice.Click += delegate(object sender, RoutedEventArgs e) { ChangeLanguage((string)((MenuItem)sender).Tag); };
                languageMenu.Items.Add(choice);
            }
            languageButton.ContextMenu = languageMenu;
            languageButton.Click += delegate { UpdateLanguageButton(); languageMenu.IsOpen = !languageMenu.IsOpen; };
            Find<Button>("ThemeButton").Click += delegate {
                settings.DarkMode = !settings.DarkMode;
                Theme.Apply(window, settings.DarkMode); Theme.ApplyTray(tray.ContextMenuStrip, settings.DarkMode);
                UpdateThemeButton(); UpdatePause(); disk.SaveSettings(settings);UpdateUsage();if(disk.Error!=null)Notify(disk.Error);
            };
            Find<Button>("SettingsCloseButton").Click += delegate { CloseSettings(); };
            Find<Button>("SaveSettingsButton").Click += delegate { SaveSettings(); };
            BindDestructiveButtons();
            Find<ComboBox>("LanguageCombo").SelectionChanged += delegate {
                var item = Find<ComboBox>("LanguageCombo").SelectedItem as ComboBoxItem;
                if (item == null || (string)item.Tag == settings.Language) return;
                ChangeLanguage((string)item.Tag);
            };
            Find<Button>("ExportButton").Click += delegate { OpenExportMenu(); };
            Find<Button>("ExportCloseButton").Click += delegate { CloseExportPanel(); };
            Find<Button>("ExportSaveButton").Click += delegate { ExportCustomDates(); };
            BindExportDate(Find<DatePicker>("ExportStart"));
            BindExportDate(Find<DatePicker>("ExportEnd"));
            Find<Button>("CopyButton").Click += delegate { Copy(false); };
            Find<Button>("CopySelectionButton").Click += delegate { Copy(true); };
            // Detached controls may still raise change events after a close.
            // Never resolve them against a new panel (or a missing window).
            Find<TextBox>("SearchBox").TextChanged += delegate {
                if (disposed || closingPanel || !ReferenceEquals(owner, window)) return;
                Find<TextBlock>("SearchHint").Visibility = String.IsNullOrEmpty(Find<TextBox>("SearchBox").Text) ? Visibility.Visible : Visibility.Collapsed;
                RefreshResults(true);
            };
            Find<ListBox>("HistoryList").SelectionChanged += delegate {
                if (!refreshing && !disposed && !closingPanel && ReferenceEquals(owner, window)) RefreshDetail();
            };
            Find<ComboBox>("VersionCombo").SelectionChanged += delegate {
                if (disposed || closingPanel || !ReferenceEquals(owner, window)) return;
                if (refreshingVersions) return;
                manualVersion = Find<ComboBox>("VersionCombo").SelectedIndex >= 0;
                RefreshVersion();
            };
            Find<TextBox>("DetailText").SelectionChanged += delegate {
                if (disposed || closingPanel || !ReferenceEquals(owner, window)) return;
                int count = Find<TextBox>("DetailText").SelectionLength;
                Find<Button>("CopySelectionButton").IsEnabled = count > 0;
                Find<TextBlock>("SelectionHint").Text = count > 0 ? L.T("已选中 ") + count + L.T(" 个字符") : L.T("拖选文字，可只复制选中部分");
            };
            Find<Button>("HotkeyButton").Click += delegate { recordingHotkey = true; Find<Button>("HotkeyButton").Content = L.T("请按组合键…"); };
            window.PreviewKeyDown += OnKey;
            owner.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) {
                if (disposed || closingPanel || !ReferenceEquals(owner, window)) return;
                e.Cancel = true;
                if (closeQueued) return;
                closeQueued = true;
                ui.BeginInvoke(new Action(delegate {
                    closeQueued = false;
                    // An intervening Hide may already have destroyed this panel.
                    if (!disposed && ReferenceEquals(owner, window)) Hide();
                }));
            };
        }
        bool deleteWaiting;
        long lastDeleteClick;
        // This runs on the existing background-priority UI tick. A busy UI can
        // process two already queued clicks seconds apart. Time alone is not
        // evidence that the user saw a new selection or confirmation prompt.
        void AdvanceDestructiveActions() {
            if (deleteWaiting && !IsRapidActivation(lastDeleteClick)) deleteWaiting = false;
            ExpireClearConfirmation();
        }
        static bool IsRapidActivation(long since) {
            long elapsed = Stopwatch.GetTimestamp() - since;
            // Leave time for a deliberate confirmation within the 4 s limit.
            int ms = Math.Max(200, Math.Min(1500, Forms.SystemInformation.DoubleClickTime));
            return elapsed >= 0 && elapsed < (long)ms * Stopwatch.Frequency / 1000;
        }
        void BindDestructiveButtons() {
            var clear = Find<Button>("ClearButton");
            var delete = Find<Button>("DeleteButton");
            var list = Find<ListBox>("HistoryList");
            var owner = window;
            foreach (Button button in new[] { clear, delete }) {
                button.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
                    if (e.IsRepeat && (e.Key == Key.Enter || e.Key == Key.Space)) e.Handled = true;
                };
                button.PreviewMouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
                    if (e.ClickCount > 1 && Forms.SystemInformation.DoubleClickTime <= 1500) e.Handled = true;
                };
            }
            deleteWaiting = false;
            string pressedId = null;
            string chosenId = null;
            bool rejectDeletePress = false;
            bool rejectClearPress = false;
            long? clearPressStamp = null;
            bool clearedHere = false;
            list.SelectionChanged += delegate {
                if (window != owner || !deleteWaiting) return;
                // A choice applies to that specific row. A subsequent filter
                // or language refresh must not transfer it to a different row.
                var current = list.SelectedItem as Entry;
                if (!refreshing) chosenId = current == null ? null : current.Id;
                else if (current != null && chosenId != current.Id) chosenId = null;
            };
            // ClickMode.Release allows a background tick between press and
            // release. A press begun while waiting must never become consent.
            Action rememberDelete = delegate {
                var item = list.SelectedItem as Entry;
                pressedId = item == null ? null : item.Id;
                rejectDeletePress = pressedId == null ||
                    (deleted != null && deleteWaiting && chosenId != pressedId);
            };
            Action rememberClear = delegate {
                clearPressStamp = clearArmed == DateTime.MinValue ? 0L : clearArmedTimestamp;
                rejectClearPress = clearArmed != DateTime.MinValue && clearAwaitingConfirmation;
            };
            delete.PreviewMouseLeftButtonDown += delegate { rememberDelete(); };
            clear.PreviewMouseLeftButtonDown += delegate { rememberClear(); };
            delete.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
                if (!e.IsRepeat && (e.Key == Key.Space || e.Key == Key.Enter)) rememberDelete();
            };
            clear.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
                if (!e.IsRepeat && (e.Key == Key.Space || e.Key == Key.Enter)) rememberClear();
            };
            delete.Click += delegate {
                if (disposed || window != owner || closingPanel || !delete.IsEnabled) return;
                var selected = list.SelectedItem as Entry;
                string atPress = pressedId;
                bool blocked = rejectDeletePress;
                pressedId = null;
                rejectDeletePress = false;
                if (selected == null) return;
                if (blocked || (atPress != null && atPress != selected.Id) ||
                    (deleted != null && deleteWaiting && (chosenId == null || chosenId != selected.Id))) {
                    lastDeleteClick = Stopwatch.GetTimestamp();
                    Notify(L.T("已保留当前条目。请稍后再点删除。"));
                    return;
                }
                DeleteSelected();
                chosenId = null;
                deleteWaiting = true;
                lastDeleteClick = Stopwatch.GetTimestamp();
            };
            clear.Click += delegate {
                if (disposed || window != owner || closingPanel || !clear.IsEnabled ||
                    Find<Border>("SettingsOverlay").Visibility != Visibility.Visible) return;
                bool blocked = rejectClearPress || (clearPressStamp.HasValue &&
                    clearArmed != DateTime.MinValue && clearPressStamp.Value != clearArmedTimestamp);
                rejectClearPress = false;
                clearPressStamp = null;
                if (blocked) return;
                if (clearedHere && history.Entries.Count == 0 && !disk.HistoryReadPending &&
                    !disk.HistoryDeletionFailed && !historyRestoreCancelled && !migrationBlocked) return;
                if (clearArmed != DateTime.MinValue && clearAwaitingConfirmation) {
                    long age = Stopwatch.GetTimestamp() - clearArmedTimestamp;
                    if (age >= 0 && age < 4L * Stopwatch.Frequency) {
                        if (IsRapidActivation(clearClickTimestamp)) clearClickTimestamp = Stopwatch.GetTimestamp();
                        return;
                    }
                }
                ClearHistory();
                if (clearArmed != DateTime.MinValue) {
                    clearClickTimestamp = Stopwatch.GetTimestamp();
                    clearAwaitingConfirmation = true;
                    clear.Content = L.T("尚未清空，请稍候…");
                } else clearedHere = !historyRestoreCancelled;
            };
        }
        bool CaptureIndicatorChanged(string warning) {
            return displayedCaptureState != captureState || displayedCaptureStatus != captureStatus ||
                displayedPaused != settings.Paused || displayedCaptureWarning != warning;
        }
        void RefreshCaptureIndicator() {
            if (window != null && CaptureIndicatorChanged(nativeCapture.Warning)) UpdateUsage();
        }
        public void Show() {
            if (disposed || popupPending) return;
            bool recent = lastInput != 0 && (Stopwatch.GetTimestamp() - lastInput) / (double)Stopwatch.Frequency < 30;
            if (!settings.Paused && recent && !(window != null && window.IsActive)) {
                // Keep the original editor focused until its latest confirmed text is read.
                popupPending = true; popupFlushId = 0; popupDeadline = DateTime.UtcNow.AddMilliseconds(850);
                if (!pending) SendCapture(true);
                return;
            }
            ShowCore();
        }
        // Preserve the normal layout on a full-size monitor. On a small
        // work area, scale the panel as a whole so its actions stay reachable.
        void ApplyWorkArea(Rect area) {
            double width = Math.Max(1, Math.Min(880, area.Width - 24));
            double height = Math.Max(1, Math.Min(590, area.Height - 24));
            // WPF applies the outer margin after the content transform.
            double scale = Math.Min(1.0, Math.Min(Math.Max(1,width-16) / 644.0, Math.Max(1,height-16) / 424.0));
            window.MinWidth = Math.Min(660, width);
            window.MinHeight = Math.Min(440, height);
            var content = (FrameworkElement)window.Content;
            content.LayoutTransform = scale < 1 ? new ScaleTransform(scale, scale) : Transform.Identity;
            window.Width = width;
            window.Height = height;
            window.Left = area.Left + (area.Width - width) / 2;
            window.Top = area.Top + (area.Height - height) / 2;
        }
        void ShowCore() {
            if (disposed) return;
            FlushCommittedInput();
            panelOpenedAt=DateTime.UtcNow;
            IntPtr foreground = Native.GetForegroundWindow();
            EnsureWindow();
            IntPtr panelHandle = new WindowInteropHelper(window).Handle;
            if (foreground != panelHandle) previousWindow = foreground;
            var screen = Forms.Screen.FromPoint(Forms.Cursor.Position);
            var transform = HwndSource.FromHwnd(panelHandle).CompositionTarget.TransformFromDevice;
            Point top = transform.Transform(new Point(screen.WorkingArea.Left, screen.WorkingArea.Top));
            Point bottom = transform.Transform(new Point(screen.WorkingArea.Right, screen.WorkingArea.Bottom));
            ApplyWorkArea(new Rect(top, bottom));
            CloseSettings();
            Find<Border>("ExportOverlay").Visibility = Visibility.Collapsed;
            RefreshList(); UpdateUsage();
            if(firstShownRecords<0){firstShownRecords=Find<ListBox>("HistoryList").Items.Count;firstShownFilter=Find<TextBox>("SearchBox").Text.Trim().Length>0;}
            Find<TextBlock>("EmptyShortcut").Text = HotkeyLabel(settings.HotkeyModifiers, settings.HotkeyKey) + L.T("    随时呼出");
            window.ShowInTaskbar = true;
            window.Show(); Native.ShowWindow(panelHandle, 5); window.Activate(); Native.SetForegroundWindow(panelHandle);
            Find<TextBox>("SearchBox").Focus();
            listDirty = false;
            if (settingsAfterPopup) { settingsAfterPopup = false; OpenSettings(); }
            if (pendingNotice != null) { string notice = pendingNotice; pendingNotice = null; Notify(notice); }
            WriteHistoryState(true);
        }
        // WPF may fail to re-arm its shared Win32 timer even during Stop().
        // A transient UI resource error must not prevent saving or cleanup.
        static bool TryWindowOperation(Action action) {
            try { action(); return true; }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }
        void ClosePanelWindow() {
            var panel = window;
            if (panel == null || closingPanel) return;
            closingPanel = true;
            try {
                var helper = new WindowInteropHelper(panel);
                if (panel.IsVisible) TryWindowOperation(panel.Hide);
                // A view can be registered with WPF before it has an HWND.
                // Closing can still be cancelled at this point. A repeated Close
                // of an already closed view, however, raises neither event.
                bool began = false, closed = false;
                System.ComponentModel.CancelEventHandler onClosing = delegate { began = true; };
                EventHandler onClosed = delegate { closed = true; };
                panel.Closing += onClosing;
                panel.Closed += onClosed;
                try {
                    bool returned = TryWindowOperation(panel.Close);
                    if ((closed || (returned && !began)) && ReferenceEquals(window, panel) &&
                        !Native.IsWindow(helper.Handle)) window = null;
                } finally {
                    panel.Closing -= onClosing;
                    panel.Closed -= onClosed;
                }
            } finally { closingPanel = false; }
        }
        void Hide() {
            popupPending = false;
            if (window == null || closingPanel || disposed) return;
            FlushCommittedInput();
            recordingHotkey = false;
            if (toastTimer != null) TryWindowOperation(toastTimer.Stop);
            ClosePanelWindow();
            if (previousWindow != IntPtr.Zero && Native.IsWindow(previousWindow)) Native.SetForegroundWindow(previousWindow);
            // A completed save already writes the final closed-panel counters,
            // including when the disk write failed. Keep the explicit snapshot
            // for clean closes and paths that return before a write attempt.
            bool publishesState = dirty && settings.RememberHistory && !migrationBlocked;
            if (dirty) SaveHistory();
            if (!publishesState) WriteHistoryState(true);
        }
        void RefreshList() { RefreshResults(false); }
        void RefreshResults(bool queryChanged, Entry preferred = null) {
            if (window == null) return;
            string query = Find<TextBox>("SearchBox").Text.Trim();
            var list = Find<ListBox>("HistoryList");
            var old = list.SelectedItem as Entry;
            var filtered = HistoryView.Filter(history.Entries, query);
            bool restoring = disk.HistoryReadPending && !historyRestoreCancelled;
            int selected = preferred == null ? -1 : filtered.IndexOf(preferred);
            if (selected < 0 && old != null) selected = filtered.IndexOf(old);
            refreshing = true;
            try {
                list.ItemsSource = filtered;
                list.SelectedIndex = selected >= 0 ? selected : (filtered.Count == 0 ? -1 : 0);
            } finally { refreshing = false; }
            // A recycled viewport can keep the old offset after filtering or
            // removal. Reveal the new target without changing its identity.
            // Undo already brings its restored row into view below.
            if (preferred == null && list.SelectedItem != null &&
                (queryChanged || (old != null && !ReferenceEquals(old, list.SelectedItem)))) {
                var owner = window;
                var target = list.SelectedItem;
                // Let the recycled containers settle. A subsequent selection,
                // undo or close in this callback supersedes the scroll request.
                list.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate {
                    if (!disposed && !closingPanel && ReferenceEquals(window, owner) &&
                        ReferenceEquals(list.SelectedItem, target))
                        list.ScrollIntoView(target);
                }));
            }
            Find<TextBlock>("ListHeading").Text = (query.Length == 0 ? L.T("最近输入") : L.T("搜索结果")) + "  /  " + filtered.Count;
            bool empty = filtered.Count == 0;
            Find<Border>("EmptyPanel").Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            Find<TextBlock>("EmptyTitle").Text = history.Entries.Count == 0 ? L.T("下一次灵感，不用重打一遍") : L.T("没有找到这段文字");
            Find<TextBlock>("EmptyDescription").Text = history.Entries.Count == 0 ? L.T("去任意支持的输入框打字，历史会自动出现在这里。") : L.T("换个关键词，或清空搜索查看全部记录。");
            if (restoring && empty) {
                Find<TextBlock>("EmptyTitle").Text = query.Length == 0 ? L.T("正在恢复历史…") : L.T("本次会话没有匹配项");
                Find<TextBlock>("EmptyDescription").Text = L.T("旧历史正在恢复，本次会话的新记录会显示在这里。");
            }
            RefreshDetail(queryChanged); UpdateUsage();
            WriteHistoryState();
        }
        void RefreshDetail(bool queryChanged = false) {
            Entry entry = Find<ListBox>("HistoryList").SelectedItem as Entry;
            var delete = Find<Button>("DeleteButton");
            delete.IsEnabled = entry != null && !migrationBlocked;
            delete.ToolTip = L.T(migrationBlocked ? "旧历史尚未完成备份，请检查数据目录后重新打开拾字" : "删除这条记录及其全部旧稿");
            Find<Grid>("DetailPanel").Visibility = entry == null ? Visibility.Hidden : Visibility.Visible;
            var combo = Find<ComboBox>("VersionCombo");
            var previous = combo.SelectedItem as ComboBoxItem;
            bool sameEntry = entry != null && ReferenceEquals(combo.Tag, entry);
            combo.Tag = entry;
            if (entry == null) {
                manualVersion = false;
                combo.Items.Clear();
                combo.Visibility = Visibility.Collapsed;
                var empty = Find<TextBox>("DetailText");
                empty.Tag = null;
                empty.Clear();
                empty.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                Find<TextBlock>("DetailSource").Text = Find<TextBlock>("DetailMeta").Text = "";
                Find<Button>("CopyButton").IsEnabled = Find<Button>("CopySelectionButton").IsEnabled = false;
                return;
            }
            Find<TextBlock>("DetailSource").Text = L.Display(entry.Source);
            refreshingVersions = true;
            combo.Items.Clear(); combo.Items.Add(new ComboBoxItem { Content = entry.PreviousVersion ? L.T("修改前 · ")+entry.Updated.ToString("HH:mm:ss") : L.T(entry.IsCleared ? "当前内容 · 已清空" : "当前内容") });
            var versions = entry.GetDisplayVersions();
            // A second can contain several revisions, including on different
            // days. Keep short labels, with a stable position on collisions.
            for (int i = 0; i < versions.Count; i++) {
                var revision = versions[i];
                string stamp = revision.Saved.ToString("HH:mm:ss");
                int second = (int)revision.Saved.TimeOfDay.TotalSeconds;
                bool repeated = entry.PreviousVersion && (int)entry.Updated.TimeOfDay.TotalSeconds == second;
                for (int k = 0; !repeated && k < versions.Count; k++)
                    repeated = k != i && (int)versions[k].Saved.TimeOfDay.TotalSeconds == second;
                string prefix = repeated ? (L.English ? "V" : "旧稿 ") + (i+1) + " · " : L.T("修改前 · ");
                combo.Items.Add(new ComboBoxItem { Content = prefix + stamp, Tag = revision,
                    ToolTip = L.T("修改前 · ") + revision.Saved.ToString("yyyy-MM-dd HH:mm:ss") });
            }
            combo.Visibility = versions.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            string query = Find<TextBox>("SearchBox").Text.Trim();
            var oldRevision = previous == null ? null : previous.Tag as Revision;
            manualVersion = manualVersion && !queryChanged && sameEntry && previous != null &&
                (oldRevision == null || versions.Contains(oldRevision));
            combo.SelectedIndex = manualVersion ? versions.IndexOf(oldRevision) + 1 :
                HistoryView.MatchVersion(entry, versions, query);
            refreshingVersions = false;
            RefreshVersion();
            // A new query can match the same draft. Enter must not copy the
            // selection from an earlier search. Passive refreshes keep it.
            if (queryChanged) Find<TextBox>("DetailText").Select(0, 0);
        }
        void RefreshVersion() {
            Entry entry = Find<ListBox>("HistoryList").SelectedItem as Entry;
            if (entry == null) return;
            var choice = Find<ComboBox>("VersionCombo").SelectedItem as ComboBoxItem;
            var revision = choice == null ? null : choice.Tag as Revision;
            string displayed = (revision == null ? entry.Text : revision.Text) ?? "";
            DateTime time = revision == null ? entry.Updated : revision.Saved;
            Find<TextBlock>("DetailMeta").Text = time.ToString(L.T("MM月dd日  HH:mm:ss"), System.Globalization.CultureInfo.GetCultureInfo(L.English ? "en-US" : "zh-CN")) + "   ·   " + displayed.Length.ToString("N0") + L.T(" 字符") + (revision != null || entry.PreviousVersion ? L.T("   ·   修改前") : "") + (entry.Truncated ? L.T("   ·   部分内容") : "");
            var text = Find<TextBox>("DetailText");
            // The same text in two cards or revisions is still two different
            // selections. Only a refresh of the very same view may retain one.
            object identity = (object)revision ?? entry;
            if (!ReferenceEquals(text.Tag, identity) || text.Text != displayed) {
                text.Tag = identity;
                // On very long drafts, reserve space for the vertical scrollbar
                // up front. Auto can lay out the whole paragraph twice as the
                // viewport narrows. Keep the same wrapped text and selection units.
                text.VerticalScrollBarVisibility = displayed.Length >= 16384
                    ? ScrollBarVisibility.Visible : ScrollBarVisibility.Auto;
                if (text.Text != displayed) text.Text = displayed;
                // Reset a real caret/selection only. A redundant Select can
                // force another WPF text layout during consecutive edits.
                if (text.SelectionStart != 0 || text.SelectionLength != 0) text.Select(0, 0);
                // Request a scroll on the template host without forcing re-layout
                // of the whole text control for each synchronous view change.
                var host = text.Template == null ? null : text.Template.FindName("PART_ContentHost", text) as ScrollViewer;
                if (host == null) text.ScrollToHome();
                else host.ScrollToHome();
            }
            bool cleared = revision == null && entry.IsCleared;
            Find<StackPanel>("ClearedDraftPanel").Visibility = cleared ? Visibility.Visible : Visibility.Collapsed;
            Find<Button>("CopyButton").IsEnabled = displayed.Length > 0;
        }
        string CurrentStatusText() {
            string status = L.Rewrite(captureStatus);
            int sourceEnd = status.IndexOf(" · ", StringComparison.Ordinal);
            return sourceEnd < 0 ? status : L.Display(status.Substring(0, sourceEnd)) + status.Substring(sourceEnd);
        }
        void UpdateUsage() {
            if (window == null) return;
            string warning = nativeCapture.Warning;
            string status = settings.Paused ? L.T("记录已暂停 · 历史仍可查看") : CurrentStatusText();
            if (CaptureIndicatorChanged(warning)) RenderPauseButton(status);
            else if (settings.Paused) Find<Button>("PauseButton").ToolTip =
                pauseSavePending ? L.T(PauseSaveWarning) : status;
            if (historyRestoreCancelled && disk.HistoryReadPending)
                status = L.T("磁盘历史未清空，新稿仅在内存中。请先复制重要文字再重试清空。");
            else if (historyRestoreCancelled) status = L.T("磁盘历史未能清空，请重试。");
            else if (!settings.RememberHistory && disk.HistoryDeletionFailed) status = L.T(HistoryRemovalWarning);
            else if (disk.HistoryReadPending) status = L.T("正在恢复旧历史，当前仅显示本次会话的记录");
            else if (migrationBlocked) status = L.T("旧历史尚未完成备份，请检查数据目录后重新打开拾字");
            else if (disk.HistoryWriteFailed) status = L.T("历史尚未保存，正在重试。请勿强制退出。");
            if (pauseSavePending) status = L.T(PauseSaveWarning) + " " + status;
            var footer = Find<TextBlock>("StatusText");
            footer.Text = status;
            // A live channel diagnostic can coexist with a healthy active field.
            // Keep it available on hover without replacing the recording status.
            footer.ToolTip = settings.Paused || String.IsNullOrEmpty(warning)
                ? status : status + "\n" + L.Rewrite(warning);
            footer.SetResourceReference(TextBlock.ForegroundProperty, migrationBlocked || pauseSavePending || historyRestoreCancelled ||
                disk.HistoryReadPending || disk.HistoryWriteFailed || disk.HistoryDeletionFailed ? "ThemeWarningText" : "ThemeMuted");

            Find<TextBlock>("UsageText").Text = HistoryView.CountCharacters(history.Entries).ToString("N0") + " / " + settings.CharacterLimit.ToString("N0") + L.T(" 字符");
            // A search or list refresh can precede the next status tick.
            // Publish the cache only once both controls reflect this status.
            displayedCaptureStatus = captureStatus;
            displayedCaptureState = captureState;
            displayedCaptureWarning = warning;
            displayedPaused = settings.Paused;
        }
        void Copy(bool selected) {
            if (!(Find<ListBox>("HistoryList").SelectedItem is Entry)) return;
            string text = selected ? Find<TextBox>("DetailText").SelectedText : Find<TextBox>("DetailText").Text;
            if (String.IsNullOrEmpty(text)) return;
            try { Clipboard.SetDataObject(text, true); Notify(selected ? L.T("已复制选中的文字") : L.T("已复制整段文字 · Esc 返回原应用")); }
            catch { Notify(L.T("剪贴板正忙，请再点一次复制。")); }
        }
        public void Notify(string text) {
            if (disposed) return;
            if (window == null || closingPanel) { pendingNotice = text; return; }
            if (!TryWindowOperation(delegate {
                Find<TextBlock>("ToastText").Text = text;
                Find<Border>("Toast").Visibility = Visibility.Visible;
                if (toastTimer != null) { toastTimer.Stop(); toastTimer.Start(); }
            })) pendingNotice = text;
        }
        void UndoDelete() {
            Entry item = deleted;
            if (item == null) return;
            if (migrationBlocked) {
                Notify(L.T("旧历史尚未完成备份，请检查数据目录后重新打开拾字"));
                return;
            }
            var result = HistoryView.RestoreDeleted(history, item);
            if (result == HistoryView.UndoResult.InsufficientSpace) {
                Notify(L.T("容量不足，未恢复。现有记录未改动。"));
                return;
            }
            deleted = null;
            if (result == HistoryView.UndoResult.AlreadyPresent) {
                Notify(L.T("这条记录已在历史中，无需恢复。"));
                return;
            }
            MarkPanelEdit();
            // Bind once to the restored row if the current filter includes it.
            RefreshResults(false, item);
            var list = Find<ListBox>("HistoryList");
            if (ReferenceEquals(list.SelectedItem, item)) list.ScrollIntoView(item);
            Notify(L.T("已恢复删除的记录"));
        }
        void OnKey(object sender, KeyEventArgs e) {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (recordingHotkey) {
                e.Handled = true;
                if (key == Key.Escape) { recordingHotkey = false; Find<Button>("HotkeyButton").Content = HotkeyLabel(candidateModifiers, candidateKey); return; }
                if (key == Key.LeftAlt || key == Key.RightAlt || key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftShift || key == Key.RightShift || key == Key.LWin || key == Key.RWin) return;
                ModifierKeys mods = Keyboard.Modifiers;
                if ((mods & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) == 0) { Find<TextBlock>("SettingsStatus").Text = L.T("请搭配 Ctrl、Alt 或 Win，避免影响正常打字。"); return; }
                candidateModifiers = ((mods & ModifierKeys.Alt) != 0 ? 1u : 0u) | ((mods & ModifierKeys.Control) != 0 ? 2u : 0u) | ((mods & ModifierKeys.Shift) != 0 ? 4u : 0u) | ((mods & ModifierKeys.Windows) != 0 ? 8u : 0u);
                candidateKey = (uint)KeyInterop.VirtualKeyFromKey(key);
                Find<Button>("HotkeyButton").Content = HotkeyLabel(candidateModifiers, candidateKey); recordingHotkey = false;
                Find<TextBlock>("SettingsStatus").Text = L.T("保存时会检查快捷键是否被占用。"); return;
            }
            if (Find<Border>("ExportOverlay").Visibility == Visibility.Visible) {
                if (key == Key.Escape) { CloseExportPanel(); e.Handled = true; }
                return;
            }
            if (key == Key.Escape) { if (Find<Border>("SettingsOverlay").Visibility == Visibility.Visible) CloseSettings(); else Hide(); e.Handled = true; return; }
            if (Find<Border>("SettingsOverlay").Visibility == Visibility.Visible) return;
            if (Keyboard.Modifiers == ModifierKeys.Control && key == Key.F) { Find<TextBox>("SearchBox").Focus(); Find<TextBox>("SearchBox").SelectAll(); e.Handled = true; }
            if (key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None &&
                (Find<TextBox>("SearchBox").IsKeyboardFocusWithin || Find<ListBox>("HistoryList").IsKeyboardFocusWithin ||
                 Find<TextBox>("DetailText").IsKeyboardFocusWithin)) {
                Copy(Find<TextBox>("DetailText").SelectionLength > 0);
                e.Handled = true;
            }
            if (key == Key.Down && Find<TextBox>("SearchBox").IsFocused) { Find<ListBox>("HistoryList").Focus(); if (Find<ListBox>("HistoryList").SelectedIndex < 0) Find<ListBox>("HistoryList").SelectedIndex = 0; e.Handled = true; }
            if (Keyboard.Modifiers == ModifierKeys.Control && key == Key.Z && deleted != null && !Find<TextBox>("SearchBox").IsFocused) {
                e.Handled = true;
                UndoDelete();
            }
        }
        static Drawing.Icon MakeIcon() {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("TypeTrail.Icon.ico"))
            using (var icon = new Drawing.Icon(stream, 32, 32)) return (Drawing.Icon)icon.Clone();
        }
    }
}
