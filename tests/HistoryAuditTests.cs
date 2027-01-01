using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;

namespace TypeTrail {
    internal static partial class HistoryRecoveryTests {
        static readonly DateTime AuditDay = new DateTime(2026,12,27,12,0,0,DateTimeKind.Local);
        static Entry AuditRow(string text, int minute) {
            var item = Draft(text);
            item.Created = item.Updated = AuditDay.AddMinutes(minute);
            return item;
        }
        static void UndoMatrix() {
            var rng = new Random(42017);
            string[] parts = {"A", "中", "e\u0301", "👩‍💻", "🇨🇳", "✈️", "\r\n"};
            bool noLoss=true, correctOrder=true, unchanged=true, noDuplicates=true;
            for (int n=0; n<2048; n++) {
                var history = new History();
                int size=rng.Next(1,18);
                for (int i=0; i<size; i++) {
                    string body=parts[rng.Next(parts.Length)];
                    int versions=rng.Next(9);
                    var item=AuditRow(versions>0 && rng.Next(3)==0 ? "" : body, rng.Next(12));
                    for (int k=0; k<versions; k++)
                        item.Versions.Add(new Revision { Text=parts[rng.Next(parts.Length)], Saved=AuditDay.AddMinutes(-k) });
                    history.Entries.Add(item);
                }
                history.Entries=history.Entries.OrderByDescending(x=>x.Updated).ToList();
                int total=history.Characters;
                int index=rng.Next(size);
                var removed=history.Entries[index];
                history.Entries.RemoveAt(index);
                var retained=history.Entries.ToList();
                var expected=retained.Concat(new[]{removed}).OrderByDescending(x=>x.Updated).ToList();
                var original=HistoryArchiveCodec.Encode(expected);
                history.Limit=total-1;
                noLoss &= HistoryView.RestoreDeleted(history,removed)==HistoryView.UndoResult.InsufficientSpace &&
                    history.Entries.SequenceEqual(retained) && original.SequenceEqual(HistoryArchiveCodec.Encode(expected));
                history.Limit=total;
                correctOrder &= HistoryView.RestoreDeleted(history,removed)==HistoryView.UndoResult.Restored &&
                    history.Entries.SequenceEqual(expected);
                history.Trim();
                unchanged &= history.Characters==total && original.SequenceEqual(HistoryArchiveCodec.Encode(history.Entries));
                var copy=AuditRow("different body",n);
                copy.Id=removed.Id;
                noDuplicates &= HistoryView.RestoreDeleted(history,copy)==HistoryView.UndoResult.AlreadyPresent &&
                    history.Entries.SequenceEqual(expected);
            }
            Check(noLoss,"2048 undersized undo cases preserve all existing records and the entire retry candidate");
            Check(correctOrder,"2048 exact-fit retries restore by updated time, stably after any equal timestamps");
            Check(unchanged,"2048 exact-fit restores preserve text, flags, versions and serialized content after trim");
            Check(noDuplicates,"2048 duplicate-ID cases cannot overwrite or duplicate an existing record");
        }
        static void RevisionMatrix() {
            var rng=new Random(3012);
            string[] stems={"项目", "e\u0301", "ABC", "🇨🇳", "👩‍💻", "line\n2", "\uD800X"};
            bool order=true, search=true, stable=true;
            for(int n=0;n<2048;n++) {
                var item=AuditRow(n%2==0 ? "" : "unrelated",1);
                string stem=stems[rng.Next(stems.Length)];
                int count=rng.Next(2,9);
                for(int i=0;i<count;i++)item.Versions.Add(new Revision {
                    Text=stem+new string('!',i), Saved=AuditDay.AddMinutes(-rng.Next(4))
                });
                item.Versions.Insert(1,null);
                item.Versions.Insert(2,new Revision{Text=""});
                var original=item.Versions.ToList();
                var versions=item.GetDisplayVersions();
                order &= versions.Count==count && original.SequenceEqual(item.Versions);
                for(int i=1;i<versions.Count;i++) {
                    var a=versions[i-1]; var b=versions[i];
                    order &= a.Saved>=b.Saved;
                    stable &= a.Saved!=b.Saved || original.IndexOf(a)<original.IndexOf(b);
                }
                for(int k=0;k<count;k++) {
                    string query=stem+new string('!',k);
                    int index=HistoryView.MatchVersion(item,versions,query);
                    search &= HistoryView.Filter(new[]{item},query).Count==1 && index>0 &&
                        versions[index-1]==versions.First(v=>v.Text.StartsWith(query,StringComparison.Ordinal));
                }
            }
            Check(order && stable,"2048 nested-prefix version lists are fully reachable, stable and leave source order intact");
            Check(search,"2048 revision lists agree with search across Unicode, newlines, incomplete text and cleared drafts");
            var row=AuditRow("unrelated",3);
            row.Versions.Add(new Revision { Text="caf\u00e9", Saved=AuditDay });
            row.Versions.Add(new Revision { Text="caf\u00e9\u0323", Saved=AuditDay.AddMinutes(-2) });
            string accent="cafe\u0301";
            Check(HistoryView.Filter(new[]{row},accent).Count==1 &&
                HistoryView.MatchVersion(row,row.GetDisplayVersions(),accent)==1,
                "a canonical match on a short draft remains selectable when the longer draft normalizes differently");
        }
        static void HistoryAudit(string folder) {
            UndoMatrix();
            RevisionMatrix();
            var rollback = AuditRow(new string('A',3000),7);
            var newer = AuditRow(new string('B',3500),10);
            var removedAfterRollback = AuditRow(new string('C',3500),9);
            var clock = new History { Limit=10000, Entries=new List<Entry>{rollback,newer} };
            HistoryView.RestoreDeleted(clock,removedAfterRollback);
            clock.Entries.Insert(0,AuditRow(new string('D',3500),11));
            clock.Trim();
            Check(clock.Entries.Count==3 && clock.Entries[1]==rollback && clock.Entries[2]==newer &&
                  !clock.Entries.Contains(removedAfterRollback) && !newer.Truncated,
                  "a clock rollback cannot make undo displace a newer record on subsequent trim");

            var firstId = AuditRow("first distinct draft",12);
            var secondId = AuditRow("second distinct draft",10);
            firstId.Id = secondId.Id = "legacy-duplicate";
            OfflineView(folder,new List<Entry>{firstId,secondId},10000,(c,panel)=>{
                ((ListBox)panel.FindName("HistoryList")).SelectedIndex=1;
                Call(c,"DeleteSelected");
                Call(c,"UndoDelete");
                Call(c,"SaveHistory");
                var saved=new DiskStore(folder).LoadHistory();
                Check(saved.Count==2 && saved[0].Text==firstId.Text && saved[1].Text==secondId.Text &&
                      saved[0].Id!=saved[1].Id,
                      "distinct drafts with a duplicate legacy ID survive delete, undo and reload");
            });
            var rows=new List<Entry> { AuditRow(new string('N',1000),3),
                AuditRow(new string('M',3000),2), AuditRow(new string('O',6000),1) };
            OfflineView(folder,rows,10000,(c,panel)=>{
                var history=Field<History>(c,"history");
                var list=(ListBox)panel.FindName("HistoryList");
                list.SelectedIndex=2;
                var target=list.SelectedItem as Entry;
                Call(c,"DeleteSelected");
                Call(c,"UndoDelete");
                Check(list.SelectedItem==target && history.Entries.Last()==target && Field<Entry>(c,"deleted")==null,
                    "undo reselects the old draft at its chronological position");
                history.Entries.Insert(0,AuditRow(new string('X',3000),4));
                history.Trim();
                Call(c,"SaveHistory");
                var persisted=new DiskStore(folder).LoadHistory();
                Check(persisted.Count==4 && persisted[0].Text.Length==3000 && persisted[1].Text==rows[0].Text &&
                      persisted[2].Text==rows[1].Text && persisted[3].Text==new string('O',3000) && persisted[3].Truncated,
                    "a later addition at capacity clips only the oldest restored draft, including after reopening");
            });
            var latest=AuditRow(new string('N',9000),3);
            var old=AuditRow(new string('O',12000),1);
            OfflineView(folder,new List<Entry>{latest,old},50000,(c,panel)=>{
                var list=(ListBox)panel.FindName("HistoryList");
                var limit=(ComboBox)panel.FindName("LimitCombo");
                var toast=(TextBlock)panel.FindName("ToastText");
                list.SelectedIndex=1;
                var removed=list.SelectedItem as Entry;
                Call(c,"DeleteSelected");
                Call(c,"OpenSettings");
                limit.SelectedItem=limit.Items.Cast<ComboBoxItem>().Single(x=>(string)x.Tag=="10000");
                Call(c,"SaveSettings");
                foreach(string language in new[]{"zh","en"}) {
                    Call(c,"ChangeLanguage",language);
                    Call(c,"UndoDelete");
                    var disk=new DiskStore(folder).LoadHistory();
                    Check(list.Items.Count==1 && ((Entry)list.Items[0]).Text==latest.Text &&
                          Field<Entry>(c,"deleted")==removed && removed.Text==old.Text && !removed.Truncated &&
                          disk.Count==1 && disk[0].Text==latest.Text && !Field<bool>(c,"dirty") &&
                          toast.Text.Contains(language=="zh"?"容量不足":"Not enough space"),
                          "lowering capacity prevents a destructive undo and explains the retry in "+language);
                }
                Call(c,"OpenSettings");
                limit.SelectedItem=limit.Items.Cast<ComboBoxItem>().Single(x=>(string)x.Tag=="50000");
                Call(c,"SaveSettings");
                Call(c,"UndoDelete");
                Call(c,"UndoDelete");
                Call(c,"SaveHistory");
                var reopened=new DiskStore(folder).LoadHistory();
                Check(reopened.Count==2 && reopened[0].Text==latest.Text && reopened[1].Text==old.Text &&
                    !reopened[1].Truncated && Field<Entry>(c,"deleted")==null,
                    "raising capacity allows a full retry once without duplicates, persisted across reload");
            });
            var current=AuditRow("current",3);
            current.Versions.Add(new Revision { Text="Proposal cancelled", Saved=AuditDay.AddHours(-3) });
            current.Versions.Add(new Revision { Text="Proposal", Saved=AuditDay });
            OfflineView(folder,new List<Entry>{current,AuditRow("other",1)},10000,(c,panel)=>{
                var query=(TextBox)panel.FindName("SearchBox");
                var detail=(TextBox)panel.FindName("DetailText");
                var list=(ListBox)panel.FindName("HistoryList");
                var combo=(ComboBox)panel.FindName("VersionCombo");
                query.Text="proposal";
                Check(list.Items.Count==1 && combo.Items.Count==3 && combo.SelectedIndex==1 && detail.Text=="Proposal",
                    "a newer independent short revision wins over an older long match");
                combo.SelectedIndex=2;
                Call(c,"RefreshList");
                Check(detail.Text=="Proposal cancelled","manual choice survives passive refresh after version sorting");
                Call(c,"DeleteSelected");
                Call(c,"UndoDelete");
                Check(query.Text=="proposal" && list.Items.Count==1 && detail.Text=="Proposal",
                    "undo in a filtered list restores the matching revision without clearing the search");
                Call(c,"DeleteSelected");
                query.Text="other";
                Call(c,"UndoDelete");
                Check(list.Items.Count==1 && detail.Text=="other" && Field<History>(c,"history").Entries.Count==2,
                    "an undo outside the updated filter keeps the visible result unchanged");
            });
        }
    }
}
