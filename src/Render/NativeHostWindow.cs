using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AWall {
// Lightweight pure-Win32 borderless black window used as the desktop wallpaper host HWND.
// Eliminates WPF Window + MIL/D3D9 render target overhead and keeps exact physical pixel
// dimensions regardless of DPI scaling (solving the 1.5x/2x DPI over-allocation bug).
public sealed class NativeHostWindow : IDisposable {
 const int WM_ERASEBKGND=0x0014, WM_WINDOWPOSCHANGING=0x0046, WM_SIZE=0x0005, WM_DESTROY=0x0002;
 const int WM_KEYDOWN=0x0100, WM_SYSKEYDOWN=0x0104, WM_LBUTTONDOWN=0x0201, WM_RBUTTONDOWN=0x0204, WM_MBUTTONDOWN=0x0207, WM_MOUSEWHEEL=0x020A;
 const int WS_POPUP=unchecked((int)0x80000000), WS_CLIPCHILDREN=0x02000000, WS_CLIPSIBLINGS=0x04000000;
 const int WS_EX_NOACTIVATE=0x08000000, WS_EX_TOOLWINDOW=0x00000080;
 const int SW_SHOWNOACTIVATE=4, SW_HIDE=0;

 [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd,int cmdShow);
 [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hWnd);
 [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
 [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd,IntPtr hdc);
 [DllImport("gdi32.dll")] static extern IntPtr GetStockObject(int fnObject);
 [DllImport("user32.dll")] static extern int FillRect(IntPtr hDC,ref Native.Rect lprc,IntPtr hbr);
 [DllImport("user32.dll")] static extern IntPtr SetCursor(IntPtr hCursor);
 [DllImport("user32.dll")] static extern IntPtr LoadCursor(IntPtr hInstance,IntPtr lpCursorName);

 sealed class HostNativeWindow : NativeWindow {
  readonly NativeHostWindow owner;
  public HostNativeWindow(NativeHostWindow owner){this.owner=owner;}
  protected override void WndProc(ref Message m){
   if(owner.HandleMessage(ref m))return;
   base.WndProc(ref m);
  }
 }

 readonly HostNativeWindow window;
 readonly bool captureInput,hideCursor;
 bool disposed,presented,shown;
 int width,height;

 public IntPtr Handle {get {return window.Handle;}}
 public bool IsDisposed {get {return disposed;}}
 public int Width {get {return width;}}
 public int Height {get {return height;}}
 public bool Presented {get {return presented;} set {presented=value;}}
 public IntPtr ParentHandle {get;set;}
 public event Action<int,int> Resized;
 public event Action UserActivity;

 public NativeHostWindow(int width,int height,bool captureInput=false,bool hideCursor=false){
  this.width=Math.Max(1,width);
  this.height=Math.Max(1,height);
  this.captureInput=captureInput;
  this.hideCursor=hideCursor;
  window=new HostNativeWindow(this);
  var cp=new CreateParams();
  cp.Caption="AWallHost";
  cp.Style=WS_POPUP|WS_CLIPCHILDREN|WS_CLIPSIBLINGS;
  cp.ExStyle=WS_EX_NOACTIVATE|WS_EX_TOOLWINDOW;
  cp.X=-32000;
  cp.Y=-32000;
  cp.Width=this.width;
  cp.Height=this.height;
  window.CreateHandle(cp);
 }

 public void ShowOffscreen(){
  if(disposed||shown)return;
  shown=true;
  ShowWindow(Handle,SW_SHOWNOACTIVATE);
 }

 public void MoveTo(IntPtr insertAfter,int x,int y,int w,int h,uint flags){
  if(disposed||Handle==IntPtr.Zero)return;
  width=Math.Max(1,w);height=Math.Max(1,h);
  Native.SetWindowPos(Handle,insertAfter,x,y,width,height,flags);
 }

 bool HandleMessage(ref Message m){
  if(m.Msg==WM_ERASEBKGND){
   Native.Rect rc;
   if(Native.GetClientRect(m.HWnd,out rc)){
    FillRect(m.WParam,ref rc,GetStockObject(4)); // BLACK_BRUSH
    m.Result=new IntPtr(1);
    return true;
   }
  }else if(m.Msg==WM_WINDOWPOSCHANGING&&!presented){
   var pos=(Native.WindowPos)Marshal.PtrToStructure(m.LParam,typeof(Native.WindowPos));
   pos.After=new IntPtr(1);
   pos.Flags&=~0x0004u; // ensure Z-order applies
   if(ParentHandle==IntPtr.Zero){pos.X=-32000;pos.Y=-32000;pos.Flags&=~0x0002u;}
   Marshal.StructureToPtr(pos,m.LParam,false);
  }else if(m.Msg==WM_SIZE){
   long lp=m.LParam.ToInt64();
   int nw=(int)(lp&0xFFFFL),nh=(int)((lp>>16)&0xFFFFL);
   if(nw>0&&nh>0&&(nw!=width||nh!=height)){
    width=nw;height=nh;
    var h=Resized;if(h!=null)h(nw,nh);
   }
  }else if(m.Msg==0x0020&&hideCursor&&presented){ // WM_SETCURSOR
   SetCursor(IntPtr.Zero);
   m.Result=new IntPtr(1);
   return true;
  }else if(captureInput&&presented&&(m.Msg==WM_KEYDOWN||m.Msg==WM_SYSKEYDOWN||m.Msg==WM_LBUTTONDOWN||m.Msg==WM_RBUTTONDOWN||m.Msg==WM_MBUTTONDOWN||m.Msg==WM_MOUSEWHEEL)){
   var h=UserActivity;if(h!=null)h();
  }else if(m.Msg==WM_DESTROY){
   disposed=true;
  }
  return false;
 }

 public void Dispose(){
  if(disposed)return;
  disposed=true;
  Resized=null;UserActivity=null;
  IntPtr h=window.Handle;
  try{window.DestroyHandle();}catch{if(h!=IntPtr.Zero)try{DestroyWindow(h);}catch{}}
 }
}
}
