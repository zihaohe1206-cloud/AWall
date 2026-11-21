using System;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace AWall {
public sealed class DesktopPages {
 public const string AWallPage="awall",WindowsPage="windows";
 public string Current {get;private set;}
 public event Action<string> PageChanged;
 internal Action BeforeWindowsPage;

 readonly Dispatcher dispatcher=Dispatcher.CurrentDispatcher;
 readonly FenceService fences;
 readonly WallpaperService wallpaper;
 Task pending=Task.FromResult(0);

 public DesktopPages(FenceService fences,WallpaperService wallpaper){
  this.fences=fences;this.wallpaper=wallpaper;Current=AWallPage;
 }
 public async void SetPage(string page){
  try{await SetPageAsync(page);}
  catch(Exception e){fences.Say("桌面页面切换失败："+e.Message);}
 }
 public Task SetPageAsync(string page){
  dispatcher.VerifyAccess();
  if(page!=AWallPage&&page!=WindowsPage)throw new ArgumentException("page 应为 awall 或 windows。","page");
  bool changed=page!=Current;
  if(!changed&&!pending.IsFaulted)return pending;
  bool windows=page==WindowsPage;
  if(changed&&windows&&BeforeWindowsPage!=null)BeforeWindowsPage();
  Current=page;
  fences.SetPageHidden(windows);
  pending=FinishPageAsync(windows);
  if(changed){var handler=PageChanged;if(handler!=null)handler(page);}
  return pending;
 }
 async Task FinishPageAsync(bool windows){
  await wallpaper.SetBlocksHidden(windows);
  await dispatcher.InvokeAsync(ScreenCapture.WaitForComposition,DispatcherPriority.Render);
 }
 public void Toggle(){SetPage(Current==AWallPage?WindowsPage:AWallPage);}
}
}
