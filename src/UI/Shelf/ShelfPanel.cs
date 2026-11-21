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
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace AWall {
// 收纳浮窗 (roadmap 7.2): opened from the dock's 收纳 icon. Search box, the three categories (软件 / 媒体 / 文件),
// one 小标题 per group. Items open, drag out (to the dock, Explorer, other apps), go into sections, and have the
// system menu under 更多选项. Data comes from ShelfService; the panel only shows and forwards.
public sealed class ShelfPanel : Window {
 public const string DragFormat="AWall.ShelfItem";
 readonly ShelfService shelf;
 readonly TextBox search;readonly TextBlock placeholder;
 readonly StackPanel tabs,body;readonly ScrollViewer scroll;readonly Border root;readonly LiveGlass glass;
 readonly Dictionary<string,Border> tabButtons=new Dictionary<string,Border>();
 readonly DispatcherTimer searchTimer=new DispatcherTimer(){Interval=TimeSpan.FromMilliseconds(120)};
 string category="apps";
 int modal; // menus / dialogs open: losing activation must not close the panel
 bool dragging;
 Border selected;
 public IntPtr Handle {get;private set;}
 public Func<System.Drawing.Rectangle> Anchor; // the dock's bounds (pixels); the panel opens above it

 public ShelfPanel(ShelfService shelf){
  this.shelf=shelf;
  WindowStyle=WindowStyle.None;AllowsTransparency=true;Background=Brushes.Transparent;ResizeMode=ResizeMode.NoResize;
  ShowInTaskbar=false;Topmost=true;Width=820;Height=580;WindowStartupLocation=WindowStartupLocation.Manual;Title="收纳";
  TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);

  // Search
  var glyph=new TextBlock(){Text="",FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=14,Foreground=Glass.B(Glass.MutedColor),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(14,0,10,0)};
  search=new TextBox(){Background=Brushes.Transparent,BorderThickness=new Thickness(0),Foreground=Glass.B(Glass.TextColor),CaretBrush=Glass.B(Glass.TextColor),FontSize=15,VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(0)};
  placeholder=new TextBlock(){Text="搜索软件、媒体和文件",Foreground=Glass.B(Glass.MutedColor),FontSize=15,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
  var field=new Grid();field.Children.Add(search);field.Children.Add(placeholder);
  var searchDock=new DockPanel();DockPanel.SetDock(glyph,Dock.Left);searchDock.Children.Add(glyph);searchDock.Children.Add(field);
  var searchBox=new Border(){Height=42,CornerRadius=new CornerRadius(21),Background=Glass.B(Color.FromArgb(0x26,0xFF,0xFF,0xFF)),BorderBrush=Glass.B(Color.FromArgb(0x30,0xFF,0xFF,0xFF)),BorderThickness=new Thickness(1),Child=searchDock,Margin=new Thickness(20,20,20,12)};
  search.TextChanged+=delegate{placeholder.Visibility=search.Text.Length==0?Visibility.Visible:Visibility.Collapsed;searchTimer.Stop();searchTimer.Start();};
  searchTimer.Tick+=delegate{searchTimer.Stop();Rebuild();};

  // Category tabs + add button
  tabs=new StackPanel(){Orientation=Orientation.Horizontal};
  foreach(var c in shelf.Store.Categories)tabs.Children.Add(Tab(c.Id,c.Title));
  var add=IconButton("","添加");add.MouseLeftButtonUp+=delegate{ShowAddMenu(add);};
  var tabRow=new DockPanel(){Margin=new Thickness(20,0,20,8)};DockPanel.SetDock(add,Dock.Right);tabRow.Children.Add(add);tabRow.Children.Add(tabs);

  body=new StackPanel(){Margin=new Thickness(12,0,12,16)};
  scroll=new ScrollViewer(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=body,Focusable=false};
  var layout=new Grid();
  for(int i=0;i<3;i++)layout.RowDefinitions.Add(new RowDefinition(){Height=i<2?GridLength.Auto:new GridLength(1,GridUnitType.Star)});
  Grid.SetRow(tabRow,1);Grid.SetRow(scroll,2);layout.Children.Add(searchBox);layout.Children.Add(tabRow);layout.Children.Add(scroll);
  root=new Border(){CornerRadius=new CornerRadius(22),Background=Brushes.Transparent,Child=layout};
  glass=new LiveGlass(this,22,delegate{return DesktopLook.PanelClarity;},4,root);
  Content=glass.Host;

  SourceInitialized+=delegate{Handle=new WindowInteropHelper(this).Handle;Glass.ToolWindow(Handle,false);};
  SizeChanged+=delegate{RoundWindow();};
  Deactivated+=delegate{if(modal==0&&!dragging)Dispatcher.BeginInvoke(new Action(delegate{if(modal==0&&!dragging&&!IsActive)Hide();}),DispatcherPriority.Background);};
  PreviewKeyDown+=Keys;
  IsVisibleChanged+=delegate{if(!IsVisible)hiddenAt=DateTime.UtcNow;};
  shelf.Changed+=delegate{if(IsVisible)Rebuild();};
  Paint();
 }
 void RoundWindow(){if(Handle==IntPtr.Zero)return;double s=Glass.Scale;Glass.Round(Handle,(int)Math.Round(ActualWidth*s),(int)Math.Round(ActualHeight*s),(int)Math.Round(22*s));}

 // ---- Open / close
 DateTime hiddenAt=DateTime.MinValue;
 // A click on the dock first deactivates (and hides) the panel; that same click must not reopen it.
 public void Toggle(){if(IsVisible)Hide();else if((DateTime.UtcNow-hiddenAt).TotalMilliseconds>400)Open(null);}
 public void Open(string inCategory){
  if(inCategory!=null&&shelf.Store.Find(inCategory)!=null)category=inCategory;
  double s=Glass.Scale;
  var anchor=Anchor==null?System.Drawing.Rectangle.Empty:Anchor();
  var screen=anchor.IsEmpty?Forms.Screen.PrimaryScreen:Forms.Screen.FromRectangle(anchor);
  var area=screen.WorkingArea;
  double w=Math.Min(820,area.Width/s-32),h=Math.Min(580,(anchor.IsEmpty?area.Bottom:anchor.Top)/s-area.Top/s-24);
  Width=w;Height=Math.Max(320,h);
  Left=(area.Left+area.Width/2.0)/s-Width/2;
  Top=(anchor.IsEmpty?area.Bottom/s-Height-24:anchor.Top/s-Height-12);
  search.Text="";Paint();Rebuild();
  Show();Activate();search.Focus();RoundWindow();
 }
 void Keys(object sender,KeyEventArgs e){
  if(e.Key==Key.Escape){if(search.Text.Length>0)search.Text="";else Hide();e.Handled=true;}
  else if(e.Key==Key.Enter){
   var tile=selected??FirstTile();if(tile!=null){OpenEntry((DesktopEntry)tile.Tag);e.Handled=true;}
  }
 }
 Border FirstTile(){foreach(var g in body.Children.OfType<StackPanel>())foreach(var w in g.Children.OfType<WrapPanel>())foreach(var t in w.Children.OfType<Border>())return t;return null;}

 // ---- Tabs
 Border Tab(string id,string title){
  var text=new TextBlock(){Text=title,FontSize=14,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
  var b=new Border(){Height=34,Padding=new Thickness(18,0,18,0),Margin=new Thickness(0,0,8,0),CornerRadius=new CornerRadius(17),Child=text,Cursor=Cursors.Hand,Tag=id,Background=Brushes.Transparent};
  b.MouseLeftButtonUp+=delegate{category=id;search.Text="";Paint();Rebuild();};
  b.MouseEnter+=delegate{Paint();};b.MouseLeave+=delegate{Paint();};
  tabButtons[id]=b;return b;
 }
 void Paint(){
  bool searching=search!=null&&search.Text.Trim().Length>0;
  foreach(var p in tabButtons){
   bool on=!searching&&p.Key==category;
   p.Value.Background=on?Glass.B(Color.FromArgb(0xD0,Glass.Accent.R,Glass.Accent.G,Glass.Accent.B)):p.Value.IsMouseOver?Glass.B(Glass.HoverColor):Brushes.Transparent;
   ((TextBlock)p.Value.Child).Foreground=Glass.B(on?Colors.White:Glass.MutedColor);
  }
 }
 Border IconButton(string glyph,string tip){
  var b=new Border(){Width=34,Height=34,CornerRadius=new CornerRadius(17),Background=Brushes.Transparent,Cursor=Cursors.Hand,ToolTip=tip,
   Child=new TextBlock(){Text=glyph,FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=13,Foreground=Glass.B(Glass.TextColor),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
  b.MouseEnter+=delegate{b.Background=Glass.B(Glass.HoverColor);};b.MouseLeave+=delegate{b.Background=Brushes.Transparent;};
  return b;
 }

 // ---- Content
 void Rebuild(){
  Paint();body.Children.Clear();selected=null;
  string q=search.Text.Trim();
  if(q.Length>0){
   var hits=shelf.Search(q,80);
   if(hits.Count==0){body.Children.Add(Hint("没有找到“"+q+"”"));return;}
   foreach(var c in shelf.Store.Categories){
    var list=hits.Where(h=>h.Category==c.Id).ToList();if(list.Count==0)continue;
    var g=new ShelfGroup(){Id="search",Title=c.Title,Kind="search"};g.Entries.AddRange(list.Select(h=>h.Entry));
    body.Children.Add(GroupView(c.Id,g));
   }
   return;
  }
  var groups=shelf.Groups(category);
  foreach(var g in groups)body.Children.Add(GroupView(category,g));
  if(groups.All(g=>g.Entries.Count==0))body.Children.Add(Hint(category=="apps"?"桌面上还没有快捷方式，可以点右上角 + 手动添加。":"还没有内容，可以点右上角 + 添加来源或小标题。"));
 }
 TextBlock Hint(string text){return new TextBlock(){Text=text,Foreground=Glass.B(Glass.MutedColor),FontSize=13,Margin=new Thickness(12,24,12,0),HorizontalAlignment=HorizontalAlignment.Center,TextWrapping=TextWrapping.Wrap};}
 StackPanel GroupView(string cat,ShelfGroup g){
  var panel=new StackPanel(){Margin=new Thickness(0,8,0,4),Tag=g};
  var title=new TextBlock(){Text=g.Title,FontSize=13,FontWeight=FontWeights.SemiBold,Foreground=Glass.B(Glass.TextColor),VerticalAlignment=VerticalAlignment.Center};
  var count=new TextBlock(){Text=g.Entries.Count.ToString(),FontSize=12,Foreground=Glass.B(Glass.MutedColor),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,0,0)};
  var head=new DockPanel(){Margin=new Thickness(10,0,6,4),Height=30,Background=Brushes.Transparent};
  if(g.Kind!="search"){var more=IconButton("","更多");more.Width=more.Height=28;DockPanel.SetDock(more,Dock.Right);head.Children.Add(more);more.MouseLeftButtonUp+=delegate{ShowGroupMenu(cat,g,more);};}
  var titles=new StackPanel(){Orientation=Orientation.Horizontal};titles.Children.Add(title);titles.Children.Add(count);head.Children.Add(titles);
  panel.Children.Add(head);
  var wrap=new WrapPanel();
  foreach(var e in g.Entries)wrap.Children.Add(Tile(cat,g,e));
  if(g.Entries.Count==0)wrap.Children.Add(new TextBlock(){Text=g.Kind=="section"?"把项目拖到这里，或在项目右键菜单里选“放入小标题”":"空",Foreground=Glass.B(Glass.MutedColor),FontSize=12,Margin=new Thickness(12,4,12,8)});
  panel.Children.Add(wrap);
  if(g.Kind=="section"){
   panel.AllowDrop=true;panel.Background=Brushes.Transparent;
   panel.DragOver+=delegate(object s,DragEventArgs e){e.Effects=e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Link:DragDropEffects.None;e.Handled=true;};
   panel.Drop+=delegate(object s,DragEventArgs e){
    var files=e.Data.GetData(DataFormats.FileDrop) as string[];e.Handled=true;if(files==null)return;
    Dispatcher.BeginInvoke(new Action(delegate{foreach(var f in files){var err=shelf.AddItem(cat,f,g.Id);if(err!=null){Say(err);break;}}}));
   };
  }
  return panel;
 }
 Border Tile(string cat,ShelfGroup g,DesktopEntry e){
  double s=Glass.Scale;
  var image=new Image(){Width=48,Height=48,Margin=new Thickness(0,4,0,6),HorizontalAlignment=HorizontalAlignment.Center};
  RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
  Glass.Icon(e,(int)Math.Round(48*s),delegate(BitmapSource b){image.Source=b;});
  var label=new TextBlock(){Text=e.Name,Foreground=Glass.B(Glass.TextColor),FontSize=12,TextWrapping=TextWrapping.Wrap,TextTrimming=TextTrimming.CharacterEllipsis,TextAlignment=TextAlignment.Center,MaxHeight=34,LineHeight=16,LineStackingStrategy=LineStackingStrategy.BlockLineHeight};
  var stack=new StackPanel();stack.Children.Add(image);stack.Children.Add(label);
  var tile=new Border(){Width=100,Margin=new Thickness(3),Padding=new Thickness(6,6,6,8),CornerRadius=new CornerRadius(10),Background=Brushes.Transparent,Child=stack,Tag=e,ToolTip=e.IsVirtual?e.Name:e.Path};
  ToolTipService.SetInitialShowDelay(tile,900);
  tile.MouseEnter+=delegate{PaintTile(tile);};tile.MouseLeave+=delegate{PaintTile(tile);};
  Point down=new Point();bool armed=false;
  tile.MouseLeftButtonDown+=delegate(object o,MouseButtonEventArgs a){
   Select(tile);if(a.ClickCount==2){OpenEntry(e);a.Handled=true;return;}
   down=a.GetPosition(this);armed=true;a.Handled=true;
  };
  tile.MouseLeftButtonUp+=delegate{armed=false;};
  tile.MouseMove+=delegate(object o,MouseEventArgs a){
   if(!armed||a.LeftButton!=MouseButtonState.Pressed)return;var p=a.GetPosition(this);
   if(Math.Abs(p.X-down.X)<6&&Math.Abs(p.Y-down.Y)<6)return;armed=false;
   if(e.IsVirtual)return;
   var data=new DataObject();data.SetData(DataFormats.FileDrop,new[]{e.Path});data.SetData(DragFormat,e.Path);
   dragging=true;try{DragDrop.DoDragDrop(tile,data,DragDropEffects.Copy|DragDropEffects.Move|DragDropEffects.Link);}catch{}finally{dragging=false;}
  };
  tile.MouseRightButtonUp+=delegate(object o,MouseButtonEventArgs a){a.Handled=true;Select(tile);ShowItemMenu(cat,g,e,tile);};
  return tile;
 }
 void Select(Border tile){var old=selected;selected=tile;if(old!=null)PaintTile(old);PaintTile(tile);}
 void PaintTile(Border t){t.Background=t==selected?Glass.B(Color.FromArgb(0x55,Glass.Accent.R,Glass.Accent.G,Glass.Accent.B)):t.IsMouseOver?Glass.B(Glass.HoverColor):Brushes.Transparent;}
 void OpenEntry(DesktopEntry e){if(!ShellItems.Open(e.Path))Say("无法打开："+e.Name);else Hide();}
 public event Action<string> Status;
 void Say(string m){var h=Status;if(h!=null)h(m);}

 // ---- Menus
 MenuItem Item(string text,Action run){var m=new MenuItem(){Header=text};m.Click+=delegate{run();};return m;}
 void Popup(ContextMenu menu,UIElement target){
  modal++;menu.Closed+=delegate{modal--;if(!IsActive&&modal==0)Activate();};
  menu.PlacementTarget=target;menu.Placement=PlacementMode.MousePoint;menu.IsOpen=true;
 }
 void ShowItemMenu(string cat,ShelfGroup g,DesktopEntry e,Border tile){
  var menu=new ContextMenu();
  menu.Items.Add(Item("打开",delegate{OpenEntry(e);}));
  if(!e.IsVirtual)menu.Items.Add(Item("在资源管理器中显示",delegate{try{System.Diagnostics.Process.Start("explorer.exe","/select,\""+e.Path+"\"");}catch{}}));
  bool pinned=shelf.Store.Dock.Any(x=>String.Equals(x,e.Path,StringComparison.OrdinalIgnoreCase));
  menu.Items.Add(Item(pinned?"从程序坞移除":"固定到程序坞",delegate{var err=pinned?shelf.UnpinDock(e.Path):shelf.PinDock(e.Path,-1);if(err!=null)Say(err);}));
  menu.Items.Add(new Separator());
  var into=new MenuItem(){Header="放入小标题"};var c=shelf.Store.Find(cat);
  if(c!=null)foreach(var sec in c.Sections){var id=sec.Id;into.Items.Add(Item(sec.Title,delegate{var err=shelf.AddItem(cat,e.Path,id);if(err!=null)Say(err);}));}
  if(into.Items.Count>0)into.Items.Add(new Separator());
  into.Items.Add(Item("新建小标题…",delegate{string t=Prompt("新建小标题","名称","");if(t==null)return;ShelfSection sec;var err=shelf.AddSection(cat,t,out sec);if(err==null)err=shelf.AddItem(cat,e.Path,sec.Id);if(err!=null)Say(err);}));
  menu.Items.Add(into);
  if(g.Kind=="section"||g.Kind=="added")menu.Items.Add(Item(g.Kind=="section"?"移出这个小标题":"移出手动添加",delegate{var err=shelf.RemoveItem(cat,e.Path);if(err!=null)Say(err);}));
  menu.Items.Add(new Separator());
  menu.Items.Add(Item("更多选项（系统菜单）",delegate{
   var p=Forms.Cursor.Position;modal++;
   try{ShellItems.ShowMenu(Handle,new[]{e.Path},p.X,p.Y,null);}catch(Exception x){Say(x.Message);}finally{modal--;}
  }));
  Popup(menu,tile);
 }
 void ShowGroupMenu(string cat,ShelfGroup g,UIElement target){
  var menu=new ContextMenu();
  if(g.Kind=="section"){
   menu.Items.Add(Item("重命名",delegate{string t=Prompt("重命名小标题","名称",g.Title);if(t!=null){var err=shelf.RenameSection(cat,g.Id,t);if(err!=null)Say(err);}}));
   menu.Items.Add(Item("删除小标题（项目回到原处，文件不动）",delegate{var err=shelf.RemoveSection(cat,g.Id);if(err!=null)Say(err);}));
  }else if(g.Kind=="source"){
   menu.Items.Add(Item("在资源管理器中打开",delegate{if(Directory.Exists(g.Folder))ShellItems.Open(g.Folder);}));
   menu.Items.Add(Item("移除这个来源（文件夹不动）",delegate{var err=shelf.RemoveSource(cat,g.Id);if(err!=null)Say(err);}));
  }else if(g.Kind=="desktop"){
   menu.Items.Add(Item("在资源管理器中打开桌面",delegate{ShellItems.Open(ShellItems.UserDesktop);}));
  }else if(g.Kind=="added"){
   menu.Items.Add(Item("全部移出",delegate{foreach(var e in g.Entries.ToList())shelf.RemoveItem(cat,e.Path);}));
  }
  if(menu.Items.Count>0)Popup(menu,target);
 }
 void ShowAddMenu(UIElement target){
  var c=shelf.Store.Find(category);if(c==null)return;string cat=category;
  var menu=new ContextMenu();
  if(c.AllowsSources)menu.Items.Add(Item("添加来源文件夹…",delegate{
   string folder=PickFolder("选择要收进“"+c.Title+"”的文件夹");if(folder==null)return;
   ShelfSource s;var err=shelf.AddSource(cat,folder,null,out s);if(err!=null)Say(err);
  }));
  menu.Items.Add(Item("新建小标题…",delegate{string t=Prompt("新建小标题","名称","");if(t==null)return;ShelfSection s;var err=shelf.AddSection(cat,t,out s);if(err!=null)Say(err);}));
  menu.Items.Add(Item("手动添加文件…",delegate{
   var dialog=new Microsoft.Win32.OpenFileDialog(){Multiselect=true,Title="手动添加到“"+c.Title+"”",DereferenceLinks=false};
   modal++;bool? ok;try{ok=dialog.ShowDialog(this);}finally{modal--;}
   if(ok==true)foreach(var f in dialog.FileNames){var err=shelf.AddItem(cat,f,null);if(err!=null){Say(err);break;}}
  }));
  if(cat=="files")menu.Items.Add(Item("手动添加文件夹…",delegate{string folder=PickFolder("选择要手动添加的文件夹");if(folder==null)return;var err=shelf.AddItem(cat,folder,null);if(err!=null)Say(err);}));
  Popup(menu,target);
 }
 string PickFolder(string description){
  using(var dialog=new Forms.FolderBrowserDialog(){Description=description,ShowNewFolderButton=false}){
   modal++;try{return dialog.ShowDialog()==Forms.DialogResult.OK?dialog.SelectedPath:null;}finally{modal--;Activate();}
  }
 }
 // A small glass input box; null when cancelled.
 string Prompt(string caption,string label,string value){
  var w=new Window(){WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,Topmost=true,
   Width=360,SizeToContent=SizeToContent.Height,Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner};
  var head=new TextBlock(){Text=caption,FontSize=15,FontWeight=FontWeights.SemiBold,Foreground=Glass.B(Glass.TextColor),Margin=new Thickness(0,0,0,12)};
  var box=new TextBox(){Text=value,FontSize=14,Padding=new Thickness(8,6,8,6),Background=Glass.B(Color.FromArgb(0x30,0xFF,0xFF,0xFF)),Foreground=Glass.B(Glass.TextColor),CaretBrush=Glass.B(Glass.TextColor),BorderBrush=Glass.B(Glass.Edge)};
  var hint=new TextBlock(){Text="Enter 确定，Esc 取消",FontSize=12,Foreground=Glass.B(Glass.MutedColor),Margin=new Thickness(0,10,0,0)};
  var stack=new StackPanel(){Margin=new Thickness(20)};stack.Children.Add(head);stack.Children.Add(box);stack.Children.Add(hint);
  w.Content=new Border(){CornerRadius=new CornerRadius(14),Background=Glass.B(Glass.TintStrong),BorderBrush=Glass.B(Glass.Edge),BorderThickness=new Thickness(1),Child=stack};
  string result=null;
  box.KeyDown+=delegate(object s,KeyEventArgs e){if(e.Key==Key.Enter){result=box.Text.Trim();w.Close();}else if(e.Key==Key.Escape)w.Close();};
  w.Loaded+=delegate{box.Focus();box.SelectAll();};
  modal++;try{w.ShowDialog();}finally{modal--;Activate();}
  return String.IsNullOrEmpty(result)?null:result;
 }
}
}
