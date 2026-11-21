using System;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Collections.Generic;
using Forms = System.Windows.Forms;

namespace AWall {
// Fences (Features/Desktop/FenceService): commands and the tray submenu. The service draws on the desktop
// itself; the window only forwards commands and Explorer events.
public partial class MainWindow {
 readonly FenceService fences=new FenceService();
 Forms.ToolStripMenuItem trayFences;
 void StartFences(){
  fences.Status+=SetStatus;
  wallpaper.DisplaysChanged+=delegate{fences.DisplaysChanged();};
  // Fence colours follow each display's wallpaper (MainWindow.Data: UpdateTheme); a fence on a display
  // that has no palette yet gets one.
  fences.Changed+=delegate{if(fences.FenceDisplays.Any(d=>!fences.HasPalette(d)))ScheduleTheme();};
  StartShelf();fences.Shelf=shelf;
  try{fences.Start(Path.Combine(AppPaths.Data,"fences.json"));}catch(Exception e){SetStatus("桌面分区启动失败："+e.Message);}
  StartBlocks();
  StartData();StartScenes();StartFrontend();
 }
 void RegisterFenceCommands(){
  commands.Register("fence.visible","fence.visible id=<分区> on=on|off","在当前桌面启用或隐藏分区，保留其配置",delegate(CommandArgs a){
   if(!a.IsFlag("on")||!fences.SetEnabled(a.Get("id"),a.Flag("on",true)))return CommandResult.Fail("请指定普通分区和 on=on|off。");
   return CommandResult.Success("已更新分区显示状态。");
  });
  commands.Register("fence.list","fence.list","列出桌面分区",delegate(CommandArgs a){
   if(fences.Store==null)return CommandResult.Fail("桌面分区尚未启动。");
   var list=fences.Store.Fences.Select(f=>{var v=fences.View(f.Id);return new Dictionary<string,object>{
    {"id",f.Id},{"kind",f.Kind},{"title",f.Title},{"display",f.Display},{"x",f.X},{"y",f.Y},{"width",f.Width},{"height",f.Height},
    {"enabled",f.Enabled},{"collapsed",f.Collapsed},{"shown",v!=null&&DesktopHost.IsVisible(v.Window.Handle)},{"count",v==null?0:v.Entries.Count},{"rule",f.Kind=="rule"?f.Rule.Describe():null},{"folder",f.Folder},
    {"shelfCategory",f.ShelfCategory},{"shelfGroup",f.ShelfGroup},{"style",FenceStore.StyleData(f.Style)}};}).ToList();
   return CommandResult.Success(list.Count+" 个分区"+(fences.Store.Takeover?"（已接管桌面图标）":"")+(fences.Store.Unlocked?"，布局已解锁":""),list);
  });
  commands.Register("fence.add","fence.add kind=rule preset=images|documents|media|archives|shortcuts|folders|today | kind=rule title=<名称> [ext=.png,.jpg] [keywords=a,b] [days=N] | kind=free title=<名称> | kind=folder folder=<路径> [title=] | kind=shelf category=apps|media|files [group=] [title=] [display=1..n]","新建桌面分区（规则 / 自由分区会接管桌面图标，文件不移动）",CmdFenceAdd);
  commands.Register("fence.source","fence.source id= kind=rule|free|folder|shelf [folder=] [category=] [group=] [preset=|ext=|keywords=|days=]","更改分区数据来源",CmdFenceSource);
  commands.Register("fence.style","fence.style id= [color=#RRGGBB|auto] [opacity=] [icon=32|40|56|72] [layout=grid|list] [title=on|off]","更改分区外观",CmdFenceStyle);
  commands.Register("fence.remove","fence.remove id=<分区>","删除分区（文件不受影响）",delegate(CommandArgs a){
   if(fences.Store==null)return CommandResult.Fail("桌面分区尚未启动。");
   var id=a.Get("id");var f=id==null?null:fences.Store.Find(id);
   if(f==null)return CommandResult.Fail("没有这个分区："+id);if(f.Kind=="other")return CommandResult.Fail("“其他”分区随规则 / 自由分区自动出现，不能单独删除。");
   fences.Remove(f.Id);return CommandResult.Success("已删除分区："+f.Title);
  });
  commands.Register("fence.set","fence.set id=<分区> [title=] [collapsed=on|off] [x= y= width= height=]","修改分区标题、收起状态或位置（像素，相对所在显示器左上角）",CmdFenceSet);
  commands.Register("fence.lock","fence.lock on=on|off","锁定 / 解锁分区布局（解锁后拖动标题移动、拖右下角改大小）",delegate(CommandArgs a){
   if(fences.Store==null)return CommandResult.Fail("桌面分区尚未启动。");
   if(!a.IsFlag("on"))return CommandResult.Fail("on 应为 on 或 off。");
   fences.SetUnlocked(!a.Flag("on",true));return CommandResult.Success(fences.Store.Unlocked?"分区布局已解锁。":"分区布局已锁定。");
  });
  commands.Register("desktop.clean","desktop.clean [on=on|off]","干净桌面：隐藏 / 恢复桌面图标和所有分区（不带参数时切换）",delegate(CommandArgs a){
   if(fences.Store==null)return CommandResult.Fail("桌面分区尚未启动。");
   if(a.Has("on")&&!a.IsFlag("on"))return CommandResult.Fail("on 应为 on 或 off。");
   fences.SetClean(a.Has("on")?a.Flag("on",true):!fences.Clean);
   return CommandResult.Success(fences.Clean?"已隐藏桌面图标和分区。":"已恢复桌面图标和分区。",new Dictionary<string,object>{{"clean",fences.Clean}});
  });
  commands.Register("desktop.double-click","desktop.double-click on=on|off","双击桌面空白处隐藏 / 恢复图标和分区（默认开启）",delegate(CommandArgs a){
   if(fences.Store==null)return CommandResult.Fail("桌面分区尚未启动。");
   if(!a.IsFlag("on"))return CommandResult.Fail("on 应为 on 或 off。");
   fences.SetDoubleClickHide(a.Flag("on",true));
   return CommandResult.Success(fences.Store.DoubleClickHide?(fences.DoubleClickRunning?"已开启双击桌面空白处隐藏图标和分区。":"已开启，但鼠标钩子没有装上，见状态栏。"):"已关闭双击隐藏。");
  });
  commands.Register("fence.theme","fence.theme","按当前壁纸重新取色（分区和 theme 数据频道）",delegate(CommandArgs a){var t=UpdateTheme(true);return CommandResult.Success("正在按壁纸重新取色。");});
  commands.Register("fence.refresh","fence.refresh","重新读取桌面和分区文件夹",delegate(CommandArgs a){fences.Refresh();return CommandResult.Success("已刷新，桌面上有 "+fences.DesktopCount+" 项。");});
 }
 static List<string> CsvList(string v){return String.IsNullOrEmpty(v)?new List<string>():v.Split(new[]{',','，',';'},StringSplitOptions.RemoveEmptyEntries).Select(x=>x.Trim()).Where(x=>x.Length>0).ToList();}
 CommandResult CmdFenceAdd(CommandArgs a){
  if(fences.Store==null)return CommandResult.Fail("桌面分区尚未启动。");
  string device,error;if(!TryDisplay(a.Get("display"),out device,out error))return CommandResult.Fail(error);
  string kind=(a.Get("kind")??"").ToLowerInvariant(),title=a.Get("title");FenceConfig f=null;
  if(kind=="rule"){
   FenceRule rule;string presetTitle;
   error=ReadFenceRule(a,out rule,out presetTitle);if(error!=null)return CommandResult.Fail(error);
   f=fences.AddRule(String.IsNullOrEmpty(title)?presetTitle??"分区":title,rule,device);
  }else if(kind=="free")f=fences.AddFree(String.IsNullOrEmpty(title)?"收纳":title,device);
  else if(kind=="folder"){
   string folder=a.Get("folder");if(String.IsNullOrEmpty(folder)||!Directory.Exists(folder))return CommandResult.Fail("folder 不存在："+folder);
   f=fences.AddFolder(folder,title,device);
  }else if(kind=="shelf"){
   f=fences.AddShelfCard(a.Get("category"),a.Get("group"),title,device);
   if(f==null)return CommandResult.Fail("收纳类别或分组不可用。");
  }else return CommandResult.Fail("kind 应为 rule / free / folder / shelf。");
  return CommandResult.Success("已新建分区："+f.Title,new Dictionary<string,object>{{"id",f.Id}});
 }
 static string ReadFenceRule(CommandArgs a,out FenceRule rule,out string title){
  title=null;
  if(a.Has("preset"))
   return FenceRule.TryPreset(a.Get("preset"),out title,out rule)?null:"preset 应为 "+String.Join(" / ",FenceRule.PresetIds)+"。";
  rule=new FenceRule(){Extensions=CsvList(a.Get("ext")).Select(x=>x==":folder"||x.StartsWith(".")?x.ToLowerInvariant():"."+x.ToLowerInvariant()).ToList(),Keywords=CsvList(a.Get("keywords"))};
  int days=0;if(a.Has("days")&&(!int.TryParse(a.Get("days"),out days)||days<0))return "days 应为非负整数。";
  rule.Days=days;
  return rule.Extensions.Count==0&&rule.Keywords.Count==0&&rule.Days==0?"规则分区需要 preset，或 ext / keywords / days 至少一项。":null;
 }
 CommandResult CmdFenceSource(CommandArgs a){
  var kind=(a.Get("kind")??"").ToLowerInvariant();
  FenceRule rule=null;
  if(kind=="rule"&&(a.Has("preset")||a.Has("ext")||a.Has("keywords")||a.Has("days"))){
   string title;var parseError=ReadFenceRule(a,out rule,out title);
   if(parseError!=null)return CommandResult.Fail(parseError);
  }
  var error=fences.SetSource(a.Get("id"),kind,a.Get("folder"),a.Get("category"),a.Get("group"),rule);
  return error==null?CommandResult.Success("已更改分区来源。"):CommandResult.Fail(error);
 }
 CommandResult CmdFenceStyle(CommandArgs a){
  var f=fences.Store==null?null:fences.Store.Find(a.Get("id"));
  if(f==null)return CommandResult.Fail("没有这个分区："+a.Get("id"));
  var original=f.Style??new FenceStyle();
  var style=new FenceStyle(){Color=original.Color,Opacity=original.Opacity,IconSize=original.IconSize,Layout=original.Layout,ShowTitle=original.ShowTitle};
  if(a.Has("color")){var color=a.Get("color");style.Color=String.Equals(color,"auto",StringComparison.OrdinalIgnoreCase)?null:color;}
  if(a.Has("opacity")&&!Double.TryParse(a.Get("opacity"),NumberStyles.Float,CultureInfo.InvariantCulture,out style.Opacity))
   return CommandResult.Fail("opacity 应为 0.2–1.0。");
  if(a.Has("icon")&&!Int32.TryParse(a.Get("icon"),out style.IconSize))return CommandResult.Fail("icon 应为 32、40、56 或 72。");
  if(a.Has("layout"))style.Layout=(a.Get("layout")??"").ToLowerInvariant();
  if(a.Has("title")){if(!a.IsFlag("title"))return CommandResult.Fail("title 应为 on 或 off。");style.ShowTitle=a.Flag("title",true);}
  if(!style.IsValid())return CommandResult.Fail("外观参数无效。颜色用 #RRGGBB 或 auto，透明度 0.2–1.0，图标 32/40/56/72，布局 grid 或 list。");
  return fences.SetStyle(f.Id,style)?CommandResult.Success("已更改分区外观。",FenceStore.StyleData(style)):CommandResult.Fail("分区外观保存失败。");
 }
 CommandResult CmdFenceSet(CommandArgs a){
  if(fences.Store==null)return CommandResult.Fail("桌面分区尚未启动。");
  var id=a.Get("id");var f=id==null?null:fences.Store.Find(id);if(f==null)return CommandResult.Fail("没有这个分区："+id);
  var v=fences.View(f.Id);
  if(a.Has("title")){if(String.IsNullOrWhiteSpace(a.Get("title")))return CommandResult.Fail("title 不能为空。");f.Title=a.Get("title").Trim();if(v!=null)fences.SetTitle(v,f.Title);}
  if(a.Has("collapsed")){if(!a.IsFlag("collapsed"))return CommandResult.Fail("collapsed 应为 on 或 off。");if(a.Flag("collapsed",false)!=f.Collapsed){if(v!=null)fences.ToggleCollapsed(v);else f.Collapsed=!f.Collapsed;}}
  int?[] g=new int?[4];string[] keys={"x","y","width","height"};
  for(int i=0;i<4;i++)if(a.Has(keys[i])){int n;if(!int.TryParse(a.Get(keys[i]),out n))return CommandResult.Fail(keys[i]+" 应为整数（像素）。");g[i]=n;}
  if(g.Any(x=>x.HasValue))fences.SetGeometry(f.Id,g[0],g[1],g[2],g[3]);
  return CommandResult.Success("已更新分区："+f.Title);
 }
 // Tray: 桌面分区 > new fence / lock.
 Forms.ToolStripMenuItem BuildFenceTray(){
  trayFences=new Forms.ToolStripMenuItem("桌面分区"){Padding=new Forms.Padding(4,4,12,4)};
  trayFences.DropDownOpening+=delegate{
   trayFences.DropDownItems.Clear();
   foreach(var id in FenceRule.PresetIds){string preset=id;trayFences.DropDownItems.Add("新建规则分区："+FenceRule.PresetTitle(id),null,delegate{Run("fence.add",new CommandArgs().Set("kind","rule").Set("preset",preset));});}
   trayFences.DropDownItems.Add("新建自由分区",null,delegate{Run("fence.add",new CommandArgs().Set("kind","free"));});
   trayFences.DropDownItems.Add("新建文件夹分区…",null,delegate{fences.AddFolderInteractive(null);});
   trayFences.DropDownItems.Add(new Forms.ToolStripSeparator());
   AddBlockTray(trayFences);
   bool dbl=fences.Store!=null&&fences.Store.DoubleClickHide;
   trayFences.DropDownItems.Add(new Forms.ToolStripMenuItem("双击桌面空白处隐藏图标和分区",null,delegate{Run("desktop.double-click",new CommandArgs().Set("on",dbl?"off":"on"));}){Checked=dbl});
   bool unlocked=fences.Store!=null&&fences.Store.Unlocked;
   trayFences.DropDownItems.Add(unlocked?"锁定分区布局":"解锁分区布局",null,delegate{Run("fence.lock",new CommandArgs().Set("on",unlocked?"on":"off"));});
  };
  trayFences.DropDownItems.Add("…");
  return trayFences;
 }
}
}
