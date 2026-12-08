using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;
using Forms = System.Windows.Forms;

namespace AWall {
public static class Native {
 public delegate bool EnumProc(IntPtr h,IntPtr p);
 [StructLayout(LayoutKind.Sequential)] public struct LastInputInfo {public uint Size,Time;}
 [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LastInputInfo info);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string c,string n);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr p,IntPtr a,string c,string n);
 [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc f,IntPtr p);
 [DllImport("user32.dll")] public static extern IntPtr SetParent(IntPtr h,IntPtr p);
 [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
 [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr h);
 [DllImport("user32.dll",SetLastError=true)] public static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);
 [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] public static extern IntPtr GetLong(IntPtr h,int index);
 [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")] public static extern IntPtr SetLong(IntPtr h,int index,IntPtr value);
 [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h,uint m,IntPtr w,IntPtr l,uint f,uint timeout,out IntPtr result);
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h,out Rect r);
 [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h,out Rect r);
 [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h,StringBuilder s,int n);
 [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h,out uint processId);
 [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
 [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
 [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd,int attr,out int value,int size);
 [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
 [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr process,IntPtr minSize,IntPtr maxSize);
 [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left,Top,Right,Bottom; }
 [StructLayout(LayoutKind.Sequential)] public struct WindowPos { public IntPtr Window,After; public int X,Y,Width,Height; public uint Flags; }
 [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);

 static readonly uint SelfPid=(uint)Process.GetCurrentProcess().Id;

 // Prefer Per-Monitor V2 DPI awareness on Windows 10 1703+ so multi-monitor mixed-DPI bounds
 // match physical pixels accurately; fall back to legacy SetProcessDPIAware on older systems.
 public static void EnableDpiAwareness(){
  try{
   // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = (DPI_AWARENESS_CONTEXT)-4
   if(SetProcessDpiAwarenessContext(new IntPtr(-4)))return;
  }catch{}
  try{SetProcessDPIAware();}catch{}
 }

 // Compact managed LOH and trim unused physical working set pages back to the OS.
 public static void TrimMemory(bool compactLoh){
  try{
   if(compactLoh){
    GCSettings.LargeObjectHeapCompactionMode=GCLargeObjectHeapCompactionMode.CompactOnce;
    GC.Collect(GC.MaxGeneration,GCCollectionMode.Optimized,false);
   }
   SetProcessWorkingSetSize(GetCurrentProcess(),new IntPtr(-1),new IntPtr(-1));
  }catch{}
 }

 public static bool FullScreenAppRunning {
  get {
   try{int state;return SHQueryUserNotificationState(out state)==0&&(state==2||state==3||state==4);}
   catch{return false;}
  }
 }

 [DllImport("powrprof.dll")] static extern uint CallNtPowerInformation(int level,IntPtr input,uint inputSize,out uint output,uint outputSize);
 // True when any app (video player, browser <video>, game, presentation) holds ES_DISPLAY_REQUIRED.
 // Pure audio players do not request display awake, so audio playback still allows idle overlay.
 public static bool DisplayRequired {
  get {
   try{uint state;return CallNtPowerInformation(16,IntPtr.Zero,0,out state,4)==0&&(state&0x2u)!=0;}
   catch{return false;}
  }
 }

 static bool TryGetCoveringForegroundRect(out Rect rect){
  rect=new Rect();
  IntPtr foreground=GetForegroundWindow();
  if(foreground==IntPtr.Zero||IsIconic(foreground)||!IsWindowVisible(foreground))return false;
  uint pid;
  if(GetWindowThreadProcessId(foreground,out pid)!=0&&pid==SelfPid)return false;
  // Filter DWM-cloaked windows (suspended UWP frames, hidden virtual-desktop windows).
  try{int cloaked;if(DwmGetWindowAttribute(foreground,14,out cloaked,4)==0&&cloaked!=0)return false;}catch{}
  // Ignore tool windows (overlays, floating panels) that shouldn't count as fullscreen apps.
  long ex=GetLong(foreground,-20).ToInt64();
  if((ex&0x00000080L)!=0)return false; // WS_EX_TOOLWINDOW
  var className=new StringBuilder(256);GetClassName(foreground,className,256);
  string cls=className.ToString();
  if(cls=="Progman"||cls=="WorkerW"||cls=="Shell_TrayWnd"||cls=="Shell_SecondaryTrayWnd"||cls=="Windows.UI.Core.CoreWindow")return false;
  if(!GetWindowRect(foreground,out rect))return false;
  if(rect.Right<=rect.Left||rect.Bottom<=rect.Top)return false;
  return true;
 }

 // True when the active foreground window covers any monitor completely (borderless games, fullscreen video).
 public static bool ForegroundCoversAnyScreen(){
  Rect rect;
  if(!TryGetCoveringForegroundRect(out rect))return false;
  foreach(var screen in Forms.Screen.AllScreens){
   var b=screen.Bounds;
   if(rect.Left<=b.Left&&rect.Top<=b.Top&&rect.Right>=b.Right&&rect.Bottom>=b.Bottom)return true;
  }
  return false;
 }

 // True when the active foreground window covers the given monitor completely.
 public static bool ForegroundCoversScreen(Forms.Screen screen){
  if(screen==null)return false;
  Rect rect;
  if(!TryGetCoveringForegroundRect(out rect))return false;
  var b=screen.Bounds;
  return rect.Left<=b.Left&&rect.Top<=b.Top&&rect.Right>=b.Right&&rect.Bottom>=b.Bottom;
 }

 // Returns true for each screen covered by an active fullscreen window (or all screens if an exclusive fullscreen app is running).
 public static bool IsScreenCovered(Forms.Screen screen,bool exclusiveFullScreen,bool hasCoveringRect,Rect fgRect){
  if(exclusiveFullScreen)return true;
  if(!hasCoveringRect||screen==null)return false;
  var b=screen.Bounds;
  return fgRect.Left<=b.Left&&fgRect.Top<=b.Top&&fgRect.Right>=b.Right&&fgRect.Bottom>=b.Bottom;
 }

 public static bool TryGetForegroundCoverage(out bool exclusiveFullScreen,out Rect fgRect){
  exclusiveFullScreen=FullScreenAppRunning;
  if(exclusiveFullScreen){fgRect=new Rect();return true;}
  return TryGetCoveringForegroundRect(out fgRect);
 }

 [StructLayout(LayoutKind.Sequential)] struct XInputGamepad {
  public ushort Buttons;
  public byte LeftTrigger,RightTrigger;
  public short ThumbLX,ThumbLY,ThumbRX,ThumbRY;
 }
 [StructLayout(LayoutKind.Sequential)] struct XInputState {
  public uint PacketNumber;
  public XInputGamepad Gamepad;
 }
 [DllImport("xinput1_4.dll",EntryPoint="XInputGetState")] static extern uint XInputGetState14(uint index,out XInputState state);
 [DllImport("xinput9_1_0.dll",EntryPoint="XInputGetState")] static extern uint XInputGetState91(uint index,out XInputState state);
 static int xinputMode; // 0=unprobed, 1=xinput1_4, 2=xinput9_1_0, -1=unavailable
 public static bool TryGetGamepad(uint index,out uint packetNumber,out bool engaged){
  packetNumber=0;engaged=false;
  if(xinputMode<0)return false;
  XInputState state=new XInputState();
  uint hr=1167; // ERROR_DEVICE_NOT_CONNECTED
  if(xinputMode==0||xinputMode==1){
   try{hr=XInputGetState14(index,out state);xinputMode=1;}
   catch(DllNotFoundException){xinputMode=2;}
   catch{xinputMode=-1;return false;}
  }
  if(xinputMode==2){
   try{hr=XInputGetState91(index,out state);}
   catch{xinputMode=-1;return false;}
  }
  if(hr!=0)return false;
  packetNumber=state.PacketNumber;
  var g=state.Gamepad;
  engaged=g.Buttons!=0||g.LeftTrigger>30||g.RightTrigger>30
   ||Math.Abs((int)g.ThumbLX)>8000||Math.Abs((int)g.ThumbLY)>8000
   ||Math.Abs((int)g.ThumbRX)>8000||Math.Abs((int)g.ThumbRY)>8000;
  return true;
 }
 public static IntPtr DesktopParent() {return DesktopHost.Parent();}
}
}
