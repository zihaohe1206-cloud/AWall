using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace AWall {
// Full-screen dynamic wallpaper overlay shown after the PC has been idle for a configured duration.
// Controlled by a switch (off by default) and an idle-timeout selector; any key press, click or
// deliberate mouse movement dismisses it immediately and restores the normal desktop / windows.
public sealed class IdleOverlay : IDisposable {
 public static readonly int[] Choices={1,3,5,10,15,30};
 public static string Label(int minutes){return minutes+" 分钟";}

 readonly WallpaperService wallpaper;
 readonly Dispatcher dispatcher=Dispatcher.CurrentDispatcher;
 readonly DispatcherTimer idleTimer=new DispatcherTimer(){Interval=TimeSpan.FromSeconds(1)};
 readonly DispatcherTimer inputTimer=new DispatcherTimer(){Interval=TimeSpan.FromMilliseconds(80)};
 readonly DispatcherTimer stageTimer=new DispatcherTimer(){Interval=TimeSpan.FromSeconds(10)};
 readonly List<OverlayWindow> windows=new List<OverlayWindow>();

 readonly uint[] gamepadPackets=new uint[4];
 readonly bool[] gamepadKnown=new bool[4];
 DateTime lastGamepadActivityUtc=DateTime.MinValue;

 bool enabled,locked,staging,visible,manualTrigger,baselineCaptured,disposed;
 int minutes=5;
 uint triggerInputTick,baselineInputTick,dismissedInputTick;
 bool hasDismissedTick;
 System.Drawing.Point baselineCursor,lastSeenCursor;
 DateTime graceUntilUtc=DateTime.MinValue;

 public bool TestMode;
 public bool Enabled {get {return enabled;}}
 public int Minutes {get {return minutes;}}
 public bool Active {get {return visible;}}
 public bool Staging {get {return staging;}}
 public event Action Changed;
 public event Action<string> Status;

 public IdleOverlay(WallpaperService wallpaper){
  this.wallpaper=wallpaper;
  idleTimer.Tick+=delegate{CheckIdle();};
  inputTimer.Tick+=delegate{CheckInput();};
  stageTimer.Tick+=delegate{stageTimer.Stop();if(staging){Say("桌面锁屏遮罩加载超时，已取消。");Dismiss(false);}};
 }

 void Say(string message){var h=Status;if(h!=null)h(message);}
 void Notify(){var h=Changed;if(h!=null)h();}

 public void LoadSettings(){
  enabled=AppSettings.Get("idleOverlay")=="on";
  int m;if(int.TryParse(AppSettings.Get("idleOverlayMinutes"),out m)&&m>=1&&m<=1440)minutes=m;
 }

 public void Start(){
  SystemEvents.SessionSwitch+=OnSessionSwitch;
  SystemEvents.DisplaySettingsChanged+=OnDisplayChanged;
  wallpaper.Changed+=OnWallpaperChanged;
  SyncTimer();
 }

 void SyncTimer(){
  if(disposed||TestMode){idleTimer.Stop();return;}
  if(enabled){idleTimer.Interval=TimeSpan.FromSeconds(1);idleTimer.Start();}else idleTimer.Stop();
 }

 public void SetEnabled(bool on){
  if(enabled==on){SyncTimer();Notify();return;}
  enabled=on;
  SaveSetting("idleOverlay",on?"on":"off");
  if(!on&& (visible||staging))Dismiss(false);
  hasDismissedTick=false;
  SyncTimer();
  Say(on?"已开启桌面锁屏遮罩：闲置 "+Label(minutes)+"后自动盖住屏幕，动鼠标或按键退出。":"已关闭桌面锁屏遮罩。");
  Notify();
 }

 public void SetMinutes(int value){
  if(value<1||value>1440)throw new ArgumentOutOfRangeException("minutes","闲置分钟数应为 1–1440。");
  minutes=value;
  SaveSetting("idleOverlayMinutes",minutes.ToString());
  hasDismissedTick=false;
  Say("桌面锁屏遮罩闲置时间："+Label(minutes)+"。");
  Notify();
 }

 public void CycleMinutes(){
  int i=Array.IndexOf(Choices,minutes);
  SetMinutes(Choices[(i+1)%Choices.Length]);
 }

 public void Configure(bool? on,int? idleMinutes){
  if(idleMinutes.HasValue){
   minutes=idleMinutes.Value;
   SaveSetting("idleOverlayMinutes",minutes.ToString());
  }
  if(on.HasValue){
   enabled=on.Value;
   SaveSetting("idleOverlay",enabled?"on":"off");
   if(!enabled&&(visible||staging))Dismiss(false);
  }
  hasDismissedTick=false;
  SyncTimer();
  Notify();
 }

 static void SaveSetting(string key,string value){try{AppSettings.Set(key,value);}catch{}}

 public static uint LastInputTick(){
  var info=new Native.LastInputInfo(){Size=(uint)Marshal.SizeOf(typeof(Native.LastInputInfo))};
  return Native.GetLastInputInfo(ref info)?info.Time:unchecked((uint)Environment.TickCount);
 }

 public static int IdleSeconds(){
  uint tick=LastInputTick();
  uint elapsed=unchecked((uint)Environment.TickCount-tick);
  return (int)(elapsed/1000u);
 }

 bool PollGamepadActive(){
  bool active=false;
  for(uint i=0;i<4;i++){
   uint packet;bool engaged;
   if(!Native.TryGetGamepad(i,out packet,out engaged)){gamepadKnown[i]=false;continue;}
   if(engaged||(gamepadKnown[i]&&gamepadPackets[i]!=packet))active=true;
   gamepadPackets[i]=packet;
   gamepadKnown[i]=true;
  }
  if(active)lastGamepadActivityUtc=DateTime.UtcNow;
  return active;
 }

 void SetNextIdleCheck(int seconds){
  int clamped=Math.Max(1,Math.Min(15,seconds));
  if((int)idleTimer.Interval.TotalSeconds!=clamped)idleTimer.Interval=TimeSpan.FromSeconds(clamped);
 }

 void CheckIdle(){
  if(disposed||!enabled||staging||visible||locked){SetNextIdleCheck(5);return;}
  int threshold=minutes*60;
  uint tick=LastInputTick();
  if(hasDismissedTick&&tick==dismissedInputTick){SetNextIdleCheck(5);return;}
  int inputIdle=IdleSeconds();
  int gamepadIdle=lastGamepadActivityUtc==DateTime.MinValue?int.MaxValue:(int)(DateTime.UtcNow-lastGamepadActivityUtc).TotalSeconds;
  int idle=Math.Min(inputIdle,gamepadIdle);
  int remaining=threshold-idle;
  // While user is active, sleep up to 15s between checks and skip heavier probes completely.
  if(remaining>15){SetNextIdleCheck(remaining);return;}
  if(PollGamepadActive()){SetNextIdleCheck(15);return;}
  if(remaining>0){SetNextIdleCheck(remaining);return;}
  // Idle threshold reached: avoid interrupting video playback, games, or fullscreen apps.
  if(wallpaper.Layout.Count==0||wallpaper.Loading||wallpaper.Paused){SetNextIdleCheck(5);return;}
  if(Native.FullScreenAppRunning||Native.ForegroundCoversAnyScreen()||Native.DisplayRequired){SetNextIdleCheck(3);return;}
  hasDismissedTick=false;
  SetNextIdleCheck(5);
  ShowInternal(false);
 }

 public bool ShowNow(out string error){
  error=null;
  if(disposed){error="遮罩服务已关闭。";return false;}
  if(visible||staging)return true;
  if(wallpaper.Layout.Count==0){error="当前没有正在播放的壁纸。";return false;}
  if(wallpaper.Loading){error="壁纸正在切换，请稍后再试。";return false;}
  ShowInternal(true);
  return true;
 }

 void ShowInternal(bool manual){
  CloseWindows();
  var screens=Forms.Screen.AllScreens;
  if(screens.Length==0)return;
  var layout=wallpaper.Layout;
  var fallback=wallpaper.Current;
  if(fallback==null)return;

  staging=true;visible=false;manualTrigger=manual;baselineCaptured=false;
  triggerInputTick=LastInputTick();
  graceUntilUtc=manual?DateTime.UtcNow.AddMilliseconds(600):DateTime.MinValue;

  try{
   foreach(var screen in screens){
    Item item;
    if(!layout.TryGetValue(screen.DeviceName,out item)||item==null)item=fallback;
    string staticImage=ResolveStaticImage(item,screen.DeviceName);
    var win=new OverlayWindow(screen,item,staticImage);
    win.ReadyChanged+=delegate{OnWindowStateChanged();};
    win.UserActivity+=delegate{if(visible&&DateTime.UtcNow>=graceUntilUtc)Dismiss(false);};
    windows.Add(win);
    win.Show();
   }
  }catch(Exception e){
   Say("桌面锁屏遮罩启动失败："+e.Message);
   Dismiss(false);
   return;
  }

  stageTimer.Stop();stageTimer.Start();
  inputTimer.Start();
  OnWindowStateChanged();
  Notify();
 }

 string ResolveStaticImage(Item item,string device){
  if(item==null)return null;
  if(item.Type=="image"&&File.Exists(item.File))return item.File;
  if(WallpaperService.RouteOf(item)==PresentRoute.SnapshotToSystemWallpaper){
   string snap=wallpaper.StaticImage(device);
   if(!String.IsNullOrEmpty(snap)&&File.Exists(snap))return snap;
  }
  return null;
 }

 void OnWindowStateChanged(){
  if(!staging)return;
  if(windows.Any(w=>w.Failed)){
   var failed=windows.First(w=>w.Failed);
   Say("桌面锁屏遮罩加载失败："+failed.LastError);
   Dismiss(false);
   return;
  }
  if(windows.Count==0||!windows.All(w=>w.Ready))return;
  // Idle-triggered overlay: if the user returned while staging, abort silently.
  if(!manualTrigger&&LastInputTick()!=triggerInputTick){
   Dismiss(false);
   return;
  }
  stageTimer.Stop();
  staging=false;visible=true;
  foreach(var w in windows)w.Present();
  wallpaper.SetOverlayActive(true);
  if(!manualTrigger){
   baselineInputTick=LastInputTick();
   baselineCursor=Forms.Cursor.Position;
   lastSeenCursor=baselineCursor;
   baselineCaptured=true;
  }
  Notify();
 }

 void CheckInput(){
  if(disposed||(!staging&&!visible)){inputTimer.Stop();return;}
  if(staging){
   if(!manualTrigger&&LastInputTick()!=triggerInputTick)Dismiss(false);
   return;
  }
  if(DateTime.UtcNow<graceUntilUtc)return;
  if(!baselineCaptured){
   baselineInputTick=LastInputTick();
   baselineCursor=Forms.Cursor.Position;
   lastSeenCursor=baselineCursor;
   baselineCaptured=true;
   return;
  }
  uint nowTick=LastInputTick();
  if(nowTick==baselineInputTick)return;
  var nowCursor=Forms.Cursor.Position;
  int dx=Math.Abs(nowCursor.X-baselineCursor.X),dy=Math.Abs(nowCursor.Y-baselineCursor.Y);
  // Deliberate mouse move (>= 8 px) OR any non-move input (key press, mouse click, scroll wheel).
  if(dx>=8||dy>=8||nowCursor==lastSeenCursor){
   Dismiss(false);
   return;
  }
  // Ignore tiny 1-7 px optical mouse sensor jitter.
  baselineInputTick=nowTick;
  lastSeenCursor=nowCursor;
 }

 public void Dismiss(bool recordDismissTick){
  if(recordDismissTick){
   dismissedInputTick=LastInputTick();
   hasDismissedTick=true;
  }
  bool wasActive=visible||staging;
  staging=false;visible=false;baselineCaptured=false;
  stageTimer.Stop();
  inputTimer.Stop();
  wallpaper.SetOverlayActive(false);
  CloseWindows();
  if(wasActive)Notify();
 }

 void CloseWindows(){
  var list=windows.ToArray();
  windows.Clear();
  foreach(var w in list){try{w.Close();}catch{}}
 }

 void OnSessionSwitch(object s,SessionSwitchEventArgs e){
  dispatcher.BeginInvoke(new Action(delegate{
   if(e.Reason==SessionSwitchReason.SessionLock){locked=true;if(visible||staging)Dismiss(false);}
   else if(e.Reason==SessionSwitchReason.SessionUnlock){locked=false;hasDismissedTick=false;}
  }));
 }

 void OnDisplayChanged(object s,EventArgs e){
  dispatcher.BeginInvoke(new Action(delegate{
   if(visible||staging)Dismiss(false);
  }));
 }

 void OnWallpaperChanged(){
  if((visible||staging)&&(!wallpaper.Active||wallpaper.Loading))Dismiss(false);
 }

 public void Dispose(){
  if(disposed)return;
  disposed=true;
  idleTimer.Stop();
  SystemEvents.SessionSwitch-=OnSessionSwitch;
  SystemEvents.DisplaySettingsChanged-=OnDisplayChanged;
  wallpaper.Changed-=OnWallpaperChanged;
  Dismiss(false);
 }

 // One full-screen topmost overlay window per display.
 sealed class OverlayWindow : Window {
  static readonly IntPtr TopmostAfter=new IntPtr(-1);
  readonly Forms.Screen monitor;
  readonly ScenePlayer scene;
  IntPtr handle;
  bool presented,closed,ready,failed;
  string lastError="";

  public bool Ready {get {return ready;}}
  public bool Failed {get {return failed;}}
  public string LastError {get {return lastError;}}
  public event Action ReadyChanged;
  public event Action UserActivity;

  public OverlayWindow(Forms.Screen screen,Item item,string staticImage){
   monitor=screen;
   WindowStyle=WindowStyle.None;
   ResizeMode=ResizeMode.NoResize;
   ShowInTaskbar=false;
   ShowActivated=false;
   Topmost=false;
   Background=Brushes.Black;
   Cursor=Cursors.None;
   Width=screen.Bounds.Width;
   Height=screen.Bounds.Height;
   Left=-32000;Top=-32000;
   WindowStartupLocation=WindowStartupLocation.Manual;

   if(!String.IsNullOrEmpty(staticImage)){
    var bmp=new BitmapImage();
    bmp.BeginInit();
    bmp.CacheOption=BitmapCacheOption.OnLoad;
    bmp.UriSource=new Uri(Path.GetFullPath(staticImage));
    bmp.EndInit();
    bmp.Freeze();
    Content=new Image(){Source=bmp,Stretch=Stretch.UniformToFill};
    ready=true;
   }else{
    scene=new ScenePlayer(item,screen.DeviceName);
    Content=scene.UsesMpv?null:scene.View;
    scene.Report+=delegate{
     if(closed)return;
     if(scene.Failed&&!failed){failed=true;lastError=scene.LastError;RaiseReady();}
     else if(scene.Ready&&!ready){ready=true;RaiseReady();}
    };
   }

   PreviewKeyDown+=delegate{RaiseActivity();};
   PreviewMouseDown+=delegate{RaiseActivity();};

   SourceInitialized+=delegate{
    handle=new WindowInteropHelper(this).Handle;
    HwndSource.FromHwnd(handle).AddHook(WindowMessage);
    // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE: keep out of Alt+Tab and avoid stealing focus while staging.
    Native.SetLong(handle,-20,new IntPtr(Native.GetLong(handle,-20).ToInt64()|0x08000080L));
    var b=monitor.Bounds;
    Native.SetWindowPos(handle,IntPtr.Zero,-32000,-32000,b.Width,b.Height,0x0004|0x0010|0x0020);
   };
   Loaded+=async delegate{
    if(scene==null)return;
    try{await scene.Initialize(handle);}
    catch(Exception e){if(!closed){failed=true;lastError=e.Message;RaiseReady();}}
   };
   Closed+=delegate{
    closed=true;
    if(scene!=null)try{scene.Dispose();}catch{}
   };
  }

  void RaiseReady(){
   if(!Dispatcher.CheckAccess()){Dispatcher.BeginInvoke(new Action(RaiseReady));return;}
   var h=ReadyChanged;if(h!=null)h();
  }
  void RaiseActivity(){var h=UserActivity;if(h!=null)h();}

  IntPtr WindowMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled){
   if(message==0x0046&&!presented){
    var pos=(Native.WindowPos)Marshal.PtrToStructure(lParam,typeof(Native.WindowPos));
    pos.After=new IntPtr(1);
    pos.Flags&=~0x0004u;
    pos.X=-32000;pos.Y=-32000;
    pos.Flags&=~0x0002u;
    Marshal.StructureToPtr(pos,lParam,false);
   }
   return IntPtr.Zero;
  }

  public void Present(){
   if(closed||handle==IntPtr.Zero)return;
   presented=true;
   // Clear WS_EX_NOACTIVATE so clicks land cleanly on the overlay, keep WS_EX_TOOLWINDOW.
   long ex=Native.GetLong(handle,-20).ToInt64();
   Native.SetLong(handle,-20,new IntPtr((ex&~0x08000000L)|0x00000080L));
   Topmost=true;
   var b=monitor.Bounds;
   Native.SetWindowPos(handle,TopmostAfter,b.Left,b.Top,b.Width,b.Height,0x0020|0x0040);
  }
 }
}
}
