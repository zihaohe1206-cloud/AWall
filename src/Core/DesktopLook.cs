using System;
using System.Globalization;

namespace AWall {
// User-tunable look and feel of the desktop pages (主窗口 > 桌面设置), stored in settings.ini (AppSettings)
// under "look.*". Values are clamped on read and write; Changed fires after every change.
public static class DesktopLook {
 public static event Action Changed;
 static double D(string key,double fallback,double min,double max){
  double v;string s=AppSettings.Get("look."+key);
  if(s==null||!double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out v))v=fallback;
  return Math.Max(min,Math.Min(max,v));
 }
 static void Save(string key,string value){try{AppSettings.Set("look."+key,value);}catch{}var h=Changed;if(h!=null)h();}
 static void SetD(string key,double v,double min,double max){Save(key,Math.Max(min,Math.Min(max,v)).ToString("0.###",CultureInfo.InvariantCulture));}

 // Glass: how much of the background shows through (0 = solid, 1 = clear). Dock / panel blur what is behind them.
 public static double DockClarity {get {return D("dockClarity",0.55,0,0.95);} set {SetD("dockClarity",value,0,0.95);}}
 public static double PanelClarity {get {return D("panelClarity",0.45,0,0.95);} set {SetD("panelClarity",value,0,0.95);}}
 public static double BlurRadius {get {return D("blur",28,0,60);} set {SetD("blur",value,0,60);}}
 // Page flip: the drag needed to turn the page, as a share of the screen diagonal.
 public static double FlipDistance {get {return D("flipDistance",0.15,0.05,0.5);} set {SetD("flipDistance",value,0.05,0.5);}}
 // Corner gesture: press-and-hold time (ms) and the corner zone (DIP, scaled per monitor).
 public static int CornerHoldMs {get {return (int)D("cornerHold",200,80,800);} set {SetD("cornerHold",value,80,800);}}
 public static int CornerSize {get {return (int)D("cornerSize",72,24,200);} set {SetD("cornerSize",value,24,200);}}
 // AWall page hides the taskbar (and the desktop icons); the Windows page shows them.
 public static bool HideTaskbar {get {return AppSettings.Get("look.hideTaskbar")!="0";} set {Save("hideTaskbar",value?"1":"0");}}
}
}
