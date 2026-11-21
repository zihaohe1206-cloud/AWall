using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Threading;

namespace AWall {
// 收纳 controller: loads shelf.json, keeps a cached listing of the desktop and of every source folder, and
// answers groups / search for the panel, the dock and cards. Folder listings are read lazily: a watcher
// only marks a listing stale, and nothing is re-read until someone asks (docs/ARCHITECTURE.md 开销原则).
public sealed class ShelfService {
 sealed class Listing {public List<DesktopEntry> Entries;public bool Stale=true;}
 const string DesktopKey="::desktop";
 public ShelfStore Store {get;private set;}
 public event Action Changed;
 public event Action<string> Status;
 // Tests replace the desktop with a scratch folder; everything else reads the real one.
 public Func<List<DesktopEntry>> DesktopProvider=ShellItems.ListDesktop;
 public Func<IList<string>> DesktopFolders=delegate{return new[]{ShellItems.UserDesktop,ShellItems.PublicDesktop};};
 public int Scans {get;private set;} // folder reads, for tests
 readonly Dispatcher dispatcher=Dispatcher.CurrentDispatcher;
 readonly Dictionary<string,Listing> listings=new Dictionary<string,Listing>(StringComparer.OrdinalIgnoreCase);
 readonly List<FileSystemWatcher> watchers=new List<FileSystemWatcher>();
 readonly DispatcherTimer changedTimer=new DispatcherTimer(){Interval=TimeSpan.FromMilliseconds(350)};
 bool started;

 public ShelfService(){changedTimer.Tick+=delegate{changedTimer.Stop();Raise();};}
 void Raise(){var h=Changed;if(h!=null)h();}
 void Say(string message){var h=Status;if(h!=null)h(message);}
 public bool Started {get {return started;}}

 public void Start(string storePath){
  if(started)return;started=true;
  Store=ShelfStore.Load(storePath);Rewatch();
 }
 public void Stop(){
  if(!started)return;started=false;changedTimer.Stop();
  foreach(var w in watchers)w.Dispose();watchers.Clear();listings.Clear();
 }
 void Save(){try{Store.Save();}catch(Exception e){Say("收纳设置保存失败："+e.Message);}}

 // ---- Listings
 void Rewatch(){
  foreach(var w in watchers)w.Dispose();watchers.Clear();
  var keep=new HashSet<string>(StringComparer.OrdinalIgnoreCase){DesktopKey};
  foreach(var dir in DesktopFolders())Watch(dir,DesktopKey);
  foreach(var s in Store.Categories.SelectMany(c=>c.Sources)){keep.Add(s.Folder);Watch(s.Folder,s.Folder);}
  foreach(var key in listings.Keys.ToList())if(!keep.Contains(key))listings.Remove(key);
 }
 void Watch(string dir,string key){
  if(String.IsNullOrEmpty(dir)||!Directory.Exists(dir))return;
  try{
   var w=new FileSystemWatcher(dir){IncludeSubdirectories=false,NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.Attributes};
   FileSystemEventHandler changed=delegate{dispatcher.BeginInvoke(new Action(delegate{MarkStale(key);}));};
   w.Created+=changed;w.Deleted+=changed;w.Changed+=changed;
   w.Renamed+=delegate(object s,RenamedEventArgs e){string from=e.OldFullPath,to=e.FullPath;dispatcher.BeginInvoke(new Action(delegate{if(started&&Store.Renamed(from,to))Save();MarkStale(key);}));};
   w.Error+=delegate{dispatcher.BeginInvoke(new Action(delegate{MarkStale(key);}));};
   w.EnableRaisingEvents=true;watchers.Add(w);
  }catch{}// An unreadable folder lists as empty.
 }
 void MarkStale(string key){
  if(!started)return;
  Listing l;if(listings.TryGetValue(key,out l))l.Stale=true;
  changedTimer.Stop();changedTimer.Start();
 }
 IList<DesktopEntry> Read(string key){
  Listing l;
  if(!listings.TryGetValue(key,out l)){l=new Listing();listings[key]=l;}
  if(l.Stale){l.Entries=key==DesktopKey?DesktopProvider():ShellItems.ListFolder(key);l.Stale=false;Scans++;}
  return l.Entries;
 }
 public IList<DesktopEntry> Desktop {get {return Read(DesktopKey);}}
 public void Refresh(){foreach(var l in listings.Values)l.Stale=true;Raise();}

 // ---- Queries
 public List<ShelfGroup> Groups(string category){
  var c=Store.Find(category);if(c==null)return new List<ShelfGroup>();
  return ShelfStore.Group(c,Desktop,Read,ShellItems.Entry);
 }
 public sealed class Hit {public string Category,Group,GroupTitle;public DesktopEntry Entry;}
 // Name contains the query (case-insensitive); names that start with it come first. Each item once per category.
 public List<Hit> Search(string query,int limit){
  var hits=new List<Hit>();query=(query??"").Trim();if(query.Length==0)return hits;
  foreach(var c in Store.Categories){
   var seen=new HashSet<string>();
   foreach(var g in Groups(c.Id))foreach(var e in g.Entries){
    if(!seen.Add(e.Key))continue;
    if(e.Name.IndexOf(query,StringComparison.CurrentCultureIgnoreCase)>=0||Path.GetFileName(e.Path).IndexOf(query,StringComparison.CurrentCultureIgnoreCase)>=0)
     hits.Add(new Hit(){Category=c.Id,Group=g.Id,GroupTitle=g.Title,Entry=e});
   }
  }
  return hits.OrderBy(h=>h.Entry.Name.StartsWith(query,StringComparison.CurrentCultureIgnoreCase)?0:1).Take(limit>0?limit:int.MaxValue).ToList();
 }

 // ---- Dock
 public IList<DesktopEntry> DockEntries(){
  if(!started)return new List<DesktopEntry>();
  return Store.Dock.Select(ShellItems.Entry).Where(e=>e!=null).ToList();
 }
 public string PinDock(string path,int index){return StoreDock(path,index,false,false);}
 public string UnpinDock(string path){return StoreDock(path,-1,true,true);}
 public string MoveDock(string path,int index){return StoreDock(path,index,true,false);}
 string StoreDock(string path,int index,bool mustExist,bool remove){
  if(!started)return "收纳尚未启动。";
  if(String.IsNullOrWhiteSpace(path))return "缺少路径。";
  if(!path.StartsWith("::"))try{path=Path.GetFullPath(path);}catch{return "路径无效："+path;}
  var dock=new List<string>(Store.Dock);
  int from=dock.FindIndex(x=>String.Equals(x,path,StringComparison.OrdinalIgnoreCase));
  if(from<0){
   if(mustExist)return "程序坞中没有这一项："+path;
   var entry=ShellItems.Entry(path);if(entry==null)return "找不到："+path;
   path=entry.Path;
  }
  if(from>=0){path=dock[from];dock.RemoveAt(from);}
  if(!remove)dock.Insert(index<0||index>dock.Count?dock.Count:index,path);
  var previous=Store.Dock;
  Store.Dock=dock;
  try{Store.Save();}
  catch(Exception e){Store.Dock=previous;return "程序坞保存失败："+e.Message;}
  Raise();return null;
 }
 public void SetDockAutoHide(bool on){
  if(!started||Store.DockAutoHide==on)return;
  Store.DockAutoHide=on;
  try{Store.Save();}
  catch(Exception e){Store.DockAutoHide=!on;Say("程序坞设置保存失败："+e.Message);return;}
  Raise();
 }

 // ---- Editing. Each returns null on success, or a message saying why not.
 public string AddSource(string category,string folder,string title,out ShelfSource added){
  added=null;var c=Store.Find(category);
  if(c==null)return "没有这个类别："+category;
  if(!c.AllowsSources)return "“"+c.Title+"”只收桌面上的项目，可以用手动添加。";
  if(String.IsNullOrEmpty(folder)||!Directory.Exists(folder))return "文件夹不存在："+folder;
  string full=Path.GetFullPath(folder).TrimEnd('\\');if(full.EndsWith(":"))full+="\\";
  if(DesktopFolders().Any(d=>String.Equals(d.TrimEnd('\\'),full.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase)))return "桌面已经是默认来源。";
  if(c.Sources.Any(s=>String.Equals(s.Folder,full,StringComparison.OrdinalIgnoreCase)))return "已经添加过这个来源："+full;
  added=new ShelfSource(){Id=Store.NewId("src"),Folder=full,Title=String.IsNullOrWhiteSpace(title)?(Path.GetFileName(full.TrimEnd('\\'))??full):title.Trim()};
  if(String.IsNullOrEmpty(added.Title))added.Title=full;
  c.Sources.Add(added);Save();Rewatch();Raise();return null;
 }
 public string RemoveSource(string category,string id){
  var c=Store.Find(category);var s=c==null?null:c.FindSource(id);if(s==null)return "没有这个来源："+id;
  c.Sources.Remove(s);Save();Rewatch();Raise();return null;
 }
 public string AddSection(string category,string title,out ShelfSection added){
  added=null;var c=Store.Find(category);if(c==null)return "没有这个类别："+category;
  if(String.IsNullOrWhiteSpace(title))return "小标题不能为空。";
  added=new ShelfSection(){Id=Store.NewId("sec"),Title=title.Trim()};c.Sections.Add(added);Save();Raise();return null;
 }
 public string RemoveSection(string category,string id){
  var c=Store.Find(category);var s=c==null?null:c.FindSection(id);if(s==null)return "没有这个分区："+id;
  c.Sections.Remove(s);Save();Raise();return null;// its items go back to their source groups
 }
 public string RenameSection(string category,string id,string title){
  var c=Store.Find(category);var s=c==null?null:c.FindSection(id);if(s==null)return "没有这个分区："+id;
  if(String.IsNullOrWhiteSpace(title))return "小标题不能为空。";
  s.Title=title.Trim();Save();Raise();return null;
 }
 // Puts an item in a section, or in 手动添加 when section is empty. An item has one manual place per category.
 public string AddItem(string category,string path,string section){
  var c=Store.Find(category);if(c==null)return "没有这个类别："+category;
  var e=ShellItems.Entry(path);if(e==null)return "找不到："+path;
  ShelfSection target=null;
  if(!String.IsNullOrEmpty(section)){target=c.FindSection(section);if(target==null)return "没有这个分区："+section;}
  Unassign(c,e.Path);
  if(target!=null)target.Items.Add(e.Path);else c.Added.Add(e.Path);
  Save();Raise();return null;
 }
 // Takes an item out of its section / 手动添加 (the file stays where it is).
 public string RemoveItem(string category,string path){
  var c=Store.Find(category);if(c==null)return "没有这个类别："+category;
  if(String.IsNullOrEmpty(path))return "缺少路径。";
  if(!path.StartsWith("::"))try{path=Path.GetFullPath(path);}catch{}
  if(!Unassign(c,path))return "这一项不是手动加进来的："+path;
  Save();Raise();return null;
 }
 static bool Unassign(ShelfCategory c,string path){
  Predicate<string> same=x=>String.Equals(x,path,StringComparison.OrdinalIgnoreCase);
  int n=c.Added.RemoveAll(same);foreach(var s in c.Sections)n+=s.Items.RemoveAll(same);return n>0;
 }
}
}
