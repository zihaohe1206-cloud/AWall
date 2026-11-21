using System;
using System.Collections.Generic;

namespace AWall {
public partial class MainWindow {
 DesktopPages pages;
 CornerGesture corners;

 void StartPages(){
  pages=new DesktopPages(fences,wallpaper);
  fences.FlipRequested+=pages.Toggle;
  if(editor!=null)editor.ShowAWallPage=delegate{pages.SetPage(DesktopPages.AWallPage);};
  pages.BeforeWindowsPage=delegate{
   if(reveal!=null&&reveal.Active)reveal.Hide();
   if(editor!=null&&editor.Active)editor.Exit();
  };
  corners=new CornerGesture(Dispatcher);
  UpdateCornerFlip();
 }
 bool UpdateCornerFlip(){
  bool on=fences.Store!=null&&fences.Store.CornerFlip;
  corners.Enabled=on;
  if(!on)return true;
  try{corners.Start();return corners.Running;}
  catch(Exception e){SetStatus("四角拖动翻页不可用："+e.Message);return false;}
 }
 void RegisterPageCommands(){
  commands.Register("desktop.page","desktop.page [page=awall|windows]","切换桌面页，无参数时翻页",delegate(CommandArgs a){
   if(pages==null)return CommandResult.Fail("桌面页面尚未启动。");
   if(!a.Has("page"))pages.Toggle();
   else {
    string page=(a.Get("page")??"").ToLowerInvariant();
    if(page!=DesktopPages.AWallPage&&page!=DesktopPages.WindowsPage)return CommandResult.Fail("page 应为 awall 或 windows。");
    pages.SetPage(page);
   }
   return PageResult();
  });
  commands.Register("desktop.clean","desktop.clean [on=on|off]","兼容命令：on 切到 Windows 页，off 切到 AWall 页，无参数时翻页",delegate(CommandArgs a){
   if(pages==null)return CommandResult.Fail("桌面页面尚未启动。");
   if(a.Has("on")&&!a.IsFlag("on"))return CommandResult.Fail("on 应为 on 或 off。");
   if(a.Has("on"))pages.SetPage(a.Flag("on",true)?DesktopPages.WindowsPage:DesktopPages.AWallPage);
   else pages.Toggle();
   return PageResult();
  });
  commands.Register("desktop.corner-flip","desktop.corner-flip on=on|off","启用或关闭四角长按拖动翻页（默认开启）",delegate(CommandArgs a){
   if(corners==null||fences.Store==null)return CommandResult.Fail("桌面页面尚未启动。");
   if(!a.IsFlag("on"))return CommandResult.Fail("on 应为 on 或 off。");
   bool on=a.Flag("on",true);fences.SetCornerFlip(on);
   if(!UpdateCornerFlip())return CommandResult.Fail("四角翻页钩子启动失败，见状态栏。");
   return CommandResult.Success(on?"已开启四角拖动翻页。":"已关闭四角拖动翻页。");
  });
 }
 CommandResult PageResult(){
  bool windows=pages.Current==DesktopPages.WindowsPage;
  return CommandResult.Success(windows?"当前为 Windows 页。":"当前为 AWall 页。",new Dictionary<string,object>{{"page",pages.Current},{"clean",windows}});
 }
}
}
