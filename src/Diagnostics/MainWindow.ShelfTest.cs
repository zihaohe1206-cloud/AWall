using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AWall {
// --test-shelf: 收纳 model (roadmap 7.1) on a private store, with a scratch folder standing in for the desktop.
// The last step reads the real desktop (never changes it). Result: %LOCALAPPDATA%\AWall\shelf-test.json.
public partial class MainWindow {
 async void TestShelf(){
  var result=new Dictionary<string,object>();var steps=new List<object>();result["steps"]=steps;bool ok=true;
  Action<string,bool,object> step=delegate(string name,bool pass,object detail){steps.Add(new Dictionary<string,object>{{"name",name},{"pass",pass},{"detail",detail}});if(!pass)ok=false;};
  string root=Path.Combine(data,"shelf-test"),desk=Path.Combine(root,"桌面"),downloads=Path.Combine(root,"下载"),store=Path.Combine(root,"shelf.json");
  var svc=new ShelfService();ShelfService real=null;
  Func<ShelfService,string,string,string> names=delegate(ShelfService s,string cat,string group){var g=s.Groups(cat).FirstOrDefault(x=>x.Id==group);return g==null?"<none>":String.Join(",",g.Entries.Select(x=>Path.GetFileName(x.Path)));};
  try{
   wallpaper.StopTimers();
   // ---- Sorting (no files).
   Func<string,bool,DesktopEntry> entry=delegate(string name,bool isFolder){return new DesktopEntry(){Path=@"C:\Desk\"+name,Name=name,Extension=isFolder?"":Path.GetExtension(name).ToLowerInvariant(),IsFolder=isFolder};};
   var fake=new List<DesktopEntry>{entry("微信.lnk",false),entry("站点.url",false),entry("a.png",false),entry("b.MP4",false),entry("c.mp3",false),entry("报告.docx",false),entry("工程",true),new DesktopEntry(){Path="::{645FF040-5081-101B-9F08-00AA002F954E}",Name="回收站",IsVirtual=true,Extension=""}};
   var cats=fake.GroupBy(ShelfStore.CategoryOf).ToDictionary(g=>g.Key,g=>String.Join(",",g.Select(x=>x.Name)));
   step("model.category-of",cats["apps"]=="微信.lnk,站点.url,回收站"&&cats["media"]=="a.png,b.MP4"&&cats["files"]=="c.mp3,报告.docx,工程",cats);
   var model=new ShelfStore();var files=model.Find("files");var media=model.Find("media");
   files.Sections.Add(new ShelfSection(){Id="sec1",Title="常用",Items=new List<string>{@"C:\Desk\报告.docx",@"C:\Gone\missing.txt"}});
   media.Sources.Add(new ShelfSource(){Id="src1",Folder=@"C:\Dl",Title="下载"});
   Func<string,IList<DesktopEntry>> dl=delegate(string f){return f==@"C:\Dl"?new List<DesktopEntry>{new DesktopEntry(){Path=@"C:\Dl\x.jpg",Name="x.jpg",Extension=".jpg"},new DesktopEntry(){Path=@"C:\Dl\y.txt",Name="y.txt",Extension=".txt"},new DesktopEntry(){Path=@"C:\Desk\a.png",Name="a.png",Extension=".png"}}:new List<DesktopEntry>();};
   Func<string,DesktopEntry> none=delegate(string p){return null;};
   var fg=ShelfStore.Group(files,fake,dl,none);var mg=ShelfStore.Group(media,fake,dl,none);
   Func<List<ShelfGroup>,string> shape=delegate(List<ShelfGroup> gs){return String.Join(" | ",gs.Select(g=>g.Title+":"+String.Join(",",g.Entries.Select(x=>x.Name))));};
   step("model.section-takes-item",shape(fg)=="常用:报告.docx | 桌面:c.mp3,工程",shape(fg));
   step("model.media-by-source",shape(mg)=="桌面:a.png,b.MP4 | 下载:x.jpg",shape(mg));// y.txt is not media; a.png is already under 桌面

   // ---- A live service on scratch folders.
   if(Directory.Exists(root))Directory.Delete(root,true);
   Directory.CreateDirectory(desk);Directory.CreateDirectory(downloads);Directory.CreateDirectory(Path.Combine(desk,"工程"));
   File.WriteAllText(Path.Combine(desk,"站点.url"),"[InternetShortcut]\r\nURL=https://example.com/\r\n");
   foreach(var n in new[]{"照片.png","clip.mp4","报告.docx"})File.WriteAllText(Path.Combine(desk,n),"x");
   foreach(var n in new[]{"b.jpg","c.txt","d.mp4"})File.WriteAllText(Path.Combine(downloads,n),"x");
   svc.DesktopProvider=delegate{return ShellItems.ListFolder(desk);};svc.DesktopFolders=delegate{return new[]{desk};};
   svc.Start(store);
   step("live.desktop-groups",names(svc,"apps","desktop")=="站点.url"&&names(svc,"media","desktop")=="clip.mp4,照片.png"&&names(svc,"files","desktop")=="工程,报告.docx",
    new{apps=names(svc,"apps","desktop"),media=names(svc,"media","desktop"),files=names(svc,"files","desktop")});
   ShelfSource src;string e1=svc.AddSource("apps",downloads,null,out src);
   step("live.apps-desktop-only",e1!=null&&src==null,e1);
   string e2=svc.AddSource("media",downloads,null,out src);string srcId=src==null?null:src.Id;
   step("live.media-source",e2==null&&src.Title=="下载"&&names(svc,"media",srcId)=="b.jpg,d.mp4",new{error=e2,items=srcId==null?null:names(svc,"media",srcId)});
   ShelfSource dup;step("live.source-duplicate-rejected",svc.AddSource("media",downloads,null,out dup)!=null&&svc.AddSource("media",desk,null,out dup)!=null,null);
   ShelfSection sec;string e3=svc.AddSection("files","常用",out sec);
   string e4=svc.AddItem("files",Path.Combine(desk,"报告.docx"),sec.Id);
   step("live.section-item",e3==null&&e4==null&&names(svc,"files",sec.Id)=="报告.docx"&&names(svc,"files","desktop")=="工程",new{section=names(svc,"files",sec.Id),desktop=names(svc,"files","desktop")});
   string e5=svc.AddItem("apps",Path.Combine(downloads,"c.txt"),null);
   step("live.added-by-hand",e5==null&&names(svc,"apps","added")=="c.txt",names(svc,"apps","added"));
   var hits=svc.Search("报告",10);
   step("live.search",hits.Count==1&&hits[0].Category=="files"&&hits[0].Group==sec.Id,hits.Select(h=>h.Category+"/"+h.GroupTitle+"/"+h.Entry.Name).ToList());

   // Watchers only mark listings stale; nothing is read again until asked.
   int changes=0;svc.Changed+=delegate{changes++;};
   int scans=svc.Scans;File.WriteAllText(Path.Combine(downloads,"新.png"),"x");
   bool notified=await WaitFor(delegate{return changes>0;},3000);int scansAfterEvent=svc.Scans;
   step("live.watch-lazy",notified&&scansAfterEvent==scans&&names(svc,"media",srcId)=="b.jpg,d.mp4,新.png"&&svc.Scans==scans+1,new{notified=notified,scansBefore=scans,scansAfterEvent=scansAfterEvent,scansAfterRead=svc.Scans});
   string error;bool renamed=ShellItems.Rename(Path.Combine(desk,"报告.docx"),"总结.docx",out error);
   step("live.rename-follows",renamed&&await WaitFor(delegate{return names(svc,"files",sec.Id)=="总结.docx";},3000),new{error=error,section=names(svc,"files",sec.Id)});
   var reloaded=ShelfStore.Load(store);var rf=reloaded.Find("files");
   step("store.round-trip",rf.Sections.Count==1&&rf.Sections[0].Title=="常用"&&rf.Sections[0].Items.Single().EndsWith("总结.docx")&&reloaded.Find("media").Sources.Single().Folder==downloads&&reloaded.Find("apps").Added.Count==1,File.ReadAllText(store));
   string e6=svc.RemoveSection("files",sec.Id);
   step("live.section-removed-items-return",e6==null&&names(svc,"files","desktop")=="工程,总结.docx",names(svc,"files","desktop"));
   string e7=svc.RemoveItem("apps",Path.Combine(downloads,"c.txt"));string e8=svc.RemoveSource("media",srcId);
   step("live.remove",e7==null&&e8==null&&names(svc,"apps","added")=="<none>"&&svc.Groups("media").Count==1,null);
   step("files.untouched",Directory.GetFileSystemEntries(desk).Length==5&&Directory.GetFileSystemEntries(downloads).Length==4,new{desk=Directory.GetFileSystemEntries(desk).Length,downloads=Directory.GetFileSystemEntries(downloads).Length});

   // ---- Real desktop, read only: every item lands in exactly one category.
   real=new ShelfService();real.Start(Path.Combine(root,"real.json"));
   int total=ShellItems.ListDesktop().Count;int inShelf=ShelfStore.CategoryIds.Sum(c=>real.Groups(c).Sum(g=>g.Entries.Count));
   step("real.desktop-covered",total==inShelf,new{desktop=total,shelf=inShelf,apps=real.Groups("apps").Sum(g=>g.Entries.Count),media=real.Groups("media").Sum(g=>g.Entries.Count),files=real.Groups("files").Sum(g=>g.Entries.Count)});
   var t0=DateTime.UtcNow;real.Refresh();real.Search("a",50);result["realSearchMs"]=(int)(DateTime.UtcNow-t0).TotalMilliseconds;
  }catch(Exception e){ok=false;result["error"]=e.ToString();}
  finally{
   try{svc.Stop();}catch{}try{if(real!=null)real.Stop();}catch{}
   try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}
  }
  result["success"]=ok;
  File.WriteAllText(Path.Combine(data,"shelf-test.json"),new JavaScriptSerializer().Serialize(result));
  await Task.Delay(300);Exit();
 }
}
}
