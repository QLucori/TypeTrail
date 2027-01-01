using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace TypeTrail {
    internal static partial class HistoryRecoveryTests {
        static object PendingPanelSave(Controller c) {
            object job=Field<object>(c,"panelSave");
            if(job==null) throw new Exception("Expected a detached panel snapshot");
            return job;
        }
        static void AwaitPanelSave(object job) {
            var ready=job.GetType().GetField("Ready",Private);
            var time=Stopwatch.StartNew();
            while(!(bool)ready.GetValue(job)) {
                if(time.ElapsedMilliseconds>12000) throw new TimeoutException("Panel save preparation");
                Thread.Sleep(1);
            }
        }
        static List<Entry> PausedRows(int n) {
            var time=new DateTime(2026,12,12,8,0,0,DateTimeKind.Local);
            var rows=new List<Entry>();
            for(int i=0;i<n;i++) {
                var row=Draft("行"+i,"上次"+i);
                row.Updated=time.AddSeconds(-i);
                row.Created=row.Updated.AddMinutes(-3);
                rows.Add(row);
            }
            return rows;
        }
        static void PausedPanelTests(string folder) {
            var store=new DiskStore(folder);
            var rows=PausedRows(2200);
            var clone=rows[0].CopyForPanelSave();
            clone.Versions[0].Text="different";
            clone.Versions.Clear();
            Check(rows[0].Versions.Count==1 && rows[0].Versions[0].Text=="上次0" &&
                clone.Id==rows[0].Id && clone.Created==rows[0].Created,
                "panel snapshots own their revision list and revision objects and keep identity");
            if(!store.TrySaveSettings(new Settings{Paused=true,Language="zh",FirstRun=false,HistoryFormat=3,CharacterLimit=500000})
                || !store.SaveHistory(rows)) throw new IOException(store.Error);
            string path=Path.Combine(folder,"history.dat");
            byte[] original=File.ReadAllBytes(path);
            PersistenceView(folder,(c,w)=>{
                Field<DispatcherTimer>(c,"tick").Stop();
                var h=Field<History>(c,"history");
                var disk=Field<DiskStore>(c,"disk");
                Call(c,"DeleteSelected");Call(c,"SaveDueHistory");
                object deleted=PendingPanelSave(c);
                Check(Field<bool>(c,"dirty") && h.Entries.Count==2199 && original.SequenceEqual(File.ReadAllBytes(path)),
                    "large deletion stays dirty and leaves the last good archive until UI commit");
                Call(c,"UndoDelete");
                AwaitPanelSave(deleted);
                Call(c,"SaveDueHistory");
                object restored=PendingPanelSave(c);
                Check(!ReferenceEquals(deleted,restored) && h.Entries.Count==2200 && original.SequenceEqual(File.ReadAllBytes(path)),
                    "undo supersedes the pending deletion before commit");
                AwaitPanelSave(restored);Call(c,"SaveDueHistory");
                var loaded=store.LoadHistory();
                Check(!Field<bool>(c,"dirty") && loaded.Select(x=>x.Id).SequenceEqual(rows.Select(x=>x.Id)) &&
                    loaded.Select(x=>x.Versions[0].Text).SequenceEqual(rows.Select(x=>x.Versions[0].Text)),
                    "latest edit commits all IDs and revisions in order");
                original=File.ReadAllBytes(path);
                Call(c,"DeleteSelected");Call(c,"SaveDueHistory");AwaitPanelSave(PendingPanelSave(c));
                using(LockPersistence(folder,"history.dat"))Call(c,"SaveDueHistory");
                Check(disk.HistoryWriteFailed && Field<bool>(c,"dirty") && original.SequenceEqual(File.ReadAllBytes(path)),
                    "locked panel commit preserves original and reports pending");
                Call(c,"SaveDueHistory");AwaitPanelSave(PendingPanelSave(c));Call(c,"SaveDueHistory");
                Check(!disk.HistoryWriteFailed && !Field<bool>(c,"dirty") && store.LoadHistory().Count==2199,
                    "retry after sharing violation commits exactly one deletion");
                Call(c,"UndoDelete");Call(c,"SaveDueHistory");
                var pending=PendingPanelSave(c);
                Call(c,"DeleteSelected");
                bool saved=(bool)Call(c,"SaveBeforeExit",true);
                AwaitPanelSave(pending);Call(c,"SaveDueHistory");
                Check(saved && Field<object>(c,"panelSave")==null && !Field<bool>(c,"dirty") &&
                    store.LoadHistory().Select(x=>x.Id).SequenceEqual(h.Entries.Select(x=>x.Id)),
                    "exit saves the latest edit even when an older undo is still preparing");
                Call(c,"UndoDelete");Call(c,"SaveDueHistory");
                pending=PendingPanelSave(c);
                Call(c,"ClearHistory");Call(c,"ClearHistory");
                AwaitPanelSave(pending);Call(c,"SaveDueHistory");
                Check(!File.Exists(path) && !File.Exists(path+".tmp") && h.Entries.Count==0 && !Field<bool>(c,"dirty") &&
                    Field<object>(c,"panelSave")==null,"finished preparation cannot resurrect cleared history");
            });
            if(!store.SaveHistory(rows))throw new IOException(store.Error);
            PersistenceView(folder,(c,w)=>{
                Field<DispatcherTimer>(c,"tick").Stop();
                Call(c,"DeleteSelected");Call(c,"SaveDueHistory");
                var pending=PendingPanelSave(c);
                Call(c,"OpenSettings");
                ((CheckBox)w.FindName("RememberCheck")).IsChecked=false;
                Call(c,"SaveSettings");
                AwaitPanelSave(pending);Call(c,"SaveDueHistory");
                Check(!store.LoadSettings().RememberHistory && !File.Exists(path) && Field<object>(c,"panelSave")==null,
                    "turning retention off discards any previously prepared bytes");
            });
            if(!store.TrySaveSettings(new Settings{Paused=true,FirstRun=false,HistoryFormat=3}) ||
               !store.SaveHistory(PausedRows(4)))throw new IOException(store.Error);
            PersistenceView(folder,(c,w)=>{
                Call(c,"DeleteSelected");Call(c,"SaveDueHistory");
                Check(Field<object>(c,"panelSave")==null && !Field<bool>(c,"dirty") && store.LoadHistory().Count==3,
                    "small edits keep the original immediate save");
            });
            var last=File.ReadAllBytes(path);
            Check(!store.CommitHistory(null) && store.HistoryWriteFailed && last.SequenceEqual(File.ReadAllBytes(path)),
                "failed preparation never replaces the last readable file with empty bytes");
            using(LockPersistence(folder,"history.dat"))store.LoadHistory();
            Check(store.HistoryReadPending && !store.CommitHistory(last) && last.SequenceEqual(File.ReadAllBytes(path)),
                "unresolved recovery also blocks a prepared commit");
        }
    }
}
