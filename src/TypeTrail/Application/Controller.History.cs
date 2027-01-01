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
    // One controller owns the state; this file contains its history responsibilities.
    internal sealed partial class Controller {
        void DeleteSelected() {
            if (migrationBlocked) {
                Notify(L.T("旧历史尚未完成备份，请检查数据目录后重新打开拾字"));
                return;
            }
            var entry = Find<ListBox>("HistoryList").SelectedItem as Entry;
            if (entry == null) return;
            deleted = entry; history.Entries.Remove(entry); history.ResetSession(); epoch++; MarkPanelEdit(); RefreshList(); Notify(L.T("已删除 · Ctrl + Z 可撤销上次删除"));
        }
        const string ClearExpired = "清空确认已过期，请重新确认。";
        long clearArmedTimestamp;
        long clearClickTimestamp;
        bool clearAwaitingConfirmation;
        void ExpireClearConfirmation() {
            if (clearArmed == DateTime.MinValue) return;
            long elapsed = Stopwatch.GetTimestamp() - clearArmedTimestamp;
            if (elapsed >= 0 && elapsed < 4L * Stopwatch.Frequency) {
                if (clearAwaitingConfirmation && !IsRapidActivation(clearClickTimestamp) && window != null) {
                    clearAwaitingConfirmation = false;
                    Find<Button>("ClearButton").Content = L.T("再点一次确认清空");
                }
                return;
            }
            clearAwaitingConfirmation = false;
            clearArmed = DateTime.MinValue;
            if (window == null) return;
            Find<Button>("ClearButton").Content = L.T("清空所有历史");
            var status = Find<TextBlock>("SettingsStatus");
            if (String.IsNullOrEmpty(status.Text)) status.Text = L.T(ClearExpired);
        }
        void HistoryRemoved() {
            if (migrationBlocked || historyRestoreCancelled) pendingNotice = null;
            migrationBlocked = false;
            historyRestoreCancelled = false;
        }
        void ClearHistory() {
            ExpireClearConfirmation();
            if (clearArmed == DateTime.MinValue) {
                // Keep the existing empty sentinel. Elapsed time comes solely
                // from the monotonic clock, including on a delayed second click.
                clearArmedTimestamp = Stopwatch.GetTimestamp();
                clearAwaitingConfirmation = false;
                clearArmed = DateTime.UtcNow;
                Find<Button>("ClearButton").Content = L.T("再点一次确认清空");
                var status = Find<TextBlock>("SettingsStatus");
                if (status.Text == L.T(ClearExpired)) status.Text = "";
                return;
            }
            CancelPanelSave();
            historyRestoreCancelled=true;
            DiscardCaptureForClear();
            epoch++; lastInput = 0; history.Clear(); directHistory.Reset(); deleted = null; dirty = false;
            pendingPaste=null; pendingPasteSerial=-1; pasteHints.Reset();
            if (captureState == "partial") ResetSessionStatus();
            clearArmed = DateTime.MinValue;
            try { disk.DeleteHistory(); HistoryRemoved(); }
            catch { Find<TextBlock>("SettingsStatus").Text = L.T("内存已清空，但磁盘文件删除失败。"); }
            // Even on a sharing violation, drop the old list snapshot and
            // selected text. A failed clear must not silently restore either.
            RefreshList();
            WriteHistoryState(true);
            Find<Button>("ClearButton").Content = L.T("清空所有历史");
            if (!historyRestoreCancelled) Find<TextBlock>("SettingsStatus").Text = L.T("历史已清空。");
            if(!settings.Paused) StartWorker();
        }
        void DiscardCaptureForClear() {
            // Clear is a capture boundary too: neither a native tail nor an
            // already queued worker IME finalization may resurrect old history.
            if(keyboardMonitor!=null){keyboardMonitor.Enabled=false;keyboardMonitor.Clear();}
            nativeCapture.Dispose();
            nativeCapture.Drain(delegate(CommittedInput input,string sourceName) {});
            StopWorker();
            typing.Clear(); retiredTyping.Clear(); pendingPaste=null;
            ResetFieldAdmission();
            pendingPasteSerial=-1; pasteHints.Reset();
            nextPasteBaseline=null;assemblingPasteBaseline=null;pendingPasteBaseline=null;pendingPasteConsumed=0;
            protectedWindow=IntPtr.Zero; inputCanInsert=false;
            if(!settings.Paused)PrepareCapture();
            if(keyboardMonitor!=null)keyboardMonitor.Enabled=!settings.Paused;
        }
        // Only for manual delete/undo with recording paused. No background
        // writer. A discarded job cannot recreate a cleared file.
        sealed class PanelSave {
            List<Entry> snapshot;
            internal volatile bool Ready;
            internal byte[] Result;
            internal bool Superseded;
            internal PanelSave(List<Entry> entries) {
                snapshot = new List<Entry>(entries.Count);
                foreach (var row in entries)
                    snapshot.Add(row == null ? null : row.CopyForPanelSave());
            }
            internal void Prepare(object unused) {
                try { Result = DiskStore.PrepareHistory(snapshot); }
                finally { snapshot = null; Ready = true; }
            }
        }
        bool panelEdited;
        PanelSave panelSave;
        void MarkPanelEdit() {
            if (panelSave != null) panelSave.Superseded = true;
            panelEdited = settings.Paused && (!dirty || panelEdited);
            dirty = true;
        }
        void CancelPanelSave() {
            panelEdited = false;
            panelSave = null;
        }
        void SaveDueHistory() {
            if (!dirty || disposed) return;
            if (!panelEdited || !settings.Paused || !settings.RememberHistory ||
                disk.HistoryReadPending || migrationBlocked || historyRestoreCancelled ||
                (history.Entries.Count < 2000 && history.Characters < 50000)) {
                SaveHistory();
                return;
            }
            if (panelSave != null) {
                if (!panelSave.Ready) return;
                if (!panelSave.Superseded) {
                    var completed = panelSave;
                    panelSave = null;
                    WriteHistory(completed);
                    return;
                }
                panelSave = null;
            }
            var next = new PanelSave(history.Entries);
            if (ThreadPool.QueueUserWorkItem(next.Prepare)) panelSave = next;
            else SaveHistory();
        }
        void SaveHistory() {
            // Explicit saves, close and shutdown remain synchronous barriers.
            CancelPanelSave();
            WriteHistory(null);
        }
        void WriteHistory(PanelSave completed) {
            lastSave = DateTime.UtcNow;
            if (!settings.RememberHistory) { dirty = false; return; }
            if(migrationBlocked)return;
            bool wasFailed = disk.HistoryWriteFailed;
            if (completed == null ? disk.SaveHistory(history.Entries) : disk.CommitHistory(completed.Result)) {
                panelEdited = false;
                dirty = false;
                lastSuccessfulHistorySave = DateTime.UtcNow;
                // After a failed clear of an already readable file, replacing
                // that file with new drafts finishes removal of its old data.
                // A pending read remains protected by DiskStore.SaveHistory.
                if (historyRestoreCancelled) {
                    historyRestoreCancelled = false;
                    if (window != null) {
                        var status = Find<TextBlock>("SettingsStatus");
                        if (status.Text == L.T("内存已清空，但磁盘文件删除失败。")) status.Text = "";
                    }
                    UpdateUsage();
                }
            }
            else if (!endingSession && !wasFailed && !disk.HistoryReadPending && window != null && window.IsVisible) Notify(disk.Error);
            if (wasFailed != disk.HistoryWriteFailed) UpdateUsage();
            WriteHistoryState(true);
        }
        List<Entry> ValidateLoadedHistory(List<Entry> loaded) {
            var valid=loaded.Where(e=>e.InputOnly).ToList();
            if(valid.Count==loaded.Count && settings.RememberHistory) {
                // A missing/stale preference marker does not make confirmed
                // input into an old document snapshot.
                if(settings.HistoryFormat<3){settings.HistoryFormat=3;disk.SaveSettings(settings);}
                return valid;
            }
            if(settings.HistoryFormat<3 || loaded.Any(e=>!e.InputOnly)) {
                int archived=loaded.Count-valid.Count;
                if(disk.ArchiveSnapshotHistory(settings.RememberHistory,valid)) {
                    settings.HistoryFormat=3;
                    disk.SaveSettings(settings);
                    if(archived>0)pendingNotice=L.T("已备份并移出 ")+archived+L.T(" 条旧版快照；现在只记录新增输入");
                }else{migrationBlocked=true;settings.Paused=true;pendingNotice=L.T("旧历史备份未完成，已暂停记录；原文件保持不变");}
                return valid;
            }
            return valid;
        }
        void RestoreMissingLimit(int savedUnits) {
            if (!settings.RecoverArchiveLimit || migrationBlocked) return;
            int limit = Math.Min(500000, Math.Max(settings.CharacterLimit, savedUnits));
            history.Limit = settings.CharacterLimit = limit;
            settings.RecoverArchiveLimit = false;
            disk.TrySaveSettings(settings);
        }
        // During a deliberate archive reduction, prefer the same complete
        // revisions that appear first in the version menu. Preserve ties.
        void OrderArchiveForReduction() {
            history.Entries = history.Entries.OrderByDescending(row => row.Updated).ToList();
            foreach (var row in history.Entries) {
                if (row.Versions != null && row.Versions.Count > 1)
                    row.Versions = row.GetDisplayVersions();
            }
        }
        void RetryHistoryLoad() {
            if(!disk.HistoryReadPending || !settings.RememberHistory || migrationBlocked || historyRestoreCancelled || DateTime.UtcNow<nextHistoryRetry)return;
            historyRetryCount++;nextHistoryRetry=DateTime.UtcNow.AddSeconds(Math.Min(30,1<<Math.Min(historyRetryCount,5)));
            var loaded=disk.LoadHistory();
            if(disk.HistoryReadPending){WriteHistoryState();return;}
            recordsAtLoad=loaded.Count;var restored=ValidateLoadedHistory(loaded);
            RestoreMissingLimit(restored.Sum(row => row.CharacterCount));
            if(migrationBlocked){if(keyboardMonitor!=null)keyboardMonitor.Enabled=false;nativeCapture.Dispose();StopWorker();}
            var seen=new HashSet<string>(StringComparer.Ordinal);
            history.Entries=history.Entries.Concat(restored).Where(e=>seen.Add(e.Id)).OrderByDescending(e=>e.Updated).ToList();
            // Capacity may have been reduced while access to the original was
            // blocked. Commit a real trim only after a successful full read.
            if (!migrationBlocked && history.Characters > history.Limit) {
                OrderArchiveForReduction();
                dirty = true;
            }
            history.Trim();listDirty=true;
            if(dirty && !migrationBlocked)SaveHistory();
            if(window!=null)RefreshList();
            Notify(migrationBlocked?pendingNotice:L.T("历史已恢复"));WriteHistoryState(true);
        }
        void WriteHistoryState(bool force=false) {
            if(!force && DateTime.UtcNow<nextHistoryState)return;
            nextHistoryState=DateTime.UtcNow.AddSeconds(1);
            int visible=-1;bool filter=false;
            if(window!=null){visible=Find<ListBox>("HistoryList").Items.Count;filter=Find<TextBox>("SearchBox").Text.Trim().Length>0;}
            HistoryState.Save(disk.Folder,pid,recordsAtLoad,history.Entries.Count,visible,filter,disk.HistoryReadPending,dirty,lastSuccessfulHistorySave,initialHistoryReadFailed,historyRetryCount,firstShownRecords,firstShownFilter);
        }
    }
}
