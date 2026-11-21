using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace AWall {
public sealed class DesktopPages {
 public const string AWallPage="awall",WindowsPage="windows";
 public string Current {get;private set;}
 public event Action<string> PageChanged;
 internal Action BeforeWindowsPage;

 readonly Dispatcher dispatcher=Dispatcher.CurrentDispatcher;
 readonly DispatcherTimer shellHealth=new DispatcherTimer(){Interval=TimeSpan.FromSeconds(2)};
 readonly FenceService fences;
 readonly WallpaperService wallpaper;
 Task pending=Task.FromResult(0);
 bool iconsApplied,taskbarApplied,hideTaskbar,stopped;

 public DesktopPages(FenceService fences,WallpaperService wallpaper){
  this.fences=fences;this.wallpaper=wallpaper;Current=AWallPage;
  fences.UsePageIcons();
  hideTaskbar=DesktopLook.HideTaskbar;
  DesktopLook.Changed+=LookChanged;
  DesktopIcons.RequestPageVisibility=RequestIconVisibility;
  ApplyIcons(false);ApplyTaskbar();
  shellHealth.Tick+=CheckShell;
  shellHealth.Start();
 }
 void LookChanged(){
  bool hide=DesktopLook.HideTaskbar;
  if(hide==hideTaskbar)return;
  hideTaskbar=hide;ApplyTaskbar();
 }
 bool RequestIconVisibility(bool visible){
  string page=visible?WindowsPage:AWallPage;
  if(Current==page)ApplyIcons(visible);
  else SetPage(page);
  return iconsApplied;
 }
 void ApplyIcons(bool windows){iconsApplied=DesktopIcons.ApplyVisible(windows);}
 bool ShouldHideTaskbar {get {return Current==AWallPage&&hideTaskbar;}}
 void ApplyTaskbar(){taskbarApplied=Taskbar.SetHidden(ShouldHideTaskbar);}
 void CheckShell(object sender,EventArgs args){
  if(!iconsApplied)ApplyIcons(Current==WindowsPage);
  if(!taskbarApplied||(ShouldHideTaskbar&&!Taskbar.Hidden))ApplyTaskbar();
 }
 internal void ShellRestarted(){
  // The shell broadcasts TaskbarCreated synchronously. Let it finish before sending messages back.
  dispatcher.BeginInvoke(new Action(delegate{
   if(stopped)return;
   ApplyIcons(Current==WindowsPage);ApplyTaskbar();
  }));
 }
 internal void Stop(){
  stopped=true;
  shellHealth.Stop();
  DesktopLook.Changed-=LookChanged;
  DesktopIcons.RequestPageVisibility=null;
 }
 public async void SetPage(string page){
  try{await SetPageAsync(page);}
  catch(Exception e){fences.Say("桌面页面切换失败："+e.Message);}
 }
 public Task SetPageAsync(string page){
  dispatcher.VerifyAccess();
  if(page!=AWallPage&&page!=WindowsPage)throw new ArgumentException("page 应为 awall 或 windows。","page");
  bool changed=page!=Current;
  if(stopped||(!changed&&!pending.IsFaulted))return pending;
  var elapsed=Stopwatch.StartNew();
  string from=Current;
  bool windows=page==WindowsPage;
  if(changed&&windows&&BeforeWindowsPage!=null)BeforeWindowsPage();
  Current=page;
  if(windows)ApplyIcons(true);
  fences.SetPageHidden(windows);
  if(!windows)ApplyIcons(false);

  var blocks=wallpaper.SetBlocksHidden(windows);
  // Hiding the taskbar takes a few hundred ms (appbar state); let the cards and icons paint first.
  if(windows)ApplyTaskbar();else dispatcher.BeginInvoke(new Action(delegate{if(!stopped)ApplyTaskbar();}),DispatcherPriority.Background);
  pending=FinishPageAsync(blocks,from,page,elapsed,elapsed.ElapsedMilliseconds);
  if(changed){var handler=PageChanged;if(handler!=null)handler(page);}
  return pending;
 }
 async Task FinishPageAsync(Task blocks,string from,string page,Stopwatch elapsed,long dispatchMs){
  bool completed=false;
  try{
   await blocks;
   if(!stopped)await dispatcher.InvokeAsync(ScreenCapture.WaitForComposition,DispatcherPriority.Render);
   completed=true;
  }finally{
   string line=DateTime.Now.ToString("s")+" "+from+" -> "+page+" dispatch="+dispatchMs+"ms total="+elapsed.ElapsedMilliseconds+"ms"+(completed?"":" failed");
   ThreadPool.QueueUserWorkItem(delegate{
    lock(pageLogLock){
     try{File.AppendAllText(Path.Combine(AppPaths.Data,"pages.log"),line+Environment.NewLine);}
     catch(IOException){}catch(UnauthorizedAccessException){}
    }
   });
  }
 }
 static readonly object pageLogLock=new object();
 public void Toggle(){SetPage(Current==AWallPage?WindowsPage:AWallPage);}
}
}
