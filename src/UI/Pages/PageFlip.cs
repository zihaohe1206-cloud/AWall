using System;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace AWall {
// 幕布翻页 (roadmap 7.5): a corner drag (CornerGesture) peels the current desktop page like a book page and
// shows the other page underneath, blurred until the turn completes. How it works:
//   1. capture the current page, cover the display with a topmost window showing that capture;
//   2. switch the real desktop to the other page under the cover (DesktopPages.SetPageAsync);
//   3. the cover is excluded from screen capture, so the other page can be captured through it;
//   4. draw the fold: the front capture clipped to the part not yet lifted, the lifted part mirrored across
//      the fold line as the page's back, the other page blurred underneath;
//   5. on release, finish or fall back with a short animation, then remove the cover (cancel switches back).
public sealed class PageFlip {
 // The fold moves faster than the pointer: dragging DesktopLook.FlipDistance of the screen diagonal brings the
 // fold to the middle of the page, which is enough to turn it (主窗口 > 桌面设置 > 翻页拖动距离).
 double amplify=1/0.15;
 readonly DesktopPages pages;
 Window cover;Canvas canvas;Image backImage,frontImage,flapImage;Canvas flap;System.Windows.Shapes.Rectangle flapShade;BlurEffect blur;
 System.Drawing.Rectangle bounds;double scale,W,H,diag;Point corner,pointer,effective;Vector direction;
 string fromPage,toPage;Task switching;bool released,backReady;
 public bool Busy {get;private set;}
 public event Action Finished;
 public event Action<string> Status;

 public PageFlip(DesktopPages pages,CornerGesture gesture){
  this.pages=pages;
  gesture.Started+=Begin;gesture.Moved+=delegate(System.Drawing.Point p){if(Busy&&!released){pointer=ToPage(p);Render(Effective(pointer));}};
  gesture.Ended+=End;
 }
 void Say(string m){var h=Status;if(h!=null)h(m);}
 Point ToPage(System.Drawing.Point p){return new Point((p.X-bounds.Left)/scale,(p.Y-bounds.Top)/scale);}

 // ---- Start: capture, cover, switch underneath
 void Begin(Forms.Screen screen,string cornerName,System.Drawing.Point at){
  if(Busy)return;
  try{
   Busy=true;released=false;backReady=false;
   amplify=1/DesktopLook.FlipDistance;bounds=screen.Bounds;scale=Glass.Scale;W=bounds.Width/scale;H=bounds.Height/scale;diag=Math.Sqrt(W*W+H*H);
   corner=new Point(cornerName=="tr"||cornerName=="br"?W:0,cornerName=="bl"||cornerName=="br"?H:0);
   var front=ScreenCapture.Capture(bounds);
   BuildCover(front);
   pointer=ToPage(at);Render(Effective(pointer));
   fromPage=pages.Current;toPage=fromPage==DesktopPages.AWallPage?DesktopPages.WindowsPage:DesktopPages.AWallPage;
   switching=SwitchUnder(toPage);
  }catch(Exception e){Say("翻页失败："+e.Message);Finish();}
 }
 void BuildCover(BitmapSource front){
  canvas=new Canvas(){Width=W,Height=H,ClipToBounds=true,Background=Brushes.Black};
  blur=new BlurEffect(){Radius=36,KernelType=KernelType.Gaussian,RenderingBias=RenderingBias.Performance};
  backImage=new Image(){Source=front,Width=W,Height=H,Stretch=Stretch.Fill,Effect=blur,Opacity=0.85};
  frontImage=new Image(){Source=front,Width=W,Height=H,Stretch=Stretch.Fill};
  flapImage=new Image(){Source=front,Width=W,Height=H,Stretch=Stretch.Fill};
  flapShade=new System.Windows.Shapes.Rectangle(){Width=W,Height=H};
  flap=new Canvas(){Width=W,Height=H,Effect=new DropShadowEffect(){BlurRadius=28,ShadowDepth=0,Opacity=0.55,Color=Colors.Black}};
  flap.Children.Add(flapImage);flap.Children.Add(flapShade);
  canvas.Children.Add(backImage);canvas.Children.Add(frontImage);canvas.Children.Add(flap);
  foreach(var el in new FrameworkElement[]{backImage,frontImage,flapImage,flapShade}){RenderOptions.SetBitmapScalingMode(el,BitmapScalingMode.LowQuality);}
  cover=new Window(){WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,Topmost=true,ShowActivated=false,Background=Brushes.Black,
   Left=bounds.Left/scale,Top=bounds.Top/scale,Width=W,Height=H,Content=canvas,WindowStartupLocation=WindowStartupLocation.Manual};
  cover.SourceInitialized+=delegate{var h=new WindowInteropHelper(cover).Handle;Glass.ToolWindow(h,true);if(!ScreenCapture.ExcludeFromCapture(h,true))Say("系统不支持排除截图，翻页时背景会是上一页的画面。");};
  cover.Show();
 }
 async Task SwitchUnder(string page){
  try{
   await pages.SetPageAsync(page);
   await Task.Delay(160);// let Explorer repaint the icons / fences before the capture
   if(cover==null)return;
   var back=ScreenCapture.Capture(bounds);
   backImage.Source=back;backImage.Opacity=1;backReady=true;
  }catch(Exception e){Say("切换桌面页面失败："+e.Message);}
 }

 // ---- Geometry
 Point Effective(Point p){
  var inward=new Vector(W/2-corner.X,H/2-corner.Y);inward.Normalize();
  var v=(p-corner)*amplify;
  if(Vector.Multiply(v,inward)<1)v=inward;// pointing outwards: barely lifted
  return corner+v;
 }
 // Keeps the part of the page on the side of the fold line where Dot(x - m, u) has the given sign.
 static List<Point> Clip(IList<Point> poly,Point m,Vector u,bool positive){
  var result=new List<Point>();
  Func<Point,double> f=delegate(Point x){double d=Vector.Multiply(x-m,u);return positive?d:-d;};
  for(int i=0;i<poly.Count;i++){
   Point a=poly[i],b=poly[(i+1)%poly.Count];double fa=f(a),fb=f(b);
   if(fa>=0)result.Add(a);
   if((fa>=0)!=(fb>=0)){double t=fa/(fa-fb);result.Add(a+(b-a)*t);}
  }
  return result;
 }
 static Geometry Polygon(List<Point> pts){
  if(pts.Count<3)return Geometry.Empty;
  var fig=new PathFigure(){StartPoint=pts[0],IsClosed=true,IsFilled=true};
  for(int i=1;i<pts.Count;i++)fig.Segments.Add(new LineSegment(pts[i],false));
  var g=new PathGeometry();g.Figures.Add(fig);g.Freeze();return g;
 }
 void Render(Point eff){
  if(cover==null)return;
  effective=eff;var v=eff-corner;double d=v.Length;
  if(d<0.5){frontImage.Clip=null;flap.Visibility=Visibility.Hidden;blur.Radius=36;return;}
  var u=v/d;direction=u;var m=corner+v/2;
  var page=new[]{new Point(0,0),new Point(W,0),new Point(W,H),new Point(0,H)};
  frontImage.Clip=Polygon(Clip(page,m,u,true));
  var lifted=Clip(page,m,u,false);
  flap.Visibility=lifted.Count>=3?Visibility.Visible:Visibility.Hidden;
  flap.Clip=Polygon(lifted);
  // Reflection across the fold line (through m, along t = perpendicular of u).
  double tx=-u.Y,ty=u.X,a=tx*tx-ty*ty,b=2*tx*ty;
  flap.RenderTransform=new MatrixTransform(new Matrix(a,b,b,-a,m.X-(a*m.X+b*m.Y),m.Y-(b*m.X-a*m.Y)));
  // The page's back: pale paper over a faint mirror of the front, darker at the fold.
  var shade=new LinearGradientBrush(){MappingMode=BrushMappingMode.Absolute,StartPoint=m,EndPoint=corner};
  shade.GradientStops.Add(new GradientStop(Color.FromArgb(0xF2,0xC9,0xCE,0xD6),0));
  shade.GradientStops.Add(new GradientStop(Color.FromArgb(0xE0,0xF4,0xF6,0xF9),0.35));
  shade.GradientStops.Add(new GradientStop(Color.FromArgb(0xD8,0xFF,0xFF,0xFF),1));
  flapShade.Fill=shade;
  double progress=Math.Min(1,d/(2*diag));
  blur.Radius=36*(1-progress)*(1-progress);
 }

 // ---- Release: finish or fall back
 void End(System.Drawing.Point at){
  if(!Busy||released)return;released=true;
  if(cover==null){Finish();return;}
  pointer=ToPage(at);var eff=Effective(pointer);
  bool commit=(eff-corner).Length>=diag;
  var u=(eff-corner).Length<0.5?new Vector(W/2-corner.X,H/2-corner.Y):(eff-corner);u.Normalize();
  double from=(eff-corner).Length,to=commit?2.05*diag:0;
  Animate(from,to,u,commit?340:240,delegate{if(commit)Complete();else Cancel();});
 }
 void Animate(double from,double to,Vector u,int ms,Action done){
  var clock=Stopwatch.StartNew();EventHandler tick=null;
  tick=delegate{
   double t=Math.Min(1,clock.ElapsedMilliseconds/(double)ms),e=1-Math.Pow(1-t,3);
   Render(corner+u*(from+(to-from)*e));
   if(t>=1){CompositionTarget.Rendering-=tick;done();}
  };
  CompositionTarget.Rendering+=tick;
 }
 async void Complete(){
  try{if(switching!=null)await switching;}catch{}
  if(!backReady)await Task.Delay(120);
  Finish();
 }
 async void Cancel(){
  frontImage.Clip=null;flap.Visibility=Visibility.Hidden;
  try{if(switching!=null)await switching;await pages.SetPageAsync(fromPage);await Task.Delay(120);}catch(Exception e){Say("恢复原来的页面失败："+e.Message);}
  Finish();
 }
 void Finish(){
  if(cover!=null){try{cover.Close();}catch{}cover=null;}
  canvas=null;Busy=false;switching=null;
  var h=Finished;if(h!=null)h();
 }
}
}
