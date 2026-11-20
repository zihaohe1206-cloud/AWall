using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Forms = System.Windows.Forms;

namespace AWall {
// Decoration blocks (BlockService, drawn by WallpaperService), edit mode (DesktopEditor) and the Explorer
// menu entry: commands, tray items and start-up wiring.
public partial class MainWindow {
 readonly BlockService blocks=new BlockService();
 DesktopEditor editor;
 void StartBlocks(){
  try{blocks.Load(Path.Combine(AppPaths.Data,"blocks.json"));}catch(Exception e){SetStatus("装饰块读取失败："+e.Message);}
  wallpaper.Blocks=blocks;
  if(blocks.LibraryErrors.Count>0)SetStatus("有 "+blocks.LibraryErrors.Count+" 个块不能用："+blocks.LibraryErrors[0]);
  editor=new DesktopEditor(fences,blocks);editor.Status+=SetStatus;
  SyncExplorerMenu();
  // Started from Explorer's "编辑桌面（AWall）" while AWall was not running.
  if(Environment.GetCommandLineArgs().Contains("--edit-desktop")){
   var t=new System.Windows.Threading.DispatcherTimer(){Interval=TimeSpan.FromSeconds(1.5)};
   t.Tick+=delegate{t.Stop();editor.Enter(true);};t.Start();
  }
 }
 // The registry entry follows the setting and always points at this AWall.exe (the build folder may move).
 void SyncExplorerMenu(){
  if(fences.Store==null)return;
  string exe=System.Reflection.Assembly.GetExecutingAssembly().Location;
  try{
   if(fences.Store.ExplorerMenu){if(ExplorerMenu.Command!=ExplorerMenu.CommandFor(exe))ExplorerMenu.Register(exe);}
   else if(ExplorerMenu.Registered)ExplorerMenu.Unregister();
  }catch(Exception e){SetStatus("资源管理器右键菜单设置失败："+e.Message);}
 }
 void RegisterBlockCommands(){
  commands.Register("block.list","block.list","列出块库和已放置的装饰块",delegate(CommandArgs a){
   var lib=blocks.Library.Select(b=>new Dictionary<string,object>{{"id",b.Manifest.Id},{"name",b.Manifest.Name},{"builtIn",b.BuiltIn},{"present",b.Manifest.Present.ToString().ToLowerInvariant()},{"width",b.Manifest.Width},{"height",b.Manifest.Height}}).ToList();
   var placed=blocks.Placements.Select(p=>new Dictionary<string,object>{{"id",p.Id},{"block",p.Block},{"title",blocks.Title(p)},{"display",p.Display},{"x",p.X},{"y",p.Y},{"width",p.Width},{"height",p.Height}}).ToList();
   return CommandResult.Success("块库 "+lib.Count+" 个，已放置 "+placed.Count+" 个"+(blocks.LibraryErrors.Count>0?"；不能用："+String.Join("；",blocks.LibraryErrors):""),new Dictionary<string,object>{{"library",lib},{"placed",placed}});
  });
  commands.Register("block.add","block.add block=<块 id> [display=1..n] [x= y=] [folder=<目录>]","在桌面上放一个装饰块（画进壁纸，图标下方）",delegate(CommandArgs a){
   string id=a.Get("block");if(String.IsNullOrEmpty(id))return CommandResult.Fail("缺少参数 block，可用："+String.Join(" / ",blocks.Library.Select(b=>b.Manifest.Id)));
   string device,error;if(!TryDisplay(a.Get("display"),out device,out error))return CommandResult.Fail(error);
   int x,y;int? px=null,py=null;
   if(a.Has("x")){if(!int.TryParse(a.Get("x"),out x))return CommandResult.Fail("x 应为整数（像素）。");px=x;}
   if(a.Has("y")){if(!int.TryParse(a.Get("y"),out y))return CommandResult.Fail("y 应为整数（像素）。");py=y;}
   var p=blocks.Add(id,device,px,py,out error,a.Get("folder"));if(p==null)return CommandResult.Fail(error);
   return CommandResult.Success("已放置装饰块："+blocks.Title(p),new Dictionary<string,object>{{"id",p.Id}});
  });
  commands.Register("block.remove","block.remove id=<已放置的块>","移除一个装饰块",delegate(CommandArgs a){
   var p=blocks.Find(a.Get("id")??"");if(p==null)return CommandResult.Fail("没有这个装饰块："+a.Get("id"));
   blocks.Remove(p.Id);return CommandResult.Success("已移除装饰块："+blocks.Title(p));
  });
  commands.Register("block.set","block.set id=<已放置的块> [x= y= width= height=]","修改装饰块的位置和大小（像素，相对所在显示器左上角）",delegate(CommandArgs a){
   var p=blocks.Find(a.Get("id")??"");if(p==null)return CommandResult.Fail("没有这个装饰块："+a.Get("id"));
   int[] v={p.X,p.Y,p.Width,p.Height};string[] keys={"x","y","width","height"};
   for(int i=0;i<4;i++)if(a.Has(keys[i])&&!int.TryParse(a.Get(keys[i]),out v[i]))return CommandResult.Fail(keys[i]+" 应为整数（像素）。");
   blocks.Move(p.Id,new System.Drawing.Rectangle(v[0],v[1],v[2],v[3]),true);
   return CommandResult.Success("已更新装饰块："+blocks.Title(p));
  });
  commands.Register("block.reload","block.reload","重新扫描块库（bin\\blocks、library\\blocks）",delegate(CommandArgs a){blocks.Reload();return CommandResult.Success("块库 "+blocks.Library.Count+" 个"+(blocks.LibraryErrors.Count>0?"；不能用："+String.Join("；",blocks.LibraryErrors):""));});
  commands.Register("desktop.edit","desktop.edit [on=on|off]","编辑桌面：最小化所有窗口，拖动分区和装饰块（不带参数时切换）",delegate(CommandArgs a){
   if(editor==null)return CommandResult.Fail("桌面尚未启动。");
   if(a.Has("on")&&!a.IsFlag("on"))return CommandResult.Fail("on 应为 on 或 off。");
   bool on=a.Has("on")?a.Flag("on",true):!editor.Active;
   if(on){if(!editor.Enter(!testMode))return CommandResult.Fail("有全屏程序在运行（游戏、演示或全屏视频），请先退出全屏再编辑桌面。");}else editor.Exit();
   return CommandResult.Success(on?"已进入编辑桌面。":"已退出编辑桌面。",new Dictionary<string,object>{{"editing",editor.Active}});
  });
  commands.Register("desktop.explorer-menu","desktop.explorer-menu on=on|off","资源管理器桌面右键菜单里的“编辑桌面（AWall）”（默认开启）",delegate(CommandArgs a){
   if(fences.Store==null)return CommandResult.Fail("桌面尚未启动。");
   if(!a.IsFlag("on"))return CommandResult.Fail("on 应为 on 或 off。");
   fences.SetExplorerMenu(a.Flag("on",true));SyncExplorerMenu();
   return CommandResult.Success(ExplorerMenu.Registered?"已加入桌面右键菜单（Windows 11 在“显示更多选项”里）。":"已从桌面右键菜单移除。");
  });
 }
 // Tray: 编辑桌面 and 添加装饰块 (inside 桌面分区).
 void AddBlockTray(Forms.ToolStripMenuItem parent){
  var add=new Forms.ToolStripMenuItem("添加装饰块");
  foreach(var b in blocks.Library){string id=b.Manifest.Id;add.DropDownItems.Add(b.Manifest.Name,null,delegate{Run("block.add",new CommandArgs().Set("block",id));});}
  if(blocks.Library.Count==0)add.DropDownItems.Add(new Forms.ToolStripMenuItem("块库是空的"){Enabled=false});
  parent.DropDownItems.Add(add);
  bool menu=fences.Store!=null&&fences.Store.ExplorerMenu;
  parent.DropDownItems.Add(new Forms.ToolStripMenuItem("桌面右键菜单里显示“编辑桌面”",null,delegate{Run("desktop.explorer-menu",new CommandArgs().Set("on",menu?"off":"on"));}){Checked=menu});
 }
}
}
