using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace AWall {
// One fence on the desktop: a native WPF block (no WebView) hosted by BlockWindow in the AboveIcons layer.
// Items behave like Explorer's: click / Ctrl+click select, double-click or Enter opens, right-click shows
// the shell menu, F2 renames in place, Delete recycles, drag out to any Explorer target, drag in to assign.
public sealed class FenceView {
 public const string DragFormat="AWall.Fence";
 // Per-view brushes so the palette can follow the wallpaper with an animated transition (ApplyPalette).
 readonly SolidColorBrush Back=new SolidColorBrush(),Line=new SolidColorBrush(),Hover=new SolidColorBrush(),Selected=new SolidColorBrush(),
  Text=new SolidColorBrush(),Muted=new SolidColorBrush(),DropMark=new SolidColorBrush();
 public FencePalette Palette {get;private set;}
 public const int TitleHeight=30; // DIP
 public void ApplyPalette(FencePalette p,bool animate){
  if(p==null)p=FencePalette.Default;Palette=p;
  var e=Styled(p);
  var pairs=new[]{Tuple.Create(Back,e.Back),Tuple.Create(Line,e.Line),Tuple.Create(Hover,e.Hover),Tuple.Create(Selected,e.Selected),Tuple.Create(Text,e.Text),Tuple.Create(Muted,e.Muted),Tuple.Create(DropMark,e.Accent)};
  foreach(var x in pairs){
   if(animate)x.Item1.BeginAnimation(SolidColorBrush.ColorProperty,new System.Windows.Media.Animation.ColorAnimation(x.Item2,new Duration(TimeSpan.FromMilliseconds(700))){EasingFunction=new System.Windows.Media.Animation.QuadraticEase()});
   else{x.Item1.BeginAnimation(SolidColorBrush.ColorProperty,null);x.Item1.Color=x.Item2;}
  }
  if(backdrop!=null){UpdateBackdrop(true);ApplyOpacity();}
 }
 // The card's own colour (右键 > 外观 > 颜色) replaces the wallpaper-derived card colours; selection keeps the wallpaper accent.
 FencePalette Styled(FencePalette p){
  var style=Config==null?null:Config.Style;Color c;
  if(style==null||!TryColor(style.Color,out c))return p;
  double h,s,l;WallpaperPalette.ToHsl(c,out h,out s,out l);bool dark=l<0.6;
  return new FencePalette(){Back=c,Line=WallpaperPalette.FromHsl(h,s,dark?Math.Min(1,l+0.12):l-0.12),Hover=WallpaperPalette.FromHsl(h,s,dark?Math.Min(1,l+0.07):l-0.07),
   Selected=p.Selected,Accent=p.Accent,Text=dark?Color.FromRgb(0xF2,0xF4,0xF8):Color.FromRgb(0x1C,0x1F,0x26),Muted=dark?Color.FromRgb(0xB0,0xB7,0xC4):Color.FromRgb(0x55,0x5C,0x6A),Average=p.Average};
 }
 static bool TryColor(string text,out Color c){
  c=Colors.Transparent;if(String.IsNullOrEmpty(text))return false;
  try{c=(Color)ColorConverter.ConvertFromString(text);c.A=255;return true;}catch{return false;}
 }

 public readonly FenceConfig Config;
 public BlockWindow Window {get;private set;}
 readonly FenceService service;
 readonly Border root;readonly TextBlock title,count,chevron,hint;Panel wrap;readonly ScrollViewer scroll;readonly Border grip;readonly Grid titleBar;
 readonly Grid frame;Image backdrop;Border sheen;string styleKey;
 readonly Dictionary<string,Border> tiles=new Dictionary<string,Border>();
 readonly HashSet<string> selection=new HashSet<string>();
 List<DesktopEntry> entries=new List<DesktopEntry>();
 string anchorKey;Point dragStart;bool dragArmed;
 // Move / resize with the mouse while the layout is unlocked.
 System.Drawing.Point gestureCursor;System.Drawing.Rectangle gestureBounds;int gesture; // 0 none, 1 move, 2 resize
 public bool Removed;

 public FenceView(FenceService owner,FenceConfig config){
  service=owner;Config=config;ApplyPalette(owner.PaletteFor(config.Display),false);
  title=new TextBlock(){Foreground=Text,FontSize=13,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
  count=new TextBlock(){Foreground=Muted,FontSize=12,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,14,0)};
  chevron=new TextBlock(){Foreground=Muted,FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=10,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,8,0)};
  var titleDock=new DockPanel(){LastChildFill=true};DockPanel.SetDock(chevron,Dock.Left);DockPanel.SetDock(count,Dock.Right);
  titleDock.Children.Add(chevron);titleDock.Children.Add(count);titleDock.Children.Add(title);
  titleBar=new Grid(){Height=TitleHeight,Background=Brushes.Transparent};titleBar.Children.Add(titleDock);
  wrap=new WrapPanel(){Margin=new Thickness(6,2,6,6)};
  scroll=new ScrollViewer(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=wrap,Focusable=false};
  hint=new TextBlock(){Foreground=Muted,FontSize=12,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(12),IsHitTestVisible=false};
  grip=new Border(){Width=14,Height=14,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Bottom,Background=Brushes.Transparent,Cursor=Cursors.SizeNWSE,
   Child=new TextBlock(){Text="",FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=9,Foreground=Muted,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
  var body=new Grid();body.Children.Add(scroll);body.Children.Add(hint);body.Children.Add(grip);
  var layout=new Grid();layout.RowDefinitions.Add(new RowDefinition(){Height=GridLength.Auto});layout.RowDefinitions.Add(new RowDefinition());
  Grid.SetRow(body,1);layout.Children.Add(titleBar);layout.Children.Add(body);
  root=new Border(){Background=Back,BorderBrush=Line,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),Child=layout,Focusable=true,AllowDrop=true};
  FocusManager.SetIsFocusScope(root,true);
  TextOptions.SetTextFormattingMode(root,TextFormattingMode.Display);
  // frame: an optional blurred copy of the wallpaper behind a see-through card (a child window cannot be
  // transparent, so "透明度" shows the wallpaper picture the palette was taken from).
  frame=new Grid(){ClipToBounds=true,Background=Back};frame.Children.Add(root);

  titleBar.MouseLeftButtonDown+=TitleDown;titleBar.MouseMove+=GestureMove;titleBar.MouseLeftButtonUp+=GestureUp;
  grip.MouseLeftButtonDown+=delegate(object s,MouseButtonEventArgs e){if(!service.Store.Unlocked)return;BeginGesture(2);grip.CaptureMouse();e.Handled=true;};
  grip.MouseMove+=GestureMove;grip.MouseLeftButtonUp+=GestureUp;
  root.MouseLeftButtonDown+=delegate(object s,MouseButtonEventArgs e){Keyboard.Focus(root);if(e.Source==root||e.OriginalSource==scroll||e.OriginalSource==wrap){ClearSelection();}};
  root.MouseRightButtonUp+=delegate(object s,MouseButtonEventArgs e){if(!e.Handled){e.Handled=true;ShowFenceMenu();}};
  root.PreviewKeyDown+=KeyDown;
  root.DragEnter+=DragOver;root.DragOver+=DragOver;root.DragLeave+=delegate{root.BorderBrush=Line;};root.Drop+=OnDrop;
  CreateWindow();
  Refresh();
 }
 void CreateWindow(){
  Window=new BlockWindow(frame);
  Window.Closed+=delegate{if(!Removed)service.WindowLost(this);};
 }
 // After the system destroyed the window (its Explorer parent went away), host the same content again.
 public void Recreate(){if(Window!=null&&!Window.IsClosed)return;try{Window.Content=null;}catch{}CreateWindow();}

 // ---- Placement
 public void Mount(System.Drawing.Rectangle bounds){
  if(Config.Collapsed&&ShowTitle)bounds.Height=(int)Math.Round(TitleHeight*service.Scale)+2;
  bool moved=bounds!=Window.Bounds;
  Window.Mount(bounds);Round(bounds);
  if(moved&&backdrop!=null)UpdateBackdrop(false);
 }
 bool ShowTitle {get {return Config.Style==null||Config.Style.ShowTitle;}}
 double CardOpacity {get {return Config.Style==null?1:Math.Max(0.2,Math.Min(1,Config.Style.Opacity));}}
 int IconPixels {get {int s=Config.Style==null?40:Config.Style.IconSize;return s<24||s>96?40:s;}}
 bool ListLayout {get {return Config.Style!=null&&String.Equals(Config.Style.Layout,"list",StringComparison.OrdinalIgnoreCase);}}

 // ---- See-through card: the wallpaper frame (theme-<display>.jpg, saved when colours are picked) cropped to the card and blurred.
 static readonly Dictionary<string,BitmapSource> frames=new Dictionary<string,BitmapSource>(StringComparer.OrdinalIgnoreCase);
 static BitmapSource Frame(string display,bool reload){
  string device=String.IsNullOrEmpty(display)?Forms.Screen.PrimaryScreen.DeviceName:display;
  string file=Path.Combine(AppPaths.Data,"theme-"+device.Trim('\\','.')+".jpg");
  if(!File.Exists(file))return null;
  string key=file+"|"+File.GetLastWriteTimeUtc(file).Ticks;BitmapSource b;
  if(!reload&&frames.TryGetValue(key,out b))return b;
  try{
   var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.CreateOptions=BitmapCreateOptions.IgnoreImageCache;image.UriSource=new Uri(file);image.EndInit();image.Freeze();
   foreach(var k in frames.Keys.Where(x=>x.StartsWith(file+"|",StringComparison.OrdinalIgnoreCase)).ToList())frames.Remove(k);
   frames[key]=image;return image;
  }catch{return null;}
 }
 void ApplyOpacity(){
  double o=CardOpacity;
  if(o>=0.999){if(backdrop!=null){frame.Children.Remove(backdrop);backdrop=null;}if(sheen!=null){frame.Children.Remove(sheen);sheen=null;}root.Background=Back;root.BorderBrush=Line;frame.Background=Back;return;}
  if(backdrop==null){
   backdrop=new Image(){Stretch=Stretch.Fill,Effect=new System.Windows.Media.Effects.BlurEffect(){Radius=22,KernelType=System.Windows.Media.Effects.KernelType.Gaussian},Margin=new Thickness(-24),IsHitTestVisible=false};
   frame.Children.Insert(0,backdrop);UpdateBackdrop(false);
   // Glass: a soft light from the top and a bright rim.
   var light=new LinearGradientBrush(){StartPoint=new Point(0,0),EndPoint=new Point(0,1)};
   light.GradientStops.Add(new GradientStop(Color.FromArgb(0x26,0xFF,0xFF,0xFF),0));light.GradientStops.Add(new GradientStop(Color.FromArgb(0,0xFF,0xFF,0xFF),0.55));
   sheen=new Border(){Background=light,IsHitTestVisible=false};frame.Children.Insert(1,sheen);
  }
  ((System.Windows.Media.Effects.BlurEffect)backdrop.Effect).Radius=Math.Max(8,DesktopLook.BlurRadius*0.8);
  var rim=new LinearGradientBrush(){StartPoint=new Point(0,0),EndPoint=new Point(0,1)};
  rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x66,0xFF,0xFF,0xFF),0));rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x14,0xFF,0xFF,0xFF),1));
  root.BorderBrush=rim;
  var c=Back.Color;var tint=new SolidColorBrush(Color.FromArgb((byte)Math.Round(255*o),c.R,c.G,c.B));
  root.Background=tint;frame.Background=Back;
 }
 void UpdateBackdrop(bool reload){
  if(backdrop==null)return;
  var image=Frame(Config.Display,reload);if(image==null){backdrop.Source=null;return;}
  var screen=String.IsNullOrEmpty(Config.Display)?Forms.Screen.PrimaryScreen:(Forms.Screen.AllScreens.FirstOrDefault(sc=>sc.DeviceName==Config.Display)??Forms.Screen.PrimaryScreen);
  var b=Window.Bounds;if(b.Width<=0||b.Height<=0)b=service.Bounds(Config);
  var s=screen.Bounds;double fx=image.PixelWidth/(double)s.Width,fy=image.PixelHeight/(double)s.Height;
  // A margin around the card so the blur has picture to work with at the edges.
  int pad=(int)Math.Round(24*service.Scale);
  int x=(int)Math.Round((b.Left-s.Left-pad)*fx),y=(int)Math.Round((b.Top-s.Top-pad)*fy),w=(int)Math.Round((b.Width+2*pad)*fx),h=(int)Math.Round((b.Height+2*pad)*fy);
  x=Math.Max(0,Math.Min(x,image.PixelWidth-1));y=Math.Max(0,Math.Min(y,image.PixelHeight-1));w=Math.Max(1,Math.Min(w,image.PixelWidth-x));h=Math.Max(1,Math.Min(h,image.PixelHeight-y));
  try{var crop=new CroppedBitmap(image,new Int32Rect(x,y,w,h));crop.Freeze();backdrop.Source=crop;}catch{backdrop.Source=null;}
 }
 [DllImport("gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int left,int top,int right,int bottom,int width,int height);
 [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr hwnd,IntPtr region,bool redraw);
 // A child window cannot be transparent (see --test-desktop), so the rounded corners are a window region.
 void Round(System.Drawing.Rectangle b){int r=(int)Math.Round(20*service.Scale);SetWindowRgn(Window.Handle,CreateRoundRectRgn(0,0,b.Width+1,b.Height+1,r,r),true);}

 // ---- Content
 public void Refresh(){
  // Appearance (右键 > 外观): rebuild the tiles when icon size or layout changed.
  var st=Config.Style;string key=st==null?"":(st.Color+"|"+st.Opacity+"|"+st.IconSize+"|"+st.Layout+"|"+st.ShowTitle);
  if(key!=styleKey){
   bool first=styleKey==null;styleKey=key;
   titleBar.Visibility=ShowTitle?Visibility.Visible:Visibility.Collapsed;
   var panel=ListLayout?(Panel)new StackPanel(){Margin=new Thickness(6,4,6,6)}:new WrapPanel(){Margin=new Thickness(6,2,6,6)};
   if(!first||panel.GetType()!=wrap.GetType()){wrap=panel;scroll.Content=wrap;tiles.Clear();var list=entries;entries=new List<DesktopEntry>();SetEntriesCore(list);}
   ApplyPalette(Palette,false);ApplyOpacity();
   if(Window!=null&&Window.Handle!=IntPtr.Zero&&!Window.Bounds.IsEmpty)Mount(service.Bounds(Config));
  }
  title.Text=String.IsNullOrEmpty(Config.Title)?"分区":Config.Title;
  chevron.Text=Config.Collapsed?"":"";
  grip.Visibility=service.Store.Unlocked&&!Config.Collapsed?Visibility.Visible:Visibility.Collapsed;
  titleBar.Cursor=service.Store.Unlocked?Cursors.SizeAll:null;
  count.Text=entries.Count==0?"":entries.Count.ToString();
  hint.Text=entries.Count>0?"":Config.Kind=="free"?"把桌面上的文件拖到这里":Config.Kind=="folder"?(Directory.Exists(Config.Folder??"")?"文件夹是空的":"找不到文件夹："+Config.Folder):Config.Kind=="other"?"其他文件都已归入分区":Config.Kind=="shelf"?"收纳里这一组还是空的":"没有符合规则的文件";
 }
 public IList<DesktopEntry> Entries {get {return entries;}}
 // For tests: tiles whose shell icon has arrived.
 public int IconCount {get {return tiles.Values.Count(t=>((Image)((StackPanel)t.Child).Children[0]).Source!=null);}}
 public void SetEntries(List<DesktopEntry> list){SetEntriesCore(list);}
 void SetEntriesCore(List<DesktopEntry> list){
  entries=list??new List<DesktopEntry>();
  var keep=new HashSet<string>(entries.Select(x=>x.Key));selection.IntersectWith(keep);
  wrap.Children.Clear();var old=new Dictionary<string,Border>(tiles);tiles.Clear();
  foreach(var e in entries){
   Border tile;
   if(!old.TryGetValue(e.Key+"|"+e.Name,out tile))tile=Tile(e);else tile.Tag=e;
   tiles[e.Key+"|"+e.Name]=tile;wrap.Children.Add(tile);Paint(tile);
  }
  Refresh();
 }
 Border Tile(DesktopEntry e){
  int px=IconPixels;bool list=ListLayout;
  var image=new Image(){Width=list?Math.Min(px,32):px,Height=list?Math.Min(px,32):px,Margin=list?new Thickness(2,0,10,0):new Thickness(0,2,0,4),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
  RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
  var label=new TextBlock(){Text=e.Name,Foreground=Text,FontSize=12,TextWrapping=list?TextWrapping.NoWrap:TextWrapping.Wrap,TextTrimming=TextTrimming.CharacterEllipsis,TextAlignment=list?TextAlignment.Left:TextAlignment.Center,MaxHeight=34,LineHeight=16,LineStackingStrategy=LineStackingStrategy.BlockLineHeight,VerticalAlignment=VerticalAlignment.Center};
  var stack=new StackPanel(){Orientation=list?Orientation.Horizontal:Orientation.Vertical};stack.Children.Add(image);stack.Children.Add(label);
  var tile=new Border(){Width=list?double.NaN:Math.Max(82,px+42),Margin=new Thickness(2),Padding=list?new Thickness(6,4,6,4):new Thickness(4,4,4,6),CornerRadius=new CornerRadius(6),Background=Brushes.Transparent,Child=stack,Tag=e,ToolTip=e.Path.StartsWith("::")?e.Name:e.Path};
  ToolTipService.SetInitialShowDelay(tile,900);
  tile.MouseEnter+=delegate{Paint(tile);};tile.MouseLeave+=delegate{Paint(tile);};
  tile.MouseLeftButtonDown+=TileDown;tile.MouseMove+=TileMove;tile.MouseLeftButtonUp+=delegate{dragArmed=false;};
  tile.MouseRightButtonUp+=TileRight;
  service.LoadIcon(e,delegate(BitmapSource icon){image.Source=icon;});
  return tile;
 }
 void Paint(Border tile){var e=(DesktopEntry)tile.Tag;tile.Background=selection.Contains(e.Key)?Selected:tile.IsMouseOver?Hover:Brushes.Transparent;}
 void PaintAll(){foreach(var t in tiles.Values)Paint(t);}
 void ClearSelection(){selection.Clear();PaintAll();}
 List<DesktopEntry> SelectedEntries(){return entries.Where(x=>selection.Contains(x.Key)).ToList();}

 void TileDown(object sender,MouseButtonEventArgs e){
  var tile=(Border)sender;var entry=(DesktopEntry)tile.Tag;Keyboard.Focus(root);e.Handled=true;
  if(e.ClickCount==2){service.Open(new[]{entry});return;}
  bool ctrl=(Keyboard.Modifiers&ModifierKeys.Control)!=0,shift=(Keyboard.Modifiers&ModifierKeys.Shift)!=0;
  if(shift&&anchorKey!=null){
   int a=entries.FindIndex(x=>x.Key==anchorKey),b=entries.IndexOf(entry);
   if(!ctrl)selection.Clear();if(a>=0)for(int i=Math.Min(a,b);i<=Math.Max(a,b);i++)selection.Add(entries[i].Key);
  }else if(ctrl){if(!selection.Remove(entry.Key))selection.Add(entry.Key);anchorKey=entry.Key;}
  else{if(!selection.Contains(entry.Key)){selection.Clear();selection.Add(entry.Key);}anchorKey=entry.Key;}
  PaintAll();dragStart=e.GetPosition(root);dragArmed=true;
 }
 void TileMove(object sender,MouseEventArgs e){
  if(!dragArmed||e.LeftButton!=MouseButtonState.Pressed)return;
  var p=e.GetPosition(root);
  if(Math.Abs(p.X-dragStart.X)<SystemParameters.MinimumHorizontalDragDistance&&Math.Abs(p.Y-dragStart.Y)<SystemParameters.MinimumVerticalDragDistance)return;
  dragArmed=false;
  var files=SelectedEntries().Where(x=>!x.IsVirtual).Select(x=>x.Path).ToArray();if(files.Length==0)return;
  var data=new DataObject();data.SetData(DataFormats.FileDrop,files);data.SetData(DragFormat,Config.Id);
  try{DragDrop.DoDragDrop((DependencyObject)sender,data,DragDropEffects.Copy|DragDropEffects.Move|DragDropEffects.Link);}catch(Exception x){service.Say("拖动失败："+x.Message);}
 }
 void TileRight(object sender,MouseButtonEventArgs e){
  e.Handled=true;var entry=(DesktopEntry)((Border)sender).Tag;Keyboard.Focus(root);
  if(!selection.Contains(entry.Key)){selection.Clear();selection.Add(entry.Key);anchorKey=entry.Key;PaintAll();}
  var cursor=Forms.Cursor.Position;
  service.ShowItemMenu(this,SelectedEntries(),cursor.X,cursor.Y,delegate{BeginRename(entry);});
 }
 void KeyDown(object sender,KeyEventArgs e){
  if(e.OriginalSource is TextBox)return;
  var chosen=SelectedEntries();
  if(e.Key==Key.Enter&&chosen.Count>0){service.Open(chosen);e.Handled=true;}
  else if(e.Key==Key.F2&&chosen.Count==1){BeginRename(chosen[0]);e.Handled=true;}
  else if(e.Key==Key.Delete&&chosen.Count>0){service.Recycle(chosen);e.Handled=true;}
  else if(e.Key==Key.A&&(Keyboard.Modifiers&ModifierKeys.Control)!=0){foreach(var x in entries)selection.Add(x.Key);PaintAll();e.Handled=true;}
  else if(e.Key==Key.Escape){ClearSelection();e.Handled=true;}
 }

 // ---- Rename in place
 public void BeginRename(DesktopEntry entry){
  if(entry==null||entry.IsVirtual)return;
  Border tile;if(!tiles.TryGetValue(entry.Key+"|"+entry.Name,out tile))return;
  var stack=(StackPanel)tile.Child;var label=(TextBlock)stack.Children[1];
  var box=new TextBox(){Text=entry.Name,FontSize=12,TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center,MaxHeight=52,AcceptsReturn=false,Padding=new Thickness(0)};
  stack.Children[1]=box;bool done=false;
  Action<bool> finish=delegate(bool commit){
   if(done)return;done=true;stack.Children[1]=label;Keyboard.Focus(root);
   if(commit&&box.Text.Trim()!=entry.Name)service.Rename(entry,box.Text.Trim());
  };
  box.KeyDown+=delegate(object s,KeyEventArgs e){if(e.Key==Key.Enter){finish(true);e.Handled=true;}else if(e.Key==Key.Escape){finish(false);e.Handled=true;}};
  box.LostKeyboardFocus+=delegate{finish(true);};
  box.Loaded+=delegate{box.Focus();box.SelectAll();};
  if(box.IsLoaded){box.Focus();box.SelectAll();}
 }

 // ---- Drag in
 void DragOver(object sender,DragEventArgs e){
  e.Effects=service.DropEffect(this,e.Data,e.KeyStates);e.Handled=true;
  root.BorderBrush=e.Effects==DragDropEffects.None?Line:DropMark;
 }
 void OnDrop(object sender,DragEventArgs e){
  root.BorderBrush=Line;e.Handled=true;
  var effect=service.DropEffect(this,e.Data,e.KeyStates);if(effect==DragDropEffects.None)return;
  // Index of the tile under the pointer: free fences insert there.
  int index=entries.Count;var point=e.GetPosition(wrap);
  for(int i=0;i<wrap.Children.Count;i++){var t=(FrameworkElement)wrap.Children[i];var at=t.TranslatePoint(new Point(0,0),wrap);
   if(point.Y<at.Y+t.ActualHeight&&(point.Y<at.Y||point.X<at.X+t.ActualWidth/2)){index=i;break;}}
  e.Effects=effect;
  // Copy the data out now (the OLE data object is released after Drop returns) and let the drag finish
  // before file operations show their dialogs.
  var files=e.Data.GetData(DataFormats.FileDrop) as string[];
  Dispatcher.CurrentDispatcher.BeginInvoke(new Action(delegate{service.Drop(this,files,index,effect);}));
 }

 // ---- Fence menu (title bar / empty area)
 void ShowFenceMenu(){
  var menu=new ContextMenu();
  Func<string,Action,MenuItem> item=delegate(string text,Action run){var m=new MenuItem(){Header=text};m.Click+=delegate{run();};return m;};
  menu.Items.Add(item(Config.Collapsed?"展开":"收起",delegate{service.ToggleCollapsed(this);}));
  if(Config.Kind!="other")menu.Items.Add(item("重命名分区",BeginTitleRename));
  if(Config.Kind=="rule")menu.Items.Add(new MenuItem(){Header="规则："+Config.Rule.Describe(),IsEnabled=false});
  if(Config.Kind=="folder")menu.Items.Add(item("在资源管理器中打开",delegate{if(Directory.Exists(Config.Folder))ShellItems.Open(Config.Folder);}));
  if(Config.Kind=="shelf")menu.Items.Add(new MenuItem(){Header="来源："+ShelfLabel(),IsEnabled=false});
  menu.Items.Add(new Separator());
  menu.Items.Add(StyleMenu(item));
  if(Config.Kind!="other")menu.Items.Add(SourceMenu(item));
  menu.Items.Add(new Separator());
  var add=new MenuItem(){Header="新建分区"};
  foreach(var id in FenceRule.PresetIds){string preset=id;add.Items.Add(item("规则："+FenceRule.PresetTitle(id),delegate{service.AddPreset(preset,Config.Display);}));}
  add.Items.Add(new Separator());
  add.Items.Add(item("自由分区",delegate{service.AddFree("收纳",Config.Display);}));
  add.Items.Add(item("文件夹分区…",delegate{service.AddFolderInteractive(Config.Display);}));
  if(service.Shelf!=null&&service.Shelf.Store!=null){add.Items.Add(new Separator());foreach(var c in service.Shelf.Store.Categories){string cat=c.Id,title=c.Title;add.Items.Add(item("收纳卡片："+title,delegate{service.AddShelfCard(cat,null,title,Config.Display);}));}}
  menu.Items.Add(add);
  menu.Items.Add(item(service.Store.Unlocked?"锁定布局":"解锁布局（拖动标题移动，右下角改大小）",delegate{service.SetUnlocked(!service.Store.Unlocked);}));
  if(Config.Kind!="other"){menu.Items.Add(new Separator());menu.Items.Add(item("删除分区（文件不受影响）",delegate{service.Remove(Config.Id);}));}
  menu.PlacementTarget=root;menu.Placement=PlacementMode.MousePoint;menu.IsOpen=true;
 }
 // ---- 外观 / 数据来源 (roadmap 7.4)
 FenceStyle CopyStyle(){var s=Config.Style??new FenceStyle();return new FenceStyle(){Color=s.Color,Opacity=s.Opacity,IconSize=s.IconSize,Layout=s.Layout,ShowTitle=s.ShowTitle};}
 void ChangeStyle(Action<FenceStyle> change){var s=CopyStyle();change(s);service.SetStyle(Config.Id,s);}
 MenuItem Check(string text,bool on,Action run){var m=new MenuItem(){Header=text,IsCheckable=true,IsChecked=on};m.Click+=delegate{run();};return m;}
 static readonly string[][] Swatches={new[]{"石墨","#22262E"},new[]{"夜蓝","#1E2A44"},new[]{"墨绿","#1F3A33"},new[]{"酒红","#3E1F2B"},new[]{"紫罗兰","#33285A"},new[]{"琥珀","#4A3418"},new[]{"雾白","#E9ECF2"},new[]{"樱粉","#F3D9E1"}};
 MenuItem StyleMenu(Func<string,Action,MenuItem> item){
  var s=Config.Style??new FenceStyle();var top=new MenuItem(){Header="外观"};
  var color=new MenuItem(){Header="颜色"};
  color.Items.Add(Check("跟随壁纸",String.IsNullOrEmpty(s.Color),delegate{ChangeStyle(x=>x.Color=null);}));
  foreach(var sw in Swatches){string hex=sw[1];var m=Check(sw[0],String.Equals(s.Color,hex,StringComparison.OrdinalIgnoreCase),delegate{ChangeStyle(x=>x.Color=hex);});
   m.Icon=new Border(){Width=14,Height=14,CornerRadius=new CornerRadius(7),Background=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)),BorderBrush=Brushes.Gray,BorderThickness=new Thickness(1)};color.Items.Add(m);}
  top.Items.Add(color);
  var opacity=new MenuItem(){Header="透明度"};
  foreach(var o in new[]{1.0,0.85,0.65,0.45,0.25}){double v=o;opacity.Items.Add(Check(o>=0.999?"不透明":"透出壁纸 "+(int)Math.Round((1-o)*100)+"%",Math.Abs(s.Opacity-o)<0.01,delegate{ChangeStyle(x=>x.Opacity=v);}));}
  top.Items.Add(opacity);
  var size=new MenuItem(){Header="图标大小"};
  foreach(var p in new[]{new object[]{"小",32},new object[]{"中",40},new object[]{"大",56},new object[]{"特大",72}}){int v=(int)p[1];size.Items.Add(Check((string)p[0],s.IconSize==v,delegate{ChangeStyle(x=>x.IconSize=v);}));}
  top.Items.Add(size);
  var layout=new MenuItem(){Header="排列"};
  layout.Items.Add(Check("网格",!ListLayout,delegate{ChangeStyle(x=>x.Layout="grid");}));
  layout.Items.Add(Check("列表",ListLayout,delegate{ChangeStyle(x=>x.Layout="list");}));
  top.Items.Add(layout);
  top.Items.Add(Check("显示标题栏",s.ShowTitle,delegate{ChangeStyle(x=>x.ShowTitle=!s.ShowTitle);}));
  return top;
 }
 string ShelfLabel(){
  var shelf=service.Shelf;if(shelf==null||shelf.Store==null)return Config.ShelfCategory;
  var c=shelf.Store.Find(Config.ShelfCategory);if(c==null)return Config.ShelfCategory;
  if(String.IsNullOrEmpty(Config.ShelfGroup))return "收纳 · "+c.Title+"（全部）";
  var g=shelf.Groups(c.Id).FirstOrDefault(x=>String.Equals(x.Id,Config.ShelfGroup,StringComparison.OrdinalIgnoreCase));
  return "收纳 · "+c.Title+" · "+(g==null?Config.ShelfGroup:g.Title);
 }
 void SetSource(string kind,string folder,string category,string group,FenceRule rule){
  var error=service.SetSource(Config.Id,kind,folder,category,group,rule);if(error!=null)service.Say(error);
 }
 MenuItem SourceMenu(Func<string,Action,MenuItem> item){
  var top=new MenuItem(){Header="数据来源"};
  var shelf=service.Shelf;
  if(shelf!=null&&shelf.Store!=null)foreach(var c in shelf.Store.Categories){
   string cat=c.Id;var sub=new MenuItem(){Header="收纳 · "+c.Title};
   sub.Items.Add(Check("全部"+c.Title,Config.Kind=="shelf"&&Config.ShelfCategory==cat&&String.IsNullOrEmpty(Config.ShelfGroup),delegate{SetSource("shelf",null,cat,null,null);}));
   var groups=shelf.Groups(cat);if(groups.Count>0)sub.Items.Add(new Separator());
   foreach(var g in groups){string gid=g.Id;sub.Items.Add(Check(g.Title+"（"+g.Entries.Count+"）",Config.Kind=="shelf"&&Config.ShelfCategory==cat&&String.Equals(Config.ShelfGroup,gid,StringComparison.OrdinalIgnoreCase),delegate{SetSource("shelf",null,cat,gid,null);}));}
   top.Items.Add(sub);
  }
  top.Items.Add(new Separator());
  top.Items.Add(item("文件夹…",delegate{
   using(var dialog=new Forms.FolderBrowserDialog(){Description="选择卡片要显示的文件夹",ShowNewFolderButton=false}){if(dialog.ShowDialog()==Forms.DialogResult.OK)SetSource("folder",dialog.SelectedPath,null,null,null);}
  }));
  var rules=new MenuItem(){Header="桌面规则"};
  foreach(var id in FenceRule.PresetIds){string preset=id;rules.Items.Add(item(FenceRule.PresetTitle(id),delegate{string t;FenceRule r;if(FenceRule.TryPreset(preset,out t,out r))SetSource("rule",null,null,null,r);}));}
  top.Items.Add(rules);
  top.Items.Add(Check("自由摆放（拖进来的桌面文件）",Config.Kind=="free",delegate{SetSource("free",null,null,null,null);}));
  return top;
 }
 void BeginTitleRename(){
  var dock=(DockPanel)titleBar.Children[0];
  var box=new TextBox(){Text=title.Text,FontSize=13,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0)};
  int at=dock.Children.IndexOf(title);dock.Children[at]=box;bool done=false;
  Action<bool> finish=delegate(bool commit){if(done)return;done=true;dock.Children[at]=title;Keyboard.Focus(root);if(commit&&box.Text.Trim().Length>0)service.SetTitle(this,box.Text.Trim());};
  box.KeyDown+=delegate(object s,KeyEventArgs e){if(e.Key==Key.Enter){finish(true);e.Handled=true;}else if(e.Key==Key.Escape){finish(false);e.Handled=true;}};
  box.LostKeyboardFocus+=delegate{finish(true);};
  box.Loaded+=delegate{box.Focus();box.SelectAll();};
 }

 // ---- Move / resize (unlocked layout), snapped to a 10-pixel grid inside the display.
 void TitleDown(object sender,MouseButtonEventArgs e){
  Keyboard.Focus(root);
  if(e.ClickCount==2){service.ToggleCollapsed(this);e.Handled=true;return;}
  if(!service.Store.Unlocked)return;
  BeginGesture(1);titleBar.CaptureMouse();e.Handled=true;
 }
 void BeginGesture(int kind){gesture=kind;gestureCursor=Forms.Cursor.Position;gestureBounds=Window.Bounds;}
 void GestureMove(object sender,MouseEventArgs e){
  if(gesture==0)return;
  var c=Forms.Cursor.Position;int dx=c.X-gestureCursor.X,dy=c.Y-gestureCursor.Y;var b=gestureBounds;
  if(gesture==1){b.X=Snap(b.X+dx);b.Y=Snap(b.Y+dy);}
  else{int min=(int)Math.Round(160*service.Scale);b.Width=Math.Max(min,Snap(b.Width+dx));b.Height=Math.Max((int)Math.Round(80*service.Scale),Snap(b.Height+dy));}
  b=service.ClampToDisplay(Config,b);
  if(b!=Window.Bounds)Mount(b);
 }
 static int Snap(int v){return (int)Math.Round(v/10.0)*10;}
 void GestureUp(object sender,MouseButtonEventArgs e){
  if(gesture==0)return;gesture=0;((UIElement)sender).ReleaseMouseCapture();
  service.Moved(this,Window.Bounds);
 }
 public void Close(){Removed=true;if(Window!=null&&!Window.IsClosed)Window.Close();}
}
}
