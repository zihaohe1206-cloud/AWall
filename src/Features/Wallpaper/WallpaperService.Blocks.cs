using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace AWall {
// Decoration blocks (roadmap 5.4) on top of each display's wallpaper:
//   live display    -> the player's page draws them (ScenePlayer.SetBlocks / scene/blocks-overlay.js)
//   image display   -> the image and the blocks are rendered off-screen together and handed to Windows
//   snapshot display-> the snapshot page already contains them
// Static displays with changing blocks (a clock) are re-rendered every minute, aligned to the minute.
public partial class WallpaperService {
 BlockService blocks;
 bool blocksHidden;
 int blocksPageVersion;
 public BlockService Blocks {
  get {return blocks;}
  set {
   if(blocks!=null){blocks.Changed-=BlocksChanged;blocks.Previewed-=BlocksPreviewed;}
   blocks=value;
   if(value==null)Player.BlocksFor=null;
   else{Player.BlocksFor=delegate(Forms.Screen s){return BlocksJson(s.DeviceName);};value.Changed+=BlocksChanged;value.Previewed+=BlocksPreviewed;}
  }
 }
 bool HasBlocks(string device){return !blocksHidden&&blocks!=null&&blocks.On(device).Count>0;}
 string BlocksJson(string device){return blocksHidden||blocks==null?"[]":blocks.JsonFor(device);}
 void PushBlocks(string device,bool updateData=false){
  foreach(var p in players.Concat(previousPlayers).Concat(standbys.Values).ToList()){
   if(p.IsClosed||p.Monitor==null||(device!=null&&p.Monitor.DeviceName!=device))continue;
   if(updateData && hub!=null)p.Scene.SetAllData(hub.LiveSnapshot(p.Monitor.DeviceName,ChannelsFor(p)));
   p.Scene.SetBlocks(BlocksJson(p.Monitor.DeviceName));
  }
 }
 public async Task SetBlocksHidden(bool hidden){
  dispatcher.VerifyAccess();
  blocksHidden=hidden;
  int version=++blocksPageVersion;
  var live=players.Concat(previousPlayers).Concat(standbys.Values).Distinct()
   .Where(p=>!p.IsClosed&&p.Monitor!=null&&p.Scene.SupportsBlocks).ToArray();
  var applyLive=live.Select(p=>ApplyPageBlocks(p,hidden)).ToArray();

  // Invalidate work that may already have captured the previous page. A wallpaper transition can
  // replace the static entries, so collect them after it commits.
  foreach(var state in statics.Values.Where(s=>s.Busy))state.Dirty=true;
  // Let the current dispatcher turn present the page before starting a static compose.
  await Dispatcher.Yield(DispatcherPriority.Background);
  while(!exiting&&version==blocksPageVersion&&Loading)await Task.Delay(25);
  if(!exiting&&version==blocksPageVersion){
   var refresh=statics.ToArray().Where(p=>blocks!=null&&(blocks.On(p.Key).Count>0||p.Value.Dirty))
    .Select(p=>RefreshPageStatic(p.Key,p.Value,version));
   await Task.WhenAll(applyLive.Concat(refresh));
  }else await Task.WhenAll(applyLive);
 }
 async Task ApplyPageBlocks(Player p,bool hidden){
  // Keep the blocks loaded and only hide them: showing them again is then instant (no iframe reloads).
  string json=blocks==null?"[]":blocks.JsonFor(p.Monitor.DeviceName);
  p.Scene.BlocksHidden=hidden;
  bool changed=p.Scene.BlocksJson!=json;
  if(changed)p.Scene.SetBlocks(json);
  if(!p.Ready)return;
  await p.Scene.Eval("window.__awallBlocksHidden && window.__awallBlocksHidden("+(hidden?"true":"false")+")");
  if(changed&&!hidden&&json!="[]"&&players.Contains(p))await p.Scene.BlocksReady(4000);
 }
 async Task RefreshPageStatic(string device,StaticDisplay state,int version){
  state.IntervalSeconds=RefreshSecondsFor(state.Item,device);
  do{
   state.Dirty=true;
   while(state.Busy&&version==blocksPageVersion&&!exiting)await Task.Delay(25);
   StaticDisplay current;
   if(version!=blocksPageVersion||exiting||!statics.TryGetValue(device,out current)||state!=current)return;
   await RefreshStatic(device,state,true);
  }while(state.Dirty&&version==blocksPageVersion&&!exiting);
 }
 void BlocksPreviewed(string device){dispatcher.BeginInvoke(new Action(delegate{PushBlocks(device);}));}
 void BlocksChanged(string device){
  dispatcher.BeginInvoke(new Action(delegate{
   PushBlocks(device,true);
   foreach(var pair in statics.ToArray()){
    if(device!=null&&pair.Key!=device)continue;
    var s=pair.Value;s.IntervalSeconds=RefreshSecondsFor(s.Item,pair.Key);
    InvalidateStatic(pair.Key,s);
   }
   if(players.Any(p=>p.Monitor!=null&&(device==null||p.Monitor.DeviceName==device)&&HasBlocks(p.Monitor.DeviceName)&&!p.Scene.SupportsBlocks))
    Say("mpv 播放器没有网页，不能显示装饰块；切回内置 MP4 播放器即可显示。");
  }));
 }
 int RefreshSecondsFor(Item item,string device){
  int a=RefreshSeconds(item),b=blocksHidden||blocks==null?0:blocks.RefreshSeconds(device);
  return a==0?b:b==0?a:Math.Min(a,b);
 }
 // Block-driven refreshes land just after the minute turns, so a clock is never a minute behind for long.
 DateTime NextRefresh(StaticDisplay s,string device){
  var now=DateTime.UtcNow;int seconds=Math.Max(PresentPolicy.MinSnapshotSeconds,s.IntervalSeconds);
  if(!blocksHidden&&blocks!=null&&blocks.RefreshSeconds(device)==PresentPolicy.MinSnapshotSeconds&&seconds==PresentPolicy.MinSnapshotSeconds){
   var local=DateTime.Now;var next=local.AddSeconds(60-local.Second).AddMilliseconds(-local.Millisecond).AddSeconds(1);
   return now.Add(next-local);
  }
  return now.AddSeconds(seconds);
 }
 // wallpaper.snapshot: what a display shows now (live frame with its blocks, or the static image) saved to a file.
 public async Task<string> SnapshotToAsync(Forms.Screen screen,string target){
  Directory.CreateDirectory(Path.GetDirectoryName(target));
  string image=await ThemeImageAsync(screen,target);if(image==null)return null;
  if(!String.Equals(Path.GetFullPath(image),target,StringComparison.OrdinalIgnoreCase))File.Copy(image,target,true);
  return target;
 }
 // An image plus the display's blocks, rendered by a throwaway page next to a copy of the image.
 internal async Task<string> RenderComposite(Item item,Forms.Screen screen){
  if(!File.Exists(item.File))throw new FileNotFoundException("图片不存在："+item.Title,item.File);
  string dir=Path.Combine(data,TestMode?"compose-test":"compose");Directory.CreateDirectory(dir);
  string key=DeviceKey(screen.DeviceName),bg="bg-"+key+Path.GetExtension(item.File).ToLowerInvariant();
  File.Copy(item.File,Path.Combine(dir,bg),true);
  string html=Path.Combine(dir,"compose-"+key+".html");
  File.WriteAllText(html,"<!doctype html><html><head><meta charset=\"utf-8\"><style>html,body{margin:0;height:100%;overflow:hidden;background:#000}"
   +"img{width:100%;height:100%;object-fit:cover;display:block}</style></head><body><img src=\""+bg+"?v="+DateTime.Now.Ticks+"\"></body></html>",new UTF8Encoding(false));
  return await RenderSnapshot(new Item(){Title=item.Title,Type="web",File=html,Preview=""},screen);
 }
}
}
