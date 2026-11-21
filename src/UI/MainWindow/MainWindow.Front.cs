using System;
using System.Linq;
using System.Collections.Generic;

namespace AWall {
// Front end of the 收纳 (roadmap 7): the 收纳 panel, opened from the "AWall 收纳" icon pinned to the Windows
// taskbar (AWall.exe --shelf), the tray or shelf.open; and the 桌面设置 window.
public partial class MainWindow {
 ShelfPanel shelfPanel;
 void StartFrontend(){
  try{shelfPanel=new ShelfPanel(shelf);shelfPanel.Status+=SetStatus;}
  catch(Exception e){SetStatus("收纳浮窗启动失败："+e.Message);}
 }
 DesktopSettingsWindow desktopSettings;
 // 桌面设置 (main window button, look.open).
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
  try{if(shelfPanel!=null)shelfPanel.Close();}catch{}
 }
 void RegisterFrontCommands(){
  commands.Register("shelf.open","shelf.open [category=apps|media|files]","打开收纳浮窗（再次执行时关闭）；固定在任务栏的“AWall 收纳”图标调用它",delegate(CommandArgs a){
   if(shelfPanel==null)return CommandResult.Fail("收纳浮窗尚未启动。");
   string cat=a.Get("category");if(cat!=null&&shelf.Store.Find(cat)==null)return CommandResult.Fail("category 应为 apps / media / files。");
   if(shelfPanel.IsVisible&&cat==null){shelfPanel.Hide();return CommandResult.Success("已关闭收纳。");}
   shelfPanel.Open(cat);return CommandResult.Success("已打开收纳。");
  });
  commands.Register("look.open","look.open","打开桌面设置",delegate(CommandArgs a){OpenDesktopSettings();return CommandResult.Success("已打开桌面设置。");});
  commands.Register("look.set","look.set panelClarity=0..0.95","收纳浮窗的通透度（立即生效）",delegate(CommandArgs a){
   double v;
   if(!a.Has("panelClarity")||!double.TryParse(a.Get("panelClarity"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out v))return CommandResult.Fail("用法：look.set panelClarity=0..0.95");
   DesktopLook.PanelClarity=v;return CommandResult.Success("收纳浮窗通透度："+(int)Math.Round(DesktopLook.PanelClarity*100)+"%");
  });
 }
}
}
