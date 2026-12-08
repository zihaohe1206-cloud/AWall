using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace AWall {
public static class Native {
 public delegate bool EnumProc(IntPtr h, IntPtr p);
 [StructLayout(LayoutKind.Sequential)] public struct LastInputInfo {public uint Size,Time;}
 [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LastInputInfo info);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string c,string n);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr p,IntPtr a,string c,string n);
 [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc f,IntPtr p);
 [DllImport("user32.dll")] public static extern IntPtr SetParent(IntPtr h,IntPtr p);
 [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
 [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr h);
 [DllImport("user32.dll",SetLastError=true)] public static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);
 [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] public static extern IntPtr GetLong(IntPtr h,int index);
 [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")] public static extern IntPtr SetLong(IntPtr h,int index,IntPtr value);
 [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h,uint m,IntPtr w,IntPtr l,uint f,uint timeout,out IntPtr result);
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h,out Rect r);
 [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h,StringBuilder s,int n);
 [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
 [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left,Top,Right,Bottom; }
 [StructLayout(LayoutKind.Sequential)] public struct WindowPos { public IntPtr Window,After; public int X,Y,Width,Height; public uint Flags; }
 [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
 public static bool FullScreenAppRunning {get {int state;return SHQueryUserNotificationState(out state)==0&&(state==2||state==3||state==4);}}
 [DllImport("powrprof.dll")] static extern uint CallNtPowerInformation(int level,IntPtr input,uint inputSize,out uint output,uint outputSize);
 // True when any app (video player, browser <video>, game, presentation) holds ES_DISPLAY_REQUIRED.
 // Pure audio players do not request display awake, so audio playback still allows idle overlay.
 public static bool DisplayRequired {
  get {
   try{uint state;return CallNtPowerInformation(16,IntPtr.Zero,0,out state,4)==0&&(state&0x2u)!=0;}
   catch{return false;}
  }
 }
 // True when the active foreground window covers any monitor completely (borderless games, fullscreen video).
 public static bool ForegroundCoversAnyScreen(){
  IntPtr foreground=GetForegroundWindow();
  if(foreground==IntPtr.Zero||IsIconic(foreground))return false;
  var className=new StringBuilder(256);GetClassName(foreground,className,256);
  string cls=className.ToString();
  if(cls=="Progman"||cls=="WorkerW")return false;
  Rect rect;
  if(!GetWindowRect(foreground,out rect))return false;
  return Forms.Screen.AllScreens.Any(screen=>{
   var bounds=screen.Bounds;
   return rect.Left<=bounds.Left&&rect.Top<=bounds.Top&&rect.Right>=bounds.Right&&rect.Bottom>=bounds.Bottom;
  });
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
