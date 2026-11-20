using System;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Forms = System.Windows.Forms;

namespace AWall {
// Edit mode (roadmap 5.5): "平时它就是桌面，编辑时它是画布". Every application window is minimized and each
// display gets a transparent top-most surface with a grid. Fences and decoration blocks show as frames that
// can be dragged (snapping to a 10-pixel grid) and resized from the corner; a toolbar adds blocks and fences.
// Fences move live (their windows follow), blocks move live inside the wallpaper page; static displays
// re-render once the change is committed. Esc / Enter / "完成" leaves edit mode and restores the windows.
public sealed class DesktopEditor {
 readonly FenceService fences;readonly BlockService blocks;
 readonly List<EditSurface> surfaces=new List<EditSurface>();
 bool minimized;
 public bool Active {get;private set;}
 public event Action<string> Status;
 public event Action Changed;
 public double Scale {get {return blocks.Scale;}}
 public DesktopEditor(FenceService fences,BlockService blocks){
  this.fences=fences;this.blocks=blocks;
  fences.Changed+=delegate{if(Active&&!Dragging)Rebuild();};
  blocks.Changed+=delegate{if(Active&&!Dragging)Rebuild();};
 }
 internal FenceService Fences {get {return fences;}}
 internal BlockService Blocks {get {return blocks;}}
 internal bool Dragging {get {return surfaces.Any(s=>s.Dragging);}}
 internal void Say(string m){var h=Status;if(h!=null)h(m);}

 static void Shell(string verb){
  try{var type=Type.GetTypeFromProgID("Shell.Application");object shell=Activator.CreateInstance(type);
   try{type.InvokeMember(verb,BindingFlags.InvokeMethod,null,shell,null);}finally{Marshal.ReleaseComObject(shell);}}catch{}
 }
 [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
 // A full-screen app (game, presentation, video) cannot be minimized away and the surfaces would cover it.
 public static bool FullScreenAppRunning {get {int s;return SHQueryUserNotificationState(out s)==0&&(s==2||s==3||s==4);}}
 // False when edit mode cannot start now (see FullScreenAppRunning).
 public bool Enter(bool minimizeWindows){
  if(Active)return true;
  if(minimizeWindows&&FullScreenAppRunning){Say("有全屏程序在运行（游戏、演示或全屏视频），请先退出全屏再编辑桌面。");return false;}
  Active=true;
  if(fences.Clean)fences.SetClean(false);
  if(minimizeWindows){Shell("MinimizeAll");minimized=true;}
  foreach(var screen in Forms.Screen.AllScreens){var s=new EditSurface(this,screen);surfaces.Add(s);s.Show();}
  Rebuild();
  var primary=surfaces.FirstOrDefault(x=>x.Screen.Primary)??surfaces.FirstOrDefault();if(primary!=null){primary.Activate();primary.Focus();}
  Say("编辑桌面：拖动分区和装饰块，右下角改大小；Esc 或“完成”退出。");Raise();return true;
 }
 public void Exit(){
  if(!Active)return;Active=false;
  foreach(var s in surfaces.ToList())try{s.Close();}catch{}surfaces.Clear();
  if(minimized){Shell("UndoMinimizeALL");minimized=false;}
  Say("已退出编辑桌面。");Raise();
 }
 void Raise(){var h=Changed;if(h!=null)h();}
 internal void Rebuild(){foreach(var s in surfaces)s.Rebuild();}
 public int ItemCount {get {return surfaces.Sum(s=>s.Items.Count);}}
 public int SurfaceCount {get {return surfaces.Count;}}
 // For tests and commands: move a frame as if dragged (screen pixels), then commit.
 public bool MoveItem(string kind,string id,System.Drawing.Rectangle screenRect){
  foreach(var s in surfaces){var item=s.Items.FirstOrDefault(i=>i.Kind==kind&&i.Id==id);if(item!=null){s.Apply(item,screenRect,true);return true;}}
  return false;
 }

 // One frame on the canvas.
 internal sealed class EditItem {
  public string Kind,Id,Title;public System.Drawing.Rectangle Bounds;public bool CanResize=true;
  public Border Frame;
 }

 // The transparent top-most surface over one display.
 internal sealed class EditSurface : Window {
  static readonly Brush Accent=Solid(0x5E,0xA8,0xFF,255),FenceFill=Solid(0xFF,0xFF,0xFF,0x14),BlockFill=Solid(0x5E,0xA8,0xFF,0x30),
   SelectedFill=Solid(0x5E,0xA8,0xFF,0x55),Bar=Solid(0x1F,0x22,0x29,0xF0),BarLine=Solid(0x34,0x3A,0x46,255),Text=Solid(0xF0,0xF2,0xF7,255),Muted=Solid(0x9A,0xA3,0xB5,255);
  static Brush Solid(byte r,byte g,byte b,byte a){var x=new SolidColorBrush(Color.FromArgb(a,r,g,b));x.Freeze();return x;}
  readonly DesktopEditor editor;public readonly Forms.Screen Screen;
  readonly Canvas canvas=new Canvas();
  public readonly List<EditItem> Items=new List<EditItem>();
  EditItem selected,drag;int mode;System.Drawing.Point startCursor;System.Drawing.Rectangle startBounds;
  public bool Dragging {get {return drag!=null;}}
  double S {get {return editor.Scale;}}
  public EditSurface(DesktopEditor editor,Forms.Screen screen){
   this.editor=editor;Screen=screen;
   WindowStyle=WindowStyle.None;AllowsTransparency=true;ResizeMode=ResizeMode.NoResize;ShowInTaskbar=false;Topmost=true;
   // A faint tint keeps every pixel hit-testable (fully transparent pixels of a layered window let clicks through).
   Background=Solid(0,0,0,0x30);
   var b=screen.Bounds;WindowStartupLocation=WindowStartupLocation.Manual;Left=b.Left/S;Top=b.Top/S;Width=b.Width/S;Height=b.Height/S;
   var root=new Grid();
   var grid=new DrawingBrush(new GeometryDrawing(null,new Pen(Solid(255,255,255,0x26),1),new RectangleGeometry(new Rect(0,0,40,40)))){TileMode=TileMode.Tile,Viewport=new Rect(0,0,40,40),ViewportUnits=BrushMappingMode.Absolute};
   grid.Freeze();root.Children.Add(new Rectangle(){Fill=grid,IsHitTestVisible=false});
   root.Children.Add(canvas);
   root.Children.Add(Toolbar());
   Content=root;
   canvas.Background=Brushes.Transparent;
   canvas.MouseLeftButtonDown+=delegate(object s,MouseButtonEventArgs e){if(e.OriginalSource==canvas)Select(null);};
   PreviewKeyDown+=delegate(object s,KeyEventArgs e){
    if(e.Key==Key.Escape||e.Key==Key.Enter){editor.Exit();e.Handled=true;}
    else if(e.Key==Key.Delete&&selected!=null){DeleteSelected();e.Handled=true;}
   };
  }
  // ---- Toolbar
  FrameworkElement Toolbar(){
   var bar=new Border(){Background=Bar,BorderBrush=BarLine,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12),Padding=new Thickness(14,8,8,8),
    HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,18,0,0)};
   var row=new StackPanel(){Orientation=Orientation.Horizontal};bar.Child=row;
   row.Children.Add(new TextBlock(){Text="编辑桌面",Foreground=Text,FontSize=14,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0)});
   row.Children.Add(new TextBlock(){Text="拖动移动 · 右下角改大小 · Delete 删除 · Esc 完成",Foreground=Muted,FontSize=12,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(4,0,14,0)});
   row.Children.Add(Button("添加装饰块",delegate(FrameworkElement anchor){ShowMenu(anchor,BlockMenu());}));
   row.Children.Add(Button("新建分区",delegate(FrameworkElement anchor){ShowMenu(anchor,FenceMenu());}));
   row.Children.Add(Button("删除所选",delegate{DeleteSelected();}));
   row.Children.Add(Button("完成",delegate{editor.Exit();},true));
   return bar;
  }
  Border Button(string text,Action<FrameworkElement> click,bool primary=false){
   var b=new Border(){Background=primary?Accent:Solid(255,255,255,0x14),CornerRadius=new CornerRadius(8),Padding=new Thickness(12,6,12,6),Margin=new Thickness(4,0,0,0),Cursor=Cursors.Hand,
    Child=new TextBlock(){Text=text,Foreground=primary?Brushes.Black:Text,FontSize=13}};
   b.MouseLeftButtonUp+=delegate(object s,MouseButtonEventArgs e){e.Handled=true;click(b);};
   return b;
  }
  static void ShowMenu(FrameworkElement anchor,ContextMenu menu){menu.PlacementTarget=anchor;menu.Placement=PlacementMode.Bottom;menu.IsOpen=true;}
  static MenuItem Item(string text,Action run){var m=new MenuItem(){Header=text};m.Click+=delegate{run();};return m;}
  ContextMenu BlockMenu(){
   var menu=new ContextMenu();
   if(editor.Blocks.Library.Count==0)menu.Items.Add(new MenuItem(){Header="块库是空的（bin\\blocks、library\\blocks）",IsEnabled=false});
   foreach(var b in editor.Blocks.Library){var lib=b;menu.Items.Add(Item(lib.Manifest.Name+(lib.BuiltIn?"":"（我的）"),delegate{
    string error;var p=editor.Blocks.Add(lib.Manifest.Id,Screen.DeviceName,null,null,out error);if(p==null)editor.Say(error);else{Rebuild();SelectId("block",p.Id);}
   }));}
   return menu;
  }
  ContextMenu FenceMenu(){
   var menu=new ContextMenu();
   foreach(var id in FenceRule.PresetIds){string preset=id;menu.Items.Add(Item("规则："+FenceRule.PresetTitle(id),delegate{var f=editor.Fences.AddPreset(preset,Screen.DeviceName);if(f!=null){Rebuild();SelectId("fence",f.Id);}}));}
   menu.Items.Add(new Separator());
   menu.Items.Add(Item("自由分区",delegate{var f=editor.Fences.AddFree("收纳",Screen.DeviceName);Rebuild();SelectId("fence",f.Id);}));
   menu.Items.Add(Item("文件夹分区…",delegate{Topmost=false;try{editor.Fences.AddFolderInteractive(Screen.DeviceName);}finally{Topmost=true;}Rebuild();}));
   return menu;
  }
  void DeleteSelected(){
   if(selected==null){editor.Say("先点选一个分区或装饰块。");return;}
   if(selected.Kind=="block")editor.Blocks.Remove(selected.Id);
   else if(!editor.Fences.Remove(selected.Id)){editor.Say("“其他”分区随规则 / 自由分区自动出现，不能单独删除。");return;}
   selected=null;Rebuild();
  }

  // ---- Frames
  public void Rebuild(){
   string keepKind=selected==null?null:selected.Kind,keepId=selected==null?null:selected.Id;
   Items.Clear();canvas.Children.Clear();selected=null;
   var b=Screen.Bounds;
   foreach(var v in editor.Fences.Views){
    if(v.Removed||!String.Equals(v.Config.Display,Screen.DeviceName,StringComparison.OrdinalIgnoreCase))continue;
    var r=v.Window.Handle!=IntPtr.Zero?v.Window.Bounds:editor.Fences.Bounds(v.Config);if(r.IsEmpty)continue;
    Add(new EditItem(){Kind="fence",Id=v.Config.Id,Title="分区："+(v.Config.Title??""),Bounds=r,CanResize=!v.Config.Collapsed});
   }
   foreach(var p in editor.Blocks.On(Screen.DeviceName))
    Add(new EditItem(){Kind="block",Id=p.Id,Title="装饰块："+editor.Blocks.Title(p),Bounds=new System.Drawing.Rectangle(b.Left+p.X,b.Top+p.Y,p.Width,p.Height)});
   if(keepId!=null)SelectId(keepKind,keepId);
  }
  void SelectId(string kind,string id){Select(Items.FirstOrDefault(i=>i.Kind==kind&&i.Id==id));}
  void Add(EditItem item){
   var label=new TextBlock(){Text=item.Title,Foreground=Text,FontSize=12,Margin=new Thickness(8,5,8,0),TextTrimming=TextTrimming.CharacterEllipsis,IsHitTestVisible=false,
    Effect=new System.Windows.Media.Effects.DropShadowEffect(){BlurRadius=4,ShadowDepth=0,Opacity=0.8}};
   var grip=new Border(){Width=16,Height=16,Background=Accent,CornerRadius=new CornerRadius(4,0,6,0),HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Bottom,
    Cursor=Cursors.SizeNWSE,Visibility=item.CanResize?Visibility.Visible:Visibility.Collapsed};
   var inner=new Grid();inner.Children.Add(label);inner.Children.Add(grip);
   var frame=new Border(){BorderBrush=Accent,BorderThickness=new Thickness(2),CornerRadius=new CornerRadius(8),Background=item.Kind=="block"?BlockFill:FenceFill,Child=inner,Cursor=Cursors.SizeAll};
   item.Frame=frame;Place(item);canvas.Children.Add(frame);Items.Add(item);
   frame.MouseLeftButtonDown+=delegate(object s,MouseButtonEventArgs e){Begin(item,1);frame.CaptureMouse();e.Handled=true;};
   grip.MouseLeftButtonDown+=delegate(object s,MouseButtonEventArgs e){Begin(item,2);frame.CaptureMouse();e.Handled=true;};
   frame.MouseMove+=delegate{Move();};
   frame.MouseLeftButtonUp+=delegate(object s,MouseButtonEventArgs e){End();frame.ReleaseMouseCapture();};
  }
  void Place(EditItem item){
   var b=Screen.Bounds;
   Canvas.SetLeft(item.Frame,(item.Bounds.Left-b.Left)/S);Canvas.SetTop(item.Frame,(item.Bounds.Top-b.Top)/S);
   item.Frame.Width=Math.Max(8,item.Bounds.Width/S);item.Frame.Height=Math.Max(8,item.Bounds.Height/S);
  }
  void Select(EditItem item){
   selected=item;
   foreach(var i in Items){i.Frame.Background=i==item?SelectedFill:i.Kind=="block"?BlockFill:FenceFill;i.Frame.BorderThickness=new Thickness(i==item?3:2);}
   Focus();
  }
  void Begin(EditItem item,int kind){Select(item);if(kind==2&&!item.CanResize)kind=1;drag=item;mode=kind;startCursor=Forms.Cursor.Position;startBounds=item.Bounds;}
  static int Snap(int v){return (int)Math.Round(v/10.0)*10;}
  void Move(){
   if(drag==null)return;
   var c=Forms.Cursor.Position;int dx=c.X-startCursor.X,dy=c.Y-startCursor.Y;var r=startBounds;var b=Screen.Bounds;
   if(mode==1){r.X=b.Left+Snap(r.X-b.Left+dx);r.Y=b.Top+Snap(r.Y-b.Top+dy);}
   else{r.Width=Math.Max((int)(60*S),Snap(r.Width+dx));r.Height=Math.Max((int)(40*S),Snap(r.Height+dy));}
   r.Width=Math.Min(r.Width,b.Width);r.Height=Math.Min(r.Height,b.Height);
   r.X=Math.Max(b.Left,Math.Min(r.X,b.Right-r.Width));r.Y=Math.Max(b.Top,Math.Min(r.Y,b.Bottom-r.Height));
   if(r!=drag.Bounds)Apply(drag,r,false);
  }
  void End(){if(drag==null)return;var item=drag;drag=null;Apply(item,item.Bounds,true);}
  // Moves the real fence window / block, live or committed.
  public void Apply(EditItem item,System.Drawing.Rectangle r,bool commit){
   var b=Screen.Bounds;
   if(item.Kind=="fence"){
    var v=editor.Fences.View(item.Id);if(v==null)return;
    r=editor.Fences.ClampToDisplay(v.Config,r);
    if(commit){editor.Fences.Moved(v,r);editor.Fences.Preview(v,r);}else editor.Fences.Preview(v,r);
   }else{
    editor.Blocks.Move(item.Id,new System.Drawing.Rectangle(r.X-b.Left,r.Y-b.Top,r.Width,r.Height),commit);
    var p=editor.Blocks.Find(item.Id);if(p!=null)r=new System.Drawing.Rectangle(b.Left+p.X,b.Top+p.Y,p.Width,p.Height);
   }
   item.Bounds=r;Place(item);
  }
 }
}
}
