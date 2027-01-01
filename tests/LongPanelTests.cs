using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace TypeTrail {
    internal static partial class HistoryRecoveryTests {
        static void LongPanelTests(string folder) {
            string exact=new string('字',192);
            Check(Draft(exact).Preview==exact && Draft(exact+"尾").Preview==exact+"…" &&
                  Draft("  第一行\r\n第二行  ").Preview=="第一行  第二行",
                  "short previews preserve whitespace rules and ellipsis starts above the display limit");
            bool whole=true;
            foreach(string cluster in new[]{"🙂","🇨🇳","👨‍👩‍👧‍👦","👩🏽‍💻","e\u0301","✈️","한","क्ष","\r\n"}) {
                for(int split=0;split<=cluster.Length;split++) {
                    string prefix=new string('A',192-split);
                    string original=prefix+cluster+"tail";
                    string expected=prefix+(split==cluster.Length?cluster.Replace('\r',' ').Replace('\n',' '):"")+"…";
                    var row=Draft(original);
                    whole &= row.Preview==expected && row.Text==original && !row.Truncated;
                }
            }
            Check(whole,"preview edges keep complete surrogate pairs, ZWJ, flags, accents, Indic, Hangul and CRLF");
            var oversizeCluster=Draft("a"+new string('\u0301',300)+"Z");
            Check(oversizeCluster.Preview=="…" && oversizeCluster.Text.Length==302 &&
                  Draft("","archived").Preview==L.T("已清空"),"a single oversize grapheme stays intact and cleared drafts retain their label");

            string suffix="尾端唯一命中👩‍💻";
            string body=new string('测',499976-suffix.Length)+suffix;
            var large=Draft(body,"short old");
            var small=Draft("short");
            large.Updated=DateTime.Now;
            small.Updated=large.Updated.AddHours(-1);
            OfflineView(folder,new List<Entry>{large,small},500000,(c,panel)=>{
                var query=(TextBox)panel.FindName("SearchBox");
                var list=(ListBox)panel.FindName("HistoryList");
                var detail=(TextBox)panel.FindName("DetailText");
                var versions=(ComboBox)panel.FindName("VersionCombo");
                var selected=(Button)panel.FindName("CopySelectionButton");
                var content=(FrameworkElement)panel.Content;
                var size=new Size(880,590);
                content.Measure(size);
                content.Arrange(new Rect(size));
                var stored=(Entry)list.Items[0];
                Check(detail.TextWrapping==TextWrapping.Wrap && detail.VerticalScrollBarVisibility==ScrollBarVisibility.Visible &&
                      detail.Text==body && stored.Text==body && stored.Preview.Length==193 && !stored.Truncated,
                      "a very long wrapped draft is shown in full with reserved scrollbar space and a bounded preview");
                detail.SelectAll();
                Check(detail.SelectedText==body && selected.IsEnabled,
                      "select-all still covers the full long draft without using a system clipboard");
                detail.Select(body.Length-suffix.Length,suffix.Length);
                Call(c,"RefreshList");
                Check(detail.SelectedText==suffix,"ordinary refresh preserves a long draft selection beyond the preview");
                query.Text=suffix;
                Check(list.Items.Count==1 && detail.Text==body && detail.SelectionLength==0 &&
                      detail.VerticalScrollBarVisibility==ScrollBarVisibility.Visible,
                      "search still finds the last characters and resets the prior selection");
                query.Text="missing-from-every-record";
                Check(list.Items.Count==0 && detail.Text=="" && detail.VerticalScrollBarVisibility==ScrollBarVisibility.Auto,
                      "no selection clears long content and returns to automatic scrollbar visibility");
                query.Text="";
                versions.SelectedIndex=1;
                Check(detail.Text=="short old" && detail.VerticalScrollBarVisibility==ScrollBarVisibility.Auto,
                      "a short earlier revision restores automatic scrollbar visibility");
                versions.SelectedIndex=0;
                list.SelectedIndex=1;
                Check(detail.Text=="short" && detail.VerticalScrollBarVisibility==ScrollBarVisibility.Auto &&
                      detail.TextWrapping==TextWrapping.Wrap && detail.SelectionLength==0,
                      "switching to a short entry preserves wrapping and clears the old selection");
                var current=(Entry)list.SelectedItem;
                current.Text=new string('A',16384);
                Call(c,"RefreshList");
                bool reserved=detail.VerticalScrollBarVisibility==ScrollBarVisibility.Visible;
                current.Text=current.Text.Substring(1);
                Call(c,"RefreshList");
                Check(reserved && detail.VerticalScrollBarVisibility==ScrollBarVisibility.Auto && detail.Text==current.Text,
                      "updates to the same entry cross the scrollbar threshold in both directions");
            });
        }
    }
}
