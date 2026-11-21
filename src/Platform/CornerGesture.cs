using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace AWall {
// Observe left-button holds on the desktop without delaying the mouse callback or blocking shell input.
public sealed class CornerGesture : IDisposable {
 [StructLayout(LayoutKind.Sequential)] struct MouseData {public Point Point;public uint Wheel,Flags,Time;public IntPtr Extra;}
 delegate IntPtr HookProc(int code,IntPtr wParam,IntPtr lParam);
 [DllImport("user32.dll",SetLastError=true)] static extern IntPtr SetWindowsHookEx(int id,HookProc proc,IntPtr module,uint thread);
 [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
 [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook,int code,IntPtr wParam,IntPtr lParam);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
 [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point point,uint flags);
 [DllImport("shcore.dll")] static extern int GetScaleFactorForMonitor(IntPtr monitor,out int scale);

 sealed class Hold {
  public Point Origin,Last;
  public Forms.Screen Screen;
  public string Corner;
  public bool OnDesktop,Active;
  public int HoldMs;
  public readonly Stopwatch Time=Stopwatch.StartNew();
 }

 // All events are delivered in order on the supplied UI dispatcher.
 public event Action<Forms.Screen,string,Point> Started;
 public event Action<Point> Moved;
 public event Action<Point> Ended;
 readonly Dispatcher ui;
 readonly HookProc callback;
 Thread thread;
 Dispatcher mouse;
 DispatcherTimer timer;
 IntPtr hook;
 Hold hold;
 volatile bool running,enabled=true,disposed;
 volatile int holdMs,cornerSize;
 public bool Running {get {return running;}}
 public bool Enabled {
  get {return enabled;}
  set {
   enabled=value;
   var worker=mouse;
   if(!value&&worker!=null)worker.BeginInvoke(new Action(delegate{if(!enabled&&hold!=null)Finish(hold.Last);}));
  }
 }
 public CornerGesture():this(Dispatcher.CurrentDispatcher){}
 public CornerGesture(Dispatcher dispatcher){
  if(dispatcher==null)throw new ArgumentNullException("dispatcher");
  ui=dispatcher;callback=Observe;
  ui.VerifyAccess();
  ReadSettings();
  DesktopLook.Changed+=ReadSettings;
 }
 void ReadSettings(){
  holdMs=DesktopLook.CornerHoldMs;
  cornerSize=DesktopLook.CornerSize;
 }
 public void Start(){
  if(disposed)throw new ObjectDisposedException("CornerGesture");
  if(thread!=null)return;
  var ready=new TaskCompletionSource<int>();
  thread=new Thread(delegate(){
   mouse=Dispatcher.CurrentDispatcher;
   timer=new DispatcherTimer(DispatcherPriority.Normal,mouse);
   timer.Tick+=delegate{timer.Stop();TryActivate();};
   hook=SetWindowsHookEx(14,callback,GetModuleHandle(null),0);
   int error=hook==IntPtr.Zero?Marshal.GetLastWin32Error():0;
   running=hook!=IntPtr.Zero;ready.SetResult(error);
   if(!running)return;
   try{Dispatcher.Run();}
   finally{timer.Stop();UnhookWindowsHookEx(hook);hook=IntPtr.Zero;running=false;}
  }){IsBackground=true,Name="AWall corner mouse hook"};
  thread.SetApartmentState(ApartmentState.STA);thread.Start();
  int result=ready.Task.GetAwaiter().GetResult();
  if(!running){thread=null;mouse=null;throw new InvalidOperationException("SetWindowsHookEx 失败（"+result+"）");}
 }
 IntPtr Observe(int code,IntPtr wParam,IntPtr lParam){
  if(code>=0&&enabled){
   int message=wParam.ToInt32();
   if(message==0x0201)Arm(ReadPoint(lParam)); // WM_LBUTTONDOWN
   else if(hold!=null&&message==0x0200)Move(ReadPoint(lParam));
   else if(hold!=null&&message==0x0202)Finish(ReadPoint(lParam));
  }
  return CallNextHookEx(hook,code,wParam,lParam);
 }
 static Point ReadPoint(IntPtr data){return ((MouseData)Marshal.PtrToStructure(data,typeof(MouseData))).Point;}
 void Arm(Point point){
  Finish(point);
  var candidate=new Hold(){Origin=point,Last=point,HoldMs=holdMs};hold=candidate;
  int edgeDip=cornerSize;
  // Screen enumeration and UI Automation can block. Keep them off the hook callback.
  ThreadPool.QueueUserWorkItem(delegate{
   try{
    var screen=Forms.Screen.FromPoint(point);
    var corner=WorkAreaCorner(screen.WorkingArea,point,edgeDip);
    bool hit=corner!=null&&!Native.FullScreenAppRunning&&DesktopHit.IsEmptyDesktop(point);
    var worker=mouse;
    if(worker!=null)worker.BeginInvoke(new Action(delegate{
     if(hold!=candidate||!enabled)return;
     if(!hit){Finish(point);return;}
     candidate.Screen=screen;candidate.Corner=corner;candidate.OnDesktop=true;
     TryActivate();
    }));
   }catch{}
  });
  timer.Interval=TimeSpan.FromMilliseconds(candidate.HoldMs);
  timer.Start();
 }
 static string WorkAreaCorner(Rectangle area,Point point,int edgeDip){
  if(!area.Contains(point))return null;
  int scale;
  if(GetScaleFactorForMonitor(MonitorFromPoint(point,2),out scale)!=0||scale<=0)scale=100;
  int edge=(int)Math.Round(edgeDip*scale/100.0);
  string vertical=point.Y-area.Top<edge?"t":area.Bottom-point.Y<=edge?"b":null;
  string horizontal=point.X-area.Left<edge?"l":area.Right-point.X<=edge?"r":null;
  return vertical!=null&&horizontal!=null?vertical+horizontal:null;
 }
 void TryActivate(){
  var current=hold;
  if(!enabled||current==null||!current.OnDesktop||current.Active)return;
  long remaining=current.HoldMs-current.Time.ElapsedMilliseconds;
  if(remaining>0){
   if(!timer.IsEnabled){timer.Interval=TimeSpan.FromMilliseconds(remaining);timer.Start();}
   return;
  }
  if(Native.FullScreenAppRunning){Finish(current.Last);return;}
  current.Active=true;
  Raise(delegate{var handler=Started;if(handler!=null)handler(current.Screen,current.Corner,current.Origin);});
 }
 void Move(Point point){
  var current=hold;
  if(current.Last==point)return;
  current.Last=point;
  if(!current.Active){
   int dx=point.X-current.Origin.X,dy=point.Y-current.Origin.Y;
   if(Math.Abs(dx)>8||Math.Abs(dy)>8||dx*dx+dy*dy>64)Finish(point);
   return;
  }
  Raise(delegate{var handler=Moved;if(handler!=null)handler(point);});
 }
 void Finish(Point point){
  var current=hold;
  hold=null;timer.Stop();
  if(current!=null&&current.Active)Raise(delegate{var handler=Ended;if(handler!=null)handler(point);});
 }
 void Raise(Action action){if(!disposed)ui.BeginInvoke(new Action(delegate{if(!disposed)action();}));}
 public void Dispose(){
  if(disposed)return;
  disposed=true;enabled=false;
  DesktopLook.Changed-=ReadSettings;
  if(thread==null)return;
  mouse.BeginInvokeShutdown(DispatcherPriority.Send);
  thread.Join(2000);
  thread=null;
 }
}
}
