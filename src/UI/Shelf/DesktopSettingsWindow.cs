using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace AWall {
// 桌面设置: glass, page flip and page behaviour (DesktopLook, plus the dock / double-click / corner switches,
// which go through the command table). Opened from the dock's gear and from the main window.
public sealed class DesktopSettingsWindow : Window {
 readonly ShelfService shelf;readonly FenceService fences;readonly Func<string,CommandArgs,CommandResult> run;
 readonly StackPanel list;readonly LiveGlass glass;
 readonly DispatcherTimer cardTimer=new DispatcherTimer(){Interval=TimeSpan.FromMilliseconds(250)};
 double pendingCardOpacity=-1;

 public DesktopSettingsWindow(ShelfService shelf,FenceService fences,Func<string,CommandArgs,CommandResult> run){
  this.shelf=shelf;this.fences=fences;this.run=run;
  WindowStyle=WindowStyle.None;AllowsTransparency=true;Background=Brushes.Transparent;ResizeMode=ResizeMode.NoResize;
  ShowInTaskbar=true;Topmost=true;Width=460;SizeToContent=SizeToContent.Height;Title="AWall 桌面设置";WindowStartupLocation=WindowStartupLocation.CenterScreen;
  TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
  var title=new TextBlock(){Text="桌面设置",FontSize=18,FontWeight=FontWeights.SemiBold,Foreground=Glass.B(Glass.TextColor),VerticalAlignment=VerticalAlignment.Center};
  var close=new Border(){Width=32,Height=32,CornerRadius=new CornerRadius(16),Background=Brushes.Transparent,Cursor=Cursors.Hand,
   Child=new TextBlock(){Text="",FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=12,Foreground=Glass.B(Glass.TextColor),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
  close.MouseEnter+=delegate{close.Background=Glass.B(Glass.HoverColor);};close.MouseLeave+=delegate{close.Background=Brushes.Transparent;};
  close.MouseLeftButtonUp+=delegate{Close();};
  var head=new DockPanel(){Margin=new Thickness(0,0,0,8),Background=Brushes.Transparent};DockPanel.SetDock(close,Dock.Right);head.Children.Add(close);head.Children.Add(title);
  head.MouseLeftButtonDown+=delegate{try{DragMove();}catch{}};
  list=new StackPanel(){Margin=new Thickness(24,20,24,22)};list.Children.Add(head);

  Section("玻璃效果");
  SliderRow("程序坞通透度",0,0.95,DesktopLook.DockClarity,Percent,delegate(double v){DesktopLook.DockClarity=v;});
  SliderRow("收纳浮窗通透度",0,0.95,DesktopLook.PanelClarity,Percent,delegate(double v){DesktopLook.PanelClarity=v;});
  SliderRow("模糊强度",0,60,DesktopLook.BlurRadius,delegate(double v){return ((int)v).ToString();},delegate(double v){DesktopLook.BlurRadius=v;});
  double cards=fences.Store==null||fences.Store.Fences.Count==0?1:fences.Store.Fences.Average(f=>f.Style==null?1:f.Style.Opacity);
  SliderRow("所有卡片的通透度",0,0.8,1-cards,Percent,delegate(double v){pendingCardOpacity=1-v;cardTimer.Stop();cardTimer.Start();});
  cardTimer.Tick+=delegate{cardTimer.Stop();ApplyCards();};

  Section("翻页");
  SliderRow("翻页拖动距离（占屏幕对角线）",0.05,0.5,DesktopLook.FlipDistance,Percent,delegate(double v){DesktopLook.FlipDistance=v;});
  SliderRow("四角按住时间",80,800,DesktopLook.CornerHoldMs,delegate(double v){return ((int)v)+" 毫秒";},delegate(double v){DesktopLook.CornerHoldMs=(int)v;});
  SliderRow("四角感应范围",24,200,DesktopLook.CornerSize,delegate(double v){return ((int)v)+" 像素";},delegate(double v){DesktopLook.CornerSize=(int)v;});
  Toggle("四角拖动翻页",fences.Store!=null&&fences.Store.CornerFlip,delegate(bool on){Report(run("desktop.corner-flip",new CommandArgs().Set("on",on?"on":"off")));});
  Toggle("双击桌面空白处切换页面",fences.Store!=null&&fences.Store.DoubleClickHide,delegate(bool on){Report(run("desktop.double-click",new CommandArgs().Set("on",on?"on":"off")));});

  Section("AWall 页");
  Toggle("隐藏任务栏（切到 Windows 页时恢复）",DesktopLook.HideTaskbar,delegate(bool on){DesktopLook.HideTaskbar=on;});
  Toggle("程序坞自动隐藏",shelf.Store.DockAutoHide,delegate(bool on){shelf.SetDockAutoHide(on);});
  hint=new TextBlock(){FontSize=12,Foreground=Glass.B(Glass.MutedColor),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,14,0,0),Text="改动立即生效并自动保存。"};
  list.Children.Add(hint);

  var inner=new Border(){Child=list};
  glass=new LiveGlass(this,20,delegate{return Math.Min(0.5,DesktopLook.PanelClarity);},3,inner);
  Content=glass.Host;
  SourceInitialized+=delegate{Glass.ToolWindow(new WindowInteropHelper(this).Handle,false);};
  PreviewKeyDown+=delegate(object s,KeyEventArgs e){if(e.Key==Key.Escape)Close();};
  Closed+=delegate{if(pendingCardOpacity>=0){cardTimer.Stop();ApplyCards();}};
 }
 TextBlock hint;
 static string Percent(double v){return (int)Math.Round(v*100)+"%";}
 void Report(CommandResult r){if(r!=null)hint.Text=r.Message;}
 void ApplyCards(){
  if(pendingCardOpacity<0||fences.Store==null)return;double o=pendingCardOpacity;pendingCardOpacity=-1;
  foreach(var f in fences.Store.Fences.ToList()){
   var s=f.Style??new FenceStyle();
   fences.SetStyle(f.Id,new FenceStyle(){Color=s.Color,Opacity=o,IconSize=s.IconSize,Layout=s.Layout,ShowTitle=s.ShowTitle});
  }
 }
 void Section(string text){
  list.Children.Add(new TextBlock(){Text=text,FontSize=13,FontWeight=FontWeights.SemiBold,Foreground=Glass.B(Color.FromRgb(0x9C,0xC4,0xFF)),Margin=new Thickness(0,14,0,6)});
 }
 void SliderRow(string label,double min,double max,double value,Func<double,string> format,Action<double> changed){
  var name=new TextBlock(){Text=label,FontSize=13,Foreground=Glass.B(Glass.TextColor),VerticalAlignment=VerticalAlignment.Center};
  var shown=new TextBlock(){Text=format(value),FontSize=12,Foreground=Glass.B(Glass.MutedColor),VerticalAlignment=VerticalAlignment.Center,MinWidth=60,TextAlignment=TextAlignment.Right};
  var top=new DockPanel();DockPanel.SetDock(shown,Dock.Right);top.Children.Add(shown);top.Children.Add(name);
  var slider=new Slider(){Minimum=min,Maximum=max,Value=Math.Max(min,Math.Min(max,value)),Margin=new Thickness(0,4,0,6),IsMoveToPointEnabled=true};
  slider.ValueChanged+=delegate{shown.Text=format(slider.Value);changed(slider.Value);};
  var row=new StackPanel(){Margin=new Thickness(0,4,0,2)};row.Children.Add(top);row.Children.Add(slider);
  list.Children.Add(row);
 }
 void Toggle(string label,bool on,Action<bool> changed){
  var box=new CheckBox(){Content=new TextBlock(){Text=label,FontSize=13,Foreground=Glass.B(Glass.TextColor)},IsChecked=on,Margin=new Thickness(0,6,0,4),VerticalContentAlignment=VerticalAlignment.Center};
  box.Click+=delegate{changed(box.IsChecked==true);};
  list.Children.Add(box);
 }
}
}
