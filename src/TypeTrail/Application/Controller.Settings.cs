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
    // One controller owns the state; this file contains its settings responsibilities.
    internal sealed partial class Controller {
        const string PauseSaveWarning = "暂停状态尚未保存。请检查数据目录后重试，强制关闭后可能恢复记录。";
        const string CleanupBeforeEnabling = "旧文件仍在磁盘上。请先取消勾选“退出后保留历史”并保存设置，清理成功后再启用。";
        bool pauseSavePending { get { return settings.Paused && !disk.PausePersisted; } }

        void WarnPersistence(string message) {
            Notify(message);
            if (liveCapture && (window == null || !window.IsVisible)) {
                try { tray.ShowBalloonTip(5000, L.T("拾字"), message, Forms.ToolTipIcon.Warning); }
                catch { } // The notification area can be unavailable during logoff.
            }
        }
        void ChangeLanguage(string language) {
            settings.Language = language; L.Language = language; captureStatus = L.Rewrite(captureStatus);
            if (window != null) {
                L.Apply(window);
                UpdateThemeButton(); UpdateLanguageButton();
                foreach (ComboBoxItem choice in Find<ComboBox>("LanguageCombo").Items) if ((string)choice.Tag == language) Find<ComboBox>("LanguageCombo").SelectedItem = choice;
                Find<TextBlock>("EmptyShortcut").Text = HotkeyLabel(settings.HotkeyModifiers, settings.HotkeyKey) + L.T("    随时呼出");
            }
            var items = tray.ContextMenuStrip.Items;
            items[0].Text = L.T("打开输入历史"); items[2].Text = L.T("设置"); items[4].Text = L.T("退出拾字");
            tray.Text = L.T("拾字 · ") + HotkeyLabel(settings.HotkeyModifiers, settings.HotkeyKey);
            disk.SaveSettings(settings);if(disk.Error!=null)Notify(disk.Error);RefreshList(); UpdatePause(); UpdateUsage();
        }
        void TogglePause() {
            if (migrationBlocked) { Notify(L.T("旧历史尚未完成备份，请检查数据目录后重新打开拾字")); return; }
            if(keyboardMonitor!=null)keyboardMonitor.Enabled=false;
            if(!settings.Paused) {
                FlushCommittedInput();nativeCapture.Dispose();nativeCapture.Drain(ReceiveCommitted);DrainAdmitted(true);
            } else {nativeCapture.Dispose();nativeCapture.Drain(delegate(CommittedInput input,string sourceName) {});}
            CancelPanelSave();
            settings.Paused = !settings.Paused; epoch++; lastInput = 0; history.ResetSession();
            if (!settings.Paused) ResetSessionStatus();
            pendingPaste=null; pendingPasteSerial=-1; pasteHints.Reset();
            nextPasteBaseline=null;assemblingPasteBaseline=null;pendingPasteBaseline=null;pendingPasteConsumed=0;
            directHistory.Reset(); typing.Clear();
            ResetFieldAdmission();
            if(keyboardMonitor!=null)keyboardMonitor.Clear();
            if(!settings.Paused)PrepareCapture();
            if(keyboardMonitor!=null)keyboardMonitor.Enabled=!settings.Paused;
            retiredTyping.Clear(); protectedWindow=IntPtr.Zero;
            if (settings.Paused) StopWorker(); else StartWorker();
            bool saved = disk.TrySaveSettings(settings);
            UpdatePause(); UpdateUsage();
            if (!saved) WarnPersistence(pauseSavePending ? L.T(PauseSaveWarning) : disk.Error);
        }
        void UpdatePause() {
            if (pauseMenu != null) pauseMenu.Text = settings.Paused ? L.T("恢复记录") : L.T("暂停记录");
            if (window == null) return;
            RenderPauseButton(settings.Paused ? L.T("记录已暂停 · 历史仍可查看") : CurrentStatusText());
        }
        void RenderPauseButton(string status) {
            var button = Find<Button>("PauseButton");
            bool warning = captureState == "partial" || captureState == "capture_error" || captureState == "confirming" || captureState == "unsupported_input" || captureState == "office_unavailable" || captureState == "unavailable" || captureState == "uncertain_input";
            string label = captureState == "partial" ? L.T("录入异常") : captureState == "capture_error" ? L.T("监听受限") : captureState == "confirming" ? L.T("等待确认") : warning ? L.T("当前未记录") : captureState == "protected" || captureState == "excluded" ? L.T("已跳过") : captureState == "composing" ? L.T("等待选词") : captureState == "ok" ? L.T("正在记录") : L.T("等待输入");
            button.ToolTip = pauseSavePending ? L.T(PauseSaveWarning) : status;
            button.Content = settings.Paused ? L.T("Ⅱ  已暂停") : "●  " + label;
            button.SetResourceReference(Button.BackgroundProperty, settings.Paused || warning ? "ThemeWarning" : "ThemePositive");
            button.SetResourceReference(Button.ForegroundProperty, settings.Paused || warning ? "ThemeWarningText" : "ThemePositiveText");
        }
        void UpdateThemeButton() {
            if (window == null) return;
            Find<System.Windows.Shapes.Path>("ThemeSun").Visibility = settings.DarkMode ? Visibility.Visible : Visibility.Collapsed;
            Find<System.Windows.Shapes.Path>("ThemeMoon").Visibility = settings.DarkMode ? Visibility.Collapsed : Visibility.Visible;
            var button = Find<Button>("ThemeButton");
            button.ToolTip = L.T(settings.DarkMode ? "切换到浅色模式" : "切换到深色模式");
            System.Windows.Automation.AutomationProperties.SetName(button, (string)button.ToolTip);
        }
        void UpdateLanguageButton() {
            if (window == null) return;
            var button = Find<Button>("LanguageButton");
            button.ToolTip = L.T("界面语言");
            System.Windows.Automation.AutomationProperties.SetName(button, (string)button.ToolTip);
            if (button.ContextMenu != null) foreach (MenuItem choice in button.ContextMenu.Items) choice.IsChecked = (string)choice.Tag == settings.Language;
        }
        void OpenSettings() {
            clearArmed = DateTime.MinValue;
            recordingHotkey = false; candidateModifiers = settings.HotkeyModifiers; candidateKey = settings.HotkeyKey;
            Find<Button>("HotkeyButton").Content = HotkeyLabel(candidateModifiers, candidateKey);
            var combo = Find<ComboBox>("LimitCombo");
            // An older profile may use any validated limit. Opening this
            // panel must not silently turn it into a smaller preset.
            var current = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(
                item => Int32.Parse((string)item.Tag) == settings.CharacterLimit);
            if (current == null) {
                current = new ComboBoxItem {
                    Tag = settings.CharacterLimit.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Content = settings.CharacterLimit.ToString("N0") + L.T(" 字符")
                };
                combo.Items.Add(current);
            }
            combo.SelectedItem = current;
            Find<CheckBox>("RememberCheck").IsChecked = settings.RememberHistory;
            Find<CheckBox>("StartupCheck").IsChecked = File.Exists(StartupPath());
            Find<TextBox>("ExcludedBox").Text = settings.ExcludedApps;
            foreach (ComboBoxItem language in Find<ComboBox>("LanguageCombo").Items) if ((string)language.Tag == settings.Language) Find<ComboBox>("LanguageCombo").SelectedItem = language;
            Find<TextBlock>("SettingsStatus").Text = !settings.RememberHistory && disk.HistoryDeletionFailed
                ? L.T(HistoryRemovalWarning) : historyRestoreCancelled ? L.T("磁盘历史未能清空，请重试。")
                : pauseSavePending ? L.T(PauseSaveWarning) : "";
            Find<Button>("ClearButton").Content = L.T("清空所有历史");
            Find<Border>("SettingsOverlay").Visibility = Visibility.Visible;
            Find<Button>("SettingsCloseButton").Focus();
        }
        void CloseSettings() {
            clearArmed = DateTime.MinValue;
            recordingHotkey = false;
            Find<Border>("SettingsOverlay").Visibility = Visibility.Collapsed;
            if (!disposed && window.IsVisible) Find<Button>("SettingsButton").Focus();
        }
        const string HistoryRemovalWarning = "已关闭历史保存，但旧文件仍在磁盘上。请再次保存设置以重试清理。";
        void FailedSettingsChange(Settings proposed, string error) {
            if ((settings.RememberHistory && !proposed.RememberHistory) ||
                !String.Equals(settings.ExcludedApps, proposed.ExcludedApps, StringComparison.Ordinal)) {
                // The existing policy could be less restrictive than the user's
                // requested one. Do not continue recording under that policy.
                if (!settings.Paused) TogglePause();
                error += " " + L.T("本次记录已暂停。请保存隐私设置后手动恢复。");
            }
            Find<TextBlock>("SettingsStatus").Text = error;
        }
        void SaveSettings() {
            if (recordingHotkey) { Find<TextBlock>("SettingsStatus").Text = L.T("请先完成快捷键设置，或按 Esc 取消。"); return; }
            var proposed = settings.Copy();
            proposed.HotkeyModifiers = candidateModifiers;
            proposed.HotkeyKey = candidateKey;
            proposed.CharacterLimit = Int32.Parse((string)((ComboBoxItem)Find<ComboBox>("LimitCombo").SelectedItem).Tag);
            proposed.ExcludedApps = Find<TextBox>("ExcludedBox").Text;
            proposed.RememberHistory = Find<CheckBox>("RememberCheck").IsChecked == true;
            if (proposed.CharacterLimit != settings.CharacterLimit || !proposed.RememberHistory)
                proposed.RecoverArchiveLimit = false;
            bool enabling = !settings.RememberHistory && proposed.RememberHistory;
            if (enabling && disk.CheckHistoryRemoval()) {
                // Do not replace the old file (or copy it as a legacy archive).
                // A separate, explicit save with retention OFF retries removal.
                FailedSettingsChange(proposed, L.T(CleanupBeforeEnabling));
                UpdateUsage();
                return;
            }
            if (proposed.RememberHistory && migrationBlocked && proposed.CharacterLimit < history.Characters) {
                FailedSettingsChange(proposed, L.T("旧历史尚未完成备份，请检查数据目录后重新打开拾字"));
                return;
            }
            // Do not let a lower limit outlive an uncommitted delete or undo.
            // On restart it would be applied to the wrong rows. A failed
            // clear needs a new explicit decision, never an implicit write.
            if (settings.Paused && settings.RememberHistory && proposed.RememberHistory &&
                proposed.CharacterLimit < settings.CharacterLimit) {
                if (historyRestoreCancelled || disk.HistoryDeletionFailed) {
                    FailedSettingsChange(proposed,L.T("清空未完成。请重试清空，再降低容量。"));
                    return;
                }
                if (dirty) {
                    SaveHistory();
                    if (dirty) {
                        FailedSettingsChange(proposed,L.T("历史未保存，容量未降低。请稍后重试。"));
                        return;
                    }
                }
            }
            bool rebind = liveCapture;
            if (rebind) Native.UnregisterHotKey(source.Handle, 1);
            if (rebind && !Native.RegisterHotKey(source.Handle, 1, candidateModifiers | 0x4000, candidateKey)) {
                Native.RegisterHotKey(source.Handle, 1, settings.HotkeyModifiers | 0x4000, settings.HotkeyKey);
                FailedSettingsChange(proposed, L.T("这个快捷键已被占用，请换一个。原快捷键仍保留。")); return;
            }
            // Nothing destructive (including a lower character limit) runs
            // before the preferences file has been committed successfully.
            if (!disk.TrySaveSettings(proposed)) {
                if (rebind) {
                    Native.UnregisterHotKey(source.Handle, 1);
                    Native.RegisterHotKey(source.Handle, 1, settings.HotkeyModifiers | 0x4000, settings.HotkeyKey);
                }
                FailedSettingsChange(proposed, disk.Error);
                return;
            }
            CancelPanelSave();
            settings.HotkeyModifiers = proposed.HotkeyModifiers;
            settings.HotkeyKey = proposed.HotkeyKey;
            if(keyboardMonitor!=null)keyboardMonitor.Enabled=false;
            DrainKeyboardInput();
            bool reducingLimit = proposed.CharacterLimit < settings.CharacterLimit;
            settings.CharacterLimit = proposed.CharacterLimit;
            settings.RecoverArchiveLimit = proposed.RecoverArchiveLimit;
            settings.ExcludedApps = proposed.ExcludedApps;
            settings.RememberHistory = proposed.RememberHistory;
            nativeCapture.Dispose();nativeCapture.Drain(ReceiveCommitted);DrainAdmitted(true);directHistory.Reset();
            ResetFieldAdmission();
            if(!settings.Paused)PrepareCapture();
            if(keyboardMonitor!=null)keyboardMonitor.Enabled=!settings.Paused;
            pendingPaste=null; pendingPasteSerial=-1; pasteHints.Reset();
            nextPasteBaseline=null;assemblingPasteBaseline=null;pendingPasteBaseline=null;pendingPasteConsumed=0;
            bool needsTrim = history.Characters > settings.CharacterLimit;
            // A clock adjustment can put older timestamps at the front.
            // Apply the same stable order used after reopening the archive.
            if (reducingLimit && needsTrim)
                OrderArchiveForReduction();
            history.Limit = settings.CharacterLimit; history.Trim(); history.ResetSession(); epoch++;
            typing.Clear(); retiredTyping.Clear(); protectedWindow=IntPtr.Zero;
            if (!settings.RememberHistory) {
                dirty = false;
                try { disk.DeleteHistory(); HistoryRemoved(); }
                catch {
                    RefreshList();
                    Find<TextBlock>("SettingsStatus").Text = L.T(HistoryRemovalWarning);
                    return;
                }
            } else {
                // Unchanged settings are not a history edit. In particular a
                // temporarily unavailable archive should not block a clean exit.
                dirty = dirty || needsTrim || (enabling && history.Entries.Count != 0);
                if (dirty) SaveHistory();
            }
            RefreshList();
            try { SetStartup(Find<CheckBox>("StartupCheck").IsChecked == true); }
            catch { Find<TextBlock>("SettingsStatus").Text = L.T("部分设置写入失败，请检查目录权限后重试。"); return; }
            if(disk.Error!=null){Find<TextBlock>("SettingsStatus").Text=disk.Error;return;}
            tray.Text = L.T("拾字 · ") + HotkeyLabel(settings.HotkeyModifiers, settings.HotkeyKey);
            Find<TextBlock>("EmptyShortcut").Text = HotkeyLabel(settings.HotkeyModifiers, settings.HotkeyKey) + L.T("    随时呼出");
            CloseSettings(); Notify(L.T("设置已保存"));
        }
        public static string HotkeyLabel(uint mods, uint key) {
            var labels = new List<string>();
            if ((mods & 2) != 0) labels.Add("Ctrl"); if ((mods & 1) != 0) labels.Add("Alt");
            if ((mods & 4) != 0) labels.Add("Shift"); if ((mods & 8) != 0) labels.Add("Win");
            labels.Add(key == 192 ? "`" : key == 32 ? "Space" : KeyInterop.KeyFromVirtualKey((int)key).ToString());
            return String.Join(" + ", labels);
        }
    }
}
