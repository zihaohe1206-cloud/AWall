using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace AWall {
// 程序坞 (roadmap 7.3): a frosted bar centred at the bottom of the primary display's work area, just above
// the taskbar, topmost over app windows. Pinned items come from ShelfService.Dock; the 收纳 button on the
// right opens ShelfPanel. Optional auto-hide; hidden while a full-screen program is in front and on the
// Windows page (MainWindow.Front decides that through PageVisible).
public sealed class DockWindow : Window {
 const string ReorderFormat="AWall.DockItem";
 const double Slot=60,IconSize=46;
 readonly ShelfService shelf;
 readonly ShelfPanel panel;
 readonly StackPanel items;readonly Border bar,shelfButton,settingsButton,marker;readonly LiveGlass glass;
 readonly DispatcherTimer poll=new DispatcherTimer(){Interval=TimeSpan.FromMilliseconds(200)};
 public IntPtr Handle {get;private set;}
 bool pageVisible=true,autoShown,menuOpen,fullScreen;
 DateTime outsideSince=DateTime.MaxValue;int pollTicks;
 public event Action<string> Status;
 public Action OpenSettings; // the gear: opens AWall's 桌面设置

 public DockWindow(ShelfService shelf,ShelfPanel panel){
  this.shelf=shelf;this.panel=panel;
  WindowStyle=WindowStyle.None;AllowsTransparency=true;Background=Brushes.Transparent;ResizeMode=ResizeMode.NoResize;
  ShowInTaskbar=false;Topmost=true;ShowActivated=false;SizeToContent=SizeToContent.WidthAndHeight;Title="AWall 程序坞";
  TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
  items=new StackPanel(){Orientation=Orientation.Horizontal};
  marker=new Border(){Width=3,Height=Slot-12,CornerRadius=new CornerRadius(1.5),Background=Glass.B(Glass.Accent),Visibility=Visibility.Collapsed,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Left,IsHitTestVisible=false};
  Func<Border> line=delegate{return new Border(){Width=1,Height=Slot-18,Margin=new Thickness(8,0,8,0),Background=Glass.B(Color.FromArgb(0x50,0xFF,0xFF,0xFF)),VerticalAlignment=VerticalAlignment.Center};};
  shelfButton=SlotFor(ShelfGlyph(),"收纳");
  shelfButton.MouseLeftButtonUp+=delegate(object s,MouseButtonEventArgs e){e.Handled=true;panel.Toggle();};
  shelfButton.MouseRightButtonUp+=delegate(object s,MouseButtonEventArgs e){e.Handled=true;ShowDockMenu(null);};
  settingsButton=SlotFor(GearGlyph(),"桌面设置");
  settingsButton.MouseLeftButtonUp+=delegate(object s,MouseButtonEventArgs e){e.Handled=true;if(OpenSettings!=null)OpenSettings();};
  // 收纳 on the left, pinned items in the middle, settings on the right.
  var row=new StackPanel(){Orientation=Orientation.Horizontal};row.Children.Add(shelfButton);row.Children.Add(line());row.Children.Add(items);row.Children.Add(line());row.Children.Add(settingsButton);
  var grid=new Grid();grid.Children.Add(row);grid.Children.Add(marker);
  bar=new Border(){CornerRadius=new CornerRadius(24),Background=Brushes.Transparent,Padding=new Thickness(10,8,10,8),Child=grid,AllowDrop=true};
  bar.MouseRightButtonUp+=delegate(object s,MouseButtonEventArgs e){if(!e.Handled){e.Handled=true;ShowDockMenu(null);}};
  bar.DragEnter+=DragOver;bar.DragOver+=DragOver;bar.DragLeave+=delegate{marker.Visibility=Visibility.Collapsed;};bar.Drop+=OnDrop;
  glass=new LiveGlass(this,24,delegate{return DesktopLook.DockClarity;},8,bar);
  Content=glass.Host;
  SourceInitialized+=delegate{Handle=new WindowInteropHelper(this).Handle;Glass.ToolWindow(Handle,true);};
  SizeChanged+=delegate{Place();};
  shelf.Changed+=delegate{Dispatcher.BeginInvoke(new Action(Rebuild));};
  poll.Tick+=delegate{Poll();};
  Rebuild();
 }
 void Say(string m){var h=Status;if(h!=null)h(m);}
 public System.Drawing.Rectangle Bounds {get {
  if(!IsVisible||Handle==IntPtr.Zero){var a=Forms.Screen.PrimaryScreen.WorkingArea;double s=Glass.Scale;return new System.Drawing.Rectangle(a.Left+a.Width/2,a.Bottom-(int)(84*s),1,(int)(84*s));}
  double sc=Glass.Scale;return new System.Drawing.Rectangle((int)Math.Round(Left*sc),(int)Math.Round(Top*sc),(int)Math.Round(ActualWidth*sc),(int)Math.Round(ActualHeight*sc));
 }}

 // ---- Visibility: page, auto-hide, full screen
 public bool PageVisible {get {return pageVisible;} set {pageVisible=value;Update();}}
 public void Start(){poll.Start();Update();}
 public void Stop(){poll.Stop();Close();}
 void Update(){
  bool want=pageVisible&&!fullScreen&&(!shelf.Store.DockAutoHide||autoShown||menuOpen||panel.IsVisible);
  if(want&&!IsVisible){Show();Place();}
  else if(!want&&IsVisible)Hide();
 }
 System.Drawing.Rectangle lastArea;
 void Poll(){
  // The work area grows when the AWall page hides the taskbar: follow it.
  var nowArea=Forms.Screen.PrimaryScreen.WorkingArea;if(nowArea!=lastArea){lastArea=nowArea;if(IsVisible)Place();}
  if(++pollTicks%5==0){bool fs=Glass.FullScreenInFront();if(fs!=fullScreen){fullScreen=fs;Update();}}
  if(!shelf.Store.DockAutoHide||!pageVisible){if(autoShown){autoShown=false;Update();}return;}
  var c=Forms.Cursor.Position;var area=Forms.Screen.PrimaryScreen.WorkingArea;var b=Bounds;
  bool atEdge=c.Y>=area.Bottom-3&&c.Y<=area.Bottom+2&&c.X>=b.Left-40&&c.X<=b.Right+40;
  bool over=IsVisible&&b.Contains(c);
  if(atEdge||over){outsideSince=DateTime.MaxValue;if(!autoShown){autoShown=true;Update();}}
  else if(autoShown){
   if(outsideSince==DateTime.MaxValue)outsideSince=DateTime.UtcNow;
   if((DateTime.UtcNow-outsideSince).TotalMilliseconds>700&&!menuOpen&&!panel.IsVisible){autoShown=false;outsideSince=DateTime.MaxValue;Update();}
  }
 }
 void Place(){
  if(Handle==IntPtr.Zero||ActualWidth<=0)return;
  double s=Glass.Scale;var area=Forms.Screen.PrimaryScreen.WorkingArea;
  Left=(area.Left+area.Width/2.0)/s-ActualWidth/2;Top=area.Bottom/s-ActualHeight-8;
  Glass.Round(Handle,(int)Math.Round(ActualWidth*s),(int)Math.Round(ActualHeight*s),(int)Math.Round(24*s));glass.Refresh();
 }

 // ---- Items
 void Rebuild(){
  items.Children.Clear();
  var list=shelf.DockEntries();
  foreach(var e in list)items.Children.Add(ItemSlot(e));
  if(list.Count==0)items.Children.Add(new TextBlock(){Text="把软件、文件夹拖到这里固定",Foreground=Glass.B(Glass.MutedColor),FontSize=13,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12,0,4,0)});
 }
 Border SlotFor(UIElement content,string tip){
  var holder=new Grid(){Width=IconSize,Height=IconSize,RenderTransformOrigin=new Point(0.5,1)};holder.Children.Add(content);
  var scale=new ScaleTransform(1,1);holder.RenderTransform=scale;
  var slot=new Border(){Width=Slot,Height=Slot,CornerRadius=new CornerRadius(14),Background=Brushes.Transparent,Child=holder,ToolTip=tip,Cursor=Cursors.Hand};
  ToolTipService.SetInitialShowDelay(slot,250);ToolTipService.SetPlacement(slot,PlacementMode.Top);ToolTipService.SetVerticalOffset(slot,-6);
  Action<double> to=delegate(double v){var a=new DoubleAnimation(v,new Duration(TimeSpan.FromMilliseconds(140))){EasingFunction=new QuadraticEase()};scale.BeginAnimation(ScaleTransform.ScaleXProperty,a);scale.BeginAnimation(ScaleTransform.ScaleYProperty,a);};
  slot.MouseEnter+=delegate{to(1.14);slot.Background=Glass.B(Glass.HoverColor);};
  slot.MouseLeave+=delegate{to(1.0);slot.Background=Brushes.Transparent;};
  return slot;
 }
 Border ItemSlot(DesktopEntry e){
  var image=new Image(){Width=IconSize,Height=IconSize};RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
  Glass.Icon(e,(int)Math.Round(IconSize*Glass.Scale*1.2),delegate(BitmapSource b){image.Source=b;});
  var slot=SlotFor(image,e.Name);slot.Tag=e;
  Point down=new Point();bool armed=false;
  slot.MouseLeftButtonDown+=delegate(object s,MouseButtonEventArgs a){down=a.GetPosition(this);armed=true;a.Handled=true;};
  slot.MouseMove+=delegate(object s,MouseEventArgs a){
   if(!armed||a.LeftButton!=MouseButtonState.Pressed)return;var p=a.GetPosition(this);
   if(Math.Abs(p.X-down.X)<6&&Math.Abs(p.Y-down.Y)<6)return;armed=false;
   var data=new DataObject();data.SetData(ReorderFormat,e.Path);// reorder only: no FileDrop, so nothing outside can move the file
   try{DragDrop.DoDragDrop(slot,data,DragDropEffects.Move);}catch{}
   marker.Visibility=Visibility.Collapsed;
  };
  slot.MouseLeftButtonUp+=delegate(object s,MouseButtonEventArgs a){
   if(!armed)return;armed=false;a.Handled=true;
   if(!ShellItems.Open(e.Path))Say("无法打开："+e.Name+"（可能已被移动或删除）");
  };
  slot.MouseRightButtonUp+=delegate(object s,MouseButtonEventArgs a){a.Handled=true;ShowDockMenu(e);};
  return slot;
 }
 UIElement GearGlyph(){
  var tile=new Border(){CornerRadius=new CornerRadius(12),Background=new LinearGradientBrush(Color.FromRgb(0x9A,0xA3,0xB5),Color.FromRgb(0x5B,0x63,0x74),45)};
  tile.Child=new TextBlock(){Text="\uE713",FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=22,Foreground=Brushes.White,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
  return tile;
 }
 UIElement ShelfGlyph(){
  // A 3 x 3 grid of rounded dots on an accent tile.
  var tile=new Border(){CornerRadius=new CornerRadius(12),Background=new LinearGradientBrush(Color.FromRgb(0x7C,0xB6,0xFF),Color.FromRgb(0x8E,0x6B,0xF5),45)};
  var grid=new UniformGrid(){Rows=3,Columns=3,Margin=new Thickness(10)};
  for(int i=0;i<9;i++)grid.Children.Add(new Ellipse(){Width=6,Height=6,Fill=Brushes.White,Opacity=0.95});
  tile.Child=grid;return tile;
 }

 // ---- Drop: pin (files from anywhere, items from the panel) or reorder (dock items)
 int IndexAt(Point p){
  for(int i=0;i<items.Children.Count;i++){var el=items.Children[i] as Border;if(el==null||el.Tag==null)continue;var at=el.TranslatePoint(new Point(0,0),bar);if(p.X<at.X+el.ActualWidth/2)return i;}
  return items.Children.OfType<Border>().Count(x=>x.Tag!=null);
 }
 void DragOver(object sender,DragEventArgs e){
  bool reorder=e.Data.GetDataPresent(ReorderFormat),files=e.Data.GetDataPresent(DataFormats.FileDrop);
  e.Effects=reorder?DragDropEffects.Move:files?DragDropEffects.Link:DragDropEffects.None;e.Handled=true;
  if(e.Effects==DragDropEffects.None){marker.Visibility=Visibility.Collapsed;return;}
  int index=IndexAt(e.GetPosition(bar));var grid=(Grid)bar.Child;double x;
  var slots=items.Children.OfType<Border>().Where(b=>b.Tag!=null).ToList();
  if(slots.Count==0)x=0;else if(index<slots.Count)x=slots[index].TranslatePoint(new Point(0,0),grid).X-1.5;else{var last=slots[slots.Count-1];x=last.TranslatePoint(new Point(last.ActualWidth,0),grid).X-1.5;}
  marker.Margin=new Thickness(Math.Max(0,x),0,0,0);marker.Visibility=Visibility.Visible;
 }
 void OnDrop(object sender,DragEventArgs e){
  marker.Visibility=Visibility.Collapsed;e.Handled=true;int index=IndexAt(e.GetPosition(bar));
  string moving=e.Data.GetData(ReorderFormat) as string;var files=e.Data.GetData(DataFormats.FileDrop) as string[];
  Dispatcher.BeginInvoke(new Action(delegate{
   string error=null;
   if(moving!=null){int from=shelf.Store.Dock.FindIndex(x=>String.Equals(x,moving,StringComparison.OrdinalIgnoreCase));error=shelf.MoveDock(moving,from>=0&&from<index?index-1:index);}
   else if(files!=null)for(int i=0;i<files.Length&&error==null;i++)error=shelf.PinDock(files[i],index+i);
   if(error!=null)Say(error);
  }));
 }

 // ---- Menu
 MenuItem Item(string text,Action run){var m=new MenuItem(){Header=text};m.Click+=delegate{run();};return m;}
 void ShowDockMenu(DesktopEntry e){
  var menu=new ContextMenu();
  if(e!=null){
   menu.Items.Add(Item("打开",delegate{if(!ShellItems.Open(e.Path))Say("无法打开："+e.Name);}));
   if(!e.IsVirtual)menu.Items.Add(Item("在资源管理器中显示",delegate{try{System.Diagnostics.Process.Start("explorer.exe","/select,\""+e.Path+"\"");}catch{}}));
   menu.Items.Add(Item("从程序坞移除",delegate{var err=shelf.UnpinDock(e.Path);if(err!=null)Say(err);}));
   menu.Items.Add(new Separator());
  }
  menu.Items.Add(Item("打开收纳",delegate{panel.Open(null);}));
  var auto=new MenuItem(){Header="自动隐藏程序坞",IsCheckable=true,IsChecked=shelf.Store.DockAutoHide};
  auto.Click+=delegate{shelf.SetDockAutoHide(!shelf.Store.DockAutoHide);autoShown=true;outsideSince=DateTime.MaxValue;Update();};
  menu.Items.Add(auto);
  menuOpen=true;menu.Closed+=delegate{menuOpen=false;Update();};
  menu.Placement=PlacementMode.MousePoint;menu.IsOpen=true;
 }
}
}
