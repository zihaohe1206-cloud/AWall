using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace AWall {
internal static class ShelfShortcut {
 public static string Ensure(bool recreate=false){
  string programs=Environment.GetFolderPath(Environment.SpecialFolder.Programs);
  if(String.IsNullOrEmpty(programs))throw new InvalidOperationException("找不到当前用户的开始菜单程序文件夹。");
  Directory.CreateDirectory(programs);
  string path=Path.Combine(programs,"AWall 收纳.lnk");
  string exe=Assembly.GetExecutingAssembly().Location;
  string directory=Path.GetDirectoryName(exe), icon=exe+",0";
  const string arguments="--shelf", description="打开 AWall 收纳";
  var shellType=Type.GetTypeFromProgID("WScript.Shell",true);
  object shell=null,shortcut=null;
  try{
   shell=Activator.CreateInstance(shellType);
   shortcut=shellType.InvokeMember("CreateShortcut",BindingFlags.InvokeMethod,null,shell,new object[]{path});
   if(!recreate&&File.Exists(path)&&Matches(shortcut,"TargetPath",exe,StringComparison.OrdinalIgnoreCase)
    &&Matches(shortcut,"Arguments",arguments)&&Matches(shortcut,"WorkingDirectory",directory,StringComparison.OrdinalIgnoreCase)
    &&(Matches(shortcut,"IconLocation",icon,StringComparison.OrdinalIgnoreCase)||Matches(shortcut,"IconLocation",exe+", 0",StringComparison.OrdinalIgnoreCase))
    &&Matches(shortcut,"Description",description))return path;
   Set(shortcut,"TargetPath",exe);Set(shortcut,"Arguments",arguments);Set(shortcut,"WorkingDirectory",directory);
   Set(shortcut,"IconLocation",icon);Set(shortcut,"Description",description);
   shortcut.GetType().InvokeMember("Save",BindingFlags.InvokeMethod,null,shortcut,null);
   return path;
  }finally{
   if(shortcut!=null)Marshal.ReleaseComObject(shortcut);
   if(shell!=null)Marshal.ReleaseComObject(shell);
  }
 }
 static bool Matches(object shortcut,string name,string value,StringComparison comparison=StringComparison.Ordinal){
  var actual=shortcut.GetType().InvokeMember(name,BindingFlags.GetProperty,null,shortcut,null) as string;
  return String.Equals(actual,value,comparison);
 }
 static void Set(object shortcut,string name,string value){
  shortcut.GetType().InvokeMember(name,BindingFlags.SetProperty,null,shortcut,new object[]{value});
 }
}
}
