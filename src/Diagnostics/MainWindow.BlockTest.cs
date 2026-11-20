using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Forms = System.Windows.Forms;

namespace AWall {
// --test-blocks: decoration blocks (5.4) and edit mode (5.5) on private stores. Renders off-screen players and
// composites; shows the edit surfaces for a moment (no windows are minimized in the test); registers the
// Explorer menu entry and restores what was there before. Result: %LOCALAPPDATA%\AWall\block-test.json.
public partial class MainWindow {
 // Brightest pixels inside / colour outside a rectangle of a rendered PNG (device pixels).
 static Dictionary<string,object> Inspect(string png,System.Drawing.Rectangle block,System.Drawing.Point outside,out int bright,out System.Drawing.Color outer){
  using(var bmp=new System.Drawing.Bitmap(png)){
   bright=0;
   for(int y=block.Top;y<block.Bottom&&y<bmp.Height;y+=2)for(int x=block.Left;x<block.Right&&x<bmp.Width;x+=2){var c=bmp.GetPixel(x,y);if(c.R>200&&c.G>200&&c.B>200)bright++;}
   outer=bmp.GetPixel(Math.Min(outside.X,bmp.Width-1),Math.Min(outside.Y,bmp.Height-1));
   return new Dictionary<string,object>{{"size",bmp.Width+"x"+bmp.Height},{"brightInBlock",bright},{"outside",Hex(outer)}};
  }
 }
 async Task<Player> TestPlayer(Item item,Forms.Screen screen,int timeoutSeconds){
  var p=new Player(item,screen);p.Show();var b=screen.Bounds;
  Native.SetWindowPos(p.Handle,IntPtr.Zero,-32000,-32000,b.Width,b.Height,0x0004|0x0010|0x0020);
  var clock=System.Diagnostics.Stopwatch.StartNew();
  while(!p.Ready&&!p.Failed&&clock.Elapsed.TotalSeconds<timeoutSeconds)await Task.Delay(100);
  if(!p.Ready){string e=p.LastError;p.Close();throw new Exception("播放器没有就绪："+e);}
  return p;
 }

 async void TestBlocks(){
  var result=new Dictionary<string,object>();var steps=new List<object>();result["steps"]=steps;bool ok=true;
  Action<string,bool,object> step=delegate(string name,bool pass,object detail){steps.Add(new Dictionary<string,object>{{"name",name},{"pass",pass},{"detail",detail}});if(!pass)ok=false;};
  string dir=Path.Combine(data,"block-test");string store=Path.Combine(dir,"blocks.json"),fenceStore=Path.Combine(dir,"fences.json");
  var blk=new BlockService();var fs=new FenceService();DesktopEditor ed=null;string menuBefore=ExplorerMenu.Command;
  var opened=new List<Player>();
  try{
   wallpaper.StopTimers();
   if(Directory.Exists(dir))Directory.Delete(dir,true);Directory.CreateDirectory(dir);
   var screen=Forms.Screen.PrimaryScreen;var sb=screen.Bounds;

   // ---- Library and placements.
   blk.Load(store);
   var ids=blk.Library.Where(x=>x.BuiltIn).Select(x=>x.Manifest.Id).OrderBy(x=>x).ToList();
   step("library.built-in",ids.SequenceEqual(new[]{"calendar","clock","date","now-playing","recent-files","spectrum","system-status"})&&blk.LibraryErrors.Count==0,new{ids=String.Join(",",ids),errors=String.Join("；",blk.LibraryErrors)});
   string error;var clock=blk.Add("clock",screen.DeviceName,null,null,out error);
   var area=screen.WorkingArea;
   bool anchored=clock!=null&&sb.Left+clock.X+clock.Width<=area.Right&&sb.Left+clock.X+clock.Width>=area.Right-(int)(80*blk.Scale)&&sb.Top+clock.Y>=area.Top;
   step("place.anchor-top-right",anchored,clock==null?(object)error:new{x=clock.X,y=clock.Y,w=clock.Width,h=clock.Height});
   var bad=blk.Add("nope",screen.DeviceName,null,null,out error);
   step("place.unknown-block-refused",bad==null&&error!=null,error);
   var reload=new BlockService();reload.Load(store);var back=reload.Find(clock.Id);
   step("store.round-trip",back!=null&&back.X==clock.X&&back.Width==clock.Width&&back.Block=="clock",null);
   string json=blk.JsonFor(screen.DeviceName);
   step("overlay.json",json.Contains("https://blocks.awall.local/clock/index.html")&&json.Contains("\"key\":\""+clock.Id+"\""),json);
   step("refresh.realtime-every-minute",blk.RefreshSeconds(screen.DeviceName)==60&&blk.RefreshSeconds("\\\\.\\NOPE")==0,blk.RefreshSeconds(screen.DeviceName));

   // ---- Live: an HTML wallpaper page with the block drawn on top.
   Player.BlocksFor=delegate(Forms.Screen s){return blk.JsonFor(s.DeviceName);};
   string page=Path.Combine(dir,"bg.html");
   File.WriteAllText(page,"<!doctype html><html><head><meta charset='utf-8'><style>html,body{margin:0;height:100%;background:rgb(30,90,60)}</style></head><body></body></html>");
   var web=await TestPlayer(new Item(){Title="block-test",Type="web",File=page,Preview=""},screen,30);opened.Add(web);
   bool loaded=await web.Scene.BlocksReady(6000);await Task.Delay(800);
   string frames=await web.Scene.Eval("document.querySelectorAll('#__awall_blocks iframe').length");
   string livePng=Path.Combine(dir,"live.png");await web.Scene.SnapshotPng(livePng);
   var rect=new System.Drawing.Rectangle(clock.X,clock.Y,clock.Width,clock.Height);
   int bright;System.Drawing.Color outer;var info=Inspect(livePng,rect,new System.Drawing.Point(20,sb.Height-20),out bright,out outer);
   step("live.web-page-draws-block",loaded&&frames=="1"&&bright>50&&Near(outer,30,90,60),new{loaded=loaded,frames=frames,image=info});
   // Live move (edit mode drags do this) and removal.
   blk.Move(clock.Id,new System.Drawing.Rectangle(100,120,clock.Width,clock.Height),false);web.Scene.SetBlocks(blk.JsonFor(screen.DeviceName));await Task.Delay(300);
   string left=await web.Scene.Eval("document.querySelector('#__awall_blocks iframe').style.left");
   string expect="\""+(100/blk.Scale).ToString(System.Globalization.CultureInfo.InvariantCulture)+"px\"";
   step("live.move",left==expect,new{left=left,expected=expect});
   web.Scene.Pause(true);await Task.Delay(200);web.Scene.Pause(false);
   web.Scene.SetBlocks("[]");await Task.Delay(300);
   step("live.remove",await web.Scene.Eval("document.querySelectorAll('#__awall_blocks iframe').length")=="0",null);
   web.Close();opened.Remove(web);
   blk.Move(clock.Id,new System.Drawing.Rectangle(clock.X,clock.Y,clock.Width,clock.Height),true);

   // ---- Live: the built-in video page and a PKG scene from the library, if there are any.
   foreach(var type in new[]{"video","scene"}){
    var item=items.FirstOrDefault(x=>x.Type==type&&File.Exists(x.File));
    if(item==null){step("live."+type+"-page",true,"素材库里没有，跳过");continue;}
    try{
     var p=await TestPlayer(item,screen,50);opened.Add(p);
     bool ready=await p.Scene.BlocksReady(8000);
     string n=await p.Scene.Eval("document.querySelectorAll('#__awall_blocks iframe').length");
     step("live."+type+"-page",ready&&n=="1",new{item=item.Title,ready=ready,frames=n});
     p.Close();opened.Remove(p);
    }catch(Exception e){step("live."+type+"-page",false,e.Message);}
   }

   // ---- Static: an image composited with its blocks for Windows.
   string png=Path.Combine(dir,"plain.png");
   using(var bmp=new System.Drawing.Bitmap(sb.Width,sb.Height))using(var g=System.Drawing.Graphics.FromImage(bmp)){g.Clear(System.Drawing.Color.FromArgb(70,40,110));bmp.Save(png);}
   wallpaper.Blocks=blk;
   string composite=await wallpaper.RenderComposite(new Item(){Title="plain",Type="image",File=png,Preview=png},screen);
   info=Inspect(composite,new System.Drawing.Rectangle(clock.X,clock.Y,clock.Width,clock.Height),new System.Drawing.Point(20,sb.Height-20),out bright,out outer);
   step("static.composite",bright>50&&Near(outer,70,40,110),info);
   wallpaper.Blocks=null;Player.BlocksFor=delegate(Forms.Screen s){return blk.JsonFor(s.DeviceName);};

   // ---- Edit mode.
   string folder=Path.Combine(dir,"fence-folder");Directory.CreateDirectory(folder);File.WriteAllText(Path.Combine(folder,"a.txt"),"a");
   fs.Start(fenceStore);var fence=fs.AddFolder(folder,"测试分区",screen.DeviceName);
   await WaitFor(delegate{var v=fs.View(fence.Id);return v!=null&&DesktopHost.IsAboveIcons(v.Window.Handle);},3000);
   ed=new DesktopEditor(fs,blk);ed.Enter(false);await Task.Delay(500);
   step("edit.surfaces",ed.Active&&ed.SurfaceCount==Forms.Screen.AllScreens.Length&&ed.ItemCount==2,new{surfaces=ed.SurfaceCount,items=ed.ItemCount});
   int wideTo=clock.Width+40;
   var to=new System.Drawing.Rectangle(sb.Left+300,sb.Top+200,clock.Width+40,clock.Height);
   bool movedBlock=ed.MoveItem("block",clock.Id,to);var pb=blk.Find(clock.Id);
   step("edit.move-block",movedBlock&&pb.X==300&&pb.Y==200&&pb.Width==wideTo&&new BlockService().Let(x=>{x.Load(store);return x.Find(clock.Id).X==300;}),new{x=pb.X,y=pb.Y,w=pb.Width});
   var fv=fs.View(fence.Id);var ft=new System.Drawing.Rectangle(sb.Left+60,sb.Top+Math.Max(80,area.Top-sb.Top+20),fv.Window.Bounds.Width,fv.Window.Bounds.Height);
   bool movedFence=ed.MoveItem("fence",fence.Id,ft);await Task.Delay(200);
   step("edit.move-fence",movedFence&&fv.Window.Bounds.Left==ft.Left&&fence.X==ft.Left-sb.Left,new{bounds=fv.Window.Bounds.ToString(),configX=fence.X});
   var added=blk.Add("date",screen.DeviceName,null,null,out error);await Task.Delay(300);
   step("edit.rebuild-on-change",ed.ItemCount==3,ed.ItemCount);
   ed.Exit();
   step("edit.exit",!ed.Active&&ed.SurfaceCount==0,null);
   fs.Stop();

   // ---- Explorer menu entry.
   string exe=System.Reflection.Assembly.GetExecutingAssembly().Location;
   ExplorerMenu.Register(exe);string cmd=ExplorerMenu.Command;
   ExplorerMenu.Unregister();bool gone=!ExplorerMenu.Registered;
   step("explorer-menu.register-unregister",cmd==ExplorerMenu.CommandFor(exe)&&gone,cmd);
  }catch(Exception e){ok=false;result["error"]=e.ToString();}
  finally{
   foreach(var p in opened)try{p.Close();}catch{}
   if(ed!=null)try{ed.Exit();}catch{}
   try{fs.Stop();}catch{}
   Player.BlocksFor=null;wallpaper.Blocks=null;
   // Put back the Explorer menu entry exactly as it was.
   try{
    if(menuBefore==null)ExplorerMenu.Unregister();
    else{int a=menuBefore.IndexOf('"'),b=menuBefore.IndexOf('"',a+1);if(a>=0&&b>a)ExplorerMenu.Register(menuBefore.Substring(a+1,b-a-1));}
   }catch{}
   result["explorerMenuAfter"]=ExplorerMenu.Command;
   try{Directory.Delete(dir,true);}catch{}
   try{var compose=Path.Combine(data,"compose-test");if(Directory.Exists(compose))Directory.Delete(compose,true);var snaps=Path.Combine(data,"snapshots-test");if(Directory.Exists(snaps))Directory.Delete(snaps,true);}catch{}
  }
  result["success"]=ok;
  File.WriteAllText(Path.Combine(data,"block-test.json"),new JavaScriptSerializer().Serialize(result));
  await Task.Delay(500);Exit();
 }
}
static class TestExtensions {public static TResult Let<T,TResult>(this T value,Func<T,TResult> f){return f(value);}}
}
