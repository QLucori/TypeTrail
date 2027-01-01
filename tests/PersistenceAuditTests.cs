using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace TypeTrail {
    internal static partial class HistoryRecoveryTests {
        static void PersistenceAudit(string folder) {
            var root = new DirectoryInfo(folder);
            IsolatedTest(root, "pause", PausePersistence);
            IsolatedTest(root, "retention", RetentionCleanup);
            IsolatedTest(root, "clear", ClearPersistence);
            IsolatedTest(root, "migration", MigrationPersistence);
            IsolatedTest(root, "recovery", RecoveryPersistence);
            IsolatedTest(root, "shrink", RecoveryShrink);
            IsolatedTest(root, "shrink-restart", RecoveryShrinkRestart);
            IsolatedTest(root, "missing-now", p=>MissingPreferences(p,0));
            IsolatedTest(root, "missing-later", p=>MissingPreferences(p,1));
            IsolatedTest(root, "missing-restart", p=>MissingPreferences(p,2));
            IsolatedTest(root, "incomplete", p=>MissingPreferences(p,3));
        }
        static void MissingPreferences(string folder,int mode) {
            var disk = new DiskStore(folder);
            var body = "start"+new string('大',80000)+"end";
            if(!disk.SaveHistory(new List<Entry>{Draft(body)})) throw new IOException(disk.Error);
            string path=Path.Combine(folder,"history.dat");
            if (mode==3) File.WriteAllText(Path.Combine(folder,"settings.json"),"{}");
            byte[] original = File.ReadAllBytes(path);
            using (var held=mode==0 ? null : LockPersistence(folder,"history.dat")) {
                PersistenceView(folder,(c,w)=>{
                    Check(Field<Settings>(c,"settings").Paused,"a missing preferences file defaults to paused, scenario "+mode);
                    if (mode==1) { held.Dispose(); Call(c,"RetryHistoryLoad"); }
                    Check((bool)Call(c,"SaveBeforeExit",true),"recovery does not block exit with no edits, scenario "+mode);
                });
            }
            PersistenceView(folder,(c,w)=>{
                var h=Field<History>(c,"history");
                Check(h.Entries.Single().Text==body && h.Limit>=body.Length && !Field<bool>(c,"dirty") &&
                    disk.LoadSettings().CharacterLimit>=body.Length && File.ReadAllBytes(path).SequenceEqual(original),
                    "the default 50k limit does not shrink an 80k archive after restart, scenario "+mode);
            });
        }

        static void SeedPersistence(string folder, bool paused=true, bool legacy=false) {
            var disk = new DiskStore(folder);
            var settings = new Settings { Paused=paused, FirstRun=false, Language="zh", HistoryFormat=3 };
            var rows = new List<Entry>{Draft("synthetic-original")};
            if (legacy) rows.Add(new Entry {Text="synthetic-obsolete",Source="demo",InputOnly=false});
            if (!disk.TrySaveSettings(settings) || !disk.SaveHistory(rows)) throw new Exception(disk.Error);
        }
        static FileStream LockPersistence(string folder, string name) {
            return new FileStream(Path.Combine(folder,name),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        }
        static void PersistenceView(string folder, Action<Controller,Window> test) {
            // No app launcher, native monitoring, visible windows, external
            // input, system logoff or actual dispatcher shutdown.
            using (var c = new Controller(folder,ProfileIdentity.Key(folder),false,true,false)) {
                Call(c,"EnsureWindow");
                var w = Field<Window>(c,"window");
                try {
                    Call(c,"RefreshList");
                    test(c,w);
                } finally {
                    if (w.IsVisible || Field<bool>(c,"liveCapture") || Field<Process>(c,"worker") != null ||
                        Field<KeyboardMonitor>(c,"keyboardMonitor").Running) throw new Exception("Offline fixture required.");
                    Set(c,"closingPanel",true);
                    w.Close();
                }
            }
        }
        static bool SimulateEnding(Controller c, bool cancelled=false) {
            var request = new SessionEndingEventArgs(SessionEndReasons.Logoff) { Cancel=cancelled };
            Call(c,"SessionEnding",null,request);
            return request.Cancel;
        }
        static void PausePersistence(string folder) {
            SeedPersistence(folder,false);
            PersistenceView(folder,(c,w) => {
                var footer = (TextBlock)w.FindName("StatusText");
                var toast = (TextBlock)w.FindName("ToastText");
                using (LockPersistence(folder,"settings.json")) {
                    Call(c,"TogglePause");
                    Check(Field<Settings>(c,"settings").Paused && footer.Text.Contains("暂停状态尚未保存")
                        && toast.Text.Contains("强制关闭"),"a blocked pause remains effective and shows its restart risk");
                    Check(!(bool)Call(c,"SaveBeforeExit",true) && !Field<bool>(c,"disposed") && !SimulateEnding(c)
                        && File.Exists(Path.Combine(folder,"last-shutdown-warning.txt")),
                        "unsaved pause needs explicit exit confirmation, but logoff is not blocked");
                }
                Check(!new DiskStore(folder).LoadSettings().Paused,"failed pause did not silently alter the old preferences");
                Check(!SimulateEnding(c) && new DiskStore(folder).LoadSettings().Paused &&
                    !footer.Text.Contains("暂停状态尚未保存") &&
                    !Convert.ToString(((Button)w.FindName("PauseButton")).ToolTip).Contains("暂停状态尚未保存"),
                    "retry before logoff persists pause and clears both tooltip and footer warnings");
                Check(SimulateEnding(c,true),"another handler's existing cancellation is not overridden");
                Check((bool)Call(c,"SaveBeforeExit",true),"ordinary exit is permitted once pause is durable");
            });
        }
        static void RetentionCleanup(string folder) {
            SeedPersistence(folder);
            var disk = new DiskStore(folder);
            string file = Path.Combine(folder,"history.dat");
            byte[] original = File.ReadAllBytes(file);
            string backup = Path.Combine(folder,"history-test-kept.dat");
            File.WriteAllBytes(backup,new byte[]{2,4,6});
            PersistenceView(folder,(c,w) => {
                Call(c,"OpenSettings");
                ((CheckBox)w.FindName("RememberCheck")).IsChecked=false;
                using (LockPersistence(folder,"history.dat")) Call(c,"SaveSettings");
                Check(!disk.LoadSettings().RememberHistory && File.ReadAllBytes(file).SequenceEqual(original),
                    "failed removal commits disabled retention and leaves the encrypted original unchanged");
            });
            var prefs=disk.LoadSettings();
            prefs.HistoryFormat=0;
            if (!disk.TrySaveSettings(prefs)) throw new Exception(disk.Error);
            PersistenceView(folder,(c,w) => {
                var store = Field<DiskStore>(c,"disk");
                var rows = Field<History>(c,"history").Entries;
                var keep = (CheckBox)w.FindName("RememberCheck");
                var status = (TextBlock)w.FindName("SettingsStatus");
                Check(rows.Count==0 && store.HistoryDeletionFailed && ((TextBlock)w.FindName("StatusText")).Text.Contains("旧文件")
                    && File.ReadAllBytes(file).SequenceEqual(original),
                    "a restart with disabled retention detects an old file without loading or migrating it");
                Call(c,"OpenSettings");
                Check(status.Text.Contains("旧文件"),"settings still explains removal after restart");
                keep.IsChecked=true;
                Call(c,"SaveSettings");
                Check(!disk.LoadSettings().RememberHistory && !Field<Settings>(c,"settings").RememberHistory &&
                    status.Text.Contains("取消勾选") && File.ReadAllBytes(file).SequenceEqual(original) &&
                    Directory.GetFiles(folder,"history-*.dat").Length==1,
                    "retention cannot duplicate or overwrite the remaining file before explicit cleanup");
                keep.IsChecked=false;
                Call(c,"SaveSettings");
                Check(!File.Exists(file) && !store.HistoryDeletionFailed && File.ReadAllBytes(backup).SequenceEqual(new byte[]{2,4,6}),
                    "saving with retention still off removes only active history and preserves backup data");
                using (LockPersistence(folder,"history.dat.tmp")) {
                    Call(c,"OpenSettings");
                    keep.IsChecked=true;
                    Call(c,"SaveSettings");
                    Check(!disk.LoadSettings().RememberHistory && store.HistoryDeletionFailed,
                        "a residual history temporary file also requires explicit cleanup");
                }
                keep.IsChecked=false;
                Call(c,"SaveSettings");
                rows.Add(Draft("synthetic-new"));
                Call(c,"OpenSettings");
                keep.IsChecked=true;
                Call(c,"SaveSettings");
                Check(disk.LoadSettings().RememberHistory && disk.LoadHistory().Single().Text=="synthetic-new" &&
                    Directory.GetFiles(folder,"history-*.dat").Length==1,
                    "retention can be re-enabled after cleanup with only the new session saved");
            });
        }
        static void ClearPersistence(string folder) {
            SeedPersistence(folder);
            PersistenceView(folder,(c,w) => {
                var status=(TextBlock)w.FindName("SettingsStatus");
                var footer=(TextBlock)w.FindName("StatusText");
                var clear=(Button)w.FindName("ClearButton");
                var rows=Field<History>(c,"history").Entries;
                Call(c,"OpenSettings");
                Call(c,"ClearHistory");
                Set(c,"clearArmed",DateTime.UtcNow.AddDays(1));
                Set(c,"clearArmedTimestamp",Stopwatch.GetTimestamp()-4L*Stopwatch.Frequency);
                Call(c,"ExpireClearConfirmation");
                Check(rows.Count==1 && Field<DateTime>(c,"clearArmed")==DateTime.MinValue &&
                    status.Text.Contains("已过期") && clear.Content.ToString()=="清空所有历史",
                    "a monotonic four-second deadline disarms clear and resets its label despite a wall-clock jump");
                Call(c,"ClearHistory");
                Set(c,"clearArmedTimestamp",Stopwatch.GetTimestamp()-5L*Stopwatch.Frequency);
                Call(c,"ClearHistory");
                Check(rows.Count==1 && clear.Content.ToString().Contains("再点一次") && !status.Text.Contains("已过期"),
                    "a delayed second click only re-arms clear, even before the next timer tick");
                using (LockPersistence(folder,"history.dat")) Call(c,"ClearHistory");
                Check(rows.Count==0 && Field<bool>(c,"historyRestoreCancelled") && footer.Text.Contains("未能清空"),
                    "a failed clear warns while the old data remains");
                rows.Add(Draft("synthetic-after-clear"));
                Set(c,"dirty",true);
                Call(c,"SaveHistory");
                Check(!Field<bool>(c,"historyRestoreCancelled") && !footer.Text.Contains("未能清空")
                    && !status.Text.Contains("删除失败") && new DiskStore(folder).LoadHistory().Single().Text=="synthetic-after-clear",
                    "successful replacement removes the stale clear warning without prompting another deletion");
            });
        }
        static void MigrationPersistence(string folder) {
            SeedPersistence(folder,true,true);
            var file=Path.Combine(folder,"history.dat");
            byte[] original=File.ReadAllBytes(file);
            using (var held=LockPersistence(folder,"history.dat.tmp")) {
                PersistenceView(folder,(c,w) => {
                    held.Dispose();
                    Call(c,"OpenSettings");
                    Call(c,"SaveSettings");
                    Check(Field<bool>(c,"migrationBlocked") && !Field<bool>(c,"dirty") &&
                        (bool)Call(c,"SaveBeforeExit",true) && File.ReadAllBytes(file).SequenceEqual(original),
                        "saving unchanged preferences after failed migration does not invent an unsaved history edit");
                    Call(c,"ClearHistory");
                    Call(c,"ClearHistory");
                    Check(!File.Exists(file) && !Field<bool>(c,"migrationBlocked") && Field<Settings>(c,"settings").Paused,
                        "explicit removal clears migration failure without resuming automatically");
                    Call(c,"TogglePause");
                    Check(!Field<Settings>(c,"settings").Paused,"a manual resume is possible after explicit cleanup");
                });
            }
        }
        static void RecoveryPersistence(string folder) {
            SeedPersistence(folder);
            using (var held=LockPersistence(folder,"history.dat")) {
                PersistenceView(folder,(c,w) => {
                    Call(c,"OpenSettings");
                    Call(c,"SaveSettings");
                    Check(Field<DiskStore>(c,"disk").HistoryReadPending && !Field<bool>(c,"dirty")
                        && (bool)Call(c,"SaveBeforeExit",true),
                        "unchanged preferences during recovery allow exit when there are no new drafts");
                    Field<History>(c,"history").Entries.Add(Draft("synthetic-recent"));
                    Set(c,"dirty",true);
                    Call(c,"SaveSettings");
                    Check(Field<bool>(c,"dirty") && !(bool)Call(c,"SaveBeforeExit",true) && !SimulateEnding(c),
                        "real pending drafts during recovery prevent ordinary exit without blocking logoff");
                    held.Dispose();
                    Call(c,"RetryHistoryLoad");
                    Check(new DiskStore(folder).LoadHistory().Count==2 && !Field<bool>(c,"dirty"),
                        "after release both old and new drafts survive recovery");
                    Field<History>(c,"history").Entries.Add(Draft("synthetic-logoff"));
                    Set(c,"dirty",true);
                    string warning=Path.Combine(folder,"last-shutdown-warning.txt");
                    File.WriteAllText(warning,"");
                    using (LockPersistence(folder,"history.dat"))
                        Check(!SimulateEnding(c) && Field<bool>(c,"dirty") &&
                            System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(warning),
                                @"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{7}Z save-not-confirmed$"),
                            "a logoff write failure preserves dirty state and logs only a timestamp and fixed warning");
                    Check(!SimulateEnding(c) && !Field<bool>(c,"dirty") && new DiskStore(folder).LoadHistory().Count==3,
                        "retrying a simulated logoff after release saves all drafts");
                });
            }
        }
        static void RecoveryShrink(string folder) {
            var disk=new DiskStore(folder);
            string body=new string('A',15000)+"END";
            if (!disk.TrySaveSettings(new Settings {Paused=true, FirstRun=false, Language="zh", HistoryFormat=3})
                || !disk.SaveHistory(new List<Entry>{Draft(body)})) throw new Exception(disk.Error);
            using (var held=LockPersistence(folder,"history.dat")) {
                PersistenceView(folder,(c,w) => {
                    Call(c,"OpenSettings");
                    ((ComboBox)w.FindName("LimitCombo")).SelectedIndex=0;
                    Call(c,"SaveSettings");
                    Check(!Field<bool>(c,"dirty") && disk.LoadSettings().CharacterLimit==10000,
                        "a lower capacity while the original is locked does not write a partial history");
                    held.Dispose();
                    Call(c,"RetryHistoryLoad");
                    var reopened=new DiskStore(folder).LoadHistory().Single();
                    Check(!Field<bool>(c,"dirty") && reopened.Truncated && reopened.Text==body.Substring(body.Length-10000),
                        "a lower capacity selected during recovery is applied on disk after the lock is released");
                });
            }
        }
        static void RecoveryShrinkRestart(string folder) {
            var disk=new DiskStore(folder);
            string body="head"+new string('B',14000);
            if (!disk.TrySaveSettings(new Settings {Paused=true, FirstRun=false, Language="zh", HistoryFormat=3})
                || !disk.SaveHistory(new List<Entry>{Draft(body)})) throw new Exception(disk.Error);
            using (LockPersistence(folder,"history.dat")) {
                PersistenceView(folder,(c,w) => {
                    Call(c,"OpenSettings");
                    ((ComboBox)w.FindName("LimitCombo")).SelectedIndex=0;
                    Call(c,"SaveSettings");
                    Check((bool)Call(c,"SaveBeforeExit",true) && disk.LoadSettings().CharacterLimit==10000,
                        "a pending lower limit can outlive an unreadable session without trapping the user");
                });
            }
            PersistenceView(folder,(c,w) => {
                Check((bool)Call(c,"SaveBeforeExit",true) && disk.LoadHistory().Single().Text==new string('B',10000),
                    "the first full load after reopening commits an outstanding lower capacity");
            });
        }
    }
}
