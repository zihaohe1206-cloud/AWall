using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace AWall {
// Wallpaper playback controller: plans per display, transitions with covers and rollback,
// PKG in-page swap, per-screen pause & occlusion suspend rules, power/session recovery,
// rotation, static/snapshot routes, and saved layout.
public partial class WallpaperService {
 readonly Dispatcher dispatcher=Dispatcher.CurrentDispatcher;
 readonly string data=AppPaths.Data;

 // ---- Set by the host before Start()
 public bool TestMode;
 public Func<List<Item>> Library;
 public string LibraryRoot=AppPaths.DefaultWallpaperRoot;

 // ---- Events for the UI
 public event Action<string> Status;
 public event Action Changed;
 public event Action RotationChanged;
 public event Action DisplaysChanged;
 public event Action LibraryChanged;
 public event Action<Item> PreviewSaved;
 public event Action<Item> Restoring;

 // ---- Playback state
 List<Player> players=new List<Player>(),previousPlayers=new List<Player>();
 bool transitioning,fading,previousManualPause,swapping,manualPause,locked,sleeping,coveredNow,overlayActive,exiting,recoveryBusy,pauseWhenCovered=true,syncLockBusy;
 DispatcherTimer transitionTimer,fadeTimer,timer,pointerTimer,trimTimer;
 List<TransitionCover> covers=new List<TransitionCover>();
 CancellationTokenSource transitionCts;
 int transitionVersion,recoveryAttempts;
 Dictionary<string,Item> recoveryPlan,pendingPlan;
 DateTime nextRecovery;
 Stopwatch transitionClock;
 Dictionary<string,Item> layout=new Dictionary<string,Item>(),previousLayout=new Dictionary<string,Item>();
 HashSet<Player> kept=new HashSet<Player>(),announced=new HashSet<Player>();
 Action finishTransition;
 string topology=ScreenTopology();
 string lastUiStateKey;
 System.Drawing.Point lastCursorPos=new System.Drawing.Point(int.MinValue,int.MinValue);

 // ---- Read-only state for the UI and commands
 public Item Current {get {return PrimaryItem(layout);}}
 public IReadOnlyDictionary<string,Item> Layout {get {return layout;}}
 public bool Paused {get {return manualPause;}}
 public bool Loading {get {return transitioning||swapping;}}
 public bool Active {get {return Current!=null||players.Count>0||previousPlayers.Count>0||statics.Count>0||transitioning||swapping;}}
 public bool HasPlayers {get {return players.Count>0;}}
 public bool HasVideo {get {return players.Any(p=>p.Item!=null&&p.Item.Type=="video");}}
 public bool HasScene {get {return players.Any(p=>p.Item!=null&&p.Item.Type=="scene");}}
 public bool PauseWhenCovered {get {return pauseWhenCovered;}}
 public bool OverlayActive {get {return overlayActive;}}
 public void SetOverlayActive(bool value){if(overlayActive==value)return;overlayActive=value;Tick();}

 // ---- For the self-tests (Diagnostics)
 internal List<Player> Players {get {return players;}}
 internal List<Player> PreviousPlayers {get {return previousPlayers;}}
 internal List<TransitionCover> Covers {get {return covers;}}
 internal bool Transitioning {get {return transitioning;}}
 internal Dictionary<string,Item> RecoveryPlan {set {recoveryPlan=value;}}

 List<Item> Items {get {var source=Library;var list=source==null?null:source();return list??new List<Item>();}}
 void Say(string message){var handler=Status;if(handler!=null)handler(message);}
 void Notify(){var handler=Changed;if(handler!=null)handler();}

 public void TransitionLog(string phase){
  AppLog.Write(Path.Combine(data,"transitions.log"),DateTime.Now.ToString("s")+" version="+transitionVersion+" phase="+phase+" elapsedMs="+(transitionClock==null?0:transitionClock.ElapsedMilliseconds));
 }

 // ---- Lifecycle
 public void Start(){
  SystemEvents.SessionSwitch+=SessionChanged;
  SystemEvents.DisplaySettingsChanged+=DisplayChanged;
  SystemEvents.PowerModeChanged+=PowerChanged;
  timer=new DispatcherTimer(){Interval=TimeSpan.FromSeconds(2)};
  timer.Tick+=delegate{Tick();RotationTick();StaticTick();};
  timer.Start();
  pointerTimer=new DispatcherTimer(){Interval=TimeSpan.FromMilliseconds(50)};
  pointerTimer.Tick+=delegate{ForwardPointer();};
  SyncPointerTimer();
 }

 public void StopTimers(){if(timer!=null)timer.Stop();if(pointerTimer!=null)pointerTimer.Stop();StopTrimTimer();}

 public void Shutdown(){
  exiting=true;StopTimers();
  SystemEvents.SessionSwitch-=SessionChanged;
  SystemEvents.DisplaySettingsChanged-=DisplayChanged;
  SystemEvents.PowerModeChanged-=PowerChanged;
  SaveLayout();
  StopPlayback(false);
 }

 bool ShouldRunPointerTimer(){
  if(exiting||manualPause||locked||sleeping||overlayActive)return false;
  for(int i=0;i<players.Count;i++){
   var p=players[i];
   if(!p.IsClosed&&p.Ready&&p.Scene!=null&&p.Scene.NeedsPointer)return true;
  }
  return false;
 }

 void SyncPointerTimer(){
  if(pointerTimer==null)return;
  bool want=ShouldRunPointerTimer();
  if(want&&!pointerTimer.IsEnabled)pointerTimer.Start();
  else if(!want&&pointerTimer.IsEnabled)pointerTimer.Stop();
 }

 void ForwardPointer(){
  if(!ShouldRunPointerTimer()){SyncPointerTimer();return;}
  var cursor=Forms.Cursor.Position;
  if(cursor==lastCursorPos)return;
  lastCursorPos=cursor;
  for(int i=0;i<players.Count;i++){
   var p=players[i];
   if(p.IsClosed||!p.Ready||p.Scene==null||!p.Scene.NeedsPointer)continue;
   var b=p.Monitor.Bounds;
   if(b.Contains(cursor))p.Scene.Pointer((double)(cursor.X-b.Left)/b.Width,(double)(cursor.Y-b.Top)/b.Height);
  }
 }

 void ScheduleMemoryTrim(){
  if(exiting)return;
  StopTrimTimer();
  trimTimer=new DispatcherTimer(TimeSpan.FromMilliseconds(1200),DispatcherPriority.Background,delegate{
   StopTrimTimer();
   if(!exiting&&!transitioning&&!swapping)Native.TrimMemory(true);
  },dispatcher);
  trimTimer.Start();
 }
 void StopTrimTimer(){if(trimTimer!=null){trimTimer.Stop();trimTimer=null;}}

 // ---- Display helpers
 public static bool SameItem(Item a,Item b){return a!=null&&b!=null&&a.Type==b.Type&&String.Equals(a.File,b.File,StringComparison.OrdinalIgnoreCase);}
 public static string ItemKey(Item item){return item==null?"":item.Type+"|"+(item.File??"").ToLowerInvariant();}
 public static Forms.Screen[] OrderedScreens(){return Forms.Screen.AllScreens.OrderBy(x=>x.Bounds.Left).ThenBy(x=>x.Bounds.Top).ToArray();}
 static string ScreenTopology(){return String.Join(";",Forms.Screen.AllScreens.Select(x=>x.DeviceName+":"+x.Bounds+":"+x.Primary));}

 static Item PrimaryItem(Dictionary<string,Item> plan){
  if(plan==null||plan.Count==0)return null;Item item;
  foreach(var s in Forms.Screen.AllScreens.OrderByDescending(x=>x.Primary).ThenBy(x=>x.Bounds.Left))if(plan.TryGetValue(s.DeviceName,out item)&&item!=null)return item;
  return plan.Values.FirstOrDefault(x=>x!=null);
 }

 // Keeps only currently connected screens present in `plan`.
 static Dictionary<string,Item> FilterPlan(Dictionary<string,Item> plan,Forms.Screen[] screens){
  var result=new Dictionary<string,Item>();
  if(plan==null||plan.Count==0||screens.Length==0)return result;
  foreach(var s in screens){Item item;if(plan.TryGetValue(s.DeviceName,out item)&&item!=null)result[s.DeviceName]=item;}
  if(result.Count==0){
   var fallback=PrimaryItem(plan);
   if(fallback!=null)foreach(var s in screens)result[s.DeviceName]=fallback;
  }
  return result;
 }

 internal static Dictionary<string,Item> Uniform(Item item){var plan=new Dictionary<string,Item>();foreach(var s in Forms.Screen.AllScreens)plan[s.DeviceName]=item;return plan;}
 static Dictionary<string,Item> LayoutOf(IEnumerable<Player> list){var result=new Dictionary<string,Item>();foreach(var p in list)if(p.Item!=null&&!p.IsClosed)result[p.Monitor.DeviceName]=p.Item;return result;}

 // Target == null sets every screen to `item`. Target == device sets ONLY that screen while
 // keeping every other screen untouched (whether managed by AWall or left as Windows' own wallpaper).
 Dictionary<string,Item> PlanFor(Item item,string target){
  var screens=Forms.Screen.AllScreens;
  if(target!=null&&!screens.Any(s=>s.DeviceName==target))target=null;
  var plan=new Dictionary<string,Item>();
  if(target==null){
   foreach(var s in screens)plan[s.DeviceName]=item;
   return plan;
  }
  foreach(var s in screens){
   if(s.DeviceName==target){plan[s.DeviceName]=item;continue;}
   Item keep;
   if(layout.TryGetValue(s.DeviceName,out keep)&&keep!=null)plan[s.DeviceName]=keep;
  }
  return plan;
 }

 bool Healthy(Player p,Forms.Screen[] screens){return !p.IsClosed&&p.Ready&&!p.Failed&&screens.Any(s=>s.DeviceName==p.Monitor.DeviceName&&s.Bounds==p.Monitor.Bounds);}

 bool PlayingPlan(Dictionary<string,Item> plan){
  var screens=Forms.Screen.AllScreens;
  var targetScreens=screens.Where(s=>plan.ContainsKey(s.DeviceName)&&plan[s.DeviceName]!=null).ToArray();
  if(targetScreens.Length==0)return false;
  var live=targetScreens.Where(s=>IsLive(plan[s.DeviceName])).ToArray();
  return players.Count==live.Length
   &&players.All(p=>Healthy(p,screens)&&live.Any(s=>s.DeviceName==p.Monitor.DeviceName)&&SameItem(p.Item,plan[p.Monitor.DeviceName]))
   &&targetScreens.Where(s=>!IsLive(plan[s.DeviceName])).All(s=>StaticShows(s.DeviceName,plan[s.DeviceName]))
   &&statics.Keys.All(k=>targetScreens.Any(s=>s.DeviceName==k&&!IsLive(plan[k])));
 }

 static string PlanTitle(Dictionary<string,Item> plan){var distinct=plan.Values.GroupBy(x=>ItemKey(x)).Select(g=>g.First()).ToList();return distinct.Count==0?"":distinct.Count==1?distinct[0].Title:distinct.Count+" 个壁纸";}

 // ---- Applying wallpapers
 public async Task ApplyChosenAsync(Item item,string target){
  if(item==null)return;recoveryPlan=null;recoveryAttempts=0;ResetRotationClock();
  await ApplyPlanAsync(false,PlanFor(item,target));
 }
 public async Task ApplyItemAsync(Item item,string target,bool force=false){if(item==null)return;await ApplyPlanAsync(force,PlanFor(item,target));}
 public async Task ReloadAsync(){await ApplyPlanAsync(true,new Dictionary<string,Item>(layout));}

 async Task ApplyPlanAsync(bool force,Dictionary<string,Item> requestedPlan){
  var screens=Forms.Screen.AllScreens;
  var plan=FilterPlan(requestedPlan,screens);
  if(plan.Count==0)return;
  foreach(var check in plan.Values.Distinct()){if(!check.Supported){Say("不支持的素材类型："+check.Type);return;}if(!File.Exists(check.File))throw new Exception("素材入口文件不存在："+check.Title);}
  if(!force&&!transitioning&&PlayingPlan(plan)){Say("当前壁纸已在播放。");return;}

  // PKG -> PKG in-page swap: zero new WebView2 controller or cover capture.
  if(!force&&swapping){if(plan.Values.All(x=>x.Type=="scene")){pendingPlan=plan;Say("正在切换中，稍后加载："+PlanTitle(plan));return;}pendingPlan=null;}
  if(!force&&!transitioning&&!swapping&&players.Count>0&&players.All(p=>Healthy(p,screens))){
   var planLiveScreens=screens.Where(s=>plan.ContainsKey(s.DeviceName)&&IsLive(plan[s.DeviceName])).ToArray();
   if(players.Count==planLiveScreens.Length&&players.All(p=>planLiveScreens.Any(s=>s.DeviceName==p.Monitor.DeviceName))){
    var changed=players.Where(p=>!SameItem(p.Item,plan[p.Monitor.DeviceName])).ToList();
    if(changed.Count>0&&changed.All(p=>p.Scene.CanSwap&&plan[p.Monitor.DeviceName].Type=="scene")){await SwapAsync(changed,plan);return;}
   }
  }

  CancelTransition();
  transitionClock=Stopwatch.StartNew();TransitionLog("begin");
  int version=++transitionVersion;previousManualPause=manualPause;
  var cts=new CancellationTokenSource();transitionCts=cts;

  var targetScreens=screens.Where(s=>plan.ContainsKey(s.DeviceName)).ToArray();
  var liveScreens=targetScreens.Where(s=>IsLive(plan[s.DeviceName])).ToArray();
  var staticScreens=targetScreens.Where(s=>!IsLive(plan[s.DeviceName])).ToArray();
  var keep=new HashSet<Player>();
  if(!force&&!swapping)foreach(var p in players)if(Healthy(p,screens)&&Native.IsWindow(p.Handle)&&plan.ContainsKey(p.Monitor.DeviceName)&&IsLive(plan[p.Monitor.DeviceName])&&SameItem(p.Item,plan[p.Monitor.DeviceName]))keep.Add(p);
  var fresh=liveScreens.Where(s=>!keep.Any(p=>p.Monitor.DeviceName==s.DeviceName)).ToArray();
  var freshStatic=staticScreens.Where(s=>force||!StaticShows(s.DeviceName,plan[s.DeviceName])).ToArray();
  var changing=fresh.Concat(freshStatic).ToArray();
  if(keep.Count>0)TransitionLog("kept "+keep.Count+" display(s)");
  if(staticScreens.Length>0)TransitionLog("static "+staticScreens.Length+" display(s), "+freshStatic.Length+" to set");

  previousPlayers=players.Where(p=>!keep.Contains(p)).ToList();previousLayout=layout;
  players=new List<Player>(keep);layout=plan;kept=keep;announced=new HashSet<Player>();manualPause=false;transitioning=true;
  var batch=players;bool coversReady=false;int liveCount=liveScreens.Length;
  var staticWork=new Task<string>[0];bool staticDone=true;

  Action finish=delegate{
   if(!coversReady||!staticDone||version!=transitionVersion||players!=batch||!transitioning||fading||batch.Count!=liveCount||!batch.All(x=>x.Ready))return;
   try{
    TransitionLog("all-content-ready");
    for(int i=0;i<freshStatic.Length;i++){
     var screen=freshStatic[i];
     CommitStatic(screen,plan[screen.DeviceName],staticWork[i].Result);
     foreach(var old in previousPlayers.Where(x=>x.Monitor.DeviceName==screen.DeviceName).ToArray()){previousPlayers.Remove(old);old.Close();}
    }
    if(freshStatic.Length>0)TransitionLog("system-wallpaper "+freshStatic.Length+" display(s)");
    foreach(var s in liveScreens)statics.Remove(s.DeviceName);
    foreach(var ready in batch)if(!keep.Contains(ready))ready.Present();
    TransitionLog("attached");
    foreach(var cover in covers)cover.Raise();
    StopTransitionTimer();
    BeginFade(batch,version);
   }catch(Exception e){CancelTransition();Say("桌面挂载失败，已恢复原壁纸："+e.Message);}
  };
  finishTransition=finish;
  transitionTimer=new DispatcherTimer(){Interval=TimeSpan.FromSeconds(60)};
  transitionTimer.Tick+=delegate{if(transitioning&&players==batch){CancelTransition();Say("壁纸加载超时，已保留原壁纸。");}};
  transitionTimer.Start();

  try{
   TransitionLog("capture-start");var oldBatch=previousPlayers.ToArray();
   var capture=Task.WhenAll(changing.Select(screen=>CaptureBackdrop(screen,oldBatch)).ToArray());
   if(freshStatic.Length>0){
    staticDone=false;
    staticWork=freshStatic.Select(s=>PrepareStatic(plan[s.DeviceName],s,cts.Token)).ToArray();
    WhenStaticReady(staticWork,version,delegate{staticDone=true;finish();});
   }
   TransitionLog("backends-start");
   foreach(var screen in fresh){
    var wanted=plan[screen.DeviceName];
    var p=new Player(wanted,screen);
    Hook(p);batch.Add(p);p.Show();
   }
   long readyAt=-1;
   while(!capture.IsCompleted){
    if(version!=transitionVersion){DisposeCapturedFrames(capture);return;}
    if(staticDone&&batch.Count==liveCount&&batch.All(x=>x.Ready)){
     if(readyAt<0)readyAt=transitionClock.ElapsedMilliseconds;
     else if(transitionClock.ElapsedMilliseconds-readyAt>=100)break;
    }
    await Task.WhenAny(capture,Task.Delay(25));
   }
   if(version!=transitionVersion){DisposeCapturedFrames(capture);return;}
   if(capture.IsCompleted&&!capture.IsFaulted&&!capture.IsCanceled){
    var frames=capture.Result;TransitionLog("capture-done");
    for(int i=0;i<changing.Length;i++){
     var cover=new TransitionCover(changing[i],frames[i]);
     covers.Add(cover);cover.Show();
    }
    await Task.Delay(30);
    if(version!=transitionVersion)return;
   }else{
    TransitionLog("covers-skipped capture-pending");
    DisposeCapturedFrames(capture);
   }
   foreach(var old in oldBatch)old.Pause(true);
   TransitionLog("covers-ready");
   coversReady=true;finish();
   var shown=changing.Length>0?plan[changing[0].DeviceName]:PrimaryItem(plan);
   var route=RouteOf(shown);
   Say((route==PresentRoute.SystemWallpaper?"正在设为系统壁纸：":route==PresentRoute.SnapshotToSystemWallpaper?"正在渲染网页快照：":shown.Type=="scene"?"正在加载 PKG：":shown.Type=="web"?"正在加载网页：":"正在加载 MP4：")+shown.Title+(screens.Length>1&&changing.Length<screens.Length?"（"+changing.Length+" 块显示器）":"")+"。锁屏图片需点击“同步锁屏快照”。");
  }catch{if(version!=transitionVersion)return;CancelTransition();throw;}
 }

 static void DisposeCapturedFrames(Task<Bitmap[]> capture){
  capture.ContinueWith(t=>{
   if(t.Status==TaskStatus.RanToCompletion&&t.Result!=null){
    foreach(var bmp in t.Result)if(bmp!=null)try{bmp.Dispose();}catch{}
   }else{var ignored=t.Exception;}
  });
 }

 void Hook(Player p){p.Report=delegate(string message){PlayerReport(p,message);};}

 void PlayerReport(Player p,string message){
  if(!players.Contains(p))return;
  if(p.Ready&&announced.Add(p))TransitionLog("backend-ready "+p.Monitor.DeviceName);
  Say(message);
  dispatcher.BeginInvoke(new Action(delegate{
   if(!players.Contains(p))return;
   var failed=players.FirstOrDefault(x=>x.Failed);
   if(failed!=null){
    string error=failed.LastError;
    if(transitioning){CancelTransition();Say("壁纸加载失败，已保留原壁纸："+error);}
    else{Stop();Say("壁纸播放器已退出："+error);}
    return;
   }
   var next=finishTransition;if(transitioning&&next!=null)next();
  }),DispatcherPriority.ContextIdle);
 }

 async Task<Bitmap> CaptureBackdrop(Forms.Screen screen,Player[] old){
  var p=old.FirstOrDefault(x=>x.Monitor.DeviceName==screen.DeviceName&&x.Ready&&!x.Failed&&Native.IsWindow(x.Handle));
  if(p!=null)try{return await p.CaptureFrame();}catch(Exception e){TransitionLog("capture-fallback: "+e.Message);}
  return await Task.Run(delegate{return StartupBackdrop.Capture(screen);});
 }

 void BeginFade(List<Player> batch,int version){
  TransitionLog("fade-start");fading=true;var elapsed=Stopwatch.StartNew();
  fadeTimer=new DispatcherTimer(){Interval=TimeSpan.FromMilliseconds(16)};
  fadeTimer.Tick+=delegate{
   if(version!=transitionVersion||players!=batch)return;
   try{
    if(batch.Any(x=>x.Failed)){CancelTransition();Say("新壁纸播放失败，已恢复原壁纸。");return;}
    double progress=Math.Min(1,elapsed.Elapsed.TotalMilliseconds/350.0);
    foreach(var cover in covers)cover.SetAlpha((byte)Math.Round(255*(1-progress)));
    if(progress<1&&covers.Count>0)return;
    CloseCovers();transitioning=false;StopFade();CancelTransitionCts();
    var old=previousPlayers;previousPlayers=new List<Player>();previousLayout=new Dictionary<string,Item>();kept=new HashSet<Player>();finishTransition=null;
    foreach(var retired in old)retired.Close();
    if(!players.Any(x=>x.Item!=null&&x.Item.Type=="scene"))ScenePlayer.ClearAssetCache();
    Tick();SyncPointerTimer();recoveryPlan=null;recoveryAttempts=0;SaveLayout();TransitionLog("complete");
    Say("壁纸切换完成。");AutoPreview();ScheduleMemoryTrim();
   }catch(Exception e){CancelTransition();Say("壁纸切换失败，已恢复原壁纸："+e.Message);}
  };
  fadeTimer.Start();
 }

 async Task SwapAsync(List<Player> targets,Dictionary<string,Item> plan){
  swapping=true;int version=++transitionVersion;var batch=players;
  transitionClock=Stopwatch.StartNew();TransitionLog("swap-begin "+targets.Count+" display(s)");
  Say("正在加载 PKG："+plan[targets[0].Monitor.DeviceName].Title+"（同页切换）。");
  bool[] results;
  try{results=await Task.WhenAll(targets.Select(p=>p.Scene.Swap(plan[p.Monitor.DeviceName])).ToArray());}
  finally{swapping=false;}
  var next=pendingPlan;pendingPlan=null;
  if(version!=transitionVersion||players!=batch)return;
  for(int i=0;i<targets.Count;i++)if(results[i])targets[i].Item=plan[targets[i].Monitor.DeviceName];
  layout=WithStatics(LayoutOf(players));
  if(results.All(x=>x)){manualPause=false;Tick();SaveLayout();TransitionLog("swap-complete");Say("壁纸切换完成。");ScheduleMemoryTrim();}
  else if(results.Any(x=>x)){TransitionLog("swap-partial rebuild");await ApplyPlanAsync(true,plan);return;}
  else{string error=String.Join("；",targets.Select(p=>p.Scene.LastSwapError).Where(x=>!String.IsNullOrEmpty(x)).Distinct().ToArray());TransitionLog("swap-failed "+error);Say("壁纸加载失败，已保留原壁纸："+error);}
  if(next!=null&&!PlayingPlan(next))await ApplyPlanAsync(false,next);
 }

 // Standby idle browsers are intentionally disabled to keep idle/MP4/static memory footprint minimal.
 public void ScheduleStandby(){}

 void CancelTransitionCts(){var c=transitionCts;transitionCts=null;if(c!=null){try{c.Cancel();}catch{}try{c.Dispose();}catch{}}}
 void StopFade(){if(fadeTimer!=null){fadeTimer.Stop();fadeTimer=null;}fading=false;}
 void CloseCovers(){var old=covers;covers=new List<TransitionCover>();foreach(var cover in old)cover.Close();}
 void StopTransitionTimer(){if(transitionTimer!=null){transitionTimer.Stop();transitionTimer=null;}}

 void CancelTransition(){
  if(!transitioning)return;TransitionLog("rollback");++transitionVersion;transitioning=false;finishTransition=null;
  CancelTransitionCts();StopTransitionTimer();StopFade();
  var pending=players;var restore=previousPlayers;var keep=kept;players=restore;manualPause=previousManualPause;
  previousPlayers=new List<Player>();previousLayout=new Dictionary<string,Item>();kept=new HashSet<Player>();
  try{
   foreach(var p in restore.ToArray()){
    try{if(!p.Ready||p.Failed||!Native.IsWindow(p.Handle))throw new InvalidOperationException("旧播放器已失效");p.Present();}
    catch(Exception e){TransitionLog("rollback-unavailable: "+e.Message);players.Remove(p);if(!p.IsClosed)p.Close();}
   }
  }finally{foreach(var p in pending)if(!keep.Contains(p)&&!p.IsClosed)p.Close();CloseCovers();}
  foreach(var p in keep){if(p.IsClosed||p.Failed){if(!p.IsClosed)p.Close();}else players.Add(p);}
  layout=WithStatics(LayoutOf(players));
  Tick();SyncPointerTimer();
 }

 // ---- Stop, pause
 public void Stop(){if(Current==null&&players.Count==0&&previousPlayers.Count==0&&statics.Count==0&&!transitioning&&!swapping){Notify();return;}StopPlayback(true);}

 internal void StopPlayback(bool clearLayout){
  recoveryPlan=null;recoveryAttempts=0;++transitionVersion;
  transitioning=false;swapping=false;pendingPlan=null;finishTransition=null;
  CancelTransitionCts();StopTransitionTimer();StopFade();CloseCovers();
  var all=previousPlayers.Concat(players).Distinct().ToArray();
  players=new List<Player>();previousPlayers=new List<Player>();
  layout=new Dictionary<string,Item>();previousLayout=new Dictionary<string,Item>();
  kept=new HashSet<Player>();statics.Clear();
  foreach(var p in all)p.Close();
  ScenePlayer.ClearAssetCache();
  SyncPointerTimer();
  if(clearLayout)try{File.Delete(LayoutPath);}catch(Exception e){Say("清除壁纸布局失败："+e.Message);}
  lastUiStateKey=null;
  Notify();
  Say("动态壁纸已停止。");
  ScheduleMemoryTrim();
 }

 public void SetPaused(bool value){manualPause=value;Tick();SyncPointerTimer();SaveLayout();}
 public void SetPauseWhenCovered(bool value){pauseWhenCovered=value;Tick();SaveLayout();}

 // ---- Every 2 s: pause rules, occlusion suspend, desktop health, recovery
 internal void Tick(){
  bool exclusive=false,hasFg=false;Native.Rect fgRect=new Native.Rect();
  if(pauseWhenCovered&&(players.Count>0||statics.Count>0))hasFg=Native.TryGetForegroundCoverage(out exclusive,out fgRect);
  TickCore(exclusive,hasFg,fgRect,false,false);
 }

 internal void Tick(bool covered){
  TickCore(covered,covered,new Native.Rect(),true,covered);
 }

 void TickCore(bool exclusive,bool hasFg,Native.Rect fgRect,bool forcedCover,bool forcedCoverValue){
  try{
   if(!transitioning&&(players.Any(p=>!Native.IsWindow(p.Handle))||(recoveryPlan!=null&&players.Count==0&&recoveryAttempts<5&&DateTime.UtcNow>=nextRecovery))){RebuildDesktop();return;}
   bool anyCovered=false;
   var allPlayers=previousPlayers.Count==0?players:previousPlayers.Concat(players).ToList();
   for(int i=0;i<allPlayers.Count;i++){
    var p=allPlayers[i];
    if(!Native.IsWindow(p.Handle))continue;
    if(p.ParentHandle!=IntPtr.Zero&&!DesktopHost.IsHealthy(p.ParentHandle))p.Attach();
    if(p.Ready){
     bool screenCovered=forcedCover?forcedCoverValue:(pauseWhenCovered&&Native.IsScreenCovered(p.Monitor,exclusive,hasFg,fgRect));
     if(screenCovered)anyCovered=true;
     bool occluded=locked||sleeping||screenCovered||overlayActive;
     bool shouldPause=(transitioning&&covers.Count>0&&previousPlayers.Contains(p))||manualPause||occluded;
     p.Pause(shouldPause);
     p.SetOccluded(occluded);
    }
   }
   if(players.Count==0&&statics.Count>0)anyCovered=forcedCover?forcedCoverValue:(pauseWhenCovered&&(exclusive||(hasFg&&Native.ForegroundCoversAnyScreen())));
   for(int i=0;i<covers.Count;i++){
    var cover=covers[i];
    if(!DesktopHost.IsHealthy(cover.ParentHandle))cover.Attach();
    cover.Raise();
   }
   coveredNow=anyCovered;
   SyncPointerTimer();
   // Only raise Changed when observable state actually changed (avoids 2s redundant UI refreshes).
   string key=(Current==null?"":ItemKey(Current))+"|"+layout.Count+"|"+players.Count+"|"+manualPause+"|"+transitioning+"|"+swapping+"|"+pauseWhenCovered;
   if(key!=lastUiStateKey){lastUiStateKey=key;Notify();}
  }catch(Exception e){Say("桌面恢复失败："+e.Message);}
 }

 public void ShellRestarted(){dispatcher.BeginInvoke(new Action(delegate{recoveryAttempts=0;nextRecovery=DateTime.MinValue;RebuildDesktop();}));}
 async void RebuildDesktop(){try{await RebuildDesktopAsync();}catch(Exception e){TransitionLog("rebuild-error "+e.Message);}}

 internal async Task RebuildDesktopAsync(){
  if(exiting||recoveryBusy)return;
  var plan=layout.Count>0?new Dictionary<string,Item>(layout):recoveryPlan;
  if(plan==null||plan.Count==0)return;
  recoveryPlan=plan;recoveryBusy=true;bool keepPause=manualPause;int version=transitionVersion;
  try{
   DesktopHost.Invalidate();
   var pending=ApplyPlanAsync(true,plan);version=transitionVersion;await pending;
   if(version==transitionVersion&&layout.Count>0){manualPause=keepPause;Tick();}
  }catch(Exception e){
   if(version==transitionVersion||Current==null){++recoveryAttempts;nextRecovery=DateTime.UtcNow.AddSeconds(Math.Min(10,recoveryAttempts*2));Say("等待 Windows 桌面恢复："+e.Message);}
  }finally{recoveryBusy=false;}
 }

 internal async Task WaitForTransition(){var started=Stopwatch.StartNew();while(transitioning&&started.Elapsed.TotalSeconds<65)await Task.Delay(25);if(transitioning)throw new Exception("切换未结束");}

 void SessionChanged(object s,SessionSwitchEventArgs e){
  dispatcher.BeginInvoke(new Action(delegate{
   if(e.Reason==SessionSwitchReason.SessionLock||e.Reason==SessionSwitchReason.ConsoleDisconnect||e.Reason==SessionSwitchReason.RemoteDisconnect)locked=true;
   else if(e.Reason==SessionSwitchReason.SessionUnlock||e.Reason==SessionSwitchReason.ConsoleConnect||e.Reason==SessionSwitchReason.RemoteConnect)locked=false;
   Tick();
  }));
 }

 void PowerChanged(object s,PowerModeChangedEventArgs e){
  dispatcher.BeginInvoke(new Action(delegate{
   if(e.Mode==PowerModes.Suspend){sleeping=true;Tick();}
   else if(e.Mode==PowerModes.Resume){
    sleeping=false;
    DesktopHost.Invalidate();
    Tick();
   }
  }));
 }

 void DisplayChanged(object s,EventArgs e){
  dispatcher.BeginInvoke(new Action(delegate{
   string next=ScreenTopology();
   if(next!=topology){
    topology=next;
    var handler=DisplaysChanged;if(handler!=null)handler();
    if(Current!=null||recoveryPlan!=null)RebuildDesktop();
   }
  }));
 }

 // ---- Things done with the playing wallpaper
 public async void SyncLock(){
  if(!CanSyncLock){Say("请先加载壁纸，再同步锁屏快照。");return;}
  if(syncLockBusy){Say("正在同步锁屏快照，请稍候。");return;}
  syncLockBusy=true;
  string tempImage=null;
  try{
   var primary=Forms.Screen.PrimaryScreen;
   string image=primary==null?null:StaticImage(primary.DeviceName);
   if(image==null){
    if(players.Count==0)image=statics.Values.First().Image;
    else{
     var p=players.FirstOrDefault(x=>x.Monitor.Primary)??players[0];
     tempImage=Path.Combine(data,"lock-"+Guid.NewGuid().ToString("N")+".jpg");
     image=await p.Snapshot(tempImage);
    }
   }
   Say("正在保存锁屏快照…");
   string result=Path.Combine(data,"lock-result.txt");
   int code=await LockScreen.Apply(image,result);
   Say(code==0?"锁屏静态快照已同步。Win+L 后显示图片，不播放视频。":"锁屏设置失败，详情见 "+result);
  }catch(Exception e){Say(e.Message);}
  finally{
   syncLockBusy=false;
   if(tempImage!=null)try{File.Delete(tempImage);}catch{}
  }
 }

 public void SetWebProperty(Item item,string name,object value){
  foreach(var p in players)if(p.Scene!=null&&SameItem(p.Item,item))p.Scene.SetProperty(name,value);
  // If this HTML wallpaper uses the snapshot route, schedule an immediate re-render with the new property.
  foreach(var pair in statics.ToArray())if(SameItem(pair.Value.Item,item)&&!pair.Value.Busy)RefreshStaticInBackground(pair.Key,pair.Value);
 }

 async void AutoPreview(){
  var item=Current;if(TestMode||item==null||item.Type!="web"||players.Count==0)return;
  if(!String.IsNullOrEmpty(item.Preview)&&File.Exists(item.Preview))return;
  string rootPrefix=LibraryRoot.EndsWith(Path.DirectorySeparatorChar.ToString())?LibraryRoot:LibraryRoot+Path.DirectorySeparatorChar;
  if(!Path.GetFullPath(item.File).StartsWith(rootPrefix,StringComparison.OrdinalIgnoreCase))return;
  try{
   await Task.Delay(1500);
   if(exiting||Current!=item||transitioning)return;
   var p=players.FirstOrDefault(x=>x.Monitor.Primary)??players[0];
   if(p.IsClosed||!p.Ready||p.Failed||!SameItem(p.Item,item))return;
   string target=Path.ChangeExtension(item.File,".jpg");
   await p.Snapshot(target);item.Preview=target;item.ResetThumb();
   var handler=PreviewSaved;if(handler!=null)handler(item);
  }catch(Exception e){TransitionLog("auto-preview failed: "+e.Message);}
 }
}
}
