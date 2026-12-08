using System;
using System.Drawing;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace AWall {
// Pure-Win32 layered desktop child holding a GDI HBITMAP for the 350ms crossfade cover.
// Replaces the previous WPF AllowsTransparency=true 4K Window, saving tens of MB per transition
// and releasing 100% of unmanaged bitmap memory immediately on Close().
public sealed class TransitionCover : IDisposable {
 const int WM_PAINT=0x000F, WM_ERASEBKGND=0x0014;
 const int WS_POPUP=unchecked((int)0x80000000);
 const int WS_EX_LAYERED=0x00080000, WS_EX_NOACTIVATE=0x08000000, WS_EX_TRANSPARENT=0x00000020, WS_EX_TOOLWINDOW=0x00000080;
 const uint LWA_ALPHA=0x2;
 const uint SRCCOPY=0x00CC0020;

 [StructLayout(LayoutKind.Sequential)] struct PAINTSTRUCT {
  public IntPtr hdc;
  public bool fErase;
  public Native.Rect rcPaint;
  public bool fRestore,fIncUpdate;
  [MarshalAs(UnmanagedType.ByValArray,SizeConst=32)] public byte[] rgbReserved;
 }

 [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr hwnd,uint crKey,byte bAlpha,uint dwFlags);
 [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd,int cmdShow);
 [DllImport("user32.dll")] static extern IntPtr BeginPaint(IntPtr hwnd,out PAINTSTRUCT lpPaint);
 [DllImport("user32.dll")] static extern bool EndPaint(IntPtr hwnd,ref PAINTSTRUCT lpPaint);
 [DllImport("user32.dll")] static extern bool InvalidateRect(IntPtr hWnd,IntPtr lpRect,bool bErase);
 [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
 [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
 [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc,IntPtr hgdiobj);
 [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr hObject);
 [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr hdcDest,int xDest,int yDest,int wDest,int hDest,IntPtr hdcSrc,int xSrc,int ySrc,int wSrc,int hSrc,uint rop);
 [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr hdcDest,int xDest,int yDest,int wDest,int hDest,IntPtr hdcSrc,int xSrc,int ySrc,uint rop);
 [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr hdc,int mode);

 sealed class CoverWindow : Forms.NativeWindow {
  readonly TransitionCover owner;
  public CoverWindow(TransitionCover owner){this.owner=owner;}
  protected override void WndProc(ref Forms.Message m){
   if(m.Msg==WM_ERASEBKGND){m.Result=new IntPtr(1);return;}
   if(m.Msg==WM_PAINT){owner.Paint(m.HWnd);return;}
   base.WndProc(ref m);
  }
 }

 readonly CoverWindow window;
 readonly Forms.Screen monitor;
 IntPtr hBitmap;
 int bmpW,bmpH;
 bool closed;

 public IntPtr Handle {get {return window.Handle;}}
 public IntPtr ParentHandle;

 // Takes ownership of `frame` (disposes the managed Bitmap after extracting its HBITMAP).
 public TransitionCover(Forms.Screen screen,Bitmap frame){
  monitor=screen;
  if(frame!=null){
   bmpW=frame.Width;bmpH=frame.Height;
   try{hBitmap=frame.GetHbitmap(Color.Black);}finally{frame.Dispose();}
  }
  window=new CoverWindow(this);
  var cp=new Forms.CreateParams();
  cp.Caption="AWallCover";
  cp.Style=WS_POPUP;
  cp.ExStyle=WS_EX_LAYERED|WS_EX_NOACTIVATE|WS_EX_TRANSPARENT|WS_EX_TOOLWINDOW;
  cp.X=-32000;cp.Y=-32000;
  cp.Width=Math.Max(1,screen.Bounds.Width);
  cp.Height=Math.Max(1,screen.Bounds.Height);
  window.CreateHandle(cp);
  SetLayeredWindowAttributes(Handle,0,255,LWA_ALPHA);
 }

 public void Show(){
  if(closed)return;
  Attach();
  ShowWindow(Handle,4); // SW_SHOWNOACTIVATE
  InvalidateRect(Handle,IntPtr.Zero,false);
 }

 public void Attach(){
  if(closed||Handle==IntPtr.Zero)return;
  DesktopHost.Attach(Handle,monitor,false);
  ParentHandle=DesktopHost.Parent();
  SetAlpha(255);
 }

 public void Raise(){if(!closed&&Handle!=IntPtr.Zero)DesktopHost.Raise(Handle);}

 public void SetAlpha(byte alpha){
  if(!closed&&Handle!=IntPtr.Zero)SetLayeredWindowAttributes(Handle,0,alpha,LWA_ALPHA);
 }

 void Paint(IntPtr hwnd){
  PAINTSTRUCT ps;
  IntPtr hdc=BeginPaint(hwnd,out ps);
  try{
   if(hBitmap!=IntPtr.Zero&&bmpW>0&&bmpH>0){
    Native.Rect rc;Native.GetClientRect(hwnd,out rc);
    int w=rc.Right-rc.Left,h=rc.Bottom-rc.Top;
    IntPtr mem=CreateCompatibleDC(hdc);
    if(mem!=IntPtr.Zero){
     IntPtr old=SelectObject(mem,hBitmap);
     if(w==bmpW&&h==bmpH)BitBlt(hdc,0,0,w,h,mem,0,0,SRCCOPY);
     else{SetStretchBltMode(hdc,4);StretchBlt(hdc,0,0,w,h,mem,0,0,bmpW,bmpH,SRCCOPY);} // HALFTONE
     SelectObject(mem,old);
     DeleteDC(mem);
    }
   }
  }finally{EndPaint(hwnd,ref ps);}
 }

 public void Close(){Dispose();}

 public void Dispose(){
  if(closed)return;
  closed=true;
  try{window.DestroyHandle();}catch{}
  if(hBitmap!=IntPtr.Zero){try{DeleteObject(hBitmap);}catch{}hBitmap=IntPtr.Zero;}
 }
}
}
