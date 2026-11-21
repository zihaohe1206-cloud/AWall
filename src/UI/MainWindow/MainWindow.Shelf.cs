using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace AWall {
// 收纳 (Features/Desktop/ShelfService): commands. The panel (7.2), dock (7.3) and cards (7.4) call these.
public partial class MainWindow {
 readonly ShelfService shelf=new ShelfService();
 void StartShelf(){
  shelf.Status+=SetStatus;
  try{shelf.Start(Path.Combine(AppPaths.Data,"shelf.json"));}catch(Exception e){SetStatus("收纳启动失败："+e.Message);}
 }
 static Dictionary<string,object> EntryData(DesktopEntry e){
  return new Dictionary<string,object>{{"name",e.Name},{"path",e.Path},{"folder",e.IsFolder},{"virtual",e.IsVirtual}};
 }
 CommandResult CmdEditDock(CommandArgs a,Func<string,int,string> edit,bool requireIndex){
  int index=-1;
  if((requireIndex||a.Has("index"))&&!int.TryParse(a.Get("index"),out index))return CommandResult.Fail("index 应为整数。");
  var error=edit(a.Get("path"),index);return error==null?CommandResult.Success("已更新程序坞。"):CommandResult.Fail(error);
 }
 const string CategoryUsage="category=apps|media|files";
 void RegisterShelfCommands(){
  commands.Register("shelf.dock.list","shelf.dock.list","列出程序坞固定项和自动隐藏设置",delegate(CommandArgs a){
   if(!shelf.Started)return CommandResult.Fail("收纳尚未启动。");
   var entries=shelf.DockEntries();
   return CommandResult.Success("程序坞有 "+entries.Count+" 项。",new Dictionary<string,object>{
    {"items",entries.Select(EntryData).ToList()},{"paths",shelf.Store.Dock},{"autoHide",shelf.Store.DockAutoHide}});
  });
  commands.Register("shelf.dock.pin","shelf.dock.pin path=<路径> [index=]","把项目固定到程序坞，序号从 0 开始",delegate(CommandArgs a){return CmdEditDock(a,shelf.PinDock,false);});
  commands.Register("shelf.dock.unpin","shelf.dock.unpin path=<路径>","从程序坞取消固定",delegate(CommandArgs a){
   var error=shelf.UnpinDock(a.Get("path"));return error==null?CommandResult.Success("已取消固定。"):CommandResult.Fail(error);
  });
  commands.Register("shelf.dock.move","shelf.dock.move path=<路径> index=","调整程序坞顺序，序号从 0 开始",delegate(CommandArgs a){return CmdEditDock(a,shelf.MoveDock,true);});
  commands.Register("shelf.dock.autohide","shelf.dock.autohide on=on|off","设置程序坞自动隐藏",delegate(CommandArgs a){
   if(!shelf.Started)return CommandResult.Fail("收纳尚未启动。");
   if(!a.IsFlag("on"))return CommandResult.Fail("on 应为 on 或 off。");
   bool on=a.Flag("on",false);shelf.SetDockAutoHide(on);
   if(shelf.Store.DockAutoHide!=on)return CommandResult.Fail("程序坞设置保存失败。");
   return CommandResult.Success(on?"已开启程序坞自动隐藏。":"已关闭程序坞自动隐藏。");
  });
  commands.Register("shelf.list","shelf.list [category=apps|media|files] [items=on|off]","列出收纳的类别、来源和小标题分区（items=on 时带上每组的项目）",delegate(CommandArgs a){
   if(!shelf.Started)return CommandResult.Fail("收纳尚未启动。");
   string only=a.Get("category");if(only!=null&&shelf.Store.Find(only)==null)return CommandResult.Fail(CategoryUsage+"。");
   bool items=a.Flag("items",false);var list=new List<object>();var summary=new List<string>();
   foreach(var c in shelf.Store.Categories){
    if(only!=null&&!String.Equals(only,c.Id,StringComparison.OrdinalIgnoreCase))continue;
    var groups=shelf.Groups(c.Id);
    summary.Add(c.Title+" "+groups.Sum(g=>g.Entries.Count));
    list.Add(new Dictionary<string,object>{{"id",c.Id},{"title",c.Title},{"groups",groups.Select(g=>{
     var d=new Dictionary<string,object>{{"id",g.Id},{"title",g.Title},{"kind",g.Kind},{"folder",g.Folder},{"count",g.Entries.Count}};
     if(items)d["items"]=g.Entries.Select(EntryData).ToList();return d;}).ToList()}});
   }
   return CommandResult.Success(String.Join("，",summary),list);
  });
  commands.Register("shelf.search","shelf.search q=<文字> [limit=50]","在收纳里按名称搜索",delegate(CommandArgs a){
   if(!shelf.Started)return CommandResult.Fail("收纳尚未启动。");
   string q=a.Get("q");if(String.IsNullOrWhiteSpace(q))return CommandResult.Fail("缺少参数 q。");
   int limit=50;if(a.Has("limit")&&(!int.TryParse(a.Get("limit"),out limit)||limit<1))return CommandResult.Fail("limit 应为正整数。");
   var hits=shelf.Search(q,limit);
   return CommandResult.Success("找到 "+hits.Count+" 项",hits.Select(h=>{var d=EntryData(h.Entry);d["category"]=h.Category;d["group"]=h.Group;d["groupTitle"]=h.GroupTitle;return d;}).ToList());
  });
  commands.Register("shelf.refresh","shelf.refresh","重新读取桌面和收纳来源",delegate(CommandArgs a){
   if(!shelf.Started)return CommandResult.Fail("收纳尚未启动。");
   shelf.Refresh();return CommandResult.Success("已刷新，桌面上有 "+shelf.Desktop.Count+" 项。");
  });
  commands.Register("shelf.source.add","shelf.source.add category=media|files folder=<路径> [title=]","给媒体或文件添加来源文件夹（软件只收桌面）",delegate(CommandArgs a){
   if(!shelf.Started)return CommandResult.Fail("收纳尚未启动。");
   ShelfSource s;var error=shelf.AddSource(a.Get("category"),a.Get("folder"),a.Get("title"),out s);
   return error!=null?CommandResult.Fail(error):CommandResult.Success("已添加来源："+s.Title,new Dictionary<string,object>{{"id",s.Id},{"folder",s.Folder}});
  });
  commands.Register("shelf.source.remove","shelf.source.remove "+CategoryUsage+" id=<来源>","移除来源（文件夹不受影响）",delegate(CommandArgs a){
   if(!shelf.Started)return CommandResult.Fail("收纳尚未启动。");
   var error=shelf.RemoveSource(a.Get("category"),a.Get("id"));return error!=null?CommandResult.Fail(error):CommandResult.Success("已移除来源。");
  });
  commands.Register("shelf.section.add","shelf.section.add "+CategoryUsage+" title=<小标题>","新建小标题分区",delegate(CommandArgs a){
   if(!shelf.Started)return CommandResult.Fail("收纳尚未启动。");
   ShelfSection s;var error=shelf.AddSection(a.Get("category"),a.Get("title"),out s);
   return error!=null?CommandResult.Fail(error):CommandResult.Success("已新建分区："+s.Title,new Dictionary<string,object>{{"id",s.Id}});
  });
  commands.Register("shelf.section.set","shelf.section.set "+CategoryUsage+" id=<分区> title=<小标题>","重命名小标题分区",delegate(CommandArgs a){
   if(!shelf.Started)return CommandResult.Fail("收纳尚未启动。");
   var error=shelf.RenameSection(a.Get("category"),a.Get("id"),a.Get("title"));return error!=null?CommandResult.Fail(error):CommandResult.Success("已重命名分区。");
  });
  commands.Register("shelf.section.remove","shelf.section.remove "+CategoryUsage+" id=<分区>","删除小标题分区（里面的项目回到原来的来源，文件不动）",delegate(CommandArgs a){
   if(!shelf.Started)return CommandResult.Fail("收纳尚未启动。");
   var error=shelf.RemoveSection(a.Get("category"),a.Get("id"));return error!=null?CommandResult.Fail(error):CommandResult.Success("已删除分区。");
  });
  commands.Register("shelf.item.add","shelf.item.add "+CategoryUsage+" path=<路径> [section=<分区>]","手动添加项目，或把它放进某个小标题分区（不移动文件）",delegate(CommandArgs a){
   if(!shelf.Started)return CommandResult.Fail("收纳尚未启动。");
   var error=shelf.AddItem(a.Get("category"),a.Get("path"),a.Get("section"));return error!=null?CommandResult.Fail(error):CommandResult.Success("已添加。");
  });
  commands.Register("shelf.item.remove","shelf.item.remove "+CategoryUsage+" path=<路径>","把手动添加的项目移出（文件不动）",delegate(CommandArgs a){
   if(!shelf.Started)return CommandResult.Fail("收纳尚未启动。");
   var error=shelf.RemoveItem(a.Get("category"),a.Get("path"));return error!=null?CommandResult.Fail(error):CommandResult.Success("已移出。");
  });
 }
}
}
