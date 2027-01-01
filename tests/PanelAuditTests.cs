using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TypeTrail {
    internal static partial class HistoryRecoveryTests {
        // In-process WPF peers inspect only the invisible test panel. Do not
        // send real keys, access the clipboard, or drive a desktop application.
        static string PanelName(Window panel, string id) {
            var control = (Control)panel.FindName(id);
            var peer = UIElementAutomationPeer.CreatePeerForElement(control);
            return peer == null ? "" : peer.GetName() ?? "";
        }
        static bool PanelBlocked(Window panel, string overlay) {
            var cover = (Border)panel.FindName(overlay);
            return cover.Visibility == Visibility.Visible && cover.IsEnabled &&
                KeyboardNavigation.GetTabNavigation(cover) == KeyboardNavigationMode.Cycle &&
                KeyboardNavigation.GetControlTabNavigation(cover) == KeyboardNavigationMode.Cycle &&
                new[]{"SearchBox","DeleteButton","CopyButton","HistoryList"}.All(name =>
                    !((Control)panel.FindName(name)).IsEnabled);
        }
        static bool PanelControlFits(Window panel, string id) {
            var root=(FrameworkElement)panel.Content;
            var size=new Size(panel.Width,panel.Height);
            root.Measure(size); root.Arrange(new Rect(new Point(),size)); root.UpdateLayout();
            var control=(FrameworkElement)panel.FindName(id);
            var corner=control.TranslatePoint(new Point(),root);
            Rect drawn=root.LayoutTransform.TransformBounds(new Rect(new Point(),root.RenderSize));
            return control.Visibility==Visibility.Visible && control.ActualWidth>0 && control.ActualHeight>0 &&
                drawn.Width<=size.Width+1 && drawn.Height<=size.Height+1 && corner.X>=-1 && corner.Y>=-1 &&
                corner.X+control.ActualWidth<=root.ActualWidth+1 && corner.Y+control.ActualHeight<=root.ActualHeight+1;
        }
        static void PanelWorkAreas(Controller c, Window panel) {
            bool shortScreen=true,negative=true,restored=true;
            foreach(string lang in new[]{"zh","en"}) {
                Call(c,"ChangeLanguage",lang);
                foreach(var area in new []{new Rect(0,0,480,320),new Rect(-1120,-480,850,420),
                    new Rect(-640,36,500,760),new Rect(-1900,-980,1750,940),new Rect(0,0,1920,1040)}) {
                    // Apply only the deterministic layout, never the real
                    // desktop lookup, activation or foreground switch.
                    Call(c,"ApplyWorkArea",area);
                    var root=(FrameworkElement)panel.Content;
                    Matrix scale=root.LayoutTransform.Value;
                    bool fits=panel.Left>=area.Left-1 && panel.Top>=area.Top-1 &&
                        panel.Left+panel.Width<=area.Right+1 && panel.Top+panel.Height<=area.Bottom+1 &&
                        Math.Abs(panel.Left+panel.Width/2-area.Left-area.Width/2)<=1 &&
                        Math.Abs(panel.Top+panel.Height/2-area.Top-area.Height/2)<=1 &&
                        scale.M11>0 && Math.Abs(scale.M11-scale.M22)<0.0001 && !panel.IsVisible &&
                        PanelControlFits(panel,"CopyButton") && PanelControlFits(panel,"DetailText") &&
                        PanelControlFits(panel,"CloseButton");
                    Call(c,"OpenSettings");
                    fits &= PanelControlFits(panel,"SettingsCloseButton") && PanelControlFits(panel,"SaveSettingsButton");
                    Call(c,"CloseSettings");
                    Call(c,"OpenExportPanel");
                    fits &= PanelControlFits(panel,"ExportCloseButton") && PanelControlFits(panel,"ExportSaveButton");
                    Call(c,"CloseExportPanel");
                    if(area.Left<0 || area.Top<0) negative &= fits;
                    if(area.Width<660 || area.Height<440) shortScreen &= fits && scale.M11<1;
                    else restored &= fits && scale.IsIdentity && Math.Abs(panel.Width-880)<1 && Math.Abs(panel.Height-590)<1;
                }
            }
            Check(shortScreen,"narrow and short displays keep main, settings and export actions reachable in both languages");
            Check(negative,"monitors with negative coordinates keep the panel centered inside the work area");
            Check(restored,"returning to a large work area removes small-screen scaling and restores normal dimensions");
            var entry=Field<History>(c,"history").Entries.Single();
            var versions=(ComboBox)panel.FindName("VersionCombo");
            var detail=(TextBox)panel.FindName("DetailText");
            string body=entry.Versions[0].Text;
            bool originalFlag=entry.Truncated,readable=true;
            try {
                entry.Truncated=true;
                entry.Versions[0].Text=new string('A',5000);
                Call(c,"RefreshList"); versions.SelectedIndex=1;
                foreach(var size in new[]{new Size(480,320),new Size(320,240),new Size(240,180)}) {
                    Call(c,"ApplyWorkArea",new Rect(new Point(),size));
                    readable &= panel.Width<=size.Width && panel.Height<=size.Height && PanelControlFits(panel,"DetailText")
                        && detail.ActualHeight>=20 && detail.Text.Length==5000;
                }
            } finally {
                entry.Truncated=originalFlag; entry.Versions[0].Text=body; versions.SelectedIndex=0;
                Call(c,"ApplyWorkArea",new Rect(0,0,1920,1040));
                Call(c,"RefreshList");
            }
            Check(readable,"fixed outer margins do not collapse a long earlier draft at very small work areas");
        }
        static void PanelAudit(string folder) {
            var disk = new DiskStore(folder);
            if (!disk.TrySaveSettings(new Settings { Paused=true, FirstRun=false, Language="zh", HistoryFormat=3,
                RememberHistory=false, CharacterLimit=123456 })) throw new Exception(disk.Error);
            using (var c = new Controller(folder, ProfileIdentity.Key(folder), false, true, false)) {
                Call(c,"EnsureWindow");
                Window panel=Field<Window>(c,"window");
                try {
                    if (panel.IsVisible || Field<bool>(c,"liveCapture") || Field<IntPtr>(c,"previousWindow")!=IntPtr.Zero)
                        throw new Exception("Panel audit requires a private hidden offline controller.");
                    var record=Draft("abc-12345-xyz","past version");
                    Field<History>(c,"history").Entries.Add(record);
                    Call(c,"RefreshList");
                    var detail=(TextBox)panel.FindName("DetailText");
                    var query=(TextBox)panel.FindName("SearchBox");
                    var partial=(Button)panel.FindName("CopySelectionButton");
                    detail.Select(0,3);
                    Call(c,"RefreshList");
                    Check(detail.SelectedText=="abc" && partial.IsEnabled,
                        "an ordinary panel refresh preserves an active selection");
                    query.Text="xyz";
                    Check(detail.Text==record.Text && detail.SelectionLength==0 && !partial.IsEnabled,
                        "a new query on the same draft cannot reuse a previous copy selection");
                    query.Text="past";
                    detail.Select(0,4);
                    query.Text="version";
                    Check(detail.Text=="past version" && detail.SelectionLength==0 && !partial.IsEnabled,
                        "a new query on the same revision clears its stale selection");
                    query.Text="";
                    var language=(ComboBox)panel.FindName("LanguageCombo");
                    var capacity=(ComboBox)panel.FindName("LimitCombo");
                    var excluded=(TextBox)panel.FindName("ExcludedBox");
                    var names=new[]{"SearchBox","HistoryList","DetailText","VersionCombo","CloseButton","LimitCombo","LanguageCombo",
                        "ExcludedBox","SettingsCloseButton","ExportStart","ExportEnd","ExportCloseButton"};
                    var zhNames=new Dictionary<string,string>();
                    // Complete the first layout so XAML ElementName bindings
                    // run just as they would before the first real click.
                    var root=(FrameworkElement)panel.Content;
                    root.Measure(new Size(880,590)); root.Arrange(new Rect(0,0,880,590));
                    root.UpdateLayout();
                    Call(c,"OpenSettings");
                    Check(PanelBlocked(panel,"SettingsOverlay") && excluded.IsEnabled,
                        "settings confines Tab and Ctrl+Tab and disables covered actions");
                    string unsaved="删除, Delete, 记事本, TestApp";
                    excluded.Text=unsaved;
                    bool switches=true, localized=true;
                    for(int i=0;i<8;i++) {
                        string lang=i%2==0?"zh":"en";
                        language.SelectedItem=language.Items.Cast<ComboBoxItem>().Single(item=>(string)item.Tag==lang);
                        switches &= L.Language==lang && (string)((ComboBoxItem)capacity.SelectedItem).Tag=="123456" &&
                            excluded.Text==unsaved && (string)((Button)panel.FindName("SaveSettingsButton")).Content==L.T("保存设置") &&
                            (string)((Button)panel.FindName("CopyButton")).Content==L.T("复制整段") &&
                            ((TextBlock)panel.FindName("DetailSource")).Text==L.Display("记事本") && detail.Text==record.Text;
                        foreach(string id in names) {
                            string name=PanelName(panel,id);
                            localized &= !String.IsNullOrWhiteSpace(name) && name!="×";
                            if(i==0)zhNames[id]=name;
                            else localized &= (lang=="zh") == (zhNames[id]==name);
                        }
                    }
                    Check(switches,"eight language selections preserve unsaved text, custom capacity, labels and content");
                    Check(localized,"search, history, detail, settings, date and close controls have localized accessibility names");
                    Call(c,"CloseSettings");
                    Check(query.IsEnabled && ((Button)panel.FindName("DeleteButton")).IsEnabled,
                        "closing settings re-enables covered controls");
                    Call(c,"OpenExportPanel");
                    var start=(DatePicker)panel.FindName("ExportStart");
                    var end=(DatePicker)panel.FindName("ExportEnd");
                    Check(PanelBlocked(panel,"ExportOverlay") && start.IsEnabled && end.IsEnabled,
                        "date export confines navigation without disabling the date editors");
                    start.SelectedDate=new DateTime(2026,12,31);
                    end.SelectedDate=new DateTime(2027,1,2);
                    bool dates=true;
                    foreach(string lang in new[]{"zh","en","zh"}) {
                        Call(c,"ChangeLanguage",lang);
                        dates &= start.SelectedDate==new DateTime(2026,12,31) && end.SelectedDate==new DateTime(2027,1,2)
                            && (string)((Button)panel.FindName("ExportSaveButton")).Content==L.T("导出为文本");
                    }
                    Check(dates,"language switches preserve the custom date range across a year boundary");
                    Call(c,"CloseExportPanel");
                    Check(query.IsEnabled && ((Button)panel.FindName("CopyButton")).IsEnabled,
                        "closing export returns an active panel");
                    bool layout=true;
                    foreach(string lang in new[]{"zh","en"}) {
                        Call(c,"ChangeLanguage",lang);
                        var content=(FrameworkElement)panel.Content;
                        foreach(var size in new[]{new Size(660,440),new Size(720,490),new Size(880,590)}) {
                            content.Measure(size); content.Arrange(new Rect(new Point(),size));
                            var copy=(Button)panel.FindName("CopyButton");
                            var corner=copy.TranslatePoint(new Point(copy.ActualWidth,copy.ActualHeight),content);
                            layout &= detail.ActualWidth>0 && detail.ActualHeight>0 && copy.ActualWidth>0 &&
                                copy.ActualHeight>0 && corner.X<=size.Width+1 && corner.Y<=size.Height+1;
                        }
                    }
                    Check(layout,"detail and copy actions fit the bilingual panel at three supported sizes");
                    string body=record.Text,source=record.Source;
                    record.Text=""; record.Truncated=true;
                    record.Source="Windows artificial editor name (long) for custom apps";
                    Call(c,"RefreshList");
                    ((ComboBox)panel.FindName("VersionCombo")).SelectedIndex=1;
                    bool warningVisible=true;
                    foreach(string lang in new[]{"zh","en"}) {
                        Call(c,"ChangeLanguage",lang);
                        var content=(FrameworkElement)panel.Content;
                        foreach(var size in new[]{new Size(660,440),new Size(720,490),new Size(880,590)}) {
                            content.Measure(size); content.Arrange(new Rect(new Point(),size));
                            var meta=(TextBlock)panel.FindName("DetailMeta");
                            var clip=VisualTreeHelper.GetClip(meta);
                            warningVisible &= meta.Text.Contains(L.T("部分内容")) && meta.ActualHeight>0 &&
                                (clip==null || (clip.Bounds.Width+1>=meta.ActualWidth && clip.Bounds.Height+1>=meta.ActualHeight)) &&
                                detail.Text=="past version" && detail.ActualHeight>=20;
                        }
                    }
                    Check(warningVisible,"a clipped revision's warning and text both fit each bilingual window size");
                    record.Text=body; record.Source=source; record.Truncated=false;
                    ((ComboBox)panel.FindName("VersionCombo")).SelectedIndex=0;
                    Call(c,"RefreshList");
                    // Test display localization only. The offline controller has
                    // no active monitor or worker. Never start one in this test.
                    var prefs=Field<Settings>(c,"settings");
                    string status=Field<string>(c,"captureStatus"),state=Field<string>(c,"captureState");
                    const string app="Application Settings (Test)";
                    bool unchanged=true;
                    try {
                        prefs.Paused=false;
                        Set(c,"captureStatus",app+" · 已记录上屏文字");
                        Set(c,"captureState","ok");
                        foreach(string lang in new[]{"zh","en","zh","en"}) {
                            Call(c,"ChangeLanguage",lang);
                            string expected=app+L.T(" · 已记录上屏文字");
                            unchanged &= ((TextBlock)panel.FindName("StatusText")).Text==expected &&
                                Convert.ToString(((Button)panel.FindName("PauseButton")).ToolTip)==expected;
                        }
                    } finally {
                        prefs.Paused=true;
                        Set(c,"captureStatus",status); Set(c,"captureState",state);
                        Call(c,"ChangeLanguage","en");
                    }
                    Check(unchanged,"repeated translations preserve literal app names in status and tooltip");
                    prefs.Paused=false;
                    Set(c,"captureStatus",app+L.T(" · 正在监听上屏文字"));
                    Set(c,"captureState","ok");
                    Call(c,"TogglePause");
                    string tip=Convert.ToString(((Button)panel.FindName("PauseButton")).ToolTip);
                    Check(prefs.Paused && tip.IndexOf("paus",StringComparison.OrdinalIgnoreCase)>=0 &&
                        !tip.Contains(L.T(" · 正在监听上屏文字")), "the pause tooltip agrees with the paused state");
                    PanelWorkAreas(c,panel);
                    bool rebuilt=true;
                    for(int i=0;i<3;i++) {
                        query.Text="xyz"; detail.Select(0,3);
                        Call(c,"OpenSettings");
                        Call(c,"Hide");
                        Call(c,"EnsureWindow");
                        panel=Field<Window>(c,"window");
                        Call(c,"RefreshList");
                        detail=(TextBox)panel.FindName("DetailText"); query=(TextBox)panel.FindName("SearchBox");
                        rebuilt &= !panel.IsVisible && query.Text=="" && query.IsEnabled && detail.Text==record.Text &&
                            detail.SelectionLength==0 && ((Border)panel.FindName("SettingsOverlay")).Visibility==Visibility.Collapsed &&
                            (string)((Button)panel.FindName("CopyButton")).Content=="Copy all";
                    }
                    Check(rebuilt,"three hidden window rebuilds reset overlays and selection while retaining drafts and language");
                } finally {
                    Set(c,"closingPanel",true);
                    panel=Field<Window>(c,"window");
                    if(panel!=null)panel.Close();
                }
            }
        }
    }
}
