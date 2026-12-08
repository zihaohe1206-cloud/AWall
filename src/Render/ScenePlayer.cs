using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace AWall {
// Renders a wallpaper onto a pure Win32 HWND using the cheapest capable engine:
//   - MP4 (default "builtin"): native Media Foundation + D3D11 hardware decode (0 extra processes);
//     automatically falls back to WebView2 if the codec lacks a system decoder.
//   - MP4 ("mpv", -WithMpv build): optional mpv child process.
//   - MP4 ("webview2"): WebView2 video.html directly.
//   - PKG / HTML: pure-Win32 CoreWebView2Controller sharing one slim CoreWebView2Environment
//     across all displays, with low memory target, occlusion suspend, and on-demand PKG streaming.
public sealed class ScenePlayer : IDisposable {
 static ScenePlayer(){Environment.SetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR","FF000000",EnvironmentVariableTarget.Process);}

 // ---- Shared slim WebView2 environment (all displays share Browser + GPU + Network processes)
 const string WebViewArgs=
  "--autoplay-policy=no-user-gesture-required "+
  "--disable-features=CalculateNativeWinOcclusion,Translate,OptimizationHints,MediaRouter,DialMediaRouteProvider,InterestFeedContentSuggestions,AutofillServerCommunication,BackForwardCache,SpareRendererForSitePerProcess "+
  "--disable-background-networking --disable-component-update --disable-sync --disable-default-apps --disable-extensions --disable-domain-reliability --disable-client-side-phishing-detection --disable-speech-api --no-first-run --mute-audio";

 // Each environment is a slot with its own reference count. New players join the current slot.
 // A slot whose browser refuses new controllers (ERROR_INVALID_STATE, seen intermittently while
 // another WebView in it is alive) is retired: later players get a fresh slot in another profile
 // folder, and the retired one is drained once its last player is gone.
 sealed class EnvSlot {public Task<CoreWebView2Environment> Task;public string Profile;public int Refs;public bool Retired,Drained;}
 static readonly object envLock=new object();
 static EnvSlot currentEnv;
 // Profile folders owned by a live or still-exiting browser process.
 static readonly HashSet<string> busyProfiles=new HashSet<string>(StringComparer.OrdinalIgnoreCase);

 static EnvSlot AcquireEnvironment(){
  lock(envLock){
   if(currentEnv!=null&&!currentEnv.Retired){currentEnv.Refs++;return currentEnv;}
   string root=Path.Combine(AppPaths.Data,"WebView2");
   int n=0;string profile;
   do{profile=Path.Combine(root,"shared-"+n++);}while(busyProfiles.Contains(profile));
   busyProfiles.Add(profile);
   var slot=new EnvSlot(){Profile=profile,Refs=1};
   slot.Task=CoreWebView2Environment.CreateAsync(null,profile,new CoreWebView2EnvironmentOptions(WebViewArgs));
   currentEnv=slot;
   slot.Task.ContinueWith(t=>{
    if(t.Status==TaskStatus.RanToCompletion)return;
    lock(envLock){
     slot.Retired=true;slot.Drained=true;
     if(currentEnv==slot)currentEnv=null;
     busyProfiles.Remove(slot.Profile);
    }
   },TaskContinuationOptions.ExecuteSynchronously);
   return slot;
  }
 }

 // Stops new players from joining this slot. Players already in it keep running.
 static void RetireEnvironment(EnvSlot slot){
  lock(envLock){slot.Retired=true;if(currentEnv==slot)currentEnv=null;}
 }

 static void ReleaseEnvironment(EnvSlot slot){
  if(slot==null)return;
  lock(envLock){
   if(slot.Refs>0)slot.Refs--;
   if(slot.Refs>0||slot.Drained)return;
   slot.Drained=true;
   if(currentEnv==slot)currentEnv=null;
  }
  // Drain once creation finished (inline if it already has). ExecuteSynchronously keeps this on the
  // UI thread that disposes players / completes CreateAsync, where WebView2 objects must be used.
  slot.Task.ContinueWith(t=>{
   if(t.Status==TaskStatus.RanToCompletion)DrainEnvironment(t.Result,slot.Profile);
   else lock(envLock)busyProfiles.Remove(slot.Profile);
  },TaskContinuationOptions.ExecuteSynchronously);
 }

 static void DrainEnvironment(CoreWebView2Environment env,string profile){
  int done=0;
  Timer fallback=null;
  Action release=delegate{
   if(Interlocked.Exchange(ref done,1)!=0)return;
   if(fallback!=null)try{fallback.Dispose();}catch{}
   lock(envLock)busyProfiles.Remove(profile);
  };
  fallback=new Timer(delegate{release();},null,15000,Timeout.Infinite);
  try{env.BrowserProcessExited+=delegate{release();};}catch{release();}
 }

 // ---- Shared Wallpaper Engine assets (small bounded cache; cleared when all PKG players stop)
 static readonly string Assets=AppPaths.WeAssets;
 static readonly object assetLock=new object();
 static Task<byte[]> materialIndex;
 static readonly Dictionary<string,byte[]> assetCache=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
 static long assetCacheBytes;
 const long AssetCacheLimit=8L*1024*1024; // 8 MB soft cap; OS page cache + Chromium HTTP cache handle the rest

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
   if(bytes.Length<=512*1024){
    lock(assetLock){
     if(!assetCache.ContainsKey(path)&&assetCacheBytes+bytes.Length<=AssetCacheLimit){
      assetCache[path]=bytes;assetCacheBytes+=bytes.Length;
     }
    }
   }
   return bytes;
  });
 }

 public static void ClearAssetCache(){
  lock(assetLock){assetCache.Clear();assetCacheBytes=0;}
 }

 // ---- MP4 backend selection: "builtin" (native MF + WebView2 fallback), "webview2", or "mpv"
 public static string VideoBackend="builtin";
 // ---- PKG post-processing quality sent to the scene page: "high" (default, full resolution), "medium" (0.7x), "low" (0.4x), "off"
 public static string PkgQuality="high";
 public static string MpvPath {get {return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"mpv","mpv.exe");}}
 public static bool MpvAvailable {get {return File.Exists(MpvPath);}}
 public readonly bool UsesMpv;

 const string AppHost="awall.local", MediaHost="wallpaper.awall.local";

 readonly Dispatcher dispatcher=Dispatcher.CurrentDispatcher;
 readonly TaskCompletionSource<bool> closed=new TaskCompletionSource<bool>();
 readonly HashSet<string> warnings=new HashSet<string>();
 readonly Dictionary<string,object> pendingProps=new Dictionary<string,object>();
 readonly Dictionary<int,PkgArchive> pkgArchives=new Dictionary<int,PkgArchive>();

 Item item;
 string log;
 IntPtr hostHwnd;
 int hostW=1,hostH=1;
 bool disposed,booted,mediaMapped,pauseBusy,propsBusy,occluded,suspended,usesNativeVideo;
 bool? paused,appliedPause;
 double lastPtrU=-1,lastPtrV=-1;
 DispatcherTimer suspendTimer;

 MpvPlayer mpv;
 MfVideoPlayer nativeVideo;
 EnvSlot envSlot;
 CoreWebView2Controller controller;
 CoreWebView2 core;

 // In-page PKG swap state
 string mediaHost=MediaHost;
 int currentPkgId,swapId;
 Item swapItem;
 string swapHost;
 TaskCompletionSource<bool> swapTcs;
 public string LastSwapError="";

 public bool Ready;
 public bool Failed;
 public int Warnings;
 public string LastError="";
 public string ReadyInfo="";
 public event Action<string> Report;

 bool IsVideo {get {return item!=null&&item.Type=="video";}}
 bool IsWeb {get {return item!=null&&item.Type=="web";}}
 bool IsPkg {get {return item!=null&&!IsVideo&&!IsWeb&&Path.GetExtension(item.File).Equals(".pkg",StringComparison.OrdinalIgnoreCase);}}
 public bool NeedsPointer {get {return !IsVideo&&!usesNativeVideo&&!UsesMpv;}}
 public bool CanSwap {get {return !disposed&&Ready&&!Failed&&item!=null&&!IsVideo&&!IsWeb&&core!=null&&swapTcs==null;}}
 string Kind {get {return IsVideo?"MP4":IsWeb?"网页":"PKG";}}

 public ScenePlayer(Item value,string display){
  item=value;
  UsesMpv=IsVideo&&VideoBackend=="mpv"&&MpvAvailable;
  usesNativeVideo=IsVideo&&!UsesMpv&&VideoBackend!="webview2";
  if(!IsVideo&&!IsWeb)MaterialIndex();
  log=LogPath(value);
 }

 static string LogPath(Item value){
  return Path.Combine(AppPaths.Data,value==null?"scene-standby.log":(value.Type=="video"?"video-":value.Type=="web"?"web-":"scene-")+LogName(value.File)+".log");
 }

 static string LogName(string file){
  if(String.IsNullOrEmpty(file))return "unknown";
  string dirPath=Path.GetDirectoryName(file);
  string dir=String.IsNullOrEmpty(dirPath)?"":Path.GetFileName(dirPath);
  string name=String.IsNullOrEmpty(dir)||dir.Equals("pkg",StringComparison.OrdinalIgnoreCase)||dir.Equals("mp4",StringComparison.OrdinalIgnoreCase)||dir.Equals("html",StringComparison.OrdinalIgnoreCase)?Path.GetFileNameWithoutExtension(file):dir;
  if(String.IsNullOrEmpty(name))name=Path.GetFileNameWithoutExtension(file);
  if(String.IsNullOrEmpty(name))return "unknown";
  var invalid=Path.GetInvalidFileNameChars();
  return new string(name.Select(c=>Array.IndexOf(invalid,c)>=0?'_':c).ToArray());
 }

 static string ProjectName(string file){var json=Path.ChangeExtension(file,".json");return File.Exists(json)?Path.GetFileName(json):null;}

 void Write(string line){AppLog.Write(log,DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff")+" "+line);}
 void WriteTo(Item target,string line){AppLog.Write(LogPath(target),DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff")+" "+line);}

 public async Task Initialize(IntPtr host,int width,int height){
  hostHwnd=host;hostW=Math.Max(1,width);hostH=Math.Max(1,height);
  if(IsVideo&&UsesMpv){
   mpv=new MpvPlayer(item.File,host);
   mpv.Report=delegate(string error){
    if(disposed)return;
    if(error!=null){Fail(error);return;}
    Ready=true;if(paused.HasValue)Pause(paused.Value);
    if(Report!=null)Report("MP4 / mpv 首帧已就绪。");
   };
   await mpv.Initialize();
   return;
  }
  if(IsVideo&&usesNativeVideo){
   var mf=new MfVideoPlayer(item.File,host,hostW,hostH);
   nativeVideo=mf;
   var initTcs=new TaskCompletionSource<string>();
   mf.Report=delegate(string error){
    if(disposed)return;
    if(!initTcs.Task.IsCompleted){initTcs.TrySetResult(error);return;}
    if(error!=null)Fail(error);
   };
   var initTask=mf.Initialize();
   string mfError=await initTcs.Task;
   if(disposed)return;
   if(mfError==null){
    Ready=true;
    if(paused.HasValue)Pause(paused.Value);
    Write("READY native-mf "+hostW+"x"+hostH);
    if(Report!=null)Report("MP4 首帧已就绪（原生硬件解码）。");
    return;
   }
   // Native codec unavailable (e.g. missing HEVC/AV1 extension): fall back seamlessly to WebView2.
   Write("NATIVE-MF fallback to WebView2: "+mfError);
   usesNativeVideo=false;
   nativeVideo=null;
   try{mf.Dispose();}catch{}
  }
  await InitializeWebView();
 }

 async Task InitializeWebView(){
  try{
   CoreWebView2Controller ctrl=null;
   for(int attempt=1;ctrl==null;attempt++){
    Write("INIT acquire-shared-environment");
    var slot=AcquireEnvironment();
    envSlot=slot;
    var env=await slot.Task;
    if(disposed)return;
    Write("INIT create-controller "+hostW+"x"+hostH+" profile="+Path.GetFileName(slot.Profile));
    try{ctrl=await env.CreateCoreWebView2ControllerAsync(hostHwnd);}
    catch(System.Runtime.InteropServices.COMException ex){
     // 0x8007139F ERROR_INVALID_STATE: this browser refuses new controllers. Retire it and retry once in a fresh one.
     if(ex.HResult!=unchecked((int)0x8007139F)||attempt>=2)throw;
     Write("INIT environment refused controller (0x8007139F); retrying in a fresh environment");
     RetireEnvironment(slot);
     if(envSlot==slot){envSlot=null;ReleaseEnvironment(slot);}
     if(disposed)return;
    }
   }
   if(disposed){try{ctrl.Close();}catch{}return;}
   controller=ctrl;
   controller.DefaultBackgroundColor=Color.Black;
   controller.Bounds=new Rectangle(0,0,hostW,hostH);
   controller.IsVisible=true;
   core=controller.CoreWebView2;

   try{core.MemoryUsageTargetLevel=CoreWebView2MemoryUsageTargetLevel.Low;}catch{}
   try{core.IsMuted=true;}catch{}
   core.Settings.AreDefaultContextMenusEnabled=false;
   core.Settings.AreDevToolsEnabled=false;
   core.Settings.IsStatusBarEnabled=false;
   core.Settings.AreHostObjectsAllowed=false;
   core.Settings.IsZoomControlEnabled=false;
   try{core.Settings.IsGeneralAutofillEnabled=false;core.Settings.IsPasswordAutosaveEnabled=false;core.Settings.IsPinchZoomEnabled=false;core.Settings.IsBuiltInErrorPageEnabled=false;}catch{}

   core.SetVirtualHostNameToFolderMapping(AppHost,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"scene"),CoreWebView2HostResourceAccessKind.DenyCors);
   MapMedia();
   core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
   core.WebResourceRequested+=Resource;
   core.PermissionRequested+=delegate(object sender,CoreWebView2PermissionRequestedEventArgs e){e.State=CoreWebView2PermissionState.Deny;};
   core.NewWindowRequested+=delegate(object sender,CoreWebView2NewWindowRequestedEventArgs e){e.Handled=true;};
   core.DownloadStarting+=delegate(object sender,CoreWebView2DownloadStartingEventArgs e){e.Cancel=true;};
   core.NavigationStarting+=delegate(object sender,CoreWebView2NavigationStartingEventArgs e){
    if(!e.Uri.StartsWith("https://awall.local/",StringComparison.OrdinalIgnoreCase)&&!(IsWeb&&e.Uri.StartsWith("https://"+MediaHost+"/",StringComparison.OrdinalIgnoreCase)))e.Cancel=true;
   };
   core.ProcessFailed+=delegate(object sender,CoreWebView2ProcessFailedEventArgs e){Fail("WebView2: "+e.ProcessFailedKind);};
   core.WebMessageReceived+=OnWebMessage;
   core.NavigationCompleted+=delegate(object sender,CoreWebView2NavigationCompletedEventArgs e){
    Write("NAV completed ok="+e.IsSuccess+" status="+e.WebErrorStatus);
    if(IsWeb&&!e.IsSuccess&&!Ready)Fail("网页加载失败："+e.WebErrorStatus);
    if(IsWeb&&e.IsSuccess&&Ready&&paused.HasValue){appliedPause=null;Pause(paused.Value);}
   };

   if(IsWeb){
    string shim=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"scene","web-shim.js");
    if(!File.Exists(shim))throw new FileNotFoundException("缺少 scene\\web-shim.js，请重新构建。",shim);
    await core.AddScriptToExecuteOnDocumentCreatedAsync("window.__awallProps="+WebProperties.Json(WebProperties.Values(item))+";");
    if(disposed)return;
    await core.AddScriptToExecuteOnDocumentCreatedAsync(File.ReadAllText(shim,Encoding.UTF8));
    if(disposed)return;
    Write("WEB navigate "+item.File);
    core.Navigate("https://"+MediaHost+"/"+Uri.EscapeDataString(Path.GetFileName(item.File)));
    return;
   }
   core.Navigate(IsVideo?"https://awall.local/video.html":"https://awall.local/index.html?localAssets=1");
  }catch(Exception ex){Write("INIT EXCEPTION "+ex);Fail(ex.Message);}
 }

 void MapMedia(){
  if(mediaMapped||item==null||disposed||core==null)return;
  core.SetVirtualHostNameToFolderMapping(MediaHost,Path.GetDirectoryName(item.File),CoreWebView2HostResourceAccessKind.Allow);
  mediaMapped=true;
 }

 public void Resize(int width,int height){
  hostW=Math.Max(1,width);hostH=Math.Max(1,height);
  if(disposed)return;
  if(nativeVideo!=null){nativeVideo.Resize(hostW,hostH);return;}
  if(controller!=null)try{controller.Bounds=new Rectangle(0,0,hostW,hostH);}catch{}
 }

 void OnWebMessage(object sender,CoreWebView2WebMessageReceivedEventArgs e){
  if(disposed)return;
  if(!e.Source.StartsWith("https://awall.local/",StringComparison.OrdinalIgnoreCase)&&!(IsWeb&&e.Source.StartsWith("https://"+MediaHost+"/",StringComparison.OrdinalIgnoreCase)))return;
  try{
   var msg=new JavaScriptSerializer(){MaxJsonLength=4*1024*1024}.Deserialize<Dictionary<string,object>>(e.WebMessageAsJson);
   string type=Convert.ToString(msg["type"]);
   object val=msg.ContainsKey("value")?msg["value"]:null;
   if(IsWeb&&type!="ready"&&type!="diagnostic")return;
   if(type=="boot"){
    if(booted)return;booted=true;Write("BOOT");
    if(item!=null)SendLoad();
   }else if(type=="ready"){
    if(Ready||Failed)return;
    Ready=true;ReadyInfo=new JavaScriptSerializer().Serialize(val);
    if(paused.HasValue)Pause(paused.Value);
    if(IsWeb&&pendingProps.Count>0)FlushProperties();
    Write("READY "+ReadyInfo);
    if(Report!=null)Report(IsVideo?"MP4 首帧已就绪（WebView2 播放器）。":Kind+" 首帧已就绪；诊断警告 "+Warnings+" 条。");
   }else if(type=="swapped"||type=="swap-error"){
    SwapMessage(type,val);
   }else if(type=="error"){
    Fail(Convert.ToString(val));
   }else if(type=="diagnostic"&&swapItem!=null&&(val as Dictionary<string,object>)!=null&&(val as Dictionary<string,object>).ContainsKey("swap")){
    var sd=(Dictionary<string,object>)val;WriteTo(swapItem,Convert.ToString(sd["level"])+" "+Convert.ToString(sd["message"]));
   }else if(type=="diagnostic"){
    var d=val as Dictionary<string,object>;
    if(d!=null){
     string level=Convert.ToString(d["level"]);string message=Convert.ToString(d["message"]);
     if(level=="warn"){if(!warnings.Add(message))return;Warnings=warnings.Count;if(Report!=null)Report(Kind+" 兼容性警告 "+Warnings+" 条："+message);}
     Write(level+" "+message);
    }
   }
  }catch(Exception ex){Write("MESSAGE "+ex.Message);}
 }

 async void SendLoad(){
  try{
   int pkgId=0;string[] fonts=null;bool streamPkg=false;
   if(IsPkg){
    var archive=await Task.Run(delegate{return PkgArchive.Open(item.File);});
    if(disposed)return;
    if(archive!=null){
     pkgId=++currentPkgId;
     lock(pkgArchives)pkgArchives[pkgId]=archive;
     fonts=archive.Fonts.ToArray();
     streamPkg=true;
     Write("PKGINDEX id="+pkgId+" fileSize="+archive.FileSize+" fonts="+fonts.Length);
    }
   }
   if(disposed||core==null)return;
   core.PostWebMessageAsJson(new JavaScriptSerializer().Serialize(new{
    type="load",
    video=IsVideo?Path.GetFileName(item.File):null,
    pkg=IsPkg?Path.GetFileName(item.File):null,
    project=IsPkg?ProjectName(item.File):null,
    streamPkg=streamPkg,
    pkgId=pkgId,
    fonts=fonts,
    quality=PkgQuality
   }));
  }catch(Exception ex){Write("LOAD "+ex.Message);}
 }

 // ---- In-page PKG swap (zero new browser / controller creation)
 void EndSwap(TaskCompletionSource<bool> tcs,bool ok,string error){
  if(tcs==null||swapTcs!=tcs)return;
  if(!ok){
   LastSwapError=error??"未知错误";
   if(swapItem!=null)WriteTo(swapItem,"SWAP failed "+LastSwapError);
   if(swapHost!=null&&core!=null)try{core.ClearVirtualHostNameToFolderMapping(swapHost);}catch{}
   lock(pkgArchives)pkgArchives.Remove(swapId);
  }
  swapHost=null;swapItem=null;swapTcs=null;tcs.TrySetResult(ok);
 }

 public async Task<bool> Swap(Item next){
  if(!CanSwap||next==null||next.Type!="scene")return false;
  EnsureResumed();
  int id=++swapId;var tcs=new TaskCompletionSource<bool>();swapTcs=tcs;swapItem=next;LastSwapError="";
  string host="w"+id+"."+AppHost;swapHost=host;
  bool pkg=Path.GetExtension(next.File).Equals(".pkg",StringComparison.OrdinalIgnoreCase);
  WriteTo(next,"SWAP start id="+id+" from "+item.File);
  try{
   core.SetVirtualHostNameToFolderMapping(host,Path.GetDirectoryName(next.File),CoreWebView2HostResourceAccessKind.Allow);
   bool streamPkg=false;string[] fonts=null;
   if(pkg){
    var archive=await Task.Run(delegate{return PkgArchive.Open(next.File);});
    if(disposed||swapTcs!=tcs){
     if(core!=null)try{core.ClearVirtualHostNameToFolderMapping(host);}catch{}
     return false;
    }
    if(archive!=null){
     lock(pkgArchives)pkgArchives[id]=archive;
     fonts=archive.Fonts.ToArray();
     streamPkg=true;
    }
   }
   if(disposed||swapTcs!=tcs||core==null){
    lock(pkgArchives)pkgArchives.Remove(id);
    if(core!=null)try{core.ClearVirtualHostNameToFolderMapping(host);}catch{}
    return false;
   }
   core.PostWebMessageAsJson(new JavaScriptSerializer().Serialize(new{
    type="swap",id=id,pkg=pkg?Path.GetFileName(next.File):null,project=pkg?ProjectName(next.File):null,
    streamPkg=streamPkg,pkgId=id,fonts=fonts,mediaBase="https://"+host,quality=PkgQuality
   }));
  }catch(Exception ex){EndSwap(tcs,false,ex.Message);return false;}
  if(await Task.WhenAny(tcs.Task,Task.Delay(60000))!=tcs.Task)EndSwap(tcs,false,"同页切换超时");
  return tcs.Task.IsCompleted&&tcs.Task.Result;
 }

 void SwapMessage(string type,object val){
  var d=val as Dictionary<string,object>;if(d==null||!d.ContainsKey("id"))return;
  int id=Convert.ToInt32(d["id"]);if(swapTcs==null||id!=swapId)return;var tcs=swapTcs;
  if(type=="swap-error"){EndSwap(tcs,false,d.ContainsKey("message")?Convert.ToString(d["message"]):"");return;}
  string oldHost=mediaHost;int oldPkgId=currentPkgId;
  item=swapItem;log=LogPath(item);mediaHost=swapHost;currentPkgId=id;
  warnings.Clear();Warnings=0;ReadyInfo=new JavaScriptSerializer().Serialize(d.ContainsKey("info")?d["info"]:null);
  lock(pkgArchives){if(oldPkgId>0&&oldPkgId!=id)pkgArchives.Remove(oldPkgId);}
  if(oldHost!=null&&core!=null)try{core.ClearVirtualHostNameToFolderMapping(oldHost);}catch{}
  Write("SWAPPED id="+id+" "+ReadyInfo);
  swapHost=null;swapItem=null;swapTcs=null;tcs.TrySetResult(true);
 }

 // ---- WebView2 resource interception (shared assets, streamed PKG entries, allowlisted CDN)
 void Response(CoreWebView2WebResourceRequestedEventArgs e,byte[] bytes,string mime,int code,string cache="no-store"){
  if(core==null)return;
  e.Response=core.Environment.CreateWebResourceResponse(new MemoryStream(bytes),code,code==200?"OK":code==403?"Forbidden":"Not Found","Content-Type: "+mime+"\r\nAccess-Control-Allow-Origin: https://awall.local\r\nCache-Control: "+cache);
 }

 void Json(CoreWebView2WebResourceRequestedEventArgs e,object value){
  Response(e,Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(value)),"application/json",200);
 }

 void Resource(object s,CoreWebView2WebResourceRequestedEventArgs e){
  try{
   var uri=new Uri(e.Request.Uri);
   if(uri.Scheme=="https"&&(uri.Host==AppHost||uri.Host.EndsWith("."+AppHost,StringComparison.OrdinalIgnoreCase))){
    if(uri.Host.Equals("pkg."+AppHost,StringComparison.OrdinalIgnoreCase)){
     HandlePkgEntry(e,uri.AbsolutePath.TrimStart('/'));
     return;
    }
    if(uri.Host!=AppHost||!uri.AbsolutePath.StartsWith("/api/local-assets",StringComparison.Ordinal))return;
    string rel=Uri.UnescapeDataString(uri.AbsolutePath.Substring("/api/local-assets".Length)).TrimStart('/');
    if(rel==""){Json(e,new{ok=Directory.Exists(Assets),roots=new[]{new{id="we",dir="local"}}});return;}
    if(rel=="we/materials/index.json"){Deferred(e,MaterialIndex(),"application/json","max-age=31536000, immutable");return;}
    if(!rel.StartsWith("we/",StringComparison.Ordinal))throw new IOException("Unknown assets root");
    var path=Path.GetFullPath(Path.Combine(Assets,rel.Substring(3).Replace('/',Path.DirectorySeparatorChar)));
    string assetsPrefix=Assets.EndsWith(Path.DirectorySeparatorChar.ToString())?Assets:Assets+Path.DirectorySeparatorChar;
    if(!path.StartsWith(assetsPrefix,StringComparison.OrdinalIgnoreCase)){Response(e,new byte[0],"text/plain",404);return;}
    Deferred(e,ReadAsset(path),"application/octet-stream","max-age=31536000, immutable");return;
   }
   if(uri.Scheme=="data"||uri.Scheme=="blob"||uri.Scheme=="about")return;
   if(IsWeb&&WebCdn.Allowed(uri)&&e.Request.Method=="GET"){Cdn(e,uri);return;}
   if(IsWeb)Warn("已拦截外部资源 "+uri.Host+"（只放行 jsdelivr / unpkg / cdnjs 的库文件）");
   Response(e,new byte[0],"text/plain",403);
  }catch(Exception ex){Write("RESOURCE ERR "+e.Request.Uri+" "+ex.Message);try{Response(e,new byte[0],"text/plain",404);}catch{}}
 }

 void HandlePkgEntry(CoreWebView2WebResourceRequestedEventArgs e,string tail){
  int slash=tail.IndexOf('/');
  int id;
  if(slash<=0||!int.TryParse(tail.Substring(0,slash),out id)){Write("PKGENTRY bad-tail "+tail);Response(e,new byte[0],"text/plain",404);return;}
  string entryName=Uri.UnescapeDataString(tail.Substring(slash+1));
  PkgArchive archive;
  lock(pkgArchives){if(!pkgArchives.TryGetValue(id,out archive)){Write("PKGENTRY no-id "+id);Response(e,new byte[0],"text/plain",404);return;}}
  // Fast-path 404 in memory (zero disk I/O for missing optional files).
  if(!archive.Has(entryName)){Response(e,new byte[0],"text/plain",404);return;}
  Deferred(e,Task.Run(delegate{return archive.Read(entryName);}),"application/octet-stream","no-store");
 }

 async void Deferred(CoreWebView2WebResourceRequestedEventArgs e,Task<byte[]> work,string mime,string cache){
  CoreWebView2Deferral deferral=null;
  try{
   deferral=e.GetDeferral();
   byte[] bytes=null;try{bytes=await work;}catch(Exception ex){Write("DEFERRED WORK ERR "+ex.Message);}
   if(disposed||core==null)return;
   if(bytes==null)Response(e,new byte[0],"text/plain",404);
   else Response(e,bytes,mime,200,cache);
  }catch(Exception ex){Write("DEFERRED ERR "+ex.Message);}
  finally{if(deferral!=null)try{deferral.Complete();}catch{}}
 }

 async void Cdn(CoreWebView2WebResourceRequestedEventArgs e,Uri uri){
  CoreWebView2Deferral deferral=null;
  try{
   deferral=e.GetDeferral();
   var entry=await WebCdn.Get(uri);
   if(disposed||core==null)return;
   var env=core.Environment;
   string path=uri.AbsolutePath.Length>80?uri.AbsolutePath.Substring(0,77)+"...":uri.AbsolutePath;
   if(entry.Error!=null){Warn("CDN 资源不可用 "+uri.Host+path+"："+entry.Error);e.Response=env.CreateWebResourceResponse(new MemoryStream(),404,"Not Found","Access-Control-Allow-Origin: *");return;}
   if(entry.Location!=null){Write("CDN redirect "+uri.AbsoluteUri+" -> "+entry.Location);e.Response=env.CreateWebResourceResponse(new MemoryStream(),302,"Found","Location: "+entry.Location+"\r\nAccess-Control-Allow-Origin: *");return;}
   if(entry.Downloaded)Write("CDN downloaded "+uri.AbsoluteUri+" "+entry.Body.Length+" bytes");
   e.Response=env.CreateWebResourceResponse(new MemoryStream(entry.Body),200,"OK","Content-Type: "+entry.Mime+"\r\nAccess-Control-Allow-Origin: *\r\nCache-Control: max-age=31536000, immutable");
  }catch(Exception ex){Write("CDN "+uri.AbsoluteUri+" "+ex.Message);}
  finally{if(deferral!=null)try{deferral.Complete();}catch{}}
 }

 void Warn(string message){if(disposed||!warnings.Add(message))return;Warnings=warnings.Count;Write("warn "+message);if(Report!=null)Report(Kind+" 警告 "+Warnings+" 条："+message);}
 void Fail(string message){if(disposed)return;Failed=true;Ready=false;LastError=message;Write("ERROR "+message);if(Report!=null)Report(Kind+" 加载失败："+message);}

 // ---- Playback control, occlusion suspension, properties & pointer
 public async void Pause(bool value){
  paused=value;
  if(mpv!=null){mpv.Pause(value);return;}
  if(nativeVideo!=null){nativeVideo.Pause(value);return;}
  if(disposed||!Ready||core==null||pauseBusy)return;
  if(!value)EnsureResumed();
  if(suspended&&value){appliedPause=true;return;}
  pauseBusy=true;
  try{
   while(!disposed&&Ready&&core!=null&&appliedPause!=paused){
    bool desired=paused.Value;
    if(suspended&&desired){appliedPause=true;break;}
    await core.ExecuteScriptAsync("window.awallPause && window.awallPause("+(desired?"true":"false")+")");
    appliedPause=desired;
   }
  }catch(Exception ex){Write("PAUSE "+ex.Message);}
  finally{pauseBusy=false;}
 }

 // Desktop is completely hidden (fullscreen game/video, locked screen, or idle overlay):
 // after 2.5s of occlusion, hide & suspend the WebView2 renderer so CPU/GPU drop to 0% and RAM shrinks.
 public void SetOccluded(bool value){
  if(disposed||occluded==value)return;
  occluded=value;
  if(mpv!=null||nativeVideo!=null||core==null)return;
  if(!value){
   StopSuspendTimer();
   EnsureResumed();
  }else if(Ready){
   StopSuspendTimer();
   suspendTimer=new DispatcherTimer(TimeSpan.FromMilliseconds(2500),DispatcherPriority.Background,delegate{
    StopSuspendTimer();
    TrySuspendNow();
   },dispatcher);
   suspendTimer.Start();
  }
 }

 void StopSuspendTimer(){if(suspendTimer!=null){suspendTimer.Stop();suspendTimer=null;}}

 async void TrySuspendNow(){
  if(disposed||!occluded||!Ready||core==null||controller==null||suspended||swapTcs!=null)return;
  try{
   controller.IsVisible=false;
   bool ok=await core.TrySuspendAsync();
   if(!disposed&&occluded&&ok){suspended=true;Write("SUSPENDED");}
   else if(!disposed&&!occluded&&controller!=null){controller.IsVisible=true;try{core.Resume();}catch{}}
  }catch{}
 }

 void EnsureResumed(){
  StopSuspendTimer();
  if(disposed||core==null)return;
  if(suspended){
   suspended=false;
   try{core.Resume();}catch{}
   Write("RESUMED");
  }
  if(controller!=null)try{if(!controller.IsVisible)controller.IsVisible=true;}catch{}
 }

 public void SetProperty(string name,object value){
  if(!IsWeb||disposed)return;
  pendingProps[name]=value;
  FlushProperties();
 }

 async void FlushProperties(){
  if(propsBusy||!Ready||disposed||core==null||pendingProps.Count==0)return;
  EnsureResumed();
  propsBusy=true;
  try{
   while(pendingProps.Count>0&&!disposed&&core!=null){
    var batch=new Dictionary<string,object>(pendingProps);pendingProps.Clear();
    await core.ExecuteScriptAsync("window.awallProperties && window.awallProperties("+WebProperties.Json(batch)+")");
   }
  }catch(Exception ex){Write("PROPERTY "+ex.Message);}
  finally{propsBusy=false;}
 }

 // Deduplicated lightweight JSON message (avoids V8 re-parsing ExecuteScriptAsync strings at 20Hz).
 public void Pointer(double u,double v){
  if(!NeedsPointer||!Ready||disposed||paused==true||suspended||core==null)return;
  if(Math.Abs(u-lastPtrU)<0.0005&&Math.Abs(v-lastPtrV)<0.0005)return;
  lastPtrU=u;lastPtrV=v;
  try{
   string json="{\"type\":\"pointer\",\"u\":"+u.ToString("0.####",System.Globalization.CultureInfo.InvariantCulture)+",\"v\":"+v.ToString("0.####",System.Globalization.CultureInfo.InvariantCulture)+"}";
   core.PostWebMessageAsJson(json);
  }catch{}
 }

 public async Task<string> SnapshotPng(string path){
  if(mpv!=null)throw new InvalidOperationException("mpv 不支持 PNG 快照。");
  if(nativeVideo!=null)return await nativeVideo.Snapshot(path);
  if(disposed||!Ready||core==null)throw new InvalidOperationException(Kind+" 尚未显示首帧。");
  EnsureResumed();
  using(var file=File.Create(path))await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
  return path;
 }

 public async Task<string> Snapshot(string path){
  if(mpv!=null)return await mpv.Snapshot(path);
  if(nativeVideo!=null)return await nativeVideo.Snapshot(path);
  if(disposed||!Ready||core==null)throw new InvalidOperationException(Kind+" 尚未显示首帧。");
  EnsureResumed();
  using(var file=File.Create(path))await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg,file);
  return path;
 }

 public async Task<Bitmap> CaptureFrame(){
  if(mpv!=null)return await mpv.CaptureFrame();
  if(nativeVideo!=null)return await nativeVideo.CaptureFrame();
  if(disposed||!Ready||core==null)throw new InvalidOperationException(Kind+" 尚未显示首帧。");
  EnsureResumed();
  using(var stream=new MemoryStream()){
   var capture=core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg,stream);
   if(await Task.WhenAny(capture,closed.Task)!=capture)throw new ObjectDisposedException("ScenePlayer");
   await capture;
   if(disposed)throw new ObjectDisposedException("ScenePlayer");
   stream.Position=0;
   using(var img=Image.FromStream(stream,false,false))return new Bitmap(img);
  }
 }

 public async Task SeekNearEnd(){
  if(mpv!=null){await mpv.SeekNearEnd();return;}
  if(nativeVideo!=null){await nativeVideo.SeekNearEnd();return;}
  if(IsWeb||core==null)return;
  EnsureResumed();
  await core.ExecuteScriptAsync("if(isFinite(video.duration)&&video.duration>0.2)video.currentTime=Math.max(0,video.duration-0.2)");
 }

 public async Task<string> Stats(){
  if(mpv!=null)return await mpv.Stats();
  if(nativeVideo!=null)return await nativeVideo.Stats();
  if(core==null)return "null";
  EnsureResumed();
  return await core.ExecuteScriptAsync("window.awallStats && window.awallStats()");
 }

 public void Dispose(){
  if(disposed)return;
  disposed=true;Ready=false;Report=null;
  StopSuspendTimer();
  closed.TrySetResult(true);
  if(swapTcs!=null){var t=swapTcs;swapTcs=null;t.TrySetResult(false);}
  lock(pkgArchives)pkgArchives.Clear();
  try{if(mpv!=null){mpv.Dispose();mpv=null;}}catch{}
  try{if(nativeVideo!=null){nativeVideo.Dispose();nativeVideo=null;}}catch{}
  var ctrl=controller;controller=null;core=null;
  if(ctrl!=null)try{ctrl.Close();}catch{}
  var slot=envSlot;envSlot=null;
  ReleaseEnvironment(slot);
 }
}
}
