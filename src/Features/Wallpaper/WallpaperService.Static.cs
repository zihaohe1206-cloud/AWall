using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;

namespace AWall {
// "能静则静" for wallpapers: displays whose wallpaper does not animate have no player at all.
public partial class WallpaperService {
 sealed class StaticDisplay {public Item Item;public string Image;public int IntervalSeconds;public DateTime Next=DateTime.MaxValue;public bool Busy;}
 readonly Dictionary<string,StaticDisplay> statics=new Dictionary<string,StaticDisplay>();

 public static PresentRoute RouteOf(Item item){
  if(item==null)return PresentRoute.LiveWindow;
  if(item.Type=="image")return PresentRoute.SystemWallpaper;
  if(item.Type=="web"){
   var present=WebPresent.Of(item.File);
   return PresentPolicy.Choose(present.Mode,present.IntervalSeconds)==PresentRoute.LiveWindow?PresentRoute.LiveWindow:PresentRoute.SnapshotToSystemWallpaper;
  }
  return PresentRoute.LiveWindow;
 }
 public static string RouteName(Item item){var route=RouteOf(item);return route==PresentRoute.SystemWallpaper?"system-wallpaper":route==PresentRoute.SnapshotToSystemWallpaper?"snapshot":"live";}
 static bool IsLive(Item item){return RouteOf(item)==PresentRoute.LiveWindow;}
 static int RefreshSeconds(Item item){if(item==null||item.Type!="web")return 0;var present=WebPresent.Of(item.File);return present.Mode==PresentMode.Interval?present.IntervalSeconds:0;}
 bool StaticShows(string device,Item item){StaticDisplay shown;return statics.TryGetValue(device,out shown)&&SameItem(shown.Item,item);}
 Dictionary<string,Item> WithStatics(Dictionary<string,Item> live){foreach(var pair in statics)if(!live.ContainsKey(pair.Key))live[pair.Key]=pair.Value.Item;return live;}
 public bool CanSyncLock {get {return players.Count>0||statics.Count>0;}}
 public string StaticImage(string device){StaticDisplay shown;return statics.TryGetValue(device,out shown)?shown.Image:null;}

 async Task<string> PrepareStatic(Item item,Forms.Screen screen,CancellationToken cancel){
  if(item.Type=="image"){if(!File.Exists(item.File))throw new FileNotFoundException("图片不存在："+item.Title,item.File);return item.File;}
  return await RenderSnapshot(item,screen,cancel);
 }

 string SnapshotDir {get {return Path.Combine(data,TestMode?"snapshots-test":"snapshots");}}
 bool IsSnapshotFile(string path){try{string dir=Path.GetDirectoryName(Path.GetFullPath(path));return String.Equals(dir,Path.GetFullPath(SnapshotDir),StringComparison.OrdinalIgnoreCase);}catch{return false;}}
 static string DeviceKey(string device){return new string((device??"").Select(c=>Path.GetInvalidFileNameChars().Contains(c)||c=='.'?'_':c).ToArray()).Trim('_');}

 async Task<string> RenderSnapshot(Item item,Forms.Screen screen,CancellationToken cancel){
  Directory.CreateDirectory(SnapshotDir);
  string path=Path.Combine(SnapshotDir,DeviceKey(screen.DeviceName)+"-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+"-"+Guid.NewGuid().ToString("N")+".png");
  var clock=Stopwatch.StartNew();var p=new Player(item,screen);
  bool committed=false;
  try{
   p.Show();
   while(!p.Ready&&!p.Failed){
    cancel.ThrowIfCancellationRequested();
    if(clock.Elapsed.TotalSeconds>30)throw new TimeoutException("网页快照超时："+item.Title);
    await Task.Delay(50,cancel);
   }
   if(p.Failed)throw new Exception("网页快照失败："+p.LastError);
   await Task.Delay(1000,cancel);
   cancel.ThrowIfCancellationRequested();
   if(p.IsClosed||p.Failed)throw new Exception("网页快照失败："+p.LastError);
   await p.Scene.SnapshotPng(path);
   cancel.ThrowIfCancellationRequested();
   committed=true;
   TransitionLog("snapshot "+screen.DeviceName+" "+Path.GetFileName(path)+" ms="+clock.ElapsedMilliseconds);
   return path;
  }finally{
   try{p.Close();}catch{}
   if(!committed&&File.Exists(path))try{File.Delete(path);}catch{}
  }
 }

 void CommitStatic(Forms.Screen screen,Item item,string image){
  SystemWallpaper.Set(image,screen);
  int interval=RefreshSeconds(item);
  statics[screen.DeviceName]=new StaticDisplay(){Item=item,Image=image,IntervalSeconds=interval,Next=interval>0?DateTime.UtcNow.AddSeconds(Math.Max(PresentPolicy.MinSnapshotSeconds,interval)):DateTime.MaxValue};
  CleanSnapshots(screen.DeviceName,image);
  string rootPrefix=LibraryRoot.EndsWith(Path.DirectorySeparatorChar.ToString())?LibraryRoot:LibraryRoot+Path.DirectorySeparatorChar;
  if(!TestMode&&item.Type=="web"&&(String.IsNullOrEmpty(item.Preview)||!File.Exists(item.Preview))&&Path.GetFullPath(item.File).StartsWith(rootPrefix,StringComparison.OrdinalIgnoreCase)){
   try{string target=Path.ChangeExtension(item.File,".png");File.Copy(image,target,true);item.Preview=target;item.ResetThumb();var handler=PreviewSaved;if(handler!=null)handler(item);}catch(Exception e){TransitionLog("snapshot-preview failed: "+e.Message);}
  }
 }

 void CleanSnapshots(string device,string keep){
  try{
   if(!Directory.Exists(SnapshotDir))return;
   foreach(var file in Directory.GetFiles(SnapshotDir,DeviceKey(device)+"-*.png"))if(!String.Equals(file,keep,StringComparison.OrdinalIgnoreCase))try{File.Delete(file);}catch{}
  }catch{}
 }

 void StaticTick(){
  if(statics.Count==0||transitioning||swapping||exiting||manualPause||locked||sleeping||coveredNow||overlayActive)return;
  var now=DateTime.UtcNow;
  foreach(var pair in statics.ToArray()){var s=pair.Value;if(!s.Busy&&s.IntervalSeconds>0&&now>=s.Next)RefreshStaticInBackground(pair.Key,s);}
 }

 async void RefreshStaticInBackground(string device,StaticDisplay state){try{await RefreshStatic(device,state,false);}catch{}}

 async Task RefreshStatic(string device,StaticDisplay s,bool reportFailure){
  var screen=Forms.Screen.AllScreens.FirstOrDefault(x=>x.DeviceName==device);if(screen==null)return;
  s.Busy=true;
  try{
   string image=await PrepareStatic(s.Item,screen,CancellationToken.None);
   StaticDisplay current;
   if(exiting||!statics.TryGetValue(device,out current)||current!=s){if(IsSnapshotFile(image))try{File.Delete(image);}catch{}return;}
   SystemWallpaper.Set(image,screen);s.Image=image;CleanSnapshots(device,image);
   ScheduleMemoryTrim();
  }catch(Exception e){TransitionLog("snapshot-refresh-failed "+e.Message);Say("网页快照刷新失败："+e.Message);if(reportFailure)throw;}
  finally{s.Busy=false;s.Next=s.IntervalSeconds>0?DateTime.UtcNow.AddSeconds(Math.Max(PresentPolicy.MinSnapshotSeconds,s.IntervalSeconds)):DateTime.MaxValue;}
 }

 async void WhenStaticReady(Task<string>[] work,int version,Action ready){
  try{await Task.WhenAll(work);}
  catch(OperationCanceledException){return;}
  catch(Exception e){
   if(version!=transitionVersion)return;
   var error=work.Where(t=>t.IsFaulted).Select(t=>t.Exception.GetBaseException().Message).FirstOrDefault()??e.Message;
   CancelTransition();Say("静态壁纸准备失败，已保留原壁纸："+error);return;
  }
  if(version==transitionVersion)ready();
  else{foreach(var t in work)if(t.Status==TaskStatus.RanToCompletion&&IsSnapshotFile(t.Result))try{File.Delete(t.Result);}catch{}}
 }

 public async Task<string> SnapshotToAsync(Forms.Screen screen,string target){
  Directory.CreateDirectory(Path.GetDirectoryName(target));
  StaticDisplay s;if(statics.TryGetValue(screen.DeviceName,out s)&&File.Exists(s.Image)){
   if(!String.Equals(Path.GetFullPath(s.Image),target,StringComparison.OrdinalIgnoreCase))File.Copy(s.Image,target,true);
   return target;
  }
  var p=players.FirstOrDefault(x=>x.Monitor!=null&&x.Monitor.DeviceName==screen.DeviceName&&!x.IsClosed&&x.Ready);
  if(p!=null){await p.Snapshot(target);if(File.Exists(target))return target;}
  Item item;if(layout.TryGetValue(screen.DeviceName,out item)&&item!=null&&!String.IsNullOrEmpty(item.Preview)&&File.Exists(item.Preview)){
   if(!String.Equals(Path.GetFullPath(item.Preview),target,StringComparison.OrdinalIgnoreCase))File.Copy(item.Preview,target,true);
   return target;
  }
  try{var system=SystemWallpaper.Get(screen);if(!String.IsNullOrEmpty(system)&&File.Exists(system)){
   if(!String.Equals(Path.GetFullPath(system),target,StringComparison.OrdinalIgnoreCase))File.Copy(system,target,true);
   return target;
  }}catch{}
  return null;
 }
}
}
