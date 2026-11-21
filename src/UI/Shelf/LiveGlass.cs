using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace AWall {
// Frosted glass for a top-level window (the dock, the 收纳 panel): the window is excluded from screen capture,
// so what lies behind it can be captured a few times a second, blurred and tinted. The system blur-behind
// cannot be used because it ignores rounded window regions. Clarity (0 solid .. 1 clear) and blur come from
// DesktopLook. When capture exclusion is not available the glass falls back to a solid tint.
public sealed class LiveGlass {
 [StructLayout(LayoutKind.Sequential)] struct Rect32 {public int Left,Top,Right,Bottom;}
 [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd,out Rect32 rect);
 static readonly Color Base=Color.FromRgb(0x14,0x17,0x20);
 readonly Window window;readonly Func<double> clarity;readonly double radius;
 readonly Grid host;readonly Image image;readonly Border tint;readonly BlurEffect blur;
 readonly DispatcherTimer timer;
 IntPtr hwnd;bool excluded;
 public Grid Host {get {return host;}}

 public LiveGlass(Window window,double cornerRadius,Func<double> clarity,int fps,UIElement content){
  this.window=window;this.clarity=clarity;radius=cornerRadius;
  blur=new BlurEffect(){KernelType=KernelType.Gaussian,RenderingBias=RenderingBias.Performance};
  image=new Image(){Stretch=Stretch.Fill,IsHitTestVisible=false};image.Effect=blur;
  RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.LowQuality);
  tint=new Border(){IsHitTestVisible=false};
  // A soft light from the top and a thin bright rim, like a pane of glass.
  var sheen=new LinearGradientBrush(){StartPoint=new Point(0,0),EndPoint=new Point(0,1)};
  sheen.GradientStops.Add(new GradientStop(Color.FromArgb(0x2A,0xFF,0xFF,0xFF),0));sheen.GradientStops.Add(new GradientStop(Color.FromArgb(0x00,0xFF,0xFF,0xFF),0.5));
  var light=new Border(){Background=sheen,IsHitTestVisible=false};
  var rimBrush=new LinearGradientBrush(){StartPoint=new Point(0,0),EndPoint=new Point(0,1)};
  rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x70,0xFF,0xFF,0xFF),0));rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x18,0xFF,0xFF,0xFF),1));
  var rim=new Border(){CornerRadius=new CornerRadius(cornerRadius),BorderThickness=new Thickness(1),BorderBrush=rimBrush,IsHitTestVisible=false};
  host=new Grid();
  // The capture sits on a Canvas so its pixel size never changes the window's layout.
  var canvas=new Canvas(){IsHitTestVisible=false};canvas.Children.Add(image);
  host.Children.Add(canvas);host.Children.Add(tint);host.Children.Add(light);host.Children.Add(content);host.Children.Add(rim);
  host.SizeChanged+=delegate{host.Clip=new RectangleGeometry(new Rect(0,0,host.ActualWidth,host.ActualHeight),radius,radius);};
  timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(1000.0/Math.Max(1,fps))};
  timer.Tick+=delegate{Refresh();};
  window.SourceInitialized+=delegate{hwnd=new WindowInteropHelper(window).Handle;excluded=ScreenCapture.ExcludeFromCapture(hwnd,true);ApplyLook();};
  window.IsVisibleChanged+=delegate{if(window.IsVisible&&excluded){Refresh();timer.Start();}else timer.Stop();};
  window.LocationChanged+=delegate{if(window.IsVisible)Refresh();};
  DesktopLook.Changed+=delegate{window.Dispatcher.BeginInvoke(new Action(ApplyLook));};
  ApplyLook();
 }
 public void ApplyLook(){
  double c=excluded?clarity():0;
  blur.Radius=DesktopLook.BlurRadius;
  tint.Background=new SolidColorBrush(Color.FromArgb((byte)Math.Round(255*(1-c*0.92)),Base.R,Base.G,Base.B));
  image.Visibility=excluded?Visibility.Visible:Visibility.Collapsed;
 }
 public void Refresh(){
  if(!excluded||hwnd==IntPtr.Zero||!window.IsVisible)return;
  Rect32 r;if(!GetWindowRect(hwnd,out r)||r.Right<=r.Left)return;
  double scale=Glass.Scale;int pad=(int)Math.Round((DesktopLook.BlurRadius+8)*scale);
  var screen=System.Windows.Forms.SystemInformation.VirtualScreen;
  int left=Math.Max(screen.Left,r.Left-pad),top=Math.Max(screen.Top,r.Top-pad),right=Math.Min(screen.Right,r.Right+pad),bottom=Math.Min(screen.Bottom,r.Bottom+pad);
  if(right<=left||bottom<=top)return;
  try{
   image.Source=ScreenCapture.Capture(new System.Drawing.Rectangle(left,top,right-left,bottom-top));
   Canvas.SetLeft(image,-(r.Left-left)/scale);Canvas.SetTop(image,-(r.Top-top)/scale);image.Width=(right-left)/scale;image.Height=(bottom-top)/scale;
  }catch{}
 }
}
}
