using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace AWall {
// Manage the Explorer taskbars and preserve the user's appbar state across crashes.
public static class Taskbar {
 const uint GetState=0x4, SetState=0xA, AutoHide=0x1;
 const int Hide=0, ShowNoActivate=8;
 [StructLayout(LayoutKind.Sequential)] struct AppBarData {
  public uint Size;
  public IntPtr Window;
  public uint CallbackMessage,Edge;
  public int Left,Top,Right,Bottom;
  public IntPtr Param;
 }
 [DllImport("shell32.dll")] static extern UIntPtr SHAppBarMessage(uint message,ref AppBarData data);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string className,string title);
 [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd,int command);
 [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);

 static string FlagPath {get {return Path.Combine(AppPaths.Data,"taskbar-hidden.flag");}}
 static IntPtr MainWindow(){return FindWindowEx(IntPtr.Zero,IntPtr.Zero,"Shell_TrayWnd",null);}
 static IEnumerable<IntPtr> Windows(IntPtr primary){
  yield return primary;
  var secondary=IntPtr.Zero;
  while((secondary=FindWindowEx(IntPtr.Zero,secondary,"Shell_SecondaryTrayWnd",null))!=IntPtr.Zero)
   yield return secondary;
 }
 static uint State(IntPtr primary){
  var data=new AppBarData(){Size=(uint)Marshal.SizeOf(typeof(AppBarData)),Window=primary};
  return SHAppBarMessage(GetState,ref data).ToUInt32();
 }
 static bool ApplyState(IntPtr primary,uint state){
  if(State(primary)==state)return true;
  var data=new AppBarData(){Size=(uint)Marshal.SizeOf(typeof(AppBarData)),Window=primary,Param=new IntPtr((long)state)};
  SHAppBarMessage(SetState,ref data);
  return State(primary)==state;
 }
 static uint? SavedState(){
  try{
   uint state;
   if(File.Exists(FlagPath)&&UInt32.TryParse(File.ReadAllText(FlagPath),NumberStyles.None,CultureInfo.InvariantCulture,out state)&&state<=3)
    return state;
  }catch(IOException){}catch(UnauthorizedAccessException){}
  return null;
 }
 public static bool Hidden {
  get {
   var primary=MainWindow();
   if(primary==IntPtr.Zero)return false;
   foreach(var window in Windows(primary))if(IsWindowVisible(window))return false;
   return true;
  }
 }
 public static bool SetHidden(bool hidden){
  var primary=MainWindow();
  if(primary==IntPtr.Zero)return false;
  var saved=SavedState();
  if(!hidden)return Show(primary,saved);
  if(!saved.HasValue){
   try{
    Directory.CreateDirectory(AppPaths.Data);
    File.WriteAllText(FlagPath,State(primary).ToString(CultureInfo.InvariantCulture));
   }catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
  }
  // Auto-hide releases the reserved area through Explorer's appbar notifications.
  bool applied=ApplyState(primary,AutoHide);
  foreach(var window in Windows(primary))if(IsWindowVisible(window))ShowWindow(window,Hide);
  return applied&&Hidden;
 }
 static bool Show(IntPtr primary,uint? saved){
  bool restored=!saved.HasValue||ApplyState(primary,saved.Value);
  foreach(var window in Windows(primary)){
   if(IsWindowVisible(window))continue;
   ShowWindow(window,ShowNoActivate);
   if(!IsWindowVisible(window))restored=false;
  }
  if(!restored||MainWindow()!=primary)return false;
  if(saved.HasValue){
   try{File.Delete(FlagPath);}
   catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
  }
  return true;
 }
 public static bool Restore(){
  if(!File.Exists(FlagPath))return true;
  var primary=MainWindow();
  var saved=SavedState();
  return primary!=IntPtr.Zero&&saved.HasValue&&Show(primary,saved);
 }
 public static bool RecoverAfterCrash(){return File.Exists(FlagPath)&&Restore();}
}
}
