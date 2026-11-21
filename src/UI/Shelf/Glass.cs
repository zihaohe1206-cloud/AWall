using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AWall {
// Shared look and helpers for the 收纳 panel, the dock and the page flip: frosted top-level windows
// (blur behind + rounded region), no-activate tool windows, a shell icon cache and a full-screen check.
public static class Glass {
 // ---- Colours (dark glass; the accent follows the wallpaper palette when one is known)
 public static readonly Color Tint=Color.FromArgb(0xE8,0x1A,0x1D,0x26);
 public static readonly Color TintStrong=Color.FromArgb(0xE6,0x1A,0x1E,0x28);
 public static readonly Color Edge=Color.FromArgb(0x40,0xFF,0xFF,0xFF);
 public static readonly Color TextColor=Color.FromRgb(0xF2,0xF4,0xF8);
 public static readonly Color MutedColor=Color.FromRgb(0xA4,0xAC,0xBC);
 public static readonly Color HoverColor=Color.FromArgb(0x30,0xFF,0xFF,0xFF);
 public static Brush B(Color c){var b=new SolidColorBrush(c);b.Freeze();return b;}
 // Panel / dock background: dark glass with a soft light from the top edge.
 public static Brush Surface(){var g=new LinearGradientBrush(){StartPoint=new Point(0,0),EndPoint=new Point(0,1)};g.GradientStops.Add(new GradientStop(Color.FromArgb(0xEC,0x2A,0x2E,0x3A),0));g.GradientStops.Add(new GradientStop(Tint,0.45));g.GradientStops.Add(new GradientStop(Color.FromArgb(0xF0,0x14,0x16,0x1D),1));g.Freeze();return g;}
 public static Color Accent=Color.FromRgb(0x6E,0xA8,0xFF);

 // ---- Blur behind (SetWindowCompositionAttribute; works on layered windows, Windows 10 and 11)
 [StructLayout(LayoutKind.Sequential)] struct AccentPolicy {public int State,Flags,Gradient,Animation;}
 [StructLayout(LayoutKind.Sequential)] struct CompositionData {public int Attribute;public IntPtr Data;public int Size;}
 [DllImport("user32.dll")] static extern int SetWindowCompositionAttribute(IntPtr hwnd,ref CompositionData data);
 public static void Blur(IntPtr hwnd,bool on){
  var accent=new AccentPolicy(){State=on?3:0};// ACCENT_ENABLE_BLURBEHIND
  int size=Marshal.SizeOf(accent);IntPtr ptr=Marshal.AllocHGlobal(size);
  try{Marshal.StructureToPtr(accent,ptr,false);var d=new CompositionData(){Attribute=19,Data=ptr,Size=size};SetWindowCompositionAttribute(hwnd,ref d);}// WCA_ACCENT_POLICY
  catch{}finally{Marshal.FreeHGlobal(ptr);}
 }
 [DllImport("gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int left,int top,int right,int bottom,int width,int height);
 [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr hwnd,IntPtr region,bool redraw);
 // Clips the window (and its blur) to a rounded rectangle. Sizes in pixels.
 public static void Round(IntPtr hwnd,int width,int height,int radius){
  if(hwnd==IntPtr.Zero)return;
  SetWindowRgn(hwnd,radius<=0?IntPtr.Zero:CreateRoundRectRgn(0,0,width+1,height+1,radius*2,radius*2),true);
 }
 // WS_EX_TOOLWINDOW (never in Alt+Tab); noActivate adds WS_EX_NOACTIVATE.
 public static void ToolWindow(IntPtr hwnd,bool noActivate){
  long ex=Native.GetLong(hwnd,-20).ToInt64()|0x80L;if(noActivate)ex|=0x08000000L;
  Native.SetLong(hwnd,-20,new IntPtr(ex));
 }
 public static double Scale {get {using(var g=System.Drawing.Graphics.FromHwnd(IntPtr.Zero))return g.DpiX/96.0;}}

 // ---- Shell icons, cached by path + size + modified time; loaded on the UI thread at background priority.
 static readonly Dictionary<string,BitmapSource> icons=new Dictionary<string,BitmapSource>(StringComparer.OrdinalIgnoreCase);
 public static void Icon(DesktopEntry e,int pixels,Action<BitmapSource> done){
  if(e==null)return;string key=e.Path+"|"+pixels+"|"+e.Modified.Ticks;BitmapSource b;
  if(icons.TryGetValue(key,out b)){if(b!=null)done(b);return;}
  Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,new Action(delegate{
   BitmapSource icon;if(!icons.TryGetValue(key,out icon)){icon=ShellItems.Icon(e.Path,pixels);icons[key]=icon;}
   if(icon!=null)done(icon);
  }));
 }

 // ---- A full-screen program in front (games, presentations, full-screen video)
 [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd,out Rect32 rect);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd,StringBuilder name,int count);
 [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
 [StructLayout(LayoutKind.Sequential)] struct Rect32 {public int Left,Top,Right,Bottom;}
 public static bool FullScreenInFront(){
  IntPtr hwnd=GetForegroundWindow();if(hwnd==IntPtr.Zero)return false;
  var cls=new StringBuilder(64);GetClassName(hwnd,cls,64);string c=cls.ToString();
  if(c=="Progman"||c=="WorkerW"||c=="Shell_TrayWnd"||c=="Shell_SecondaryTrayWnd")return false;
  uint pid;GetWindowThreadProcessId(hwnd,out pid);if(pid==(uint)System.Diagnostics.Process.GetCurrentProcess().Id)return false;
  // A maximized window with a title bar covers the screen when the taskbar auto-hides; that is not full screen.
  if((Native.GetLong(hwnd,-16).ToInt64()&0x00C00000L)==0x00C00000L)return false;// WS_CAPTION
  Rect32 r;if(!GetWindowRect(hwnd,out r))return false;
  var s=System.Windows.Forms.Screen.FromHandle(hwnd).Bounds;
  return r.Left<=s.Left&&r.Top<=s.Top&&r.Right>=s.Right&&r.Bottom>=s.Bottom;
 }
}
}
