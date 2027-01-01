using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace TypeTrail {
    internal static partial class HistoryRecoveryTests {
        static void PanelSafetyTests(string folder) {
            var root = new DirectoryInfo(folder);
            foreach (string lang in new[]{"zh","en"}) {
                IsolatedTest(root,lang,p=>CheckPanelClicks(p,lang));
            }
            IsolatedTest(root,"rollback",p=>CheckReducedLimit(p,9996,true));
            IsolatedTest(root,"filter-intent",CheckFilteredDelete);
            IsolatedTest(root,"replacement",CheckReplacement);
            IsolatedTest(root,"writer",CheckExclusiveCommit);
            IsolatedTest(root,"ordinary",p=>CheckReducedLimit(p,9996,false));
            IsolatedTest(root,"exact",p=>CheckReducedLimit(p,9994,true));
            IsolatedTest(root,"old-close",CheckCloseOwner);
            IsolatedTest(root,"cancel-close",CheckCancelledClose);
            IsolatedTest(root,"old-order",CheckArchiveOrder);
            IsolatedTest(root,"clear-pending",CheckExitWithPartialClear);
            IsolatedTest(root,"migration-readonly",CheckMigrationEdits);
            IsolatedTest(root,"reduce-after-delete",p=>CheckPendingReduction(p,false));
            IsolatedTest(root,"reduce-after-undo",p=>CheckPendingReduction(p,true));
        }
        static void CheckPendingReduction(string folder, bool undo) {
            var disk=new DiskStore(folder);
            var seed=new List<Entry>{SafetyRow("A",new string('A',4500),3),
                SafetyRow("B",new string('B',4500),2),SafetyRow("C",new string('C',4500),1)};
            foreach (var item in seed)
                item.Versions.Add(new Revision { Text="abc",Saved=item.Updated.AddMinutes(-1) });
            if (!disk.TrySaveSettings(new Settings {Language="zh",FirstRun=false,Paused=true,HistoryFormat=3,CharacterLimit=50000}) ||
                !disk.SaveHistory(seed)) throw new IOException(disk.Error);
            PersistenceView(folder,(c,w)=>{
                var h=Field<History>(c,"history");
                var file=Path.Combine(folder,"history.dat");
                var status=(TextBlock)w.FindName("SettingsStatus");
                Call(c,"DeleteSelected");
                if (undo) { Call(c,"SaveHistory");Call(c,"UndoDelete"); }
                string original=String.Join("",disk.LoadHistory().Select(x=>x.Id));
                var originalBytes=File.ReadAllBytes(file);
                var pending=Field<Entry>(c,"deleted");
                string expected=undo?"ABC":"BC";
                int units=undo?13509:9006;
                Call(c,"OpenSettings");
                var combo=(ComboBox)w.FindName("LimitCombo");
                combo.SelectedItem=combo.Items.Cast<ComboBoxItem>().Single(x=>(string)x.Tag=="10000");
                using (DiskStore.BeginWrite(file)) {
                    Call(c,"SaveSettings");Call(c,"SaveSettings");
                    Check(Field<bool>(c,"dirty") && h.Limit==50000 && h.Characters==units &&
                        disk.LoadSettings().CharacterLimit==50000 && Field<Entry>(c,"deleted")==pending &&
                        status.Text.Contains("容量未降低") &&
                        ((FrameworkElement)w.FindName("SettingsOverlay")).Visibility==Visibility.Visible,
                        "a blocked commit prevents reduction even on retry, undo="+undo);
                    Check(File.ReadAllBytes(file).SequenceEqual(originalBytes) &&
                        String.Join("",disk.LoadHistory().Select(x=>x.Id))==original && original!=expected,
                        "a restart cannot apply a lower limit to unedited rows, undo="+undo);
                }
                Call(c,"SaveSettings");
                var read=disk.LoadHistory();
                Check(!Field<bool>(c,"dirty") && h.Limit==10000 && h.Characters==Math.Min(10000,units) &&
                    disk.LoadSettings().CharacterLimit==10000 && String.Join("",read.Select(x=>x.Id))==expected &&
                    read.Count==h.Entries.Count && read.Zip(h.Entries,EqualRecord).All(x=>x),
                    "an explicit retry commits the intended rows after release, undo="+undo);
            });
        }
        static void CheckCloseOwner(string folder) {
            SeedPersistence(folder);
            using (var c=new Controller(folder,ProfileIdentity.Key(folder),false,true,false)) {
                Field<System.Windows.Threading.DispatcherTimer>(c,"tick").Stop();
                Call(c,"EnsureWindow");
                var a=Field<Window>(c,"window");
                var button=(Button)a.FindName("CloseButton");
                int closed=0;
                a.Closed+=delegate{closed++;};
                a.Close();a.Close();
                Call(c,"Hide");
                Call(c,"EnsureWindow");Call(c,"RefreshList");
                var b=Field<Window>(c,"window");
                var search=(TextBox)b.FindName("SearchBox");
                search.Text="synthetic";
                LocalPanelClick(button);
                b.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,new Action(delegate{}));
                Check(closed==1 && b!=a && b==Field<Window>(c,"window") && !b.IsVisible &&
                    search.Text=="synthetic" && ((ListBox)b.FindName("HistoryList")).Items.Count==1,
                    "queued and direct close events from an old panel cannot close its replacement");
                b.Close();
                b.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,new Action(delegate{}));
                Check(Field<Window>(c,"window")==null,"the current panel still honors its own close request");
            }
        }
        static void CheckCancelledClose(string folder) {
            SeedPersistence(folder);
            using(var c=new Controller(folder,ProfileIdentity.Key(folder),false,true,false)) {
                Call(c,"EnsureWindow");
                var w=Field<Window>(c,"window");
                int attempts=0,closed=0;
                w.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e) {
                    if (++attempts==1) e.Cancel=true;
                };
                w.Closed+=delegate{closed++;};
                c.Dispose();c.Dispose();
                Check(attempts==2 && closed==1 && Field<Window>(c,"window")==null,
                    "one cancellation does not leak the final panel or cause a double close");
            }
        }
        static void CheckArchiveOrder(string folder) {
            var disk=new DiskStore(folder);
            var entry=SafetyRow("one",new string('z',9995),1);
            var t=entry.Updated;
            entry.Versions.Add(new Revision { Text="old-A",Saved=t.AddDays(-1) });
            entry.Versions.Add(new Revision { Text="new-B",Saved=t });
            entry.Versions.Add(new Revision { Text="new-C",Saved=t });
            var entries=new List<Entry>{entry};
            string exported=ExportText(new HistoryExport(entries,null,null,true,false,t));
            Check(exported.Contains("new-B") && exported.IndexOf("new-B",StringComparison.Ordinal) <
                exported.IndexOf("new-C",StringComparison.Ordinal) && exported.IndexOf("new-C",StringComparison.Ordinal) <
                exported.IndexOf("old-A",StringComparison.Ordinal) && entry.Versions[0].Text=="old-A",
                "export follows menu order and preserves ties without reordering the source");
            if(!disk.TrySaveSettings(new Settings {Language="zh",FirstRun=false,Paused=true,HistoryFormat=3,CharacterLimit=50000})
                || !disk.SaveHistory(entries)) throw new IOException(disk.Error);
            PersistenceView(folder,(c,w)=>{
                var choices=((ComboBox)w.FindName("VersionCombo")).Items.Cast<ComboBoxItem>().Skip(1).ToList();
                Check(choices.Count==3 && choices.Select(x=>(string)x.Content).Distinct().Count()==3 &&
                    choices.All(x=>x.ToolTip!=null) && ((Revision)choices[0].Tag).Text=="new-B",
                    "revisions at identical clock times have distinguishable labels");
                Call(c,"OpenSettings");
                var limit=(ComboBox)w.FindName("LimitCombo");
                limit.SelectedItem=limit.Items.Cast<ComboBoxItem>().Single(x=>(string)x.Tag=="10000");
                Call(c,"SaveSettings");
                Check(disk.LoadHistory().Single().Versions.Single().Text=="new-B",
                    "reducing the archive to one complete revision keeps the first menu item on restart");
            });
        }
        static void CheckExitWithPartialClear(string folder) {
            SeedPersistence(folder);
            PersistenceView(folder,(c,w)=>{
                var file=Path.Combine(folder,"history.dat");
                var original=File.ReadAllBytes(file);
                Call(c,"OpenSettings");
                using(var held=LockPersistence(folder,"history.dat")) {
                    Call(c,"ClearHistory");Call(c,"ClearHistory");
                    Check(Field<bool>(c,"historyRestoreCancelled") && !(bool)Call(c,"SaveBeforeExit",true)
                        && !(bool)Call(c,"SaveBeforeExit",false),
                        "a failed explicit clear is not reported as a clean exit or a successful logoff write");
                }
                Call(c,"CloseSettings");Call(c,"OpenSettings");
                Check(((TextBlock)w.FindName("SettingsStatus")).Text.Length>0 && !(bool)Call(c,"SaveBeforeExit",true)
                    && File.ReadAllBytes(file).SequenceEqual(original),
                    "releasing a lock does not silently clear history or dismiss the warning");
                ((ComboBox)w.FindName("LimitCombo")).SelectedIndex=0;
                Call(c,"SaveSettings");
                Check(new DiskStore(folder).LoadSettings().CharacterLimit==50000 &&
                    Field<bool>(c,"historyRestoreCancelled") && File.ReadAllBytes(file).SequenceEqual(original),
                    "an incomplete clear cannot be bypassed by lowering the capacity");
                Call(c,"ClearHistory");Call(c,"ClearHistory");
                Check((bool)Call(c,"SaveBeforeExit",true) && !File.Exists(file),
                    "another explicit clear completes removal before a clean exit");
            });
        }
        static void CheckMigrationEdits(string folder) {
            SeedPersistence(folder,true,true);
            var original=File.ReadAllBytes(Path.Combine(folder,"history.dat"));
            using(var held=LockPersistence(folder,"history.dat.tmp")) {
                PersistenceView(folder,(c,w)=>{
                    held.Dispose();
                    var button=(Button)w.FindName("DeleteButton");
                    LocalPanelClick(button);
                    Call(c,"DeleteSelected");
                    Check(Field<bool>(c,"migrationBlocked") && !button.IsEnabled &&
                        Field<History>(c,"history").Entries.Count==1 && !Field<bool>(c,"dirty") &&
                        Field<Entry>(c,"deleted")==null && (bool)Call(c,"SaveBeforeExit",true) &&
                        File.ReadAllBytes(Path.Combine(folder,"history.dat")).SequenceEqual(original),
                        "blocked migration preserves the visible row and cannot trap ordinary exit after a delete");
                });
            }
        }
        static void CheckExclusiveCommit(string folder) {
            string path=Path.Combine(folder,"history.dat");
            var first=new DiskStore(folder);
            var other=new DiskStore(folder);
            var records=new List<Entry>{SafetyRow("A","alpha",0)};
            if (!first.SaveHistory(records)) throw new IOException(first.Error);
            other.LoadHistory();
            var settings=new Settings{Language="zh",FirstRun=false,Paused=true,HistoryFormat=3};
            using(DiskStore.BeginWrite(path)) {
                File.WriteAllText(path+".tmp","active");
                Check(!other.SaveHistory(new List<Entry>()) && other.HistoryWriteFailed &&
                    File.ReadAllText(path+".tmp")=="active","a concurrent writer cannot replace a staged history");
                bool refused=false;
                try { other.DeleteHistory(); } catch(IOException) {refused=true;}
                Check(refused && other.HistoryDeletionFailed && File.ReadAllText(path+".tmp")=="active" &&
                    first.LoadHistory().Single().Id=="A","clear fails without disturbing an active commit");
                Check(first.TrySaveSettings(settings),"different files can be committed independently");
            }
            using(DiskStore.BeginWrite(Path.Combine(folder,"SETTINGS.JSON"))) {
                settings.Language="en";
                Check(!other.TrySaveSettings(settings) && first.LoadSettings().Language=="zh",
                    "a settings write conflict is detected across path casing");
            }
            Check(other.SaveHistory(new List<Entry>()) && !other.HistoryWriteFailed &&
                first.LoadHistory().Count==0 && !File.Exists(path+".tmp") &&
                other.TrySaveSettings(settings) && first.LoadSettings().Language=="en",
                "retry after release commits both files");
        }
        static void CheckReplacement(string folder) {
            string original=Path.Combine(folder,"synthetic.bin"), staged=original+".tmp";
            const int transient=unchecked((int)0x80070497);
            foreach(int failures in new[]{0,1,2,3}) {
                File.WriteAllText(original,"one");File.WriteAllText(staged,"two");
                int calls=0;
                bool rejected=false;
                try {
                    DiskStore.ReplaceExisting(staged,original,(s,d,b)=>{
                        if(s!=staged || d!=original || b!=null)throw new Exception("Incorrect replacement path");
                        if(++calls<=failures)throw new IOException("controlled",transient);
                        File.Replace(s,d,b);
                    });
                } catch(IOException ex){if(ex.HResult!=transient)throw;rejected=true;}
                Check(calls==Math.Min(failures+1,3) && rejected==(failures==3) &&
                    (rejected ? File.ReadAllText(original)=="one" && File.ReadAllText(staged)=="two"
                              : File.ReadAllText(original)=="two" && !File.Exists(staged)),
                    "atomic replacement with "+failures+" controlled 1175 errors preserves transaction boundaries");
            }
            foreach(int code in new[]{5,32,33,112,1176,1177}) {
                int calls=0;
                var simulated=new IOException("controlled",unchecked((int)0x80070000)|code);
                bool same=false;
                try { DiskStore.ReplaceExisting(staged,original,(s,d,b)=>{calls++;throw simulated;}); }
                catch(IOException ex) {same=Object.ReferenceEquals(ex,simulated);}
                Check(same && calls==1 && File.ReadAllText(original)=="one" && File.ReadAllText(staged)=="two",
                    "non-retryable failure is reported immediately without changing files "+code);
            }
        }
        // Only route a local click. No system keys, actual mouse, or desktop focus.
        static void LocalPanelClick(Button button) {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
        }
        static void LocalPanelPress(Button button) {
            var args=new System.Windows.Input.MouseButtonEventArgs(
                System.Windows.Input.Mouse.PrimaryDevice,0,System.Windows.Input.MouseButton.Left) {
                RoutedEvent=UIElement.PreviewMouseLeftButtonDownEvent, Source=button };
            button.RaiseEvent(args);
            if(args.Handled)throw new Exception("First press unexpectedly consumed");
        }
        static Entry SafetyRow(string id,string text,int offset) {
            var item = Draft(text);
            item.Id=id;
            item.Updated=item.Created=new DateTime(2026,1,1,12,0,0,DateTimeKind.Local).AddSeconds(offset);
            return item;
        }
        static void CheckFilteredDelete(string folder) {
            var store = new DiskStore(folder);
            var data = new List<Entry>{SafetyRow("A","alpha",3),SafetyRow("B","bravo",2),SafetyRow("C","charlie",1)};
            if(!store.TrySaveSettings(new Settings{Language="zh",FirstRun=false,Paused=true,HistoryFormat=3}) ||
                !store.SaveHistory(data)) throw new IOException(store.Error);
            PersistenceView(folder,(c,w)=>{
                var h=Field<History>(c,"history");
                var list=(ListBox)w.FindName("HistoryList");
                var delete=(Button)w.FindName("DeleteButton");
                var query=(TextBox)w.FindName("SearchBox");
                LocalPanelClick(delete);
                list.SelectedItem=h.Entries.Single(row=>row.Id=="C");
                query.Text="bravo";
                LocalPanelClick(delete);
                Check(((Entry)list.SelectedItem).Id=="B" && h.Entries.Count==2 && Field<Entry>(c,"deleted").Id=="A",
                    "a filter cannot transfer a deliberate selection to another delete target");
                Set(c,"lastDeleteClick",Stopwatch.GetTimestamp()-2L*Stopwatch.Frequency);
                LocalPanelClick(delete);
                Check(h.Entries.Count==2,"an overdue queued delete waits for the panel to process background work");
                Set(c,"lastDeleteClick",Stopwatch.GetTimestamp()-2L*Stopwatch.Frequency);
                LocalPanelPress(delete);
                Call(c,"AdvanceDestructiveActions");
                LocalPanelClick(delete);
                Check(h.Entries.Count==2 && Field<Entry>(c,"deleted").Id=="A",
                    "a delete held through a background tick cannot consume an automatic selection");
                LocalPanelPress(delete);
                LocalPanelClick(delete);
                Check(h.Entries.Count==1 && h.Entries[0].Id=="C","a later deliberate delete succeeds after the panel updated");
            });
        }
        static void CheckPanelClicks(string folder,string language) {
            var store = new DiskStore(folder);
            var data = new List<Entry> {SafetyRow("A","same",3),SafetyRow("B","same",2),SafetyRow("C","same",1)};
            data[1].Versions.Add(new Revision {Text="old",Saved=data[1].Updated.AddSeconds(-1)});
            if(!store.TrySaveSettings(new Settings {Language=language,FirstRun=false,Paused=true,HistoryFormat=3}) ||
               !store.SaveHistory(data)) throw new IOException(store.Error);
            PersistenceView(folder,(c,w)=>{
                var list=(ListBox)w.FindName("HistoryList");
                var delete=(Button)w.FindName("DeleteButton");
                var clear=(Button)w.FindName("ClearButton");
                var h=Field<History>(c,"history");
                list.SelectedIndex=1;
                Check((string)delete.Content==L.T("删除整条") && (string)delete.ToolTip==L.T("删除这条记录及其全部旧稿"),
                    "delete identifies the full entry and its earlier versions "+language);
                LocalPanelClick(delete);LocalPanelClick(delete);LocalPanelClick(delete);
                Check(h.Entries.Select(x=>x.Id).SequenceEqual(new[]{"A","C"}) &&
                    Field<Entry>(c,"deleted").Id=="B","a rapid delete burst cannot consume the automatically selected row "+language);
                Call(c,"UndoDelete");
                Check(h.Entries.Select(x=>x.Id).SequenceEqual(new[]{"A","B","C"}) &&
                    h.Entries[1].Versions.Single().Text=="old","one undo restores the intended row and its revision "+language);
                LocalPanelClick(delete);
                list.SelectedItem=h.Entries.Single(x=>x.Id=="C");
                LocalPanelClick(delete);
                Check(h.Entries.Single().Id=="A","another deliberate selection is independently removable "+language);
                Call(c,"UndoDelete");Call(c,"SaveHistory");
                var original=File.ReadAllBytes(Path.Combine(folder,"history.dat"));
                LocalPanelClick(clear);LocalPanelClick(clear);
                Check(Field<DateTime>(c,"clearArmed")==DateTime.MinValue && h.Entries.Count==2,
                    "an inactive settings button cannot arm or confirm clearing "+language);
                Call(c,"OpenSettings");
                LocalPanelClick(clear);
                long stamp=Field<long>(c,"clearArmedTimestamp");
                LocalPanelClick(clear);LocalPanelClick(clear);
                Check(Field<long>(c,"clearArmedTimestamp")==stamp && Field<DateTime>(c,"clearArmed")!=DateTime.MinValue &&
                    h.Entries.Count==2 && File.ReadAllBytes(Path.Combine(folder,"history.dat")).SequenceEqual(original),
                    "repeated clear clicks preserve both data and the original deadline "+language);
                Set(c,"clearArmedTimestamp",Stopwatch.GetTimestamp()-5L*Stopwatch.Frequency);
                LocalPanelClick(clear);
                Check(h.Entries.Count==2 && Field<long>(c,"clearArmedTimestamp")!=stamp,
                    "late confirmation starts a fresh request "+language);
                Call(c,"CloseSettings");Call(c,"OpenSettings");LocalPanelClick(clear);
                Check(h.Entries.Count==2,"closing settings disarms confirmation "+language);
                long now=Stopwatch.GetTimestamp();
                Set(c,"clearClickTimestamp",now-2L*Stopwatch.Frequency);
                Set(c,"clearArmedTimestamp",now-2L*Stopwatch.Frequency);
                LocalPanelClick(clear);
                Check(h.Entries.Count==2 && (string)clear.Content==L.T("尚未清空，请稍候…"),
                    "queued click cannot both show and accept a confirmation "+language);
                LocalPanelPress(clear);
                Call(c,"AdvanceDestructiveActions");
                Check((string)clear.Content==L.T("再点一次确认清空"),"confirmation prompt changes when ready "+language);
                LocalPanelClick(clear);
                Check(h.Entries.Count==2 && File.ReadAllBytes(Path.Combine(folder,"history.dat")).SequenceEqual(original),
                    "a press that began before confirmation cannot clear on release "+language);
                LocalPanelPress(clear);
                LocalPanelClick(clear);
                Check(h.Entries.Count==0 && !File.Exists(Path.Combine(folder,"history.dat")),
                    "deliberate confirmation removes the synthetic archive "+language);
                LocalPanelClick(clear);
                Check(Field<DateTime>(c,"clearArmed")==DateTime.MinValue,
                    "a trailing click cannot re-arm an already cleared archive "+language);
            });
        }
        static void CheckReducedLimit(string folder,int length,bool rollback) {
            var disk=new DiskStore(folder);
            if(!disk.TrySaveSettings(new Settings {Language="zh",FirstRun=false,Paused=true,HistoryFormat=3,CharacterLimit=50000}))
                throw new IOException(disk.Error);
            bool exact=length==9994;
            string[] expected=exact ? new[]{"P","C","B","A"} : rollback ? new[]{"P","B","A"} : new[]{"P","C","B"};
            PersistenceView(folder,(c,w)=>{
                var h=Field<History>(c,"history");
                h.Entries.AddRange(new[] { SafetyRow("P",new string('A',length),3),SafetyRow("C","cc",rollback?-60:2),
                    SafetyRow("B","xx",1),SafetyRow("A","xx",1) });
                Call(c,"OpenSettings");
                var combo=(ComboBox)w.FindName("LimitCombo");
                combo.SelectedItem=combo.Items.Cast<ComboBoxItem>().Single(x=>(string)x.Tag=="10000");
                Call(c,"SaveSettings");
                Check(h.Entries.Select(x=>x.Id).SequenceEqual(expected),
                    "manual reduction uses stable archive order only for a real trim, rollback="+rollback+" exact="+exact);
                if(!exact) Check(disk.LoadHistory().Select(x=>x.Id).SequenceEqual(expected),
                    "reopening confirms the same retained identities after reduction, rollback="+rollback);
            });
        }
    }
}
