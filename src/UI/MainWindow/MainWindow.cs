using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace AWall {
// Main window: fields, construction, layout of the window, now-playing and detail views.
//
// Layout: glass sidebar and toolbar (functional layer), near-opaque content card (content layer).
//   ┌ sidebar (on the glass) ┬ toolbar: now-playing capsule · settings ───────────┐
//   │ 素材库 · count     [+] │ ┌ content card ───────────────────────────────────┐ │
//   │ search                 │ │ preview / title / meta / 应用到 / actions        │ │
//   │ library list           │ │ (or the settings page)                           │ │
//   │                        │ └──────────────────────────────────────────────────┘ │
//   │                        │ status line                                          │
public partial class MainWindow : Window {
 ListBox library=new ListBox(); TextBlock status=new TextBlock(); TextBox search=new TextBox(); TextBlock libraryEmpty=new TextBlock();
 const double PreviewAspect=76.0/44.0; ImageBrush previewBrush=new ImageBrush(){Stretch=Stretch.UniformToFill}; Border previewImage=new Border(); TextBlock previewHint=new TextBlock();
 TextBlock detailTitle=new TextBlock(),detailMeta=new TextBlock(),detailFile=new TextBlock(),badgeText=new TextBlock(),nowText=new TextBlock(),countText=new TextBlock(); Border badge=new Border();
 System.Windows.Shapes.Ellipse nowDot=new System.Windows.Shapes.Ellipse(); TextBlock pauseGlyph; Forms.ToolStripLabel trayNow; Forms.ToolStripMenuItem trayPause,trayStop; Forms.ContextMenuStrip trayMenu; string lastNow;
 string themeMode="system"; bool darkNow,glassNow; IntPtr windowHandle;
 Button propsButton,applyButton,stopButton,pauseButton,lockButton,settingsButton; PropertiesWindow propsWindow;
 FrameworkElement detailPage,settingsPage;
 CheckBox pauseCovered=new CheckBox(){IsChecked=true};
 List<Item> items=new List<Item>();
 Forms.NotifyIcon tray; bool exiting; bool testMode;
 string data=AppPaths.Data;
 // Wallpaper root: <project>\library\wallpapers; shared assets stay in library\we-assets.
 string root=AppPaths.DefaultWallpaperRoot;
 // Target of "设为动态桌面": null = every display, otherwise a Screen.DeviceName.
 string applyTarget; Panel targetPanel; FrameworkElement targetRow; TextBlock applyLabel;
 CheckBox autostartSwitch=new CheckBox(),rotationSwitch=new CheckBox(),overlaySwitch=new CheckBox();
 Button rotationItemButton,rotationIntervalButton,rotationOrderButton,videoBackendButton,pkgQualityButton,overlayMinutesButton,themePopup; TextBlock settingsHint; Forms.ToolStripMenuItem trayNext;
 IdleOverlay overlay;
 bool started,autostartLaunch;
 public MainWindow(bool test,bool autostart=false) {
  testMode=test; autostartLaunch=autostart&&!test; Directory.CreateDirectory(data); HookWallpaper(); overlay=new IdleOverlay(wallpaper); overlay.TestMode=test; overlay.LoadSettings(); overlay.Status+=SetStatus; overlay.Changed+=UpdateSettingsUi; RegisterCommands(); LoadLibraryRoot(); wallpaper.LibraryRoot=root; LoadVideoBackend(); LoadPkgQuality(); wallpaper.LoadSettings(); Title="AWall · 轻量动态壁纸"; Width=1080; Height=740; MinWidth=900; MinHeight=620; WindowStartupLocation=WindowStartupLocation.CenterScreen;
  string themeError;var styles=Theme.Load(out themeError);themeMode=LoadThemeMode();darkNow=ResolveDark();glassNow=Theme.GlassAvailable();
  var resources=new ResourceDictionary();resources.MergedDictionaries.Add(Theme.Palette(darkNow,glassNow));resources.MergedDictionaries.Add(styles);Resources=resources;
  SetResourceReference(BackgroundProperty,"WindowBg"); SetResourceReference(ForegroundProperty,"Text"); FontFamily=new FontFamily("Microsoft YaHei UI, Segoe UI"); FontSize=13; UseLayoutRounding=true; SnapsToDevicePixels=true;
  TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
  var appIcon=Theme.AppIcon(); if(appIcon!=null)Icon=appIcon;
  var outer=new Grid(); Content=outer;
  outer.ColumnDefinitions.Add(new ColumnDefinition(){Width=new GridLength(300)}); outer.ColumnDefinitions.Add(new ColumnDefinition());
  BuildSidebar(outer); BuildMain(outer);
  library.SelectionChanged+=delegate{ShowDetail(library.SelectedItem as Item);UpdateActionButtons();};
  KeyDown+=delegate(object s,KeyEventArgs e){if(e.Key==Key.Escape&&settingsPage.Visibility==Visibility.Visible){ShowSettings(false);e.Handled=true;}};
  BuildTray(test); Closing+=delegate(object s,System.ComponentModel.CancelEventArgs e){if(!exiting){e.Cancel=true;HideToTray();}};
  SourceInitialized+=delegate{var handle=new WindowInteropHelper(this).Handle;HwndSource.FromHwnd(handle).AddHook(ShellMessage);windowHandle=handle;ApplyBackdrop();};
  // A second launch (desktop icon, Start menu) signals this event instead of showing a message box.
  if(!test&&Program.ShowSignal!=null)System.Threading.ThreadPool.RegisterWaitForSingleObject(Program.ShowSignal,delegate{Dispatcher.BeginInvoke(new Action(ShowMain));},null,-1,false);
  SystemEvents.UserPreferenceChanged+=PreferenceChanged;
  wallpaper.Start(); overlay.Start();
  if(themeError!=null)SetStatus("界面样式加载失败，已使用默认样式："+themeError);
  Scan(); Loaded+=delegate{Startup();};
  UpdateNowPlaying();
 }
 // ---- Sidebar: sits directly on the glass (functional layer), like a macOS source list.
 void BuildSidebar(Grid outer){
  var side=new DockPanel(){Margin=new Thickness(16,10,8,14)}; outer.Children.Add(side);
  var head=new DockPanel(){Margin=new Thickness(4,0,0,10)}; DockPanel.SetDock(head,Dock.Top); side.Children.Add(head);
  var add=IconButton(head,"","添加素材",null); DockPanel.SetDock(add,Dock.Right);
  add.Click+=delegate{OpenMenu(add,new MenuChoice("导入本地文件…",false,Import),new MenuChoice("从 Wallpaper Engine 导入…",false,ImportFromWe),null,new MenuChoice("重新扫描素材库",false,delegate{Run("library.scan");}));};
  var titleRow=new StackPanel(){Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center}; head.Children.Add(titleRow);
  titleRow.Children.Add(new TextBlock(){Text="素材库",FontSize=17,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});
  Fg(countText,"Faint"); countText.FontSize=12; countText.Margin=new Thickness(8,3,0,0); countText.VerticalAlignment=VerticalAlignment.Center; titleRow.Children.Add(countText);
  search.Style=TryFindResource("SearchBox") as Style; search.Margin=new Thickness(0,0,4,10); search.TextChanged+=delegate{ApplyFilter();}; AutomationProperties.SetName(search,"搜索素材名称"); DockPanel.SetDock(search,Dock.Top); side.Children.Add(search);
  var listHost=new Grid(); side.Children.Add(listHost);
  library.Style=TryFindResource("Library") as Style; library.ItemTemplate=TryFindResource("ItemTemplate") as DataTemplate; AutomationProperties.SetName(library,"素材库"); listHost.Children.Add(library);
  Fg(libraryEmpty,"Faint"); libraryEmpty.TextWrapping=TextWrapping.Wrap; libraryEmpty.TextAlignment=TextAlignment.Center; libraryEmpty.Margin=new Thickness(16,40,16,0); libraryEmpty.IsHitTestVisible=false; libraryEmpty.Visibility=Visibility.Collapsed; listHost.Children.Add(libraryEmpty);
 }
 // ---- Toolbar, content card (detail / settings) and status line.
 void BuildMain(Grid outer){
  var main=new Grid(){Margin=new Thickness(8,10,16,12)}; Grid.SetColumn(main,1); outer.Children.Add(main);
  main.RowDefinitions.Add(new RowDefinition(){Height=GridLength.Auto}); main.RowDefinitions.Add(new RowDefinition()); main.RowDefinitions.Add(new RowDefinition(){Height=GridLength.Auto});
  // Toolbar: what is on the desktop now, with its controls; settings at the trailing end.
  var toolbar=new DockPanel(){Margin=new Thickness(0,0,0,10)}; main.Children.Add(toolbar);
  settingsButton=IconButton(toolbar,"","设置",delegate{ShowSettings(settingsPage.Visibility!=Visibility.Visible);}); DockPanel.SetDock(settingsButton,Dock.Right);
  var capsule=new Border(){CornerRadius=new CornerRadius(18),BorderThickness=new Thickness(1),Padding=new Thickness(14,2,4,2),HorizontalAlignment=HorizontalAlignment.Left,MinHeight=36};
  capsule.SetResourceReference(Border.BackgroundProperty,"Capsule"); capsule.SetResourceReference(Border.BorderBrushProperty,"Line"); toolbar.Children.Add(capsule);
  var capsuleRow=new StackPanel(){Orientation=Orientation.Horizontal}; capsule.Child=capsuleRow;
  nowDot.Width=8; nowDot.Height=8; nowDot.Fill=Theme.Idle; nowDot.VerticalAlignment=VerticalAlignment.Center; nowDot.Margin=new Thickness(0,1,9,0); capsuleRow.Children.Add(nowDot);
  nowText.Text="未播放"; nowText.MaxWidth=340; nowText.TextTrimming=TextTrimming.CharacterEllipsis; nowText.VerticalAlignment=VerticalAlignment.Center; nowText.Margin=new Thickness(0,0,8,0); capsuleRow.Children.Add(nowText);
  var divider=new Border(){Width=1,Height=16,Margin=new Thickness(2,0,4,0),VerticalAlignment=VerticalAlignment.Center}; divider.SetResourceReference(Border.BackgroundProperty,"Line"); capsuleRow.Children.Add(divider);
  pauseButton=IconButton(capsuleRow,"","暂停",delegate{Run("wallpaper.toggle-pause");}); pauseGlyph=(TextBlock)((StackPanel)pauseButton.Content).Children[0];
  lockButton=IconButton(capsuleRow,"","同步锁屏快照：把主显示器当前画面设为锁屏图片",delegate{Run("wallpaper.lock-snapshot");});
  stopButton=IconButton(capsuleRow,"","停止壁纸（并清除下次启动时恢复的布局）",delegate{Run("wallpaper.stop");});
  foreach(var b in new[]{pauseButton,lockButton,stopButton}){b.MinWidth=30;b.MinHeight=30;b.Padding=new Thickness(7,5,7,5);}
  // Content card: the content layer, near-opaque so text and the preview stay legible over any wallpaper.
  var card=new Border(){BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(14)}; card.SetResourceReference(Border.BackgroundProperty,"Surface"); card.SetResourceReference(Border.BorderBrushProperty,"Line"); Grid.SetRow(card,1); main.Children.Add(card);
  var pages=new Grid(); card.Child=pages;
  detailPage=BuildDetail(); pages.Children.Add(detailPage);
  settingsPage=BuildSettings(); settingsPage.Visibility=Visibility.Collapsed; pages.Children.Add(settingsPage);
  // Status line: progress and results of the last action.
  var statusBar=new DockPanel(){Margin=new Thickness(6,10,6,0)}; Grid.SetRow(statusBar,2); main.Children.Add(statusBar);
  var statusIcon=Fg(new TextBlock(){Text="",FontSize=12,Margin=new Thickness(0,1,8,0),VerticalAlignment=VerticalAlignment.Center},"Faint"); statusIcon.SetResourceReference(TextBlock.FontFamilyProperty,"IconFont"); statusBar.Children.Add(statusIcon);
  Fg(status,"Muted"); status.FontSize=12; status.TextTrimming=TextTrimming.CharacterEllipsis; status.VerticalAlignment=VerticalAlignment.Center; statusBar.Children.Add(status);
 }
 FrameworkElement BuildDetail(){
  var right=new Grid(){Margin=new Thickness(20,20,20,12)};
  right.RowDefinitions.Add(new RowDefinition(){MinHeight=140}); for(int i=0;i<3;i++)right.RowDefinitions.Add(new RowDefinition(){Height=GridLength.Auto});
  // Preview: same framing as the library thumbnails (76:44, fill + centre crop), scaled to the space available.
  var previewFrame=new Border(){CornerRadius=new CornerRadius(12)}; previewFrame.SetResourceReference(Border.BackgroundProperty,"PreviewBack");
  previewFrame.Effect=new DropShadowEffect(){BlurRadius=22,ShadowDepth=6,Direction=270,Opacity=0.16,Color=Colors.Black};
  var previewHost=new Grid(); right.Children.Add(previewHost); previewFrame.HorizontalAlignment=HorizontalAlignment.Center; previewFrame.VerticalAlignment=VerticalAlignment.Center; previewHost.Children.Add(previewFrame);
  previewHost.SizeChanged+=delegate{double w=previewHost.ActualWidth,h=previewHost.ActualHeight-10;if(w<=0||h<=0)return;double fw=Math.Min(w,h*PreviewAspect);previewFrame.Width=Math.Floor(fw);previewFrame.Height=Math.Floor(fw/PreviewAspect);};
  var previewGrid=new Grid(); previewFrame.Child=previewGrid;
  previewHint.Text="选择左侧的素材查看预览"; Fg(previewHint,"Faint"); previewHint.HorizontalAlignment=HorizontalAlignment.Center; previewHint.VerticalAlignment=VerticalAlignment.Center; previewGrid.Children.Add(previewHint);
  previewImage.CornerRadius=new CornerRadius(12); previewImage.Background=previewBrush; previewImage.Visibility=Visibility.Collapsed; previewGrid.Children.Add(previewImage);
  var info=new StackPanel(){Margin=new Thickness(2,14,2,0)}; Grid.SetRow(info,1); right.Children.Add(info);
  detailTitle.Text="未选择素材"; detailTitle.FontSize=20; detailTitle.FontWeight=FontWeights.SemiBold; detailTitle.TextTrimming=TextTrimming.CharacterEllipsis; info.Children.Add(detailTitle);
  var metaRow=new StackPanel(){Orientation=Orientation.Horizontal,Margin=new Thickness(0,7,0,0)}; info.Children.Add(metaRow);
  badge.CornerRadius=new CornerRadius(4); badge.Padding=new Thickness(7,1,7,2); badge.Margin=new Thickness(0,0,10,0); badge.VerticalAlignment=VerticalAlignment.Center; badge.Visibility=Visibility.Collapsed; badge.Child=badgeText; metaRow.Children.Add(badge);
  badgeText.FontSize=11; badgeText.FontWeight=FontWeights.SemiBold;
  Fg(detailMeta,"Muted"); detailMeta.VerticalAlignment=VerticalAlignment.Center; metaRow.Children.Add(detailMeta);
  Fg(detailFile,"Faint"); detailFile.FontSize=12; detailFile.Margin=new Thickness(0,5,0,0); detailFile.TextTrimming=TextTrimming.CharacterEllipsis; info.Children.Add(detailFile);
  // "应用到": a segmented control, only shown with more than one display.
  var targets=new DockPanel(){Margin=new Thickness(2,14,2,0)}; Grid.SetRow(targets,2); right.Children.Add(targets); targetRow=targets;
  targets.Children.Add(Fg(new TextBlock(){Text="应用到",FontSize=12,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,10,0)},"Muted"));
  var segments=new Border(){CornerRadius=new CornerRadius(8),Padding=new Thickness(2),HorizontalAlignment=HorizontalAlignment.Left}; segments.SetResourceReference(Border.BackgroundProperty,"SegmentBack"); targets.Children.Add(segments);
  targetPanel=new StackPanel(){Orientation=Orientation.Horizontal}; segments.Child=targetPanel;
  // Actions on the selected item. Playback controls live in the toolbar capsule.
  var actions=new WrapPanel(){Margin=new Thickness(2,16,2,0)}; Grid.SetRow(actions,3); right.Children.Add(actions);
  applyButton=AddButton(actions,"","设为动态桌面",Apply,"PrimaryButton"); applyLabel=(TextBlock)((StackPanel)applyButton.Content).Children[1];
  rotationItemButton=AddButton(actions,"","加入轮播",ToggleRotationItem,"SoftButton");
  propsButton=AddButton(actions,"","调整参数",OpenProperties,"SoftButton");propsButton.Visibility=Visibility.Collapsed;
  foreach(var b in new[]{rotationItemButton,propsButton})b.MinHeight=36;
  BuildTargets();
  return right;
 }
 // ---- Settings page: grouped rows, a label on the left and its control on the right (settings.md).
 FrameworkElement BuildSettings(){
  var scroll=new ScrollViewer(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false,Style=TryFindResource("SlimScroll") as Style};
  var page=new StackPanel(){Margin=new Thickness(24,18,24,24)}; scroll.Content=page;
  var head=new DockPanel(){Margin=new Thickness(0,0,0,4)}; page.Children.Add(head);
  var done=new Button(){Content="完成",Style=TryFindResource("SoftButton") as Style,Margin=new Thickness(0),Padding=new Thickness(16,5,16,6)}; done.Click+=delegate{ShowSettings(false);}; DockPanel.SetDock(done,Dock.Right); head.Children.Add(done);
  head.Children.Add(new TextBlock(){Text="设置",FontSize=20,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});
  foreach(var sw in new[]{pauseCovered,autostartSwitch,rotationSwitch,overlaySwitch}){sw.Style=TryFindResource("Switch") as Style;sw.VerticalAlignment=VerticalAlignment.Center;}
  pauseCovered.Click+=delegate{wallpaper.SetPauseWhenCovered(pauseCovered.IsChecked==true);};
  autostartSwitch.IsChecked=Autostart.Enabled; autostartSwitch.Click+=delegate{SetAutostart(autostartSwitch.IsChecked==true);};
  rotationSwitch.IsChecked=wallpaper.RotationOn; rotationSwitch.Click+=delegate{wallpaper.SetRotation(rotationSwitch.IsChecked==true);};
  overlaySwitch.IsChecked=overlay.Enabled; overlaySwitch.Click+=delegate{overlay.SetEnabled(overlaySwitch.IsChecked==true);};
  videoBackendButton=PopupButton(delegate{var list=new List<MenuChoice>{new MenuChoice("原生硬解（推荐）",ScenePlayer.VideoBackend=="builtin",delegate{SetVideoBackend("builtin");}),new MenuChoice("WebView2",ScenePlayer.VideoBackend=="webview2",delegate{SetVideoBackend("webview2");})};if(ScenePlayer.MpvAvailable)list.Add(new MenuChoice("mpv",ScenePlayer.VideoBackend=="mpv",delegate{SetVideoBackend("mpv");}));return list;});
  pkgQualityButton=PopupButton(delegate{return PkgQualityLevels.Select(level=>new MenuChoice(PkgQualityLabel(level),ScenePlayer.PkgQuality==level,delegate{SetPkgQuality(level);})).ToList();});
  rotationIntervalButton=PopupButton(delegate{return WallpaperService.RotationChoices.Select(m=>new MenuChoice("每 "+WallpaperService.RotationLabel(m),wallpaper.RotationMinutes==m,delegate{wallpaper.SetRotationInterval(m);})).ToList();});
  rotationOrderButton=PopupButton(delegate{return new List<MenuChoice>{new MenuChoice("按素材库顺序",!wallpaper.RotationRandom,delegate{wallpaper.SetRotationOrder(false);}),new MenuChoice("随机",wallpaper.RotationRandom,delegate{wallpaper.SetRotationOrder(true);})};});
  overlayMinutesButton=PopupButton(delegate{return IdleOverlay.Choices.Select(m=>new MenuChoice(IdleOverlay.Label(m),overlay.Minutes==m,delegate{overlay.SetMinutes(m);})).ToList();});
  themePopup=PopupButton(delegate{return new List<MenuChoice>{new MenuChoice("跟随系统",themeMode=="system",delegate{SetThemeMode("system");}),new MenuChoice("浅色",themeMode=="light",delegate{SetThemeMode("light");}),new MenuChoice("深色",themeMode=="dark",delegate{SetThemeMode("dark");})};});
  settingsHint=new TextBlock();
  page.Children.Add(Group("播放",null,
   Row("全屏应用时暂停","看视频、玩游戏时壁纸停止渲染，几乎不占资源。",pauseCovered),
   Row("MP4 播放器","原生硬解零额外进程、内存最低；不支持的编码自动改用 WebView2。",videoBackendButton),
   Row("PKG 画质","Wallpaper Engine 场景的辉光等特效分辨率。档位越低越省内存和显存。",pkgQualityButton)));
  page.Children.Add(Group("轮播",settingsHint,
   Row("轮播",null,rotationSwitch),
   Row("间隔",null,rotationIntervalButton),
   Row("顺序",null,rotationOrderButton)));
  page.Children.Add(Group("桌面锁屏遮罩",Footnote("闲置达到设定时间后，用当前壁纸全屏盖住屏幕，动鼠标或按键退出。看视频、玩游戏时不会弹出。"),
   Row("桌面锁屏遮罩",null,overlaySwitch),
   Row("闲置时间",null,overlayMinutesButton)));
  page.Children.Add(Group("通用",Footnote("关闭窗口后 AWall 驻留在托盘，单击托盘图标可再次打开。"),
   Row("开机自动启动","登录后只在托盘运行，并恢复上次的壁纸。",autostartSwitch),
   Row("外观",null,themePopup)));
  UpdateSettingsUi();
  return scroll;
 }
 void ShowSettings(bool show){
  if(settingsPage==null)return;
  settingsPage.Visibility=show?Visibility.Visible:Visibility.Collapsed;detailPage.Visibility=show?Visibility.Collapsed:Visibility.Visible;
  if(show)settingsButton.SetResourceReference(Button.BackgroundProperty,"Selected");else settingsButton.Background=Brushes.Transparent;
  settingsButton.ToolTip=show?"返回素材详情":"设置";
 }
 static TextBlock Footnote(string text){return Fg(new TextBlock(){Text=text},"Faint");}
 FrameworkElement Group(string title,TextBlock footer,params FrameworkElement[] rows){
  var box=new StackPanel(){Margin=new Thickness(0,18,0,0)};
  box.Children.Add(Fg(new TextBlock(){Text=title,FontSize=12,FontWeight=FontWeights.SemiBold,Margin=new Thickness(12,0,0,7)},"Muted"));
  var card=new Border(){CornerRadius=new CornerRadius(10),BorderThickness=new Thickness(1)}; card.SetResourceReference(Border.BackgroundProperty,"Group"); card.SetResourceReference(Border.BorderBrushProperty,"Line"); box.Children.Add(card);
  var list=new StackPanel(); card.Child=list;
  for(int i=0;i<rows.Length;i++){
   if(i>0){var line=new Border(){Height=1,Margin=new Thickness(14,0,0,0)};line.SetResourceReference(Border.BackgroundProperty,"Line");list.Children.Add(line);}
   list.Children.Add(rows[i]);
  }
  if(footer!=null){footer.FontSize=12;footer.TextWrapping=TextWrapping.Wrap;footer.Margin=new Thickness(12,7,12,0);Fg(footer,"Faint");box.Children.Add(footer);}
  return box;
 }
 static FrameworkElement Row(string title,string description,FrameworkElement control){
  var row=new Grid(){Margin=new Thickness(14,9,12,9),MinHeight=30};
  row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition(){Width=GridLength.Auto});
  var text=new StackPanel(){VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,16,0)}; row.Children.Add(text);
  text.Children.Add(new TextBlock(){Text=title,TextWrapping=TextWrapping.Wrap});
  if(description!=null)text.Children.Add(Fg(new TextBlock(){Text=description,FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,0)},"Faint"));
  AutomationProperties.SetName(control,title);
  control.VerticalAlignment=VerticalAlignment.Center; Grid.SetColumn(control,1); row.Children.Add(control);
  return row;
 }
 // ---- Menus: pop-up buttons (every choice visible, current one checked) and the + button.
 sealed class MenuChoice {public readonly string Text;public readonly bool Checked;public readonly Action Run;public MenuChoice(string text,bool isChecked,Action run){Text=text;Checked=isChecked;Run=run;}}
 Button PopupButton(Func<List<MenuChoice>> choices){
  var value=new TextBlock(){VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
  var chevron=new TextBlock(){Text="",FontSize=10,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,1,0,0)}; chevron.SetResourceReference(TextBlock.FontFamilyProperty,"IconFont"); Fg(chevron,"Muted");
  var content=new DockPanel(); DockPanel.SetDock(chevron,Dock.Right); content.Children.Add(chevron); content.Children.Add(value);
  var b=new Button(){Content=content,Style=TryFindResource("PopupButton") as Style,Tag=value};
  b.Click+=delegate{OpenMenu(b,choices().ToArray());};
  return b;
 }
 static void SetPopupText(Button b,string text){if(b==null)return;var value=b.Tag as TextBlock;if(value!=null)value.Text=text;}
 void OpenMenu(Button owner,params MenuChoice[] choices){
  var menu=new ContextMenu(){Style=TryFindResource("PopupMenu") as Style,PlacementTarget=owner,Placement=PlacementMode.Bottom,MinWidth=Math.Max(owner.ActualWidth,180)};
  foreach(var c in choices){
   if(c==null){menu.Items.Add(new Separator(){Style=TryFindResource("PopupMenuSeparator") as Style});continue;}
   var choice=c;var item=new MenuItem(){Header=choice.Text,IsChecked=choice.Checked,Style=TryFindResource("PopupMenuItem") as Style};
   item.Click+=delegate{try{choice.Run();}catch(Exception e){SetStatus(e.Message);}};
   menu.Items.Add(item);
  }
  // Attached to the button so the menu resolves the window's theme resources.
  owner.ContextMenu=menu;menu.IsOpen=true;
 }
 // Runs once: from Loaded, or directly for a hidden --autostart launch (the window is first shown
 // later from the tray, and its Loaded must not restore a second time).
 void Startup(){
  if(started)return;started=true;
  if(testMode){Hide();var a=Environment.GetCommandLineArgs();int at=Array.IndexOf(a,"--test-file");if(at>=0&&at+1<a.Length){string f=Path.GetFullPath(a[at+1]);items=new List<Item>{new Item(){Title=Path.GetFileName(f),Type=Item.TypeOf(f),File=f,Preview=""}};Bind();library.SelectedIndex=0;}if(a.Contains("--test-transitions"))TestTransitions();else if(a.Contains("--test-library"))TestLibrary();else RunTest();return;}
  if(DesktopIcons.RecoverAfterCrash())SetStatus("上次 AWall 隐藏桌面图标后异常退出，已恢复桌面图标。");
  if(Taskbar.RecoverAfterCrash())SetStatus("已恢复旧版 AWall 隐藏的任务栏。");
  ExplorerMenu.Cleanup();
  RepairAutostart();wallpaper.ResetRotationClock();
  if(autostartLaunch)RestoreAfterLogin();else RestoreLayout();
 }
 // Create the window handle (tray, shell hooks) without showing the main window.
 public void StartHidden(){new WindowInteropHelper(this).EnsureHandle();Dispatcher.BeginInvoke(new Action(Startup));}
 // Theme-aware foreground: TextBlock and Control share TextElement.ForegroundProperty.
 static T Fg<T>(T element,string key) where T:FrameworkElement{element.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,key);return element;}
 Button AddButton(Panel p,string glyph,string text,Action a,string style) {
  var icon=new TextBlock(){Text=glyph,FontSize=14,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,text==null?0:8,0)};icon.SetResourceReference(TextBlock.FontFamilyProperty,"IconFont");
  var content=new StackPanel(){Orientation=Orientation.Horizontal};content.Children.Add(icon);if(text!=null)content.Children.Add(new TextBlock(){Text=text,VerticalAlignment=VerticalAlignment.Center});
  var b=new Button(){Content=content,Style=TryFindResource(style) as Style};if(a!=null)b.Click+=delegate{try{a();}catch(Exception e){SetStatus(e.Message);}};p.Children.Add(b);return b;
 }
 // Icon-only button: the tooltip doubles as the accessible name.
 Button IconButton(Panel p,string glyph,string label,Action a){var b=AddButton(p,glyph,null,a,"PlainButton");b.ToolTip=label;AutomationProperties.SetName(b,label);return b;}
 // ---- Now playing across displays
 string NowTitle(){var distinct=wallpaper.Layout.Values.Where(x=>x!=null).GroupBy(x=>WallpaperService.ItemKey(x)).Select(g=>g.First()).ToList();return distinct.Count==0?"":distinct.Count==1?distinct[0].Title:distinct.Count+" 个壁纸（多屏）";}
 string NowDetail(){
  var layout=wallpaper.Layout;if(layout.Count==0)return null;var screens=WallpaperService.OrderedScreens();if(screens.Length<2)return current==null?null:current.Title;
  var lines=new List<string>();
  for(int i=0;i<screens.Length;i++){Item shown;lines.Add("显示器 "+(i+1)+(screens[i].Primary?"（主）":"")+"："+(layout.TryGetValue(screens[i].DeviceName,out shown)&&shown!=null?shown.Title:"未播放"));}
  return String.Join("\n",lines.ToArray());
 }
 // ---- "应用到" segments: all displays, or one of them (numbered left to right)
 void BuildTargets(){
  if(targetPanel==null)return;targetPanel.Children.Clear();
  var screens=WallpaperService.OrderedScreens();
  if(applyTarget!=null&&!screens.Any(s=>s.DeviceName==applyTarget))applyTarget=null;
  if(screens.Length<2){applyTarget=null;targetRow.Visibility=Visibility.Collapsed;UpdateTargetButtons();return;}
  targetRow.Visibility=Visibility.Visible;
  AddTarget("全部显示器",null);
  for(int i=0;i<screens.Length;i++)AddTarget("显示器 "+(i+1)+(screens[i].Primary?" · 主":""),screens[i].DeviceName);
  UpdateTargetButtons();
 }
 void AddTarget(string text,string device){
  var b=new Button(){Content=text,Style=TryFindResource("SegmentButton") as Style,Tag=device};
  b.Click+=delegate{applyTarget=device;UpdateActionButtons();};
  targetPanel.Children.Add(b);
 }
 void UpdateTargetButtons(){
  var screens=WallpaperService.OrderedScreens();var layout=wallpaper.Layout;
  if(targetPanel!=null)foreach(var b in targetPanel.Children.OfType<Button>()){
   string device=b.Tag as string;bool on=device==applyTarget;
   if(on)b.SetResourceReference(Button.BackgroundProperty,"SegmentOn");else b.Background=Brushes.Transparent;
   b.FontWeight=on?FontWeights.SemiBold:FontWeights.Normal;
   var screen=screens.FirstOrDefault(x=>x.DeviceName==device);Item shown;
   b.ToolTip=device==null?"所有显示器播放同一张壁纸":screen==null?null:screen.Bounds.Width+"×"+screen.Bounds.Height+" · 当前："+(layout.TryGetValue(device,out shown)&&shown!=null?shown.Title:"未播放");
  }
  if(applyLabel!=null){int index=applyTarget==null?-1:Array.FindIndex(screens,x=>x.DeviceName==applyTarget);applyLabel.Text=index<0?"设为动态桌面":"设到显示器 "+(index+1);}
 }
 static void SetButtonText(Button b,string text){if(b==null)return;var content=b.Content as StackPanel;if(content!=null&&content.Children.Count>1)((TextBlock)content.Children[1]).Text=text;}
 static string Shorten(string text,int max){text=text??"";return text.Length>max?text.Substring(0,max-1)+"…":text;}
 void HideToTray(){
  Hide();
  // Release decoded UI preview & thumbnail bitmaps while sitting in the tray.
  previewBrush.ImageSource=null;
  previewImage.Visibility=Visibility.Collapsed;
  foreach(var it in items)it.ResetThumb();
  var t=new DispatcherTimer(TimeSpan.FromMilliseconds(800),DispatcherPriority.Background,delegate(object s,EventArgs e){
   ((DispatcherTimer)s).Stop();
   if(!IsVisible&&!exiting)Native.TrimMemory(true);
  },Dispatcher);
  t.Start();
 }
 void ShowMain(){
  if(exiting)return;
  bool wasHidden=!IsVisible;
  if(wasHidden)Show();
  if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;
  if(wasHidden){library.Items.Refresh();ShowDetail(library.SelectedItem as Item);}
  Activate();Topmost=true;Topmost=false;Focus();
 }
 static string WebMeta(Item item){
  var present=WebPresent.Of(item.File);
  if(WallpaperService.RouteOf(item)==PresentRoute.SnapshotToSystemWallpaper)
   return present.Mode==PresentMode.Interval?"网页 · 快照档：每 "+present.IntervalSeconds+" 秒离屏渲染一次，设为系统壁纸":"网页 · 静态：渲染一次后设为系统壁纸";
  return "网页 · WebView2 离线渲染（首次播放后自动生成预览图）";
 }
 void ShowDetail(Item item){
  if(item==null)return;
  detailTitle.Text=String.IsNullOrEmpty(item.Title)?"未命名素材":item.Title;detailTitle.ToolTip=item.Title;
  badge.Visibility=Visibility.Visible;badge.SetResourceReference(Border.BackgroundProperty,item.BadgeKey+"Back");badgeText.SetResourceReference(TextBlock.ForegroundProperty,item.BadgeKey+"Fore");badgeText.Text=item.Badge;
  detailMeta.Text=item.Type=="video"?(MpvActive?"视频 · mpv 硬件解码":ScenePlayer.VideoBackend=="webview2"?"视频 · WebView2 硬件解码":"视频 · 原生 Media Foundation 硬件解码（零额外进程）"):item.Type=="scene"?"PKG 场景 · WebGL 兼容渲染（非官方引擎）":item.Type=="image"?"图片 · 设为 Windows 系统壁纸（AWall 不参与渲染）":WebMeta(item);
  detailFile.Text=Path.GetFileName(item.File??"");detailFile.ToolTip=item.File;
  propsButton.Visibility=item.Type=="web"&&WebProperties.Parse(item).Count>0?Visibility.Visible:Visibility.Collapsed;
  SetButtonText(rotationItemButton,wallpaper.InRotation(item)?"移出轮播":"加入轮播");
  var image=Item.LoadImage(item.Preview,1280);previewBrush.ImageSource=image;
  previewImage.Visibility=image==null?Visibility.Collapsed:Visibility.Visible;previewHint.Visibility=image==null?Visibility.Visible:Visibility.Collapsed;
  previewHint.Text="暂无预览";
 }
 // Parameters declared inside an HTML wallpaper. Changes apply live when that wallpaper is playing
 // and are saved for the next time it plays.
 void OpenProperties(){
  var item=library.SelectedItem as Item;if(item==null||item.Type!="web")return;
  string error;var props=WebProperties.Parse(item,out error);
  if(error!=null){SetStatus(error);return;}
  if(props.Count==0){SetStatus("这个网页没有声明可调参数。");return;}
  if(propsWindow!=null){propsWindow.Close();propsWindow=null;}
  propsWindow=new PropertiesWindow(this,item,props,delegate(string name,object value){
   wallpaper.SetWebProperty(item,name,value);
  },darkNow);
  propsWindow.Closed+=delegate(object s,EventArgs e){if(propsWindow==s)propsWindow=null;};
  propsWindow.Show();
 }
 void Bind(){library.ItemsSource=null;library.ItemsSource=items;ApplyFilter();}
 void ApplyFilter(){
  var view=CollectionViewSource.GetDefaultView(items);if(view==null)return;string q=(search.Text??"").Trim();
  if(q.Length==0){view.Filter=null;countText.Text=items.Count+" 项";ShowLibraryEmpty(items.Count==0?"素材库还是空的\n点右上角的 + 导入 MP4、PKG、HTML 或图片":null);return;}
  int matched=0;
  view.Filter=delegate(object o){var it=o as Item;bool ok=it!=null&&(it.Title??"").IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0;if(ok)matched++;return ok;};
  countText.Text=matched+" / "+items.Count;
  ShowLibraryEmpty(matched==0?"没有名称包含“"+q+"”的素材":null);
 }
 void ShowLibraryEmpty(string text){libraryEmpty.Text=text??"";libraryEmpty.Visibility=text==null?Visibility.Collapsed:Visibility.Visible;}
 // "设为动态桌面" is disabled while the selected item is already the active
 // wallpaper (playing, paused or loading); "停止壁纸" only when nothing is active.
 bool IsItemActive(Item item){
  var layout=wallpaper.Layout;if(item==null||layout.Count==0)return false;
  var screens=Forms.Screen.AllScreens;
  var targets=applyTarget!=null&&screens.Any(s=>s.DeviceName==applyTarget)?new[]{applyTarget}:screens.Select(s=>s.DeviceName).ToArray();
  foreach(var device in targets){Item shown;if(!layout.TryGetValue(device,out shown)||!WallpaperService.SameItem(shown,item))return false;}
  return true;
 }
 void UpdateActionButtons(){
  bool active=wallpaper.Active;
  if(applyButton!=null)applyButton.IsEnabled=library.SelectedItem is Item&&!IsItemActive(library.SelectedItem as Item);
  if(stopButton!=null)stopButton.IsEnabled=active;
  if(pauseButton!=null)pauseButton.IsEnabled=current!=null;
  if(lockButton!=null)lockButton.IsEnabled=current!=null;
  UpdateTargetButtons();
 }
 void UpdateNowPlaying(){
  UpdateActionButtons();
  bool loading=wallpaper.Loading,paused=wallpaper.Paused;
  string text=current==null?"未播放":(loading?"正在加载 · ":paused?"已暂停 · ":"正在播放 · ")+NowTitle();
  string detail=NowDetail();
  string key=text+"|"+paused+"|"+detail;if(key==lastNow)return;lastNow=key;
  nowText.Text=text;nowText.ToolTip=detail;
  nowDot.Fill=current==null?Theme.Idle:loading?Theme.Accent:paused?Theme.Warn:Theme.Ok;
  if(pauseGlyph!=null){pauseGlyph.Text=paused?"":"";string label=paused?"继续播放":"暂停";pauseButton.ToolTip=label;AutomationProperties.SetName(pauseButton,label);}
  if(tray!=null)tray.Text=Shorten("AWall · "+text,63);
 }
 void SetStatus(string s){status.Text=s;status.ToolTip=s;UpdateNowPlaying();AppLog.Write(Path.Combine(data,"AWall.log"),DateTime.Now.ToString("s")+" "+s);}
 void Exit(){
  exiting=true;
  if(overlay!=null)overlay.Dispose();
  DesktopIcons.Restore();
  wallpaper.Shutdown();
  SystemEvents.UserPreferenceChanged-=PreferenceChanged;
  if(tray!=null){var ico=tray.Icon;tray.Visible=false;tray.Dispose();if(ico!=null)try{ico.Dispose();}catch{}}
  if(trayMenu!=null)try{trayMenu.Dispose();}catch{}
  Application.Current.Shutdown();
 }
}
}
