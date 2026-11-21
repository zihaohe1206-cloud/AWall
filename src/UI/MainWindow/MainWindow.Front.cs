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
   dock=new DockWindow(shelf,shelfPanel);dock.Status+=SetStatus;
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
 void StopFrontend(){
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
 }
}
}
