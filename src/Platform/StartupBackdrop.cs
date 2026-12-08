using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace AWall {
// Captures the static Windows system background into a lightweight GDI Bitmap
// (no WPF DrawingVisual / RenderTargetBitmap / MIL GPU surface allocation).
public static class StartupBackdrop {
 public static Bitmap Capture(Forms.Screen screen){
  string path="",style="10",tile="0",rgb="0 0 0";
  try{using(var key=Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop")){if(key!=null){path=Convert.ToString(key.GetValue("WallPaper",""));style=Convert.ToString(key.GetValue("WallpaperStyle","10"));tile=Convert.ToString(key.GetValue("TileWallpaper","0"));}}}catch{}
  string own=SystemWallpaper.Get(screen);if(!String.IsNullOrEmpty(own)&&File.Exists(own))path=own;
  try{using(var key=Registry.CurrentUser.OpenSubKey(@"Control Panel\Colors")){if(key!=null)rgb=Convert.ToString(key.GetValue("Background","0 0 0"));}}catch{}
  var parts=rgb.Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries);byte r=0,g=0,b=0;
  var color=parts.Length==3&&byte.TryParse(parts[0],out r)&&byte.TryParse(parts[1],out g)&&byte.TryParse(parts[2],out b)?Color.FromArgb(255,r,g,b):Color.Black;

  var bounds=screen.Bounds;
  int bw=Math.Max(1,bounds.Width),bh=Math.Max(1,bounds.Height);
  var frame=new Bitmap(bw,bh,PixelFormat.Format32bppPArgb);
  using(var gfx=Graphics.FromImage(frame)){
   gfx.Clear(color);
   gfx.InterpolationMode=InterpolationMode.HighQualityBicubic;
   gfx.PixelOffsetMode=PixelOffsetMode.Half;
   if(!String.IsNullOrEmpty(path)&&File.Exists(path)){
    try{
     // Open via FileStream so Windows never keeps the wallpaper file locked.
     using(var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
     using(var img=Image.FromStream(fs,false,false)){
      int iw=img.Width,ih=img.Height;
      if(iw>0&&ih>0){
       var area=style=="22"?Forms.SystemInformation.VirtualScreen:bounds;
       double w=iw,h=ih,x=area.Left-bounds.Left,y=area.Top-bounds.Top;
       if(tile=="1"){
        using(var brush=new TextureBrush(img,WrapMode.Tile)){gfx.FillRectangle(brush,0,0,bw,bh);}
       }else{
        if(style=="2"){w=area.Width;h=area.Height;}
        else if(style=="6"||style=="10"||style=="22"){double scale=style=="6"?Math.Min(area.Width/w,area.Height/h):Math.Max(area.Width/w,area.Height/h);w*=scale;h*=scale;}
        x+=(area.Width-w)/2.0;y+=(area.Height-h)/2.0;
        gfx.DrawImage(img,(float)x,(float)y,(float)w,(float)h);
       }
      }
     }
    }catch{}
   }
  }
  return frame;
 }
}
}
