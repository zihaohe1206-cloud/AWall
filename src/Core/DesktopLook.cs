using System;
using System.Globalization;

namespace AWall {
// User-tunable shelf appearance (主窗口 > 桌面设置), stored in settings.ini (AppSettings)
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

 // Glass: how much of the background shows through (0 = solid, 1 = clear).
 public static double PanelClarity {get {return D("panelClarity",0.45,0,0.95);} set {SetD("panelClarity",value,0,0.95);}}
 public static double BlurRadius {get {return D("blur",28,0,60);} set {SetD("blur",value,0,60);}}
}
}
