using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace AWall {
public static class ScreenCapture {
 [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr handle);
 [DllImport("gdi32.dll",SetLastError=true)] static extern bool BitBlt(IntPtr target,int x,int y,int width,int height,IntPtr source,int sourceX,int sourceY,uint operation);
 [DllImport("user32.dll",SetLastError=true)] static extern IntPtr GetDC(IntPtr hwnd);
 [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd,IntPtr dc);
 [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr hwnd,uint affinity);
 [DllImport("dwmapi.dll")] static extern int DwmFlush();

 public static BitmapSource Capture(Rectangle screenPixels){
  if(screenPixels.Width<=0||screenPixels.Height<=0)throw new ArgumentOutOfRangeException("screenPixels");
  using(var image=new Bitmap(screenPixels.Width,screenPixels.Height,PixelFormat.Format24bppRgb)){
   using(var graphics=Graphics.FromImage(image)){
    var screen=GetDC(IntPtr.Zero);
    if(screen==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
    try{
     var target=graphics.GetHdc();
     try{
      const uint sourceCopy=0x00CC0020,captureBlt=0x40000000;
      if(!BitBlt(target,0,0,screenPixels.Width,screenPixels.Height,screen,screenPixels.X,screenPixels.Y,sourceCopy|captureBlt))
       throw new Win32Exception(Marshal.GetLastWin32Error());
     }finally{graphics.ReleaseHdc(target);}
    }finally{ReleaseDC(IntPtr.Zero,screen);}
   }
   var handle=image.GetHbitmap();
   try{
    var source=Imaging.CreateBitmapSourceFromHBitmap(handle,IntPtr.Zero,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
    source.Freeze();return source;
   }finally{DeleteObject(handle);}
  }
 }
 public static bool ExcludeFromCapture(IntPtr hwnd,bool on){
  // Before 2004 Windows treats 0x11 as WDA_MONITOR, which leaves a black box in the capture.
  return hwnd!=IntPtr.Zero&&(!on||Environment.OSVersion.Version.Build>=19041)&&SetWindowDisplayAffinity(hwnd,on?0x11u:0u);
 }
 internal static void WaitForComposition(){DwmFlush();}
}
}
