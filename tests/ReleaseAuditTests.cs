using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace TypeTrail {
    internal static partial class HistoryRecoveryTests {
        static void ReleaseAudit(string folder) {
            string lang = L.Language;
            try {
                ErrorReporting(folder);
                RepeatedRevisions();
                GeneratedArchives(folder);
                InternationalFormats(folder);
                HandlingBadData(folder);
            } finally { L.Language = lang; }
        }
        static void RepeatedRevisions() {
            var day=new DateTime(2026,12,30,0,0,0,DateTimeKind.Local);
            var row=Draft("A");
            row.Updated=day.AddHours(10);
            for(int i=8;i>=1;i--) row.Versions.Add(new Revision{Saved=day.AddHours(i),Text=i==1?"A":"old"+i});
            var previous=row.Versions.Last();
            var refreshed=row.PriorVersion();
            Check(row.Versions.Count==8 && previous==refreshed && refreshed==row.Versions[0] &&
                refreshed.Saved==row.Updated, "a revisited revision updates its own timestamp without a second copy");
            row.Text="B"; row.Updated=day.AddHours(11); row.PriorVersion();
            row.Text="C"; row.Updated=day.AddHours(12);
            var h=new History();h.Entries.Add(row);h.Trim();
            var versions=HistoryArchiveCodec.Decode(HistoryArchiveCodec.Encode(h.Entries)).Single().GetDisplayVersions();
            Check(versions.Count==8 && versions[0].Text=="B" && versions[1].Text=="A" &&
                versions[1].Saved==day.AddHours(10) && !versions.Any(v=>v.Text=="old2"),
                "the eight-version limit evicts the oldest distinct revision after a revisit");
            bool good=true;
            var random=new Random(43);
            row.Versions=null;
            var expected=new List<string>();
            for(int i=0;i<1500;i++) {
                string text="body"+random.Next(16);
                expected.Remove(text);expected.Insert(0,text);
                if(expected.Count>8)expected.RemoveAt(8);
                row.Updated=day.AddMinutes(i);row.Text=text;row.PriorVersion();h.Trim();
                good &= row.Versions.Select(x=>x.Text).SequenceEqual(expected) && row.Versions[0].Saved==row.Updated;
            }
            Check(good,"1500 revision revisits match the independent most-recent-distinct-body model");
        }
        static void ErrorReporting(string folder) {
            var err = new InvalidOperationException("private example body");
            int calls=0;
            Action<string> throwing = delegate(string label) {
                calls++;
                throw new System.ComponentModel.Win32Exception(1158);
            };
            Program.ReportPanelError(folder,err,throwing);
            string path=Path.Combine(folder,"last-error.txt");
            string log=File.ReadAllText(path);
            Check(calls==1 && log.Contains("InvalidOperationException") && !log.Contains(err.Message),
                "a failing toast does not recurse, replace the first error or print a draft");
            using(var held=new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                Program.ReportPanelError(folder,err,throwing);
            Check(calls==2 && File.ReadAllText(path)==log,"even simultaneous log and notification failures are contained");
            Program.ReportPanelError(folder,new System.ComponentModel.Win32Exception(1158),throwing);
            log=File.ReadAllText(path);
            Check(calls==2 && log.Contains("native=1158") && log.Contains(" USER=") && log.Contains(" peakUSER=") &&
                log.Contains(" GDI=") && log.Contains(" handles="),
                "USER exhaustion logs the original counters without allocating another toast timer");
        }
        static bool EqualRecord(Entry a, Entry b) {
            return a.Id==b.Id && a.Created.ToBinary()==b.Created.ToBinary() && a.Updated.ToBinary()==b.Updated.ToBinary() &&
                a.Text==b.Text && a.Source==b.Source && a.Truncated==b.Truncated && a.InputOnly==b.InputOnly &&
                a.PreviousVersion==b.PreviousVersion && a.Versions.Count==b.Versions.Count &&
                a.Versions.Zip(b.Versions,(x,y)=>x.Text==y.Text && x.Saved.ToBinary()==y.Saved.ToBinary()).All(ok=>ok);
        }
        static void GeneratedArchives(string folder) {
            int seed;
            if(!Int32.TryParse(Environment.GetEnvironmentVariable("TYPETRAIL_TEST_SEED"),out seed)) seed=13791;
            var r=new Random(seed);
            var ds=new DiskStore(folder);
            var pool=new[]{"甲","e\u0301","\r\n","A","\uD83D\uDC69\u200D\uD83D\uDCBB"," ","\u1100\u1161","\uD801","\0","é","🙂","العربية","ก","क्‍ष","🇨🇳"};
            Func<string> mixed=()=>String.Concat(Enumerable.Range(0,r.Next(1,50)).Select(i=>pool[r.Next(pool.Length)]));
            DateTime time=new DateTime(2026,12,31,23,59,59,DateTimeKind.Local);
            int generated=0,kept=0,diskCount=0;
            for(int n=0;n<200;n++) {
                var h=new History{Limit=r.Next(5000,20001)};
                int size=r.Next(8,110);
                for(int i=0;i<size;i++) {
                    var e=Draft(mixed());
                    e.Source="Demo"+r.Next(4);e.Updated=time.AddSeconds(-i);e.Created=e.Updated.AddMinutes(-2);
                    e.PreviousVersion=r.Next(4)==0;
                    for(int v=r.Next(9);v>0;v--)e.Versions.Add(new Revision{Text=mixed(),Saved=e.Updated.AddHours(-v)});
                    if(e.Versions.Count>0 && r.Next(5)==0)e.Text="";
                    h.Entries.Add(e);generated++;
                }
                h.Trim();
                var snapshot=HistoryArchiveCodec.Decode(HistoryArchiveCodec.Encode(h.Entries));
                h.Trim();
                if(h.Characters>h.Limit || snapshot.Count!=h.Entries.Count || !snapshot.Zip(h.Entries,EqualRecord).All(ok=>ok))
                    throw new Exception("Generated history mismatch at seed "+seed+" index "+n);
                kept+=snapshot.Count;
                if(n%4==0) {
                    if(!ds.SaveHistory(h.Entries))throw new Exception(ds.Error);
                    var loaded=ds.LoadHistory();
                    if(ds.HistoryReadPending || loaded.Count!=snapshot.Count || !loaded.Zip(snapshot,EqualRecord).All(ok=>ok))
                        throw new Exception("Disk roundtrip mismatch at seed "+seed+" index "+n);
                    diskCount++;
                }
            }
            Check(true,"seed "+seed+" | 200 generated archives, "+generated+" entries, "+kept+" retained, "+diskCount+" on-disk comparisons");
        }
        static void InternationalFormats(string folder) {
            CultureInfo original=Thread.CurrentThread.CurrentCulture,ui=Thread.CurrentThread.CurrentUICulture;
            string language=L.Language;
            try {
                foreach(string culture in new[]{"zh-CN","en-US","de-DE","tr-TR","ja-JP","ar-SA","th-TH","fr-FR"}) {
                    Thread.CurrentThread.CurrentUICulture=Thread.CurrentThread.CurrentCulture=new CultureInfo(culture);
                    L.Language="auto";
                    var d=new DateTime(2028,2,29,0,0,0,DateTimeKind.Local);
                    var row=Draft("TypeTrail / 复制整段 / Settings / 👩‍💻 / e\u0301","old123");
                    row.Created=d; row.Updated=d.AddDays(1).AddTicks(-1);
                    var doc=new HistoryExport(new[]{row},d,d,false,false,d);
                    var text=ExportText(doc);
                    Check(L.English!=(culture=="zh-CN") && doc.Count==1 && doc.FileName=="TypeTrail-2028-02-29.txt" &&
                        text.Contains("2028-02-29 23:59:59") && text.Contains(row.Text) && !text.Contains("old123"),
                        "leap-day export, invariant time and unchanged user text in "+culture);
                    var ds=new DiskStore(folder);
                    var prefs=new Settings{Paused=true,CharacterLimit=120000,HistoryFormat=3,Language="auto",FirstRun=false};
                    Check(ds.TrySaveSettings(prefs) && ds.LoadSettings().CharacterLimit==120000 && ds.LoadSettings().Paused,
                        "persisted preferences roundtrip in "+culture);
                }
            } finally { Thread.CurrentThread.CurrentCulture=original;Thread.CurrentThread.CurrentUICulture=ui;L.Language=language; }
        }
        static void HandlingBadData(string folder) {
            var disk=new DiskStore(folder);
            var rows=new List<Entry>{Draft("synthetic intact row")};
            string historyPath=Path.Combine(folder,"history.dat");
            if(!disk.SaveHistory(rows))throw new Exception(disk.Error);
            byte[] saved=File.ReadAllBytes(historyPath);
            var bad=new byte[]{1,2,3,4,5};
            File.WriteAllBytes(historyPath,bad);
            var reopened=new DiskStore(folder);
            var list=reopened.LoadHistory();
            Check(reopened.HistoryReadPending && list.Count==0 && !reopened.SaveHistory(new List<Entry>()) && !reopened.SaveHistory(rows) &&
                File.ReadAllBytes(historyPath).SequenceEqual(bad),"unreadable data is never overwritten with an empty database");
            File.WriteAllBytes(historyPath,saved);
            Check(reopened.LoadHistory().Count==1 && !reopened.HistoryReadPending && reopened.SaveHistory(rows),
                "restoring the fixture releases the write block");
            string prefsPath=Path.Combine(folder,"settings.json");
            string prefs=File.ReadAllText(prefsPath);
            try {
                foreach(string fixture in new[]{"{ invalid", "null","{\"CharacterLimit\":\"oops\"}","["}) {
                    File.WriteAllText(prefsPath,fixture);
                    bool failed=false;
                    try { reopened.LoadSettings(); }catch(IOException){failed=true;}
                    Check(failed && File.ReadAllText(prefsPath)==fixture,"malformed settings fail closed and remain untouched");
                }
            } finally {File.WriteAllText(prefsPath,prefs);}
        }
    }
}
