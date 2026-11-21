using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace AWall {
// Frosted glass for a top-level window (the dock, the 收纳 panel, 桌面设置), drawn by the system compositor:
// Windows 11's acrylic backdrop (DWMWA_SYSTEMBACKDROP_TYPE) behind a non-layered window, clipped to a
// rounded window region. The GPU does the blur live, so it costs no CPU (the earlier screen-capture glass
// was slow). Acrylic turns opaque when its window is inactive, and the dock is never active, so the window
// is told it stays active (WM_NCACTIVATE). DesktopLook's clarity sets how much of our own tint lies over
// the acrylic. Older Windows gets the tint only.
public sealed class LiveGlass {
 [StructLayout(LayoutKind.Sequential)] struct Margins {public int Left,Right,Top,Bottom;}
 [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd,ref Margins margins);
 [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
 [DllImport("user32.dll")] static extern IntPtr DefWindowProc(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);
 [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);
 static readonly Color Base=Color.FromRgb(0x12,0x15,0x1D);
 readonly Window window;readonly Func<double> clarity;readonly double radius;
 readonly Grid host;readonly Border tint;
 IntPtr hwnd;bool acrylic;
 public Grid Host {get {return host;}}

 public LiveGlass(Window window,double cornerRadius,Func<double> clarity,int fps,UIElement content){
  this.window=window;this.clarity=clarity;radius=cornerRadius;
  // The system backdrop needs a normal (non-layered) window with the glass frame extended over it.
  window.AllowsTransparency=false;window.Background=Brushes.Transparent;
  WindowChrome.SetWindowChrome(window,new WindowChrome(){CaptionHeight=0,GlassFrameThickness=new Thickness(-1),ResizeBorderThickness=new Thickness(0),UseAeroCaptionButtons=false,CornerRadius=new CornerRadius(0)});
  tint=new Border(){IsHitTestVisible=false};
  var sheen=new LinearGradientBrush(){StartPoint=new Point(0,0),EndPoint=new Point(0,1)};
  sheen.GradientStops.Add(new GradientStop(Color.FromArgb(0x22,0xFF,0xFF,0xFF),0));sheen.GradientStops.Add(new GradientStop(Color.FromArgb(0x00,0xFF,0xFF,0xFF),0.5));
  var light=new Border(){Background=sheen,IsHitTestVisible=false};
  var rimBrush=new LinearGradientBrush(){StartPoint=new Point(0,0),EndPoint=new Point(0,1)};
  rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x66,0xFF,0xFF,0xFF),0));rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x14,0xFF,0xFF,0xFF),1));
  var rim=new Border(){CornerRadius=new CornerRadius(cornerRadius),BorderThickness=new Thickness(1),BorderBrush=rimBrush,IsHitTestVisible=false};
  host=new Grid(){Background=Brushes.Transparent};
  host.Children.Add(tint);host.Children.Add(light);host.Children.Add(content);host.Children.Add(rim);
  window.SourceInitialized+=delegate{Attach();};
  window.SizeChanged+=delegate{Region();};
  DesktopLook.Changed+=delegate{window.Dispatcher.BeginInvoke(new Action(ApplyLook));};
  ApplyLook();
 }
 void Attach(){
  hwnd=new WindowInteropHelper(window).Handle;
  var source=HwndSource.FromHwnd(hwnd);
  source.CompositionTarget.BackgroundColor=Colors.Transparent;
  var m=new Margins(){Left=-1,Right=-1,Top=-1,Bottom=-1};
  try{
   DwmExtendFrameIntoClientArea(hwnd,ref m);
   int on=1;DwmSetWindowAttribute(hwnd,20,ref on,4);                 // DWMWA_USE_IMMERSIVE_DARK_MODE
   int none=unchecked((int)0xFFFFFFFE);DwmSetWindowAttribute(hwnd,34,ref none,4); // DWMWA_BORDER_COLOR: none
   int kind=3;acrylic=DwmSetWindowAttribute(hwnd,38,ref kind,4)==0;  // DWMWA_SYSTEMBACKDROP_TYPE: transient (acrylic)
  }catch{acrylic=false;}
  // Keep the "active" look so the acrylic never falls back to a flat colour.
  source.AddHook(delegate(IntPtr h,int message,IntPtr wParam,IntPtr lParam,ref bool handled){
   if(message==0x86&&acrylic){handled=true;return DefWindowProc(h,message,new IntPtr(1),lParam);}// WM_NCACTIVATE
   // WindowChrome resets the window region after size / position changes: put the rounded one back afterwards.
   if(message==0x47||message==0x05)window.Dispatcher.BeginInvoke(new Action(Region),System.Windows.Threading.DispatcherPriority.Background);// WM_WINDOWPOSCHANGED, WM_SIZE
   return IntPtr.Zero;
  });
  if(acrylic)SendMessage(hwnd,0x86,new IntPtr(1),IntPtr.Zero);
  ApplyLook();Region();
 }
 [StructLayout(LayoutKind.Sequential)] struct Rect32 {public int Left,Top,Right,Bottom;}
 [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd,out Rect32 rect);
 [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int a,int b,int c,int d);
 [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
 [DllImport("user32.dll")] static extern int GetWindowRgn(IntPtr hwnd,IntPtr region);
 System.Drawing.Size regionSize;
 void Region(){
  if(hwnd==IntPtr.Zero||window.ActualWidth<=0)return;
  // Pixels from the window itself, scale from the window's own DPI (per-monitor aware).
  Rect32 r;if(!GetWindowRect(hwnd,out r))return;
  var source=PresentationSource.FromVisual(window);double s=source!=null&&source.CompositionTarget!=null?source.CompositionTarget.TransformToDevice.M11:Glass.Scale;
  var size=new System.Drawing.Size(r.Right-r.Left,r.Bottom-r.Top);
  // Setting a region sends WM_WINDOWPOSCHANGED again: skip when our rounded region is still in place.
  var probe=CreateRectRgn(0,0,0,0);int kind=GetWindowRgn(hwnd,probe);DeleteObject(probe);
  if(kind==3&&size==regionSize)return;// COMPLEXREGION = ours
  regionSize=size;
  Glass.Round(hwnd,size.Width,size.Height,(int)Math.Round(radius*s));
 }
 public void ApplyLook(){
  // Without acrylic the tint is the whole background, so it stays nearly solid.
  double c=acrylic?clarity():0.08;
  tint.Background=new SolidColorBrush(Color.FromArgb((byte)Math.Round(255*(1-c)),Base.R,Base.G,Base.B));
 }
 public void Refresh(){Region();}
}
}
