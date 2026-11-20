using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Forms = System.Windows.Forms;

namespace AWall {
// --test-data: data channels (roadmap 6.1). The hub's demand / de-duplication rules, the time / idle / theme
// sources, delivery into a block iframe and an HTML wallpaper page (pixels of an off-screen player), pushes,
// re-delivery after navigation, static composites, and sampling stopping while the desktop is hidden.
// Uses a temporary user block (library\blocks\__awall-data-test, removed afterwards).
// Result: %LOCALAPPDATA%\AWall\data-test.json.
public partial class MainWindow {
 sealed class CountingSource : DataSource {
  public int Starts,Stops;public object Value="a";
  public override string Name {get {return "fake";}}
  public override object Read(string display){return Value;}
  public override void Start(){Starts++;}
  public override void Stop(){Stops++;}
  public void Push(object v){Value=v;Raise(null,v);}
 }
 static System.Drawing.Color ParseHex(string hex){int n=Convert.ToInt32(hex.TrimStart('#'),16);return System.Drawing.Color.FromArgb((n>>16)&255,(n>>8)&255,n&255);}
 static System.Drawing.Color PixelAt(string png,int x,int y){using(var bmp=new System.Drawing.Bitmap(png))return bmp.GetPixel(Math.Min(x,bmp.Width-1),Math.Min(y,bmp.Height-1));}
 static bool Near(System.Drawing.Color a,System.Drawing.Color b){return Near(a,b.R,b.G,b.B);}

 async void TestData(){
  var result=new Dictionary<string,object>();var steps=new List<object>();result["steps"]=steps;bool ok=true;
  Action<string,bool,object> step=delegate(string name,bool pass,object detail){steps.Add(new Dictionary<string,object>{{"name",name},{"pass",pass},{"detail",detail}});if(!pass)ok=false;};
  string dir=Path.Combine(data,"data-test"),blockDir=Path.Combine(BlockFolders.User,"__awall-data-test");
  var opened=new List<Player>();var h=new DataHub();var blk=new BlockService();
  try{
   wallpaper.StopTimers();
   if(Directory.Exists(dir))Directory.Delete(dir,true);Directory.CreateDirectory(dir);
   var screen=Forms.Screen.PrimaryScreen;var sb=screen.Bounds;

   // ---- Hub rules.
   step("hub.source-of",DataHub.SourceOf("sys.cpu")=="sys"&&DataHub.SourceOf(" Theme ")=="theme"&&DataHub.SourceOf("folder:C:\\a.b")=="folder:C:\\a.b"&&DataHub.SourceOf("")==null,null);
   var fake=new CountingSource();h.Register(fake);
   h.SetDemand(new[]{"fake.x"});h.SetDemand(new[]{"fake","fake.y","nope"});
   bool once=fake.Starts==1&&h.IsActive("fake")&&!h.IsActive("nope");
   h.SetDemand(new string[0]);
   step("hub.demand-start-stop",once&&fake.Stops==1&&!h.IsActive("fake"),new{starts=fake.Starts,stops=fake.Stops});
   int published=0;h.Published+=delegate{published++;};
   fake.Push("b");fake.Push("b");fake.Push("c");
   step("hub.publish-only-changes",published==2&&h.PublishCount("fake")==2,published);

   // ---- Sources.
   var time=new TimeSource();var idle=new IdleSource();var theme=new ThemeSource();
   h.Register(time);h.Register(idle);h.Register(theme);
   var tv=(Dictionary<string,object>)time.Read(null);
   step("time.read",(string)tv["zone"]==TimeZoneInfo.Local.Id&&(int)tv["offset"]==(int)TimeZoneInfo.Local.GetUtcOffset(DateTime.Now).TotalMinutes,tv);
   var iv=(Dictionary<string,object>)idle.Read(null);
   step("idle.read",(int)iv["idle"]>=0&&(int)iv["idle"]<=Environment.TickCount/1000+1&&iv.ContainsKey("away"),iv);
   var wp=WebPresent.Parse("<head><meta name=\"awall-data\" content=\"theme, idle; folder:C:\\a b\"><meta name='awall-present' content='interval=120'></head>");
   step("web-present.meta",wp.Data.SequenceEqual(new[]{"theme","idle","folder:C:\\a b"})&&wp.Mode==PresentMode.Interval,String.Join(" | ",wp.Data));

   // ---- A user block that paints itself in the theme accent, and an HTML wallpaper that paints its background.
   Directory.CreateDirectory(blockDir);
   File.WriteAllText(Path.Combine(blockDir,"awall.json"),"{\"id\":\"__awall-data-test\",\"name\":\"data test\",\"kind\":\"web\",\"present\":\"realtime\",\"fps\":1,\"size\":{\"width\":200,\"height\":120},\"anchor\":\"top-left\",\"data\":[\"theme\",\"idle.seconds\"]}");
   File.WriteAllText(Path.Combine(blockDir,"index.html"),"<!doctype html><html><head><meta charset='utf-8'><style>html,body{margin:0;height:100%;background:#000}</style></head><body><script>"
    +"if(window.awall){awall.on('theme',function(t){document.body.style.background=t.accent;});awall.on('idle',function(v){document.title=String(v.idle);});}</script></body></html>");
   blk.Load(Path.Combine(dir,"blocks.json"));
   string error;var placed=blk.Add("__awall-data-test",screen.DeviceName,400,300,out error);
   if(placed==null)throw new Exception("测试块放置失败："+error);
   step("block.channels",blk.ChannelsFor(screen.DeviceName).SetEquals(new[]{"theme","idle"}),String.Join(",",blk.ChannelsFor(screen.DeviceName)));
   var pal1=FencePalette.From(System.Windows.Media.Color.FromRgb(20,40,160),System.Windows.Media.Color.FromRgb(230,60,200));
   var pal2=FencePalette.From(System.Windows.Media.Color.FromRgb(150,90,20),System.Windows.Media.Color.FromRgb(40,200,90));
   theme.Set(screen.DeviceName,pal1);
   var v1=ThemeSource.Value(pal1);var v2=ThemeSource.Value(pal2);
   wallpaper.Blocks=blk;wallpaper.Data=h;

   string page=Path.Combine(dir,"bg.html");
   File.WriteAllText(page,"<!doctype html><html><head><meta charset='utf-8'><meta name='awall-data' content='theme'><style>html,body{margin:0;height:100%;background:rgb(30,90,60)}</style></head><body><script>"
    +"awall.on('theme',function(t){document.body.style.background=t.back;});</script></body></html>");
   var pageItem=new Item(){Title="data-test",Type="web",File=page,Preview=""};
   step("wallpaper.channels",wallpaper.ChannelsFor(screen.DeviceName,pageItem).SetEquals(new[]{"theme","idle"}),null);
   var web=await TestPlayer(pageItem,screen,30);opened.Add(web);
   bool loaded=await web.Scene.BlocksReady(6000);await Task.Delay(800);
   string png=Path.Combine(dir,"live.png");await web.Scene.SnapshotPng(png);
   var inBlock=PixelAt(png,placed.X+placed.Width/2,placed.Y+placed.Height/2);var outside=PixelAt(png,20,sb.Height-20);
   step("live.block-gets-theme",loaded&&Near(inBlock,ParseHex((string)v1["accent"])),new{pixel=Hex(inBlock),expected=v1["accent"]});
   step("live.wallpaper-gets-theme",Near(outside,ParseHex((string)v1["back"])),new{pixel=Hex(outside),expected=v1["back"]});

   // ---- Pushes go through WallpaperService (the test player stands in for a live display).
   wallpaper.Players.Add(web);
   theme.Set(screen.DeviceName,pal2);await Task.Delay(600);
   await web.Scene.SnapshotPng(png);inBlock=PixelAt(png,placed.X+placed.Width/2,placed.Y+placed.Height/2);outside=PixelAt(png,20,sb.Height-20);
   step("live.push-change",Near(inBlock,ParseHex((string)v2["accent"]))&&Near(outside,ParseHex((string)v2["back"])),new{block=Hex(inBlock),page=Hex(outside),expected=v2["accent"]+" / "+v2["back"]});

   // ---- Demand: visible -> idle runs and reaches the block; hidden -> every source stops, nothing is pushed.
   wallpaper.TestDemand(false);await Task.Delay(2500);
   string delivered=await web.Scene.Eval("JSON.stringify(window.__awallDataDelivered())");
   bool idleOn=h.IsActive("idle")&&!h.IsActive("time")&&h.IsActive("theme");
   int idlePushes=h.PublishCount("idle");
   step("demand.visible",idleOn&&idlePushes>=1&&delivered.Contains(placed.Id),new{active=String.Join(",",h.Active),idlePushes=idlePushes,delivered=delivered});
   var visiblePerf=await PerfProbe.Measure(5);
   wallpaper.TestDemand(true);int before=h.PublishCount("idle");
   var hiddenPerf=await PerfProbe.Measure(5);
   step("demand.hidden-stops-sources",!h.Active.Any()&&h.PublishCount("idle")==before,new{active=String.Join(",",h.Active),visibleCpu=visiblePerf["cpuPercent"],hiddenCpu=hiddenPerf["cpuPercent"]});
   result["perfVisible"]=visiblePerf;result["perfHidden"]=hiddenPerf;
   wallpaper.TestDemand(false);

   // ---- After a reload the page gets the latest values again (ScenePlayer re-sends on navigation).
   await web.Scene.Eval("location.reload()");await Task.Delay(1500);
   loaded=await web.Scene.BlocksReady(6000);await Task.Delay(800);
   await web.Scene.SnapshotPng(png);inBlock=PixelAt(png,placed.X+placed.Width/2,placed.Y+placed.Height/2);outside=PixelAt(png,20,sb.Height-20);
   step("live.after-reload",loaded&&Near(inBlock,ParseHex((string)v2["accent"]))&&Near(outside,ParseHex((string)v2["back"])),new{block=Hex(inBlock),page=Hex(outside)});
   wallpaper.Players.Remove(web);wallpaper.TestDemand(true);
   web.Close();opened.Remove(web);

   // ---- Static: the composite reads the current values once.
   string img=Path.Combine(dir,"plain.png");
   using(var bmp=new System.Drawing.Bitmap(sb.Width,sb.Height))using(var g=System.Drawing.Graphics.FromImage(bmp)){g.Clear(System.Drawing.Color.FromArgb(70,40,110));bmp.Save(img);}
   string composite=await wallpaper.RenderComposite(new Item(){Title="plain",Type="image",File=img,Preview=img},screen);
   inBlock=PixelAt(composite,placed.X+placed.Width/2,placed.Y+placed.Height/2);
   step("static.composite-theme",Near(inBlock,ParseHex((string)v2["accent"])),new{pixel=Hex(inBlock),expected=v2["accent"]});

   // ---- Built-in blocks subscribe to theme.
   var date=blk.Block("date");var cal=blk.Block("calendar");
   step("built-in.theme",date!=null&&cal!=null&&date.Manifest.Data.Contains("theme")&&cal.Manifest.Data.Contains("theme"),null);
   await VerifySceneData(dir,blockDir,blk,h,step);
  }catch(Exception e){ok=false;result["error"]=e.ToString();}
  finally{
   foreach(var p in opened){try{wallpaper.Players.Remove(p);p.Close();}catch{}}
   try{h.StopAll();}catch{}
   wallpaper.Data=null;wallpaper.Blocks=null;Player.BlocksFor=null;Player.DataFor=null;
   try{if(Directory.Exists(blockDir))Directory.Delete(blockDir,true);}catch{}
   try{Directory.Delete(dir,true);}catch{}
   try{var compose=Path.Combine(data,"compose-test");if(Directory.Exists(compose))Directory.Delete(compose,true);var snaps=Path.Combine(data,"snapshots-test");if(Directory.Exists(snaps))Directory.Delete(snaps,true);}catch{}
  }
  result["success"]=ok;
  File.WriteAllText(Path.Combine(data,"data-test.json"),new JavaScriptSerializer().Serialize(result));
  await Task.Delay(500);Exit();
 }
}
}
