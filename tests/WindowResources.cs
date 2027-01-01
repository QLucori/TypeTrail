using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace TypeTrail {
    internal sealed partial class Controller {
        internal static Controller CreateOfflineController() {
            string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"case-"+Guid.NewGuid().ToString("N"));
            var store = new DiskStore(folder);
            if (!store.TrySaveSettings(new Settings { Paused=true,FirstRun=false,HistoryFormat=3,Language="zh",RememberHistory=false }))
                throw new IOException("Cannot create the temporary profile");
            var c = new Controller(folder,ProfileIdentity.Key(folder),false,true,false);
            c.tick.Stop();
            if(c.liveCapture || !c.settings.Paused || c.tick.IsEnabled || c.worker!=null ||
                c.previousWindow!=IntPtr.Zero || c.keyboardMonitor.Running || c.tray.Visible)
                throw new InvalidOperationException("Offline invariant failed");
            c.history.Entries.Add(new Entry{Text="test entry",Source="Demo",InputOnly=true});
            return c;
        }
        internal IntPtr PrepareOfflinePanel() {
            EnsureWindow();
            var hwnd = new WindowInteropHelper(window).Handle;
            if(!Native.IsWindow(hwnd) || window.IsVisible || window.IsActive || previousWindow!=IntPtr.Zero)
                throw new InvalidOperationException("Expected a hidden native panel");
            var root = (FrameworkElement)window.Content;
            RefreshList();
            root.Measure(new Size(880,590));root.Arrange(new Rect(0,0,880,590));root.UpdateLayout();
            return hwnd;
        }
        internal bool NotifyBurst(int count) {
            for(int i=0;i<count;i++) Notify("synthetic "+i);
            return toastTimer.IsEnabled && Find<Border>("Toast").Visibility==Visibility.Visible &&
                Find<TextBlock>("ToastText").Text=="synthetic "+(count-1);
        }
        internal bool TimedNotices() {
            PrepareOfflinePanel();
            toastTimer.Interval=TimeSpan.FromMilliseconds(30);
            if(!NotifyBurst(1000))return false;
            var watch=Stopwatch.StartNew();
            while(toastTimer.IsEnabled && watch.ElapsedMilliseconds<1200) {
                Thread.Sleep(5);WindowResources.Pump();
            }
            return !toastTimer.IsEnabled && Find<Border>("Toast").Visibility==Visibility.Collapsed;
        }
        internal bool PanelCycle() {
            IntPtr panel=PrepareOfflinePanel();
            if(!NotifyBurst(25))return false;
            Hide();
            return !Native.IsWindow(panel) && window==null && !toastTimer.IsEnabled && !closingPanel;
        }
        internal bool PanelCloseEdge(int mode) {
            IntPtr hwnd=IntPtr.Zero;
            if(mode==0)window=new Window();
            else hwnd=PrepareOfflinePanel();
            var panel=window;
            int closed=0;
            panel.Closed+=delegate {closed++;};
            if(mode==0 && new WindowInteropHelper(panel).Handle!=IntPtr.Zero)throw new Exception("Expected an uninitialized handle");
            try {
                if(mode==1) {
                    closingPanel=true;
                    try { panel.Close(); }
                    finally { closingPanel=false; }
                }
                if(mode==2){Hide();Hide();}
                if(mode==3) {
                    System.ComponentModel.CancelEventHandler cancel=delegate(object sender,System.ComponentModel.CancelEventArgs e) {e.Cancel=true;};
                    panel.Closing+=cancel;
                    try {Hide();}
                    finally {panel.Closing-=cancel;}
                    if(window!=panel || !Native.IsWindow(hwnd))return false;
                }
                Dispose();
                Dispose();
                return closed==1 && !closingPanel && window==null && (hwnd==IntPtr.Zero || !Native.IsWindow(hwnd));
            } finally {
                if(closed==0) {
                    closingPanel=true;
                    try {panel.Close();} finally {closingPanel=false;}
                }
            }
        }
        internal bool NotificationFailure() {
            PrepareOfflinePanel();
            var text=Find<TextBlock>("ToastText");
            var property=System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty,typeof(TextBlock));
            EventHandler fail=delegate {throw new System.ComponentModel.Win32Exception(1158);};
            property.AddValueChanged(text,fail);
            try {Notify("synthetic failure");}
            catch(System.ComponentModel.Win32Exception){return false;}
            finally {property.RemoveValueChanged(text,fail);}
            return pendingNotice=="synthetic failure" && NotifyBurst(2);
        }
        internal bool InterruptedWaiter() {
            var field=typeof(Controller).GetField("signalThread",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);
            if(field==null)throw new InvalidOperationException("Missing test-owned instance thread");
            var waiter=(Thread)field.GetValue(this);
            var menu=tray.ContextMenuStrip;
            IntPtr panel=PrepareOfflinePanel(), menuWindow=menu.Handle;
            var signals=new[]{showEvent,exitEvent,healthEvent,languageEvents[0],languageEvents[1],languageEvents[2]};
            var handles=signals.Select(h=>h.SafeWaitHandle).ToArray();
            if(!SpinWait.SpinUntil(()=> (waiter.ThreadState & System.Threading.ThreadState.WaitSleepJoin)!=0,1500))return false;
            waiter.Interrupt();
            bool stopped=waiter.Join(1600);
            Dispose();
            return stopped && handles.All(h=>h.IsClosed) && !Native.IsWindow(panel) && !Native.IsWindow(menuWindow) && source.IsDisposed;
        }
        internal void CloseOfflineController(WindowResources.Counts result, bool hideFirst) {
            IntPtr panel=PrepareOfflinePanel(), message=source.Handle;
            var menu=tray.ContextMenuStrip;
            IntPtr menuWindow=menu.Handle;
            var events=new []{showEvent,exitEvent,healthEvent,languageEvents[0],languageEvents[1],languageEvents[2]};
            var handles=events.Select(e=>e.SafeWaitHandle).ToArray();
            if(menu.Visible || !Native.IsWindow(menuWindow) || !Native.IsWindow(message) || handles.Any(h=>h.IsClosed))
                throw new InvalidOperationException("Resource creation failed");
            NotifyBurst(3);
            if(hideFirst)Hide();
            Dispose();
            Dispose();
            if(Native.IsWindow(panel))result.openPanel++;
            if(Native.IsWindow(message) || !source.IsDisposed)result.openSource++;
            if(Native.IsWindow(menuWindow) || !menu.IsDisposed)result.openMenu++;
            result.openSignals+=handles.Count(h=>!h.IsClosed);
            if(tick.IsEnabled || toastTimer.IsEnabled)result.activeTimers++;
            result.total++;
        }
    }
    internal static class WindowResources {
        [DllImport("user32.dll")] static extern uint GetGuiResources(IntPtr process, uint flag);
        internal sealed class Counts {
            internal int total,openPanel,openSource,openMenu,openSignals,activeTimers;
            public bool Ok {get{return openPanel+openSource+openMenu+openSignals+activeTimers==0;}}
        }
        static readonly List<WeakReference> owners=new List<WeakReference>();
        static readonly Stopwatch watch=new Stopwatch();
        static int errors;
        static void Expect(bool pass,string text) {
            if(!pass)errors++;
            Console.WriteLine((pass?"PASS ":"FAIL ")+text);
        }
        internal static void Pump() {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(delegate{}));
        }
        static void Settle() {
            for(int i=0;i<2;i++){
                Pump();GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
            }
            Pump();
        }
        static void Sample(string label,int step,Counts summary=null) {
            Settle();
            using(var process=Process.GetCurrentProcess()) {
                uint user=GetGuiResources(process.Handle,1), gdi=GetGuiResources(process.Handle,0);
                Console.WriteLine("{0} n={1} USER={2} GDI={3} handles={4} managedKiB={5} ownersAfterGC={6} ms={7}",
                    label,step,user,gdi,process.HandleCount,GC.GetTotalMemory(false)/1024,owners.Count(x=>x.IsAlive),watch.ElapsedMilliseconds);
                if(user==0 || gdi==0 || user>=360 || gdi>=360 || process.HandleCount>=3200)
                    throw new InvalidOperationException("Stopped at the bounded resource ceiling.");
            }
            if(summary!=null)Console.WriteLine("PostDispose cumulative n={0} unclosedPanels={1} unclosedSources={2} unclosedMenus={3} unclosedEvents={4} activeTimers={5}",
                summary.total,summary.openPanel,summary.openSource,summary.openMenu,summary.openSignals,summary.activeTimers);
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Cycle(Counts results,bool hideFirst) {
            var c=Controller.CreateOfflineController();
            owners.Add(new WeakReference(c));
            c.CloseOfflineController(results,hideFirst);
            Pump();
        }
        static void Controllers(int cycles) {
            var results=new Counts();
            watch.Restart();
            Sample("controllers",0);
            for(int i=1;i<=cycles;i++){
                Cycle(results,i%2==0);
                if(i%5==0 || i==cycles)Sample("controllers",i,results);
            }
            Expect(results.Ok,"closing controllers with or without prior Hide releases native panels, message windows, tray menus, timers and six event handles each");
        }
        static void Panels(int cycles) {
            using(var c=Controller.CreateOfflineController()) {
                watch.Restart();
                bool proper=true;
                for(int i=1;i<=cycles;i++){
                    proper &= c.PanelCycle();Pump();
                    if(i%(cycles>=100?20:5)==0 || i==cycles)Sample("panels",i);
                }
                Console.WriteLine("Measured {0} hidden HWND create-layout-close cycles, {1} notifications, {2} ms",cycles,cycles*25,watch.ElapsedMilliseconds);
                Expect(proper,"repeated hidden WPF panel creation and Hide destroy each HWND and stop every toast timer");
            }
        }
        [STAThread] public static int Main(string[] args) {
            try {
                int cycles=Int32.Parse(args[1]);
                string test=args[0];
                if(cycles<4 || cycles>(test=="panels"?360:80))throw new ArgumentOutOfRangeException("cycles");
                Console.WriteLine("Offline WPF HWND audit: paused synthetic profiles, no worker, capture, hotkey, clipboard, tray visibility or foreground activation.");
                if(test=="notifications" || test=="all") {
                    using(var c=Controller.CreateOfflineController())
                        Expect(c.TimedNotices(),"1000 rapid notifications leave only the latest text and expire on the dispatcher");
                }
                if(test=="panels" || test=="all")Panels(cycles);
                if(test=="controllers" || test=="all")Controllers(cycles);
                if(test=="all" || test=="edges") {
                    using(var c=Controller.CreateOfflineController())Expect(c.PanelCloseEdge(0),"a window with no handle yet still closes exactly once");
                    using(var c=Controller.CreateOfflineController())Expect(c.PanelCloseEdge(1),"an externally closed window can be released without closing twice");
                    using(var c=Controller.CreateOfflineController())Expect(c.PanelCloseEdge(2),"repeated Hide and Dispose are idempotent");
                    using(var c=Controller.CreateOfflineController())Expect(c.PanelCloseEdge(3),"cancelled closing retains the original window for a subsequent attempt");
                    using(var c=Controller.CreateOfflineController())Expect(c.NotificationFailure(),"a Win32 failure while updating a toast does not escape or break later notices");
                    if(typeof(Controller).GetMethod("StopSignalThread",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!=null)
                        using(var c=Controller.CreateOfflineController())Expect(c.InterruptedWaiter(),"a prematurely interrupted test waiter releases events and allows final UI cleanup");
                }
                Console.WriteLine("Failures: "+errors);
                return errors==0 ? 0:1;
            } catch(Exception ex) {
                Console.Error.WriteLine(ex);return 2;
            }
        }
    }
}
