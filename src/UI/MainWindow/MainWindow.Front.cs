using System;
using System.Linq;
using System.Collections.Generic;

namespace AWall {
// Front end of roadmap 7: the 收纳 panel, the dock and the page flip. The services (shelf, fences, pages,
// corners) live in the other partials; this file creates the windows and keeps them in step with the page.
public partial class MainWindow {
 ShelfPanel shelfPanel;DockWindow dock;PageFlip flip;
 void StartFrontend(){
  try{
   shelfPanel=new ShelfPanel(shelf);shelfPanel.Status+=SetStatus;
   dock=new DockWindow(shelf,shelfPanel);dock.Status+=SetStatus;dock.OpenSettings=delegate{ShowMain();OpenDesktopSettings();};
   shelfPanel.Anchor=delegate{return dock.Bounds;};
   if(pages!=null){
    dock.PageVisible=pages.Current==DesktopPages.AWallPage;
    // The dock belongs to the AWall page. While a flip is drawn, showing it would put it above the cover,
    // so it comes back when the flip has finished.
    pages.PageChanged+=delegate(string page){
     if(page!=DesktopPages.AWallPage){dock.PageVisible=false;shelfPanel.Hide();}
     else if(flip==null||!flip.Busy)dock.PageVisible=true;
    };
   }
   dock.Start();
   if(pages!=null&&corners!=null){
    flip=new PageFlip(pages,corners);flip.Status+=SetStatus;
    flip.Finished+=delegate{dock.PageVisible=pages.Current==DesktopPages.AWallPage;};
   }
  }catch(Exception e){SetStatus("程序坞或收纳启动失败："+e.Message);}
 }
 DesktopSettingsWindow desktopSettings;
 // 桌面设置 (dock gear, main window button, look.open).
 void OpenDesktopSettings(){
  if(desktopSettings==null){
   desktopSettings=new DesktopSettingsWindow(shelf,fences,delegate(string name,CommandArgs args){return commands.Execute(name,args);});
   desktopSettings.Closed+=delegate{desktopSettings=null;};
   desktopSettings.Show();
  }
  desktopSettings.Activate();
 }
 void StopFrontend(){
  try{if(desktopSettings!=null)desktopSettings.Close();}catch{}
  try{if(dock!=null)dock.Stop();}catch{}
  try{if(shelfPanel!=null)shelfPanel.Close();}catch{}
 }
 void RegisterFrontCommands(){
  commands.Register("shelf.open","shelf.open [category=apps|media|files]","打开收纳浮窗（再次执行时关闭）",delegate(CommandArgs a){
   if(shelfPanel==null)return CommandResult.Fail("收纳浮窗尚未启动。");
   string cat=a.Get("category");if(cat!=null&&shelf.Store.Find(cat)==null)return CommandResult.Fail("category 应为 apps / media / files。");
   if(shelfPanel.IsVisible&&cat==null){shelfPanel.Hide();return CommandResult.Success("已关闭收纳。");}
   shelfPanel.Open(cat);return CommandResult.Success("已打开收纳。");
  });
  commands.Register("look.open","look.open","打开桌面设置",delegate(CommandArgs a){OpenDesktopSettings();return CommandResult.Success("已打开桌面设置。");});
  commands.Register("look.list","look.list","列出桌面外观设置",delegate(CommandArgs a){
   var d=new Dictionary<string,object>{{"dockClarity",DesktopLook.DockClarity},{"panelClarity",DesktopLook.PanelClarity},{"blur",DesktopLook.BlurRadius},{"flipDistance",DesktopLook.FlipDistance},{"cornerHold",DesktopLook.CornerHoldMs},{"cornerSize",DesktopLook.CornerSize},{"hideTaskbar",DesktopLook.HideTaskbar}};
   return CommandResult.Success(String.Join("，",d.Select(x=>x.Key+"="+x.Value)),d);
  });
  commands.Register("look.set","look.set [dockClarity=0..0.95] [panelClarity=0..0.95] [blur=0..60] [flipDistance=0.05..0.5] [cornerHold=80..800] [cornerSize=24..200] [hideTaskbar=on|off]","修改桌面外观设置（立即生效）",delegate(CommandArgs a){
   double v;var inv=System.Globalization.CultureInfo.InvariantCulture;var ns=System.Globalization.NumberStyles.Float;int n=0;
   if(a.Has("dockClarity")&&double.TryParse(a.Get("dockClarity"),ns,inv,out v)){DesktopLook.DockClarity=v;n++;}
   if(a.Has("panelClarity")&&double.TryParse(a.Get("panelClarity"),ns,inv,out v)){DesktopLook.PanelClarity=v;n++;}
   if(a.Has("blur")&&double.TryParse(a.Get("blur"),ns,inv,out v)){DesktopLook.BlurRadius=v;n++;}
   if(a.Has("flipDistance")&&double.TryParse(a.Get("flipDistance"),ns,inv,out v)){DesktopLook.FlipDistance=v;n++;}
   if(a.Has("cornerHold")&&double.TryParse(a.Get("cornerHold"),ns,inv,out v)){DesktopLook.CornerHoldMs=(int)v;n++;}
   if(a.Has("cornerSize")&&double.TryParse(a.Get("cornerSize"),ns,inv,out v)){DesktopLook.CornerSize=(int)v;n++;}
   if(a.Has("hideTaskbar")&&a.IsFlag("hideTaskbar")){DesktopLook.HideTaskbar=a.Flag("hideTaskbar",true);n++;}
   return n==0?CommandResult.Fail("没有可识别的设置项，见 look.set 的用法。"):CommandResult.Success("已更新 "+n+" 项设置。");
  });
 }
}
}
