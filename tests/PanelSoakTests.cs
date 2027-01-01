using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Collections.Generic;
namespace TypeTrail {
    internal static partial class HistoryRecoveryTests {
        [DllImport("user32.dll")] static extern uint GetGuiResources(IntPtr process, uint flag);
        static void SettlePanel() {
            var dispatcher=Dispatcher.CurrentDispatcher;
            for(int i=0;i<2;i++){
                dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));
                GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
            }
        }
        static void PanelSoak(string folder) {
            var store=new DiskStore(folder);
            if(!store.TrySaveSettings(new Settings {FirstRun=false, Paused=true, Language="zh", HistoryFormat=3}))
                throw new Exception(store.Error);
            using(var c=new Controller(folder,ProfileIdentity.Key(folder),false,true,false))
            using(var process=Process.GetCurrentProcess()){
                Field<DispatcherTimer>(c,"tick").Stop();
                if(Field<bool>(c,"liveCapture") || Field<object>(c,"worker")!=null ||
                    Field<IntPtr>(c,"previousWindow")!=IntPtr.Zero)throw new Exception("Expected offline profile");
                var h=Field<History>(c,"history");
                var time=new DateTime(2026,12,29,12,0,0,DateTimeKind.Local);
                for(int i=0;i<450;i++){
                    var record=Draft("D"+i+" 中文 👩‍💻 MULTI\nLINE","restore-"+i,"restore-"+i+"b");
                    record.Updated=time.AddMinutes(-i);h.Entries.Add(record);
                }
                var ids=h.Entries.Select(x=>x.Id).ToArray();
                long baseUser=0,baseGdi=0;
                bool proper=true;int refreshes=0;
                for(int n=1;n<=160;n++){
                    Call(c,"EnsureWindow");
                    var w=Field<Window>(c,"window");
                    if(w.IsVisible)throw new Exception("Unexpected visible panel");
                    var content=(FrameworkElement)w.Content;
                    var search=(TextBox)w.FindName("SearchBox");
                    var text=(TextBox)w.FindName("DetailText");
                    var list=(ListBox)w.FindName("HistoryList");
                    var size=n%2==0?new Size(660,440):new Size(880,590);
                    Call(c,"RefreshList");
                    content.Measure(size);content.Arrange(new Rect(size));
                    Call(c,"ChangeLanguage",n%2==0?"en":"zh");
                    foreach(var query in new[]{"restore-1","NO_SUCH_RESULT","MULTI\nLINE","👩‍💻","D1","D10","restore-39",""}) {
                        search.Text=query;
                        Call(c,"RefreshList");
                        if(query=="NO_SUCH_RESULT")proper &= list.Items.Count==0 && text.Text=="";
                        else proper &= list.Items.Count>0 && text.Text.Contains(query);
                        c.Notify("synthetic");refreshes++;
                    }
                    list.SelectedIndex=n%h.Entries.Count;
                    Call(c,"DeleteSelected");Call(c,"UndoDelete");
                    proper &= h.Entries.Select(x=>x.Id).SequenceEqual(ids);
                    Call(c,"OpenSettings");Call(c,"CloseSettings");
                    Call(c,"OpenExportPanel");Call(c,"CloseExportPanel");
                    Call(c,"Hide");
                    Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));
                    if(n%20==0){
                        SettlePanel();process.Refresh();
                        long user=GetGuiResources(process.Handle,1),gdi=GetGuiResources(process.Handle,0);
                        if(n==20){baseUser=user;baseGdi=gdi;}
                        Console.WriteLine("SOAK cycles={0} USER={1} GDI={2} handles={3} managed-KiB={4}",n,user,gdi,process.HandleCount,GC.GetTotalMemory(false)/1024);
                        if(user>400 || gdi>400)throw new Exception("Resource ceiling reached");
                        proper &= user>0 && gdi>0 && user<=baseUser+12 && gdi<=baseGdi+12;
                    }
                }
                Check(proper && refreshes==1280,"160 hidden panels and 1280 queries keep text, order and GUI resources within bounds");
                var onDisk=store.LoadHistory();
                Check(!store.HistoryReadPending && onDisk.Count==h.Entries.Count && onDisk.Zip(h.Entries,EqualRecord).All(ok=>ok),
                    "160 hide/save cycles leave an exact disk snapshot of all 450 synthetic entries");
            }
        }
    }
}
