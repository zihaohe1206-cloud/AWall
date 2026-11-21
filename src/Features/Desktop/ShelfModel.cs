using System;
using System.IO;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace AWall {
// 收纳 (shelf, roadmap 7.1 in docs/tasks/desktop.md): the desktop and folders the user adds, sorted into
// 软件 / 媒体 / 文件 for the launcher panel, the dock and cards. A view only, like fences: nothing is moved.
//   apps  - shortcuts / programs / shell icons on the desktop, plus items added by hand (no other sources)
//   media - pictures and videos, one group per source (桌面, then added folders)
//   files - folders and every other file, one group per source
// Each category can also have user sections (小标题分区) holding items by path. An item in a section is
// taken out of its source group, the way a free fence takes items from rule fences.
public sealed class ShelfSource {public string Id,Folder,Title;}
public sealed class ShelfSection {public string Id,Title;public List<string> Items=new List<string>();}
public sealed class ShelfCategory {
 public string Id,Title;
 public List<ShelfSource> Sources=new List<ShelfSource>();
 public List<ShelfSection> Sections=new List<ShelfSection>();
 public List<string> Added=new List<string>(); // added by hand, outside any section
 public bool AllowsSources {get {return Id!="apps";}}
 public ShelfSource FindSource(string id){return Sources.FirstOrDefault(x=>String.Equals(x.Id,id,StringComparison.OrdinalIgnoreCase));}
 public ShelfSection FindSection(string id){return Sections.FirstOrDefault(x=>String.Equals(x.Id,id,StringComparison.OrdinalIgnoreCase));}
}
// One 小标题 in the panel. Kind: section | added | desktop | source.
public sealed class ShelfGroup {
 public string Id,Title,Kind,Folder;
 public List<DesktopEntry> Entries=new List<DesktopEntry>();
}

public sealed class ShelfStore {
 public static readonly string[] CategoryIds={"apps","media","files"};
 public static readonly string[] AppExtensions={".lnk",".url",".exe",".appref-ms"};
 public static readonly string[] MediaExtensions={".jpg",".jpeg",".png",".gif",".bmp",".webp",".heic",".svg",".tif",".tiff",".mp4",".mkv",".mov",".avi",".webm",".wmv",".m4v"};
 public List<ShelfCategory> Categories=new List<ShelfCategory>();
 public List<string> Dock=new List<string>(); // pinned paths, in order
 public bool DockAutoHide;
 public string Path;

 public ShelfStore(){
  Categories.Add(new ShelfCategory(){Id="apps",Title="软件"});
  Categories.Add(new ShelfCategory(){Id="media",Title="媒体"});
  Categories.Add(new ShelfCategory(){Id="files",Title="文件"});
 }
 public ShelfCategory Find(string id){return Categories.FirstOrDefault(x=>String.Equals(x.Id,id,StringComparison.OrdinalIgnoreCase));}
 // Ids are unique across the store, so a card can name a section or source without its category.
 public string NewId(string prefix){
  var used=new HashSet<string>(Categories.SelectMany(c=>c.Sources.Select(s=>s.Id).Concat(c.Sections.Select(s=>s.Id))),StringComparer.OrdinalIgnoreCase);
  int n=1;while(used.Contains(prefix+n))n++;return prefix+n;
 }

 // Which category a desktop item belongs to.
 public static string CategoryOf(DesktopEntry e){
  if(e.IsVirtual)return "apps";
  if(e.IsFolder)return "files";
  if(AppExtensions.Contains(e.Extension,StringComparer.OrdinalIgnoreCase))return "apps";
  if(IsMedia(e))return "media";
  return "files";
 }
 public static bool IsMedia(DesktopEntry e){return !e.IsFolder&&!e.IsVirtual&&MediaExtensions.Contains(e.Extension,StringComparer.OrdinalIgnoreCase);}

 // The groups of one category, in display order: sections, 手动添加, 桌面, added sources.
 // listFolder reads a source folder; entryOf resolves a stored path (null when it is gone).
 public static List<ShelfGroup> Group(ShelfCategory c,IList<DesktopEntry> desktop,Func<string,IList<DesktopEntry>> listFolder,Func<string,DesktopEntry> entryOf){
  var groups=new List<ShelfGroup>();var taken=new HashSet<string>();
  Func<string,DesktopEntry> resolve=delegate(string path){var d=desktop.FirstOrDefault(x=>String.Equals(x.Path,path,StringComparison.OrdinalIgnoreCase));return d??entryOf(path);};
  foreach(var s in c.Sections){
   var g=new ShelfGroup(){Id=s.Id,Title=s.Title,Kind="section"};
   foreach(var path in s.Items){var e=resolve(path);if(e!=null&&taken.Add(e.Key))g.Entries.Add(e);}
   groups.Add(g);
  }
  var added=new ShelfGroup(){Id="added",Title="手动添加",Kind="added"};
  foreach(var path in c.Added){var e=resolve(path);if(e!=null&&taken.Add(e.Key))added.Entries.Add(e);}
  if(added.Entries.Count>0)groups.Add(added);
  var desk=new ShelfGroup(){Id="desktop",Title="桌面",Kind="desktop"};
  foreach(var e in desktop)if(CategoryOf(e)==c.Id&&taken.Add(e.Key))desk.Entries.Add(e);
  groups.Add(desk);
  if(c.AllowsSources)foreach(var s in c.Sources){
   var g=new ShelfGroup(){Id=s.Id,Title=s.Title,Kind="source",Folder=s.Folder};
   foreach(var e in listFolder(s.Folder))if((c.Id!="media"||IsMedia(e))&&taken.Add(e.Key))g.Entries.Add(e);
   groups.Add(g);
  }
  return groups;
 }

 // Every stored path that names the old one follows a rename.
 public bool Renamed(string from,string to){
  bool dirty=false;
  Func<List<string>,bool> fix=delegate(List<string> list){bool any=false;for(int i=0;i<list.Count;i++)if(String.Equals(list[i],from,StringComparison.OrdinalIgnoreCase)){list[i]=to;any=true;}return any;};
  foreach(var c in Categories){if(fix(c.Added))dirty=true;foreach(var s in c.Sections)if(fix(s.Items))dirty=true;}
  if(fix(Dock))dirty=true;
  return dirty;
 }

 public static ShelfStore Load(string path){
  var store=new ShelfStore(){Path=path};
  try{
   if(!File.Exists(path))return store;
   var j=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(path));
   if(j==null)return store;
   object v;store.Dock=Strings(j,"dock").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
   if(j.TryGetValue("dockAutoHide",out v)&&v is bool)store.DockAutoHide=(bool)v;
   var cats=j.TryGetValue("categories",out v)?v as Dictionary<string,object>:null;
   if(cats!=null)foreach(var c in store.Categories){
    var d=cats.TryGetValue(c.Id,out v)?v as Dictionary<string,object>:null;if(d==null)continue;
    c.Added=Strings(d,"added");
    foreach(var s in Maps(d,"sources")){var src=new ShelfSource(){Id=Str(s,"id"),Folder=Str(s,"folder"),Title=Str(s,"title")};if(!String.IsNullOrEmpty(src.Id)&&!String.IsNullOrEmpty(src.Folder)&&c.FindSource(src.Id)==null&&c.AllowsSources)c.Sources.Add(src);}
    foreach(var s in Maps(d,"sections")){var sec=new ShelfSection(){Id=Str(s,"id"),Title=Str(s,"title"),Items=Strings(s,"items")};if(!String.IsNullOrEmpty(sec.Id)&&c.FindSection(sec.Id)==null)c.Sections.Add(sec);}
   }
  }catch{}// A broken file starts empty; Save writes a fresh one.
  return store;
 }
 public void Save(){
  if(String.IsNullOrEmpty(Path))return;
  var cats=new Dictionary<string,object>();
  foreach(var c in Categories)cats[c.Id]=new Dictionary<string,object>{
   {"added",c.Added},
   {"sources",c.Sources.Select(s=>new Dictionary<string,object>{{"id",s.Id},{"folder",s.Folder},{"title",s.Title}}).ToList()},
   {"sections",c.Sections.Select(s=>new Dictionary<string,object>{{"id",s.Id},{"title",s.Title},{"items",s.Items}}).ToList()}};
  Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path));
  string temp=Path+".tmp";
  File.WriteAllText(temp,new JavaScriptSerializer().Serialize(new Dictionary<string,object>{{"version",1},{"categories",cats},{"dock",Dock},{"dockAutoHide",DockAutoHide}}));
  if(File.Exists(Path))File.Replace(temp,Path,null);else File.Move(temp,Path);
 }
 static string Str(Dictionary<string,object> d,string k){object v;return d.TryGetValue(k,out v)&&v!=null?Convert.ToString(v):null;}
 static List<string> Strings(Dictionary<string,object> d,string k){object v;var a=d.TryGetValue(k,out v)?v as ArrayList:null;return a==null?new List<string>():a.Cast<object>().Where(x=>x!=null).Select(x=>Convert.ToString(x)).ToList();}
 static IEnumerable<Dictionary<string,object>> Maps(Dictionary<string,object> d,string k){object v;var a=d.TryGetValue(k,out v)?v as ArrayList:null;return a==null?Enumerable.Empty<Dictionary<string,object>>():a.OfType<Dictionary<string,object>>();}
}
}
