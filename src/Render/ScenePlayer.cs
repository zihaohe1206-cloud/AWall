using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Web.Script.Serialization;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace AWall {
public sealed partial class ScenePlayer : IDisposable {
 // The property alone is applied too late for the browser's earliest surface.
 static ScenePlayer(){Environment.SetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR","FF000000",EnvironmentVariableTarget.Process);}
 // Profile folders in use. A folder stays here after Dispose until its browser process has exited
 // (ReleaseProfile): creating a new environment on a folder whose old browser is still shutting
 // down fails with 0x8007139F.
 static readonly HashSet<string> activeProfiles=new HashSet<string>();
 CoreWebView2Environment environment;
 // MP4 backend. "builtin" plays through WebView2 (scene/video.html, Chromium hardware decoding,
 // nothing extra to ship). "mpv" uses the optional mpv\mpv.exe next to AWall.exe (build.ps1 -WithMpv).
 // Chosen per player when it is created; a missing mpv falls back to builtin.
 public static string VideoBackend="builtin";
 public static string MpvPath {get {return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"mpv","mpv.exe");}}
 public static bool MpvAvailable {get {return File.Exists(MpvPath);}}
 public readonly bool UsesMpv;
 // Set this before creating the native controller, including its initial about:blank.
 public readonly WebView2 View = new WebView2(){DefaultBackgroundColor=System.Drawing.Color.Black};
 public bool Ready; public bool Failed; public int Warnings; public string LastError="";
 public string ReadyInfo=""; public event Action<string> Report;
 bool disposed,pointerBusy,pauseBusy; bool? paused,appliedPause; string log,profile; Item item; readonly HashSet<string> warnings=new HashSet<string>();
 readonly TaskCompletionSource<bool> closed=new TaskCompletionSource<bool>();
 bool IsVideo {get {return item!=null&&item.Type=="video";}}
 // AI-generated / hand-written single-file HTML wallpaper (library\wallpapers\html\<name>.html).
 bool IsWeb {get {return item!=null&&item.Type=="web";}}
 // A standby player is created without an item: it starts the browser process,
 // loads index.html and the engine script, then waits at "boot" until Assign().
 public bool Standby {get {return item==null;}}
 bool booted,mediaMapped; CoreWebView2 bootCore;
 // In-page scene swap: the next scene mounts in a second layer of the same
 // page while the current one keeps playing, then crossfades and the old
 // instance is destroyed. No new browser process, page load or cover capture.
 string mediaHost=MediaHost; int swapId; Item swapItem; string swapHost; CoreWebView2SharedBuffer swapBuffer;
 TaskCompletionSource<bool> swapTcs; public string LastSwapError="";
 public bool CanSwap {get {return !disposed&&Ready&&!Failed&&item!=null&&!IsVideo&&!IsWeb&&bootCore!=null&&swapTcs==null;}}
 void WriteTo(Item target,string line){try{File.AppendAllText(LogPath(target),DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff")+" "+line+Environment.NewLine);}catch{}}
 void EndSwap(TaskCompletionSource<bool> tcs,bool ok,string error){
  if(tcs==null||swapTcs!=tcs)return;
  if(!ok){LastSwapError=error??"未知错误";if(swapItem!=null)WriteTo(swapItem,"SWAP failed "+LastSwapError);
   if(swapHost!=null&&View.CoreWebView2!=null)try{View.CoreWebView2.ClearVirtualHostNameToFolderMapping(swapHost);}catch{}
   if(swapBuffer!=null)try{swapBuffer.Dispose();}catch{}}
  swapBuffer=null;swapHost=null;swapItem=null;swapTcs=null;tcs.TrySetResult(ok);
 }
 public async Task<bool> Swap(Item next){
  if(!CanSwap||next==null||next.Type!="scene")return false;
  var core=bootCore;int id=++swapId;var tcs=new TaskCompletionSource<bool>();swapTcs=tcs;swapItem=next;LastSwapError="";
  string host="w"+id+"."+AppHost;swapHost=host;
  bool pkg=Path.GetExtension(next.File).Equals(".pkg",StringComparison.OrdinalIgnoreCase);
  WriteTo(next,"SWAP start id="+id+" from "+item.File);
  try{
   core.SetVirtualHostNameToFolderMapping(host,Path.GetDirectoryName(next.File),CoreWebView2HostResourceAccessKind.Allow);
   bool buffered=false;
   if(pkg){try{
     var buffer=await CopyPkg(core,next.File,null);
     if(buffer!=null){if(swapTcs!=tcs||disposed){buffer.Dispose();return false;}
      core.PostSharedBufferToScript(buffer,CoreWebView2SharedBufferAccess.ReadWrite,"{\"type\":\"pkg\",\"id\":"+id+"}");swapBuffer=buffer;buffered=true;}
    }catch(Exception ex){WriteTo(next,"PKGBUFFER fallback "+ex.Message);}}
   if(disposed||swapTcs!=tcs)return false;
   core.PostWebMessageAsJson(new JavaScriptSerializer().Serialize(new{type="swap",id=id,pkg=pkg?Path.GetFileName(next.File):null,project=pkg?ProjectName(next.File):null,buffered=buffered,mediaBase="https://"+host}));
  }catch(Exception ex){EndSwap(tcs,false,ex.Message);return false;}
  if(await Task.WhenAny(tcs.Task,Task.Delay(60000))!=tcs.Task)EndSwap(tcs,false,"同页切换超时");
  return tcs.Task.IsCompleted&&tcs.Task.Result;
 }
 void SwapMessage(string type,object val){
  var d=val as Dictionary<string,object>;if(d==null||!d.ContainsKey("id"))return;
  int id=Convert.ToInt32(d["id"]);if(swapTcs==null||id!=swapId)return;var tcs=swapTcs;
  if(type=="swap-error"){EndSwap(tcs,false,d.ContainsKey("message")?Convert.ToString(d["message"]):"");return;}
  // swapped: the page has crossfaded and destroyed the old scene.
  string oldHost=mediaHost;var oldBuffer=pkgBuffer;
  item=swapItem;log=LogPath(item);mediaHost=swapHost;pkgBuffer=swapBuffer;
  warnings.Clear();Warnings=0;ReadyInfo=new JavaScriptSerializer().Serialize(d.ContainsKey("info")?d["info"]:null);
  if(oldBuffer!=null)try{oldBuffer.Dispose();}catch{}
  if(oldHost!=null&&View.CoreWebView2!=null)try{View.CoreWebView2.ClearVirtualHostNameToFolderMapping(oldHost);}catch{}
  Write("SWAPPED id="+id+" "+ReadyInfo);
  swapBuffer=null;swapHost=null;swapItem=null;swapTcs=null;tcs.TrySetResult(true);
 }
 string Kind {get {return IsVideo?"MP4":IsWeb?"网页":"PKG";}}
 const string AppHost="awall.local", MediaHost="wallpaper.awall.local";
 // Shared Wallpaper Engine assets, copied locally into <project>\library\we-assets (git-ignored).
 // The exe runs from <project>\\bin (or bin-next), so the project root is its parent folder.
 static readonly string Assets=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\','/')),"library","we-assets"));
 // Shared Wallpaper Engine assets are immutable for the life of the process.
 // Enumerating materials\*.tex recursively and reading TEX files used to run
 // synchronously on the UI thread for every player and every switch, which
 // stalled all WebView2 callbacks (including other monitors) during PKG load.
 static readonly object assetLock=new object();
 static Task<byte[]> materialIndex;
 static readonly Dictionary<string,byte[]> assetCache=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
 static long assetCacheBytes; const long AssetCacheLimit=256L*1024*1024;
 static readonly Dictionary<string,Task> pkgWarmups=new Dictionary<string,Task>(StringComparer.OrdinalIgnoreCase);
 static Task<byte[]> MaterialIndex(){
  lock(assetLock){
   if(materialIndex==null||materialIndex.IsFaulted)materialIndex=Task.Run(delegate{
    var dir=Path.Combine(Assets,"materials");
    var names=Directory.Exists(dir)?Directory.GetFiles(dir,"*.tex",SearchOption.AllDirectories).Select(x=>x.Substring(dir.Length+1).Replace('\\','/')).Select(x=>x.Substring(0,x.Length-4)).ToArray():new string[0];
    return Encoding.UTF8.GetBytes(new JavaScriptSerializer(){MaxJsonLength=int.MaxValue}.Serialize(new{names=names}));
   });
   return materialIndex;
  }
 }
 static Task<byte[]> ReadAsset(string path){
  lock(assetLock){byte[] cached;if(assetCache.TryGetValue(path,out cached))return Task.FromResult(cached);}
  return Task.Run(delegate{
   if(!File.Exists(path))return (byte[])null;
   var bytes=File.ReadAllBytes(path);
   lock(assetLock){if(!assetCache.ContainsKey(path)&&assetCacheBytes+bytes.Length<=AssetCacheLimit){assetCache[path]=bytes;assetCacheBytes+=bytes.Length;}}
   return bytes;
  });
 }
 // Read the PKG once in the background while the WebView2 browser process is
 // still starting, so the later copy into shared memory comes from the OS file
 // cache. Players for several monitors share one warm-up read.
 static Task WarmPkg(string path){
  lock(pkgWarmups){
   Task task;if(pkgWarmups.TryGetValue(path,out task))return task;
   task=Task.Run(delegate{
    try{var chunk=new byte[1<<20];using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,1<<16,FileOptions.SequentialScan))while(f.Read(chunk,0,chunk.Length)>0){}}
    finally{lock(pkgWarmups)pkgWarmups.Remove(path);}
   });
   pkgWarmups[path]=task;return task;
  }
 }
 Task pkgWarm; CoreWebView2SharedBuffer pkgBuffer;
 bool IsPkg {get {return item!=null&&!IsVideo&&Path.GetExtension(item.File).Equals(".pkg",StringComparison.OrdinalIgnoreCase);}}
 public ScenePlayer(Item value,string display) {
  item=value;
  UsesMpv=IsVideo&&VideoBackend=="mpv"&&MpvAvailable;
  if(!IsVideo&&!IsWeb){MaterialIndex();if(IsPkg)pkgWarm=WarmPkg(item.File);}
  string key=new string(display.Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'_':c).ToArray());
  int slot=0;
  // Adjacent wallpapers must not share a browser process: pausing the old
  // renderer can otherwise stall startup of the replacement. Reuse a free slot,
  // including after cancellation, without ever reusing the live player's slot.
  string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AWall","WebView2",key);
  do{profile=Path.Combine(folder,"slot-"+slot++);}while(activeProfiles.Contains(profile));
  activeProfiles.Add(profile);
  log=LogPath(value);
 }
 static string LogPath(Item value){return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AWall",value==null?"scene-standby.log":(value.Type=="video"?"video-":value.Type=="web"?"web-":"scene-")+LogName(value.File)+".log");}
 // Typed library files sit directly in pkg\ or mp4\, so name logs by file; old per-folder items keep the folder (workshop id).
 static string LogName(string file){string dir=Path.GetFileName(Path.GetDirectoryName(file));return dir.Equals("pkg",StringComparison.OrdinalIgnoreCase)||dir.Equals("mp4",StringComparison.OrdinalIgnoreCase)||dir.Equals("html",StringComparison.OrdinalIgnoreCase)?Path.GetFileNameWithoutExtension(file):dir;}
 // A typed-library PKG carries its project as <name>.json next to it; null means the folder's project.json.
 static string ProjectName(string file){var json=Path.ChangeExtension(file,".json");return File.Exists(json)?Path.GetFileName(json):null;}
 void MapMedia(){if(mediaMapped||item==null||disposed||View.CoreWebView2==null)return;View.CoreWebView2.SetVirtualHostNameToFolderMapping(MediaHost,Path.GetDirectoryName(item.File),CoreWebView2HostResourceAccessKind.Allow);mediaMapped=true;}
 public void Assign(Item value){
  if(disposed)throw new ObjectDisposedException("ScenePlayer");
  if(item!=null||value==null||value.Type!="scene")throw new InvalidOperationException("只能为待命的 PKG 播放器分配场景。");
  Write("ASSIGN "+value.File+" booted="+booted);
  item=value;log=LogPath(value);Write("ASSIGN from standby booted="+booted);
  MaterialIndex();if(IsPkg)pkgWarm=WarmPkg(item.File);
  MapMedia();
  if(booted)SendLoad(bootCore);
 }
 void Write(string line){ try{File.AppendAllText(log,DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff")+" "+line+Environment.NewLine);}catch{} }
 void Response(CoreWebView2WebResourceRequestedEventArgs e,byte[] bytes,string mime,int code,string cache="no-store"){e.Response=View.CoreWebView2.Environment.CreateWebResourceResponse(new MemoryStream(bytes),code,code==200?"OK":code==403?"Forbidden":"Not Found","Content-Type: "+mime+"\r\nAccess-Control-Allow-Origin: https://awall.local\r\nCache-Control: "+cache);}
 void Json(CoreWebView2WebResourceRequestedEventArgs e,object value){Response(e,Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(value)),"application/json",200);}
 void Resource(object s,CoreWebView2WebResourceRequestedEventArgs e){
  try{
   var uri=new Uri(e.Request.Uri);
   if(BlockDocument(e,uri))return;
   if(uri.Scheme=="https"&&(uri.Host==AppHost||uri.Host.EndsWith("."+AppHost,StringComparison.OrdinalIgnoreCase))){
    if(uri.Host!=AppHost||!uri.AbsolutePath.StartsWith("/api/local-assets"))return;
    string rel=Uri.UnescapeDataString(uri.AbsolutePath.Substring("/api/local-assets".Length)).TrimStart('/');
    if(rel==""){Json(e,new{ok=Directory.Exists(Assets),roots=new[]{new{id="we",dir="local"}}});return;}
    if(rel=="we/materials/index.json"){Deferred(e,MaterialIndex(),"application/json");return;}
    if(!rel.StartsWith("we/"))throw new IOException("Unknown assets root");
    var path=Path.GetFullPath(Path.Combine(Assets,rel.Substring(3).Replace('/',Path.DirectorySeparatorChar)));
    if(!path.StartsWith(Assets+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)){Response(e,new byte[0],"text/plain",404);return;}
    Deferred(e,ReadAsset(path),"application/octet-stream");return;
   }
   if(uri.Scheme=="data"||uri.Scheme=="blob"||uri.Scheme=="about")return;
   // The one network exception: library files from allowlisted CDNs, downloaded once and cached.
   if(IsWeb&&WebCdn.Allowed(uri)&&e.Request.Method=="GET"){Cdn(e,uri);return;}
   // HTML wallpapers run offline: external CDNs, fonts and APIs are refused and reported once per host.
   if(IsWeb)Warn("已拦截外部资源 "+uri.Host+"（只放行 jsdelivr / unpkg / cdnjs 的库文件）");
   Response(e,new byte[0],"text/plain",403);
  }catch{Response(e,new byte[0],"text/plain",404);}
 }
 // File work runs on the thread pool; only the response object is created
 // back on the UI thread. The engine requests these with cache:"force-cache",
 // so let the per-profile HTTP cache keep them across switches.
 async void Deferred(CoreWebView2WebResourceRequestedEventArgs e,Task<byte[]> work,string mime){
  var deferral=e.GetDeferral();
  try{
   byte[] bytes=null;try{bytes=await work;}catch{}
   if(disposed||View.CoreWebView2==null)return;
   if(bytes==null)Response(e,new byte[0],"text/plain",404);
   else Response(e,bytes,mime,200,"max-age=31536000, immutable");
  }catch{}
  finally{deferral.Complete();}
 }
 async void Cdn(CoreWebView2WebResourceRequestedEventArgs e,Uri uri){
  var deferral=e.GetDeferral();
  try{
   var entry=await WebCdn.Get(uri);
   if(disposed||View.CoreWebView2==null)return;
   var env=View.CoreWebView2.Environment;
   string path=uri.AbsolutePath.Length>80?uri.AbsolutePath.Substring(0,77)+"...":uri.AbsolutePath;
   if(entry.Error!=null){Warn("CDN 资源不可用 "+uri.Host+path+"："+entry.Error);e.Response=env.CreateWebResourceResponse(new MemoryStream(),404,"Not Found","Access-Control-Allow-Origin: *");return;}
   if(entry.Location!=null){Write("CDN redirect "+uri.AbsoluteUri+" -> "+entry.Location);e.Response=env.CreateWebResourceResponse(new MemoryStream(),302,"Found","Location: "+entry.Location+"\r\nAccess-Control-Allow-Origin: *");return;}
   if(entry.Downloaded)Write("CDN downloaded "+uri.AbsoluteUri+" "+entry.Body.Length+" bytes");
   // Module scripts load cross-origin from the wallpaper's host, so CORS must allow it.
   e.Response=env.CreateWebResourceResponse(new MemoryStream(entry.Body),200,"OK","Content-Type: "+entry.Mime+"\r\nAccess-Control-Allow-Origin: *\r\nCache-Control: max-age=31536000, immutable");
  }catch(Exception ex){Write("CDN "+uri.AbsoluteUri+" "+ex.Message);}
  finally{deferral.Complete();}
 }
 MpvPlayer mpv;
 public async Task Initialize(IntPtr host){
  if(IsVideo&&UsesMpv){mpv=new MpvPlayer(item.File,host);mpv.Report=delegate(string error){if(disposed)return;if(error!=null){Fail(error);return;}Ready=true;if(paused.HasValue)Pause(paused.Value);if(Report!=null)Report("MP4 / mpv 首帧已就绪。");};await mpv.Initialize();return;}
  try{
   // A replacement renders beneath the old wallpaper until its first frame.
   // Native occlusion tracking would otherwise throttle that staging renderer.
   Write("INIT create-environment profile="+profile);
   var env=await CoreWebView2Environment.CreateAsync(null,profile,new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required --disable-features=CalculateNativeWinOcclusion"));
   environment=env;if(disposed)return;
   Write("INIT create-controller");
   await View.EnsureCoreWebView2Async(env);if(disposed)return;
   Write("INIT controller-ready");
   var core=View.CoreWebView2;
   core.Settings.AreDefaultContextMenusEnabled=false;core.Settings.AreDevToolsEnabled=false;
   core.Settings.IsStatusBarEnabled=false;core.Settings.AreHostObjectsAllowed=false;core.Settings.IsZoomControlEnabled=false;
   core.SetVirtualHostNameToFolderMapping(AppHost,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"scene"),CoreWebView2HostResourceAccessKind.DenyCors);
   MapMedia();
   await InstallBlocks(core);if(disposed)return;
   core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
   core.WebResourceRequested+=Resource;
   core.PermissionRequested+=delegate(object sender,CoreWebView2PermissionRequestedEventArgs e){e.State=CoreWebView2PermissionState.Deny;};
   core.NewWindowRequested+=delegate(object sender,CoreWebView2NewWindowRequestedEventArgs e){e.Handled=true;};
   core.DownloadStarting+=delegate(object sender,CoreWebView2DownloadStartingEventArgs e){e.Cancel=true;};
   core.NavigationStarting+=delegate(object sender,CoreWebView2NavigationStartingEventArgs e){if(!e.Uri.StartsWith("https://awall.local/",StringComparison.OrdinalIgnoreCase)&&!(IsWeb&&e.Uri.StartsWith("https://"+MediaHost+"/",StringComparison.OrdinalIgnoreCase)))e.Cancel=true;};
   core.ProcessFailed+=delegate(object sender,CoreWebView2ProcessFailedEventArgs e){Fail("WebView2: "+e.ProcessFailedKind);};
   core.WebMessageReceived+=delegate(object sender,CoreWebView2WebMessageReceivedEventArgs e){
    if(disposed)return;
    if(!e.Source.StartsWith("https://awall.local/",StringComparison.OrdinalIgnoreCase)&&!(IsWeb&&e.Source.StartsWith("https://"+MediaHost+"/",StringComparison.OrdinalIgnoreCase)))return;
    try{
     var msg=new JavaScriptSerializer(){MaxJsonLength=4*1024*1024}.Deserialize<Dictionary<string,object>>(e.WebMessageAsJson);
     string type=Convert.ToString(msg["type"]);object val=msg.ContainsKey("value")?msg["value"]:null;
     if(IsWeb&&type!="ready"&&type!="diagnostic")return;
     if(type=="boot"){if(booted)return;booted=true;bootCore=core;Write("BOOT"+(item==null?" standby":""));if(item!=null)SendLoad(core);}
     else if(type=="ready"){if(Ready||Failed)return;Ready=true;ReadyInfo=new JavaScriptSerializer().Serialize(val);if(paused.HasValue)Pause(paused.Value);if(IsWeb&&pendingProps.Count>0){var first=pendingProps.First();SetProperty(first.Key,first.Value);}Write("READY "+ReadyInfo);if(Report!=null)Report(IsVideo?"MP4 首帧已就绪（内置播放器）。":Kind+" 首帧已就绪；诊断警告 "+Warnings+" 条。");}
     else if(type=="swapped"||type=="swap-error")SwapMessage(type,val);
     else if(type=="error")Fail(Convert.ToString(val));
     else if(type=="diagnostic"&&swapItem!=null&&(val as Dictionary<string,object>)!=null&&(val as Dictionary<string,object>).ContainsKey("swap")){var sd=(Dictionary<string,object>)val;WriteTo(swapItem,Convert.ToString(sd["level"])+" "+Convert.ToString(sd["message"]));}
     else if(type=="diagnostic"){var d=val as Dictionary<string,object>;string level=Convert.ToString(d["level"]);string message=Convert.ToString(d["message"]);if(level=="warn"){if(!warnings.Add(message))return;Warnings=warnings.Count;if(Report!=null)Report(Kind+" 兼容性警告 "+Warnings+" 条："+message);}Write(level+" "+message);}
    }catch(Exception ex){Write("MESSAGE "+ex.Message);}
   };
   core.NavigationCompleted+=delegate(object sender,CoreWebView2NavigationCompletedEventArgs e){Write("NAV completed ok="+e.IsSuccess+" status="+e.WebErrorStatus);if(IsWeb&&!e.IsSuccess&&!Ready)Fail("网页加载失败："+e.WebErrorStatus);
    // A page without a parameter listener reloads on change; re-apply the pause state to the fresh document.
    if(IsWeb&&e.IsSuccess&&Ready&&paused.HasValue){appliedPause=null;Pause(paused.Value);}};
   if(IsWeb){
    // The shim must be registered before navigation so it runs ahead of page scripts.
    string shim=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"scene","web-shim.js");
    if(!File.Exists(shim))throw new FileNotFoundException("缺少 scene\\web-shim.js，请重新构建。",shim);
    // Current parameter values (defaults + saved) are visible to page scripts from the first line.
    await core.AddScriptToExecuteOnDocumentCreatedAsync("window.__awallProps="+WebProperties.Json(WebProperties.Values(item))+";");if(disposed)return;
    await core.AddScriptToExecuteOnDocumentCreatedAsync(File.ReadAllText(shim,Encoding.UTF8));if(disposed)return;
    Write("WEB navigate "+item.File);
    core.Navigate("https://"+MediaHost+"/"+Uri.EscapeDataString(Path.GetFileName(item.File)));
    return;
   }
   core.Navigate(IsVideo?"https://awall.local/video.html":"https://awall.local/index.html?localAssets=1");
  }catch(Exception ex){Write("INIT EXCEPTION "+ex.ToString());Fail(ex.Message);}
 }
 // PKG bytes used to be fetched through the virtual host mapping, which pipes
 // the whole package (often hundreds of MB) through the browser's network
 // stack before the renderer can parse it. Copy it into WebView2 shared memory
 // instead; the page receives an ArrayBuffer over the same memory with no
 // further copy. Any failure falls back to the old fetch path.
 async void SendLoad(CoreWebView2 core){
  bool buffered=false;
  if(IsPkg){try{buffered=await PostPkgBuffer(core);}catch(Exception ex){Write("PKGBUFFER fallback "+ex.Message);}}
  if(disposed)return;
  try{core.PostWebMessageAsJson(new JavaScriptSerializer().Serialize(new{type="load",video=IsVideo?Path.GetFileName(item.File):null,pkg=IsPkg?Path.GetFileName(item.File):null,project=IsPkg?ProjectName(item.File):null,buffered=buffered}));}
  catch(Exception ex){Write("LOAD "+ex.Message);}
 }
 async Task<bool> PostPkgBuffer(CoreWebView2 core){
  var clock=Stopwatch.StartNew();
  var buffer=await CopyPkg(core,item.File,pkgWarm);
  if(buffer==null)return false;
  if(disposed){buffer.Dispose();return false;}
  try{core.PostSharedBufferToScript(buffer,CoreWebView2SharedBufferAccess.ReadWrite,"{\"type\":\"pkg\",\"id\":0}");}
  catch{buffer.Dispose();throw;}
  pkgBuffer=buffer;
  Write("PKGBUFFER "+buffer.Size+" bytes total="+clock.ElapsedMilliseconds+"ms");
  return true;
 }
 // Copy a PKG into a new WebView2 shared buffer off the UI thread.
 async Task<CoreWebView2SharedBuffer> CopyPkg(CoreWebView2 core,string file,Task warm){
  long length=new FileInfo(file).Length;
  if(length<=0||length>int.MaxValue)return null;
  if(warm!=null)try{await warm;}catch{}
  if(disposed)return null;
  var buffer=core.Environment.CreateSharedBuffer((ulong)length);
  try{
   IntPtr target=buffer.Buffer;
   long copied=await Task.Run(delegate{
    long offset=0;var chunk=new byte[1<<20];
    using(var f=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,1<<16,FileOptions.SequentialScan)){
     int read;while(offset<length&&(read=f.Read(chunk,0,(int)Math.Min(chunk.Length,length-offset)))>0){Marshal.Copy(chunk,0,new IntPtr(target.ToInt64()+offset),read);offset+=read;}
    }
    return offset;
   });
   if(disposed)return null;
   if(copied!=length)throw new IOException("PKG 读取长度不一致："+copied+"/"+length);
   var result=buffer;buffer=null;return result;
  }finally{if(buffer!=null)try{buffer.Dispose();}catch{}}
 }
 void Warn(string message){if(disposed||!warnings.Add(message))return;Warnings=warnings.Count;Write("warn "+message);if(Report!=null)Report(Kind+" 警告 "+Warnings+" 条："+message);}
 void Fail(string message){if(disposed)return;Failed=true;Ready=false;LastError=message;Write("ERROR "+message);if(Report!=null)Report(Kind+" 加载失败："+message);}
 // ---- Decoration blocks (BelowIcons) drawn by scene/blocks-overlay.js inside this page.
 // JSON array of {key, src, kind, x, y, w, h} in device pixels of this display; re-sent after every navigation.
 string blocksJson="[]";bool blocksInstalled;
 public string BlocksJson {get {return blocksJson;}}
 async Task InstallBlocks(CoreWebView2 core){
  try{
   if(Directory.Exists(BlockFolders.BuiltIn))core.SetVirtualHostNameToFolderMapping(BlockFolders.BuiltInHost,BlockFolders.BuiltIn,CoreWebView2HostResourceAccessKind.Allow);
   Directory.CreateDirectory(BlockFolders.User);
   core.SetVirtualHostNameToFolderMapping(BlockFolders.UserHost,BlockFolders.User,CoreWebView2HostResourceAccessKind.Allow);
   string overlay=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"scene","blocks-overlay.js");
   if(!File.Exists(overlay)){Write("BLOCKS overlay missing");return;}
   core.FrameCreated+=TrackDataFrame;
   await core.AddScriptToExecuteOnDocumentCreatedAsync(File.ReadAllText(overlay,Encoding.UTF8));
   core.NavigationCompleted+=delegate(object s,CoreWebView2NavigationCompletedEventArgs e){if(e.IsSuccess)ApplyBlocks();};
   blocksInstalled=true;
  }catch(Exception ex){Write("BLOCKS "+ex.Message);}
 }
 // Hidden blocks stay loaded (DesktopPages: the Windows page); see __awallBlocksHidden in blocks-overlay.js.
 public bool BlocksHidden;
 public void SetBlocks(string json){blocksJson=String.IsNullOrEmpty(json)?"[]":json;UpdateRecipients();ApplyBlocks();}
 async void ApplyBlocks(){
  if(disposed||!blocksInstalled||View.CoreWebView2==null)return;
  try{
   // Data first: blocks that load afterwards get the current values from the overlay.
   foreach(var pair in data.ToList())await DeliverData(pair.Key,pair.Value);
   await View.CoreWebView2.ExecuteScriptAsync("window.__awallBlocks && window.__awallBlocks("+blocksJson+")");if(BlocksHidden)await View.CoreWebView2.ExecuteScriptAsync("window.__awallBlocksHidden && window.__awallBlocksHidden(true)");if(paused==true)await View.CoreWebView2.ExecuteScriptAsync("window.__awallBlocksPause && window.__awallBlocksPause(true)");
  }
  catch(Exception ex){Write("BLOCKS apply "+ex.Message);}
 }
 // ---- Data channels (DataHub): latest JSON per channel, re-sent after every navigation.
 readonly Dictionary<string,string> data=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
 static string DataScript(string channel,string json){return "window.__awallData && window.__awallData("+new JavaScriptSerializer().Serialize(channel)+","+json+")";}
 public void SetAllData(Dictionary<string,string> values){data.Clear();if(values!=null)foreach(var pair in values)data[pair.Key]=pair.Value;}
 public async void SetData(string channel,string json){await SetDataAsync(channel,json);}
 internal async Task SetDataAsync(string channel,string json){
  data[channel]=json;
  if(disposed||!blocksInstalled||View.CoreWebView2==null)return;
  try{await DeliverData(channel,json);}catch(Exception ex){Write("DATA "+ex.Message);}
 }
 // Snapshots wait until every block has loaded (or the timeout).
 public async Task<bool> BlocksReady(int timeoutMs){
  if(mpv!=null||blocksJson=="[]")return true;
  var until=DateTime.UtcNow.AddMilliseconds(timeoutMs);
  while(!disposed&&DateTime.UtcNow<until){
   try{if(View.CoreWebView2!=null&&await View.CoreWebView2.ExecuteScriptAsync("window.__awallBlocksReady ? window.__awallBlocksReady() : false")=="true")return true;}catch{}
   await Task.Delay(100);
  }
  return false;
 }
 public async Task<string> Eval(string script){return disposed||View.CoreWebView2==null?null:await View.CoreWebView2.ExecuteScriptAsync(script);}
 public bool SupportsBlocks {get {return mpv==null&&!UsesMpv;}}
 public async void Pause(bool value){
  PauseScene(value);
  if(blocksInstalled&&!disposed&&View.CoreWebView2!=null&&blocksJson!="[]")try{await View.CoreWebView2.ExecuteScriptAsync("window.__awallBlocksPause && window.__awallBlocksPause("+(value?"true":"false")+")");}catch{}
 }
 async void PauseScene(bool value){
  paused=value;if(mpv!=null){mpv.Pause(value);return;}if(disposed||!Ready||View.CoreWebView2==null||pauseBusy)return;
  pauseBusy=true;
  try{while(!disposed&&Ready&&appliedPause!=paused){bool desired=paused.Value;await View.CoreWebView2.ExecuteScriptAsync("window.awallPause && window.awallPause("+(desired?"true":"false")+")");appliedPause=desired;}}
  catch(Exception ex){Write("PAUSE "+ex.Message);}finally{pauseBusy=false;}
 }
 // Live parameter change from the properties window. Rapid slider moves are coalesced:
 // only the latest value of each property is sent while a script call is in flight.
 readonly Dictionary<string,object> pendingProps=new Dictionary<string,object>(); bool propsBusy;
 public async void SetProperty(string name,object value){
  if(!IsWeb||disposed)return;pendingProps[name]=value;if(propsBusy||!Ready||View.CoreWebView2==null)return;
  propsBusy=true;
  try{while(pendingProps.Count>0&&!disposed&&View.CoreWebView2!=null){var batch=new Dictionary<string,object>(pendingProps);pendingProps.Clear();await View.CoreWebView2.ExecuteScriptAsync("window.awallProperties && window.awallProperties("+WebProperties.Json(batch)+")");}}
  catch(Exception ex){Write("PROPERTY "+ex.Message);}finally{propsBusy=false;}
 }
 public async void Pointer(double u,double v){if(IsVideo||!Ready||disposed||paused==true||pointerBusy)return;pointerBusy=true;try{await View.CoreWebView2.ExecuteScriptAsync("window.awallPointer("+u.ToString(System.Globalization.CultureInfo.InvariantCulture)+","+v.ToString(System.Globalization.CultureInfo.InvariantCulture)+")");}catch{}finally{pointerBusy=false;}}
 // Lossless frame for the snapshot route (handed to Windows as the wallpaper). WebView2 pages only.
 public async Task<string> SnapshotPng(string path){if(mpv!=null||disposed||!Ready||View.CoreWebView2==null)throw new InvalidOperationException(Kind+" 尚未显示首帧。");using(var file=File.Create(path))await View.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);return path;}
 public async Task<string> Snapshot(string path){if(mpv!=null)return await mpv.Snapshot(path);if(!Ready)throw new InvalidOperationException(Kind+" 尚未显示首帧。");using(var file=File.Create(path))await View.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg,file);return path;}
 public async Task<BitmapSource> CaptureFrame(){
  if(mpv!=null)return await mpv.CaptureFrame();
  if(disposed||!Ready)throw new InvalidOperationException(Kind+" 尚未显示首帧。");
  using(var stream=new MemoryStream()){
   // JPEG encodes/decodes far faster than PNG at 4K; the frame only backs the
   // 350ms transition cover, so lossless output is unnecessary.
   var capture=View.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg,stream);
   // Disposing a controller with a pending capture can leave its COM task
   // unresolved. Wake cancelled switching requests independently of that task.
   if(await Task.WhenAny(capture,closed.Task)!=capture)throw new ObjectDisposedException("ScenePlayer");
   await capture;
   if(disposed)throw new ObjectDisposedException("ScenePlayer");
   stream.Position=0;var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=stream;image.EndInit();image.Freeze();return image;
  }
 }
 public async Task SeekNearEnd(){if(mpv!=null){await mpv.SeekNearEnd();return;}if(IsWeb)return;await View.CoreWebView2.ExecuteScriptAsync("video.currentTime=Math.max(0,video.duration-0.2)");}
 public async Task<string> Stats(){if(mpv!=null)return await mpv.Stats();return View.CoreWebView2==null?"null":await View.CoreWebView2.ExecuteScriptAsync("window.awallStats && window.awallStats()");}

 public void Dispose(){if(disposed)return;disposed=true;Ready=false;Report=null;closed.TrySetResult(true);if(swapTcs!=null){var t=swapTcs;swapTcs=null;t.TrySetResult(false);}try{if(mpv!=null)mpv.Dispose();View.Dispose();if(pkgBuffer!=null)try{pkgBuffer.Dispose();}catch{}if(swapBuffer!=null)try{swapBuffer.Dispose();}catch{}}finally{ReleaseProfile();}}
 // Frees the profile folder once the browser process has exited, at the latest after 15 s.
 // Runs on the UI thread right after View.Dispose; the exit event is raised on this thread later, so it cannot be missed.
 void ReleaseProfile(){
  string slot=profile;var env=environment;environment=null;
  if(env==null){activeProfiles.Remove(slot);return;}
  bool released=false;var dispatcher=System.Windows.Threading.Dispatcher.CurrentDispatcher;
  var fallback=new System.Windows.Threading.DispatcherTimer(){Interval=TimeSpan.FromSeconds(15)};
  Action release=delegate{if(released)return;released=true;fallback.Stop();activeProfiles.Remove(slot);};
  fallback.Tick+=delegate{release();};fallback.Start();
  try{env.BrowserProcessExited+=delegate{dispatcher.BeginInvoke(release);};}catch{release();}
 }
}
}
