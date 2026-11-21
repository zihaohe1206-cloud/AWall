using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace AWall {
// One-time recovery for the old AWall taskbar hiding feature. Never hides or claims the taskbar.
internal static class Taskbar {
 const uint GetState=0x4, WindowPosChanged=0x9, SetState=0xA;
 const int Show=5;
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

 static IntPtr MainWindow(){return FindWindowEx(IntPtr.Zero,IntPtr.Zero,"Shell_TrayWnd",null);}
 static IEnumerable<IntPtr> Windows(IntPtr primary){
  yield return primary;
  var secondary=IntPtr.Zero;
  while((secondary=FindWindowEx(IntPtr.Zero,secondary,"Shell_SecondaryTrayWnd",null))!=IntPtr.Zero)
   yield return secondary;
 }
 public static bool RecoverAfterCrash(){
  string marker=Path.Combine(AppPaths.Data,"taskbar-hidden.flag");
  bool marked=File.Exists(marker);
  var primary=MainWindow();
  if(primary==IntPtr.Zero||(!marked&&IsWindowVisible(primary)))return false;
  uint saved=0;
  bool hasState=false, readable=true;
  if(marked)try{hasState=UInt32.TryParse(File.ReadAllText(marker),NumberStyles.Integer,CultureInfo.InvariantCulture,out saved)&&saved<=3;}
  catch(IOException){readable=false;}catch(UnauthorizedAccessException){readable=false;}
  var data=new AppBarData(){Size=(uint)Marshal.SizeOf(typeof(AppBarData)),Window=primary};
  if(hasState&&SHAppBarMessage(GetState,ref data).ToUInt32()!=saved){
   data.Param=new IntPtr((long)saved);
   SHAppBarMessage(SetState,ref data);
  }
  bool visible=true;
  foreach(var window in Windows(primary)){
   if(!IsWindowVisible(window))ShowWindow(window,Show);
   if(!IsWindowVisible(window))visible=false;
  }
  SHAppBarMessage(WindowPosChanged,ref data);
  if(!visible||!readable||MainWindow()!=primary||(hasState&&SHAppBarMessage(GetState,ref data).ToUInt32()!=saved))return false;
  if(marked)try{File.Delete(marker);}
  catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
  return true;
 }
}
}
