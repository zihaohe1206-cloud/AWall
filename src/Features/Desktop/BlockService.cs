using System;
using System.IO;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using Forms = System.Windows.Forms;

namespace AWall {
// A decoration block placed on a display (BelowIcons layer). Pixels relative to the display's top-left.
public sealed class BlockPlacement {
 public string Id,Block,Display,Folder;
 public int X,Y,Width,Height;
}
// A block package from bin\blocks (built in) or library\blocks (user / AI made).
public sealed class LibraryBlock {
 public BlockManifest Manifest;public bool BuiltIn;public string FolderName;
 public string Url {get {return "https://"+(BuiltIn?BlockFolders.BuiltInHost:BlockFolders.UserHost)+"/"+Uri.EscapeDataString(FolderName)+"/"+String.Join("/",Manifest.Entry.Replace('\\','/').Split('/').Select(Uri.EscapeDataString));}}
}

// Decoration blocks (roadmap 5.4). They are not windows: WallpaperService draws them inside each display's
// wallpaper page (scene/blocks-overlay.js), or composites them into the static / snapshot image.
// Stored in %LOCALAPPDATA%\AWall\blocks.json.
public sealed class BlockService {
 public string StorePath {get;private set;}
 public double Scale {get;private set;}
 readonly List<BlockPlacement> placements=new List<BlockPlacement>();
 readonly List<LibraryBlock> library=new List<LibraryBlock>();
 public List<string> LibraryErrors=new List<string>();
 // A committed change on a display (null = every display): pages update, static images are re-rendered.
 public event Action<string> Changed;
 // A live position change while dragging in edit mode: pages update, static images wait for the commit.
 public event Action<string> Previewed;

 public BlockService(){using(var g=System.Drawing.Graphics.FromHwnd(IntPtr.Zero))Scale=g.DpiX/96.0;}
 public IList<LibraryBlock> Library {get {return library;}}
 public IList<BlockPlacement> Placements {get {return placements;}}
 public IList<BlockPlacement> On(string display){return placements.Where(p=>String.Equals(p.Display,display,StringComparison.OrdinalIgnoreCase)).ToList();}
 public BlockPlacement Find(string id){return placements.FirstOrDefault(p=>String.Equals(p.Id,id,StringComparison.OrdinalIgnoreCase));}
 public LibraryBlock Block(string id){return library.FirstOrDefault(b=>String.Equals(b.Manifest.Id,id,StringComparison.OrdinalIgnoreCase));}

 public void Load(string path){
  StorePath=path;ScanLibrary();placements.Clear();
  try{
   if(!File.Exists(path))return;
   var j=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(path));object v;
   var list=j!=null&&j.TryGetValue("blocks",out v)?v as ArrayList:null;
   if(list!=null)foreach(var o in list){
    var d=o as Dictionary<string,object>;if(d==null)continue;
    var p=new BlockPlacement(){Folder=Str(d,"folder"),Id=Str(d,"id"),Block=Str(d,"block"),Display=Str(d,"display"),X=Int(d,"x"),Y=Int(d,"y"),Width=Int(d,"width"),Height=Int(d,"height")};
    if(String.IsNullOrEmpty(p.Id)||String.IsNullOrEmpty(p.Block)||Find(p.Id)!=null)continue;
    placements.Add(p);
   }
  }catch{}
 }
 void Save(){
  if(String.IsNullOrEmpty(StorePath))return;
  var list=placements.Select(p=>new Dictionary<string,object>{{"id",p.Id},{"block",p.Block},{"folder",p.Folder},{"display",p.Display},{"x",p.X},{"y",p.Y},{"width",p.Width},{"height",p.Height}}).ToList();
  DesktopJson.Write(StorePath,new Dictionary<string,object>{{"version",1},{"blocks",list}});
 }
 static string Str(Dictionary<string,object> d,string k){object v;return d.TryGetValue(k,out v)&&v!=null?Convert.ToString(v):null;}
 static int Int(Dictionary<string,object> d,string k){object v;try{return d.TryGetValue(k,out v)&&v!=null?Convert.ToInt32(v):0;}catch{return 0;}}

 // User blocks with the same id as a built-in one take its place.
 public void ScanLibrary(){
  library.Clear();LibraryErrors.Clear();
  foreach(var root in new[]{BlockFolders.User,BlockFolders.BuiltIn}){
   if(!Directory.Exists(root))continue;
   foreach(var dir in Directory.GetDirectories(root).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase)){
    if(!File.Exists(Path.Combine(dir,BlockManifest.FileName)))continue;
    string error;var m=BlockManifest.Load(dir,out error);
    if(m==null){LibraryErrors.Add(Path.GetFileName(dir)+"："+error);continue;}
    if(m.Layer!=DesktopLayer.BelowIcons){LibraryErrors.Add(m.Id+"：目前只支持 belowIcons 层的装饰块");continue;}
    if(m.Kind=="native"){LibraryErrors.Add(m.Id+"：native 块尚未支持");continue;}
    if(Block(m.Id)!=null)continue;
    library.Add(new LibraryBlock(){Manifest=m,BuiltIn=root==BlockFolders.BuiltIn,FolderName=Path.GetFileName(dir)});
   }
  }
 }
 public string NewId(){int n=1;while(Find("b"+n)!=null)n++;return "b"+n;}
 static Forms.Screen ScreenOf(string display){return String.IsNullOrEmpty(display)?Forms.Screen.PrimaryScreen:Forms.Screen.AllScreens.FirstOrDefault(s=>s.DeviceName==display);}

 // Default size from the manifest (CSS pixels, scaled to the display), placed by its anchor in the work area.
 public DataPermissions Permissions;
 public Func<LibraryBlock,BlockPlacement,bool> Authorize;
 public IEnumerable<string> AllowedChannels(LibraryBlock block,BlockPlacement placement){
  return block.Manifest.Data.Select(d=>DataPermissions.Channel(d,placement.Folder)).Where(c=>c!=null &&
   (!DataPermissions.Restricted(c) || (Permissions!=null && Permissions.Allows(block.Manifest.Folder,c))));
 }
 public void ReplacePlacements(IEnumerable<BlockPlacement> next){
  var copy=next.ToList();placements.Clear();placements.AddRange(copy);Save();Raise(null);
 }
 public BlockPlacement Add(string blockId,string display,int? x,int? y,out string error,string folder=null){
  error=null;var b=Block(blockId);if(b==null){error="块库里没有："+blockId;return null;}
  var screen=ScreenOf(display)??Forms.Screen.PrimaryScreen;var s=screen.Bounds;var a=screen.WorkingArea;
  int w=(int)Math.Round((b.Manifest.Width>0?b.Manifest.Width:320)*Scale),h=(int)Math.Round((b.Manifest.Height>0?b.Manifest.Height:180)*Scale);
  w=Math.Min(w,a.Width);h=Math.Min(h,a.Height);
  int m=(int)Math.Round(32*Scale),left=a.Left-s.Left,top=a.Top-s.Top,right=a.Right-s.Left,bottom=a.Bottom-s.Top;
  string anchor=b.Manifest.Anchor;
  int px=anchor.EndsWith("left")||anchor=="left"?left+m:anchor.EndsWith("right")||anchor=="right"?right-w-m:left+(right-left-w)/2;
  int py=anchor.StartsWith("top")?top+m:anchor.StartsWith("bottom")?bottom-h-m:top+(bottom-top-h)/2;
  // Same block already there: shift down so the copies do not stack exactly.
  int offset=On(screen.DeviceName).Count(q=>q.Block==b.Manifest.Id)*(int)Math.Round(24*Scale);
  var p=new BlockPlacement(){Id=NewId(),Block=b.Manifest.Id,Display=screen.DeviceName,X=x??px,Y=y??(anchor.StartsWith("bottom")?py-offset:py+offset),Width=w,Height=h};
  p.Folder=folder;
  if(Authorize!=null&&!Authorize(b,p)){error="已取消放置装饰块。";return null;}
  Clamp(p);placements.Add(p);Save();Raise(p.Display);return p;
 }
 public bool Remove(string id){var p=Find(id);if(p==null)return false;placements.Remove(p);Save();Raise(p.Display);return true;}
 // rect relative to the display. commit=false: live preview while dragging (not saved).
 public bool Move(string id,System.Drawing.Rectangle rect,bool commit){
  var p=Find(id);if(p==null)return false;
  p.X=rect.X;p.Y=rect.Y;p.Width=Math.Max((int)(40*Scale),rect.Width);p.Height=Math.Max((int)(30*Scale),rect.Height);Clamp(p);
  if(commit){Save();Raise(p.Display);}else{var h=Previewed;if(h!=null)h(p.Display);}
  return true;
 }
 void Clamp(BlockPlacement p){
  var screen=ScreenOf(p.Display);if(screen==null)return;var s=screen.Bounds;
  p.Width=Math.Min(p.Width,s.Width);p.Height=Math.Min(p.Height,s.Height);
  p.X=Math.Max(0,Math.Min(p.X,s.Width-p.Width));p.Y=Math.Max(0,Math.Min(p.Y,s.Height-p.Height));
 }
 void Raise(string display){var h=Changed;if(h!=null)h(display);}
 public void Reload(){ScanLibrary();Raise(null);}

 // What blocks-overlay.js gets for one display.
 public string JsonFor(string display){
  var list=new List<object>();
  foreach(var p in On(display)){var b=Block(p.Block);if(b==null)continue;
   list.Add(new Dictionary<string,object>{{"key",p.Id},{"src",b.Url+"#"+Uri.EscapeDataString(p.Id)},{"kind",b.Manifest.Kind},{"x",p.X},{"y",p.Y},{"w",p.Width},{"h",p.Height},{"data",AllowedChannels(b,p).ToArray()}});}
  return new JavaScriptSerializer().Serialize(list);
 }
 // Data channels (DataHub source names) the blocks on one display subscribe to.
 public HashSet<string> ChannelsFor(string display){
  var set=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  foreach(var p in On(display)){var b=Block(p.Block);if(b==null)continue;foreach(var d in AllowedChannels(b,p)){var s=DataHub.SourceOf(d);if(s!=null)set.Add(s);}}
  return set;
 }
 // How often a static display must be re-rendered for its blocks: 0 = once; realtime blocks every minute.
 public int RefreshSeconds(string display){
  int best=0;
  foreach(var p in On(display)){var b=Block(p.Block);if(b==null)continue;
   int s=b.Manifest.Present==PresentMode.Static?0:b.Manifest.Present==PresentMode.Realtime?PresentPolicy.MinSnapshotSeconds:Math.Max(PresentPolicy.MinSnapshotSeconds,b.Manifest.IntervalSeconds);
   if(s>0&&(best==0||s<best))best=s;}
  return best;
 }
 public string Title(BlockPlacement p){var b=Block(p.Block);return b==null?p.Block+"（缺失）":b.Manifest.Name;}
}
}
