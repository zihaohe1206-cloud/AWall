using System;
using Microsoft.Win32;

namespace AWall {
// "编辑桌面（AWall）" in Explorer's desktop right-click menu (Windows 11: under "显示更多选项").
// Added under HKCU\Software\Classes\DesktopBackground\Shell; Explorer's own menu is not touched.
// The command is "AWall.exe --edit-desktop": a running AWall enters edit mode, otherwise AWall starts in it.
public static class ExplorerMenu {
 const string Key=@"Software\Classes\DesktopBackground\Shell\AWall.EditDesktop";
 public const string Label="编辑桌面（AWall）";
 public static string Command {
  get {try{using(var k=Registry.CurrentUser.OpenSubKey(Key+@"\command"))return k==null?null:k.GetValue("") as string;}catch{return null;}}
 }
 public static bool Registered {get {return Command!=null;}}
 public static string CommandFor(string exe){return "\""+exe+"\" --edit-desktop";}
 public static void Register(string exe){
  using(var k=Registry.CurrentUser.CreateSubKey(Key)){k.SetValue("",Label);k.SetValue("MUIVerb",Label);k.SetValue("Icon","\""+exe+"\",0");}
  using(var c=Registry.CurrentUser.CreateSubKey(Key+@"\command"))c.SetValue("",CommandFor(exe));
 }
 public static void Unregister(){try{Registry.CurrentUser.DeleteSubKeyTree(Key,false);}catch{}}
}
}
