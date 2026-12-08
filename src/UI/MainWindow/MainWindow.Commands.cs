using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Forms = System.Windows.Forms;

namespace AWall {
// The command table. Tray items and buttons call these; a CLI / named pipe / MCP bridge will call the
// same names later (docs/ARCHITECTURE.md). Handlers run on the UI thread.
public partial class MainWindow {
 readonly CommandBus commands=new CommandBus();
 public CommandBus Commands {get {return commands;}}
 void RegisterCommands(){
  commands.Executed+=delegate(string name,CommandArgs args,CommandResult result){
   AppLog.Write(Path.Combine(data,"commands.log"),DateTime.Now.ToString("s")+" "+name+" "+String.Join(" ",args.ToDictionary().Select(x=>x.Key+"="+x.Value).ToArray())+" -> "+(result.Ok?"ok":"fail")+" "+result.Message);
  };
  commands.Register("app.show","app.show","打开主窗口",delegate(CommandArgs a){ShowMain();return CommandResult.Success("已打开主窗口。");});
  commands.Register("app.exit","app.exit","退出 AWall",delegate(CommandArgs a){Dispatcher.BeginInvoke(new Action(Exit));return CommandResult.Success("正在退出。");});
  commands.Register("app.commands","app.commands","列出全部命令",delegate(CommandArgs a){var list=commands.List();return CommandResult.Success(list.Count+" 个命令",list);});
  commands.Register("wallpaper.status","wallpaper.status","当前每块显示器的壁纸与暂停状态",delegate(CommandArgs a){return CommandResult.Success(current==null?"未播放":(wallpaper.Paused?"已暂停：":"正在播放：")+NowTitle(),StatusData());});
  commands.Register("wallpaper.apply","wallpaper.apply file=<路径或标题> [display=all|1..n]","把素材库里的素材设为动态壁纸（display 按“应用到”从左到右编号）",CmdApply);
  commands.Register("wallpaper.pause","wallpaper.pause","暂停壁纸",delegate(CommandArgs a){return SetPause(true);});
  commands.Register("wallpaper.resume","wallpaper.resume","继续播放壁纸",delegate(CommandArgs a){return SetPause(false);});
  commands.Register("wallpaper.toggle-pause","wallpaper.toggle-pause","暂停 / 继续",delegate(CommandArgs a){return SetPause(!wallpaper.Paused);});
  commands.Register("wallpaper.next","wallpaper.next","轮播到下一张",delegate(CommandArgs a){if(current==null)return CommandResult.Fail("当前没有壁纸。");wallpaper.RotateNow(true);return CommandResult.Success("正在切换到下一张。");});
  commands.Register("wallpaper.stop","wallpaper.stop","停止动态壁纸并清除恢复布局",delegate(CommandArgs a){wallpaper.Stop();return CommandResult.Success("动态壁纸已停止。");});
  commands.Register("wallpaper.lock-snapshot","wallpaper.lock-snapshot","把主显示器当前画面设为锁屏图片",delegate(CommandArgs a){if(!wallpaper.CanSyncLock)return CommandResult.Fail("请先加载壁纸，再同步锁屏快照。");wallpaper.SyncLock();return CommandResult.Success("正在同步锁屏快照。");});
  commands.Register("wallpaper.snapshot","wallpaper.snapshot file=<图片路径> [display=1..n]","把某块显示器当前的壁纸画面存成图片",delegate(CommandArgs a){
   string file=a.Get("file");if(String.IsNullOrEmpty(file))return CommandResult.Fail("缺少参数 file。");
   string device,error;if(!TryDisplay(a.Get("display"),out device,out error))return CommandResult.Fail(error);
   var screen=device==null?Forms.Screen.PrimaryScreen:Forms.Screen.AllScreens.First(s=>s.DeviceName==device);
   string target=Path.GetFullPath(file);
   wallpaper.SnapshotToAsync(screen,target).ContinueWith(t=>Dispatcher.BeginInvoke(new Action(delegate{SetStatus(t.IsFaulted?"截图失败："+t.Exception.GetBaseException().Message:t.Result==null?"这块显示器没有可截的画面。":"已保存画面："+t.Result);})));
   return CommandResult.Success("正在保存画面："+target);
  });
  commands.Register("library.scan","library.scan","重新扫描素材库",delegate(CommandArgs a){Scan();return CommandResult.Success("已扫描 "+items.Count+" 个素材。");});
  commands.Register("library.list","library.list","列出素材库",delegate(CommandArgs a){return CommandResult.Success(items.Count+" 个素材",items.Select(x=>new Dictionary<string,object>{{"title",x.Title},{"type",x.Type},{"file",x.File}}).ToList());});
  commands.Register("rotation.set","rotation.set [on=on|off] [minutes=5|15|30|60|180] [order=sequential|random]","设置轮播",CmdRotation);
  commands.Register("pkg.quality","pkg.quality [level=high|medium|low|off]","查看或设置 PKG 场景画质（后处理分辨率：原画质 / 均衡 / 省电 / 关闭特效）",delegate(CommandArgs a){
   string level=a.Get("level");
   if(String.IsNullOrEmpty(level))return CommandResult.Success("PKG 画质："+PkgQualityLabel(ScenePlayer.PkgQuality)+"（"+ScenePlayer.PkgQuality+"）",new Dictionary<string,object>{{"level",ScenePlayer.PkgQuality}});
   level=level.ToLowerInvariant();
   if(!PkgQualityLevels.Contains(level))return CommandResult.Fail("level 应为 high、medium、low 或 off。");
   return CommandResult.Success(SetPkgQuality(level),new Dictionary<string,object>{{"level",level}});
  });
  commands.Register("autostart.set","autostart.set on=on|off","开机自动启动",CmdAutostart);
  commands.Register("overlay.status","overlay.status","查看桌面锁屏遮罩的开关、闲置时间和当前状态",delegate(CommandArgs a){
   return CommandResult.Success("桌面锁屏遮罩："+(overlay.Enabled?"开":"关")+"，闲置 "+IdleOverlay.Label(overlay.Minutes)+(overlay.Active?"（正在显示）":""),
    new Dictionary<string,object>{{"enabled",overlay.Enabled},{"minutes",overlay.Minutes},{"active",overlay.Active},{"staging",overlay.Staging}});
  });
  commands.Register("overlay.set","overlay.set [on=on|off] [minutes=1..1440]","开启 / 关闭桌面锁屏遮罩，或设置闲置分钟数",CmdOverlaySet);
  commands.Register("overlay.show","overlay.show [on=on|off]","立即显示或关闭桌面锁屏遮罩（不带参数时切换）",CmdOverlayShow);
  commands.Register("desktop.icons","desktop.icons [visible=on|off]","显示 / 隐藏系统桌面图标（不带参数时切换；退出 AWall 时总会恢复）",CmdIcons);
  commands.Register("system-wallpaper.set","system-wallpaper.set file=<图片> [display=all|1..n]","任意位置的图片设为 Windows 系统壁纸（静态档：AWall 不参与渲染；其他显示器的动态壁纸保持不变）",CmdSystemWallpaper);
 }
 // Runs a command from the UI. Handlers report their own progress; failures show in the status line.
 void Run(string name){Run(name,null);}
 void Run(string name,CommandArgs args){var result=commands.Execute(name,args);if(!result.Ok&&!String.IsNullOrEmpty(result.Message))SetStatus(result.Message);}

 CommandResult SetPause(bool value){
  if(current==null)return CommandResult.Fail("当前没有壁纸。");
  wallpaper.SetPaused(value);return CommandResult.Success(value?"壁纸已暂停。":"壁纸继续播放。");
 }
 object StatusData(){
  var screens=WallpaperService.OrderedScreens();var layout=wallpaper.Layout;var displays=new List<Dictionary<string,object>>();
  for(int i=0;i<screens.Length;i++){Item shown;layout.TryGetValue(screens[i].DeviceName,out shown);
   displays.Add(new Dictionary<string,object>{{"display",i+1},{"primary",screens[i].Primary},{"title",shown==null?null:shown.Title},{"type",shown==null?null:shown.Type},{"file",shown==null?null:shown.File},{"route",shown==null?null:WallpaperService.RouteName(shown)}});}
  return new Dictionary<string,object>{{"paused",wallpaper.Paused},{"loading",wallpaper.Loading},{"displays",displays}};
 }
 // A library item by full path, then by title.
 Item FindItem(string key){
  if(String.IsNullOrEmpty(key))return null;
  var found=items.FirstOrDefault(x=>String.Equals(x.File,key,StringComparison.OrdinalIgnoreCase));if(found!=null)return found;
  try{string full=Path.GetFullPath(key);found=items.FirstOrDefault(x=>String.Equals(x.File,full,StringComparison.OrdinalIgnoreCase));if(found!=null)return found;}catch{}
  return items.FirstOrDefault(x=>String.Equals(x.Title,key,StringComparison.OrdinalIgnoreCase));
 }
 // display: empty or "all" = every display (device null), "1".."n" = numbered left to right.
 bool TryDisplay(string value,out string device,out string error){
  device=null;error=null;if(String.IsNullOrEmpty(value)||value.Equals("all",StringComparison.OrdinalIgnoreCase))return true;
  var screens=WallpaperService.OrderedScreens();int index;
  if(!int.TryParse(value,out index)||index<1||index>screens.Length){error="display 应为 all 或 1–"+screens.Length+"。";return false;}
  device=screens[index-1].DeviceName;return true;
 }
 CommandResult CmdApply(CommandArgs a){
  string key=a.Get("file");if(String.IsNullOrEmpty(key))return CommandResult.Fail("缺少参数 file。");
  var item=FindItem(key);if(item==null)return CommandResult.Fail("素材库里没有："+key);
  string device,error;if(!TryDisplay(a.Get("display"),out device,out error))return CommandResult.Fail(error);
  ApplyItem(item,device);return CommandResult.Success("正在加载："+item.Title);
 }
 async void ApplyItem(Item item,string device){try{await wallpaper.ApplyChosenAsync(item,device);}catch(Exception e){SetStatus(e.Message);}}
 CommandResult CmdRotation(CommandArgs a){
  int minutes=wallpaper.RotationMinutes;string order=a.Get("order");
  if(a.Has("minutes")&&(!int.TryParse(a.Get("minutes"),out minutes)||Array.IndexOf(WallpaperService.RotationChoices,minutes)<0))return CommandResult.Fail("minutes 只能是 5、15、30、60、180。");
  if(order!=null&&order!="sequential"&&order!="random")return CommandResult.Fail("order 应为 sequential 或 random。");
  if(a.Has("on")&&!a.IsFlag("on"))return CommandResult.Fail("on 应为 on 或 off。");
  wallpaper.ConfigureRotation(a.Has("minutes")?(int?)minutes:null,order,a.Has("on")?(bool?)a.Flag("on",wallpaper.RotationOn):null);
  return CommandResult.Success("轮播："+(wallpaper.RotationOn?"开":"关")+"，每 "+WallpaperService.RotationLabel(wallpaper.RotationMinutes)+"，"+(wallpaper.RotationRandom?"随机":"按顺序")+"。");
 }
 CommandResult CmdAutostart(CommandArgs a){
  if(!a.IsFlag("on"))return CommandResult.Fail("缺少参数 on=on|off。");
  bool on=a.Flag("on",false);SetAutostart(on);
  return Autostart.Enabled==on?CommandResult.Success(on?"已开启开机自动启动。":"已关闭开机自动启动。"):CommandResult.Fail("设置开机自动启动失败。");
 }
 // Static route of "能静则静": Windows draws the image, AWall renders nothing. Goes through the same
 // per-display plan as wallpaper.apply, so other displays keep their live wallpaper.
 CommandResult CmdSystemWallpaper(CommandArgs a){
  string file=a.Get("file");if(String.IsNullOrEmpty(file)||!File.Exists(file))return CommandResult.Fail("图片不存在："+file);
  if(!Item.IsImageFile(file))return CommandResult.Fail("只支持 "+String.Join(" / ",Item.ImageExtensions)+" 图片："+file);
  string device,error;if(!TryDisplay(a.Get("display"),out device,out error))return CommandResult.Fail(error);
  string full=Path.GetFullPath(file);
  var item=items.FirstOrDefault(x=>x.Type=="image"&&String.Equals(x.File,full,StringComparison.OrdinalIgnoreCase))??new Item(){Title=Path.GetFileNameWithoutExtension(full),Type="image",File=full,Preview=full};
  ApplyItem(item,device);
  return CommandResult.Success("正在设为系统壁纸："+item.Title);
 }
 CommandResult CmdOverlaySet(CommandArgs a){
  if(a.Has("on")&&!a.IsFlag("on"))return CommandResult.Fail("on 应为 on 或 off。");
  int minutes=overlay.Minutes;
  if(a.Has("minutes")&&(!int.TryParse(a.Get("minutes"),out minutes)||minutes<1||minutes>1440))return CommandResult.Fail("minutes 应为 1–1440 的整数。");
  overlay.Configure(a.Has("on")?(bool?)a.Flag("on",overlay.Enabled):null,a.Has("minutes")?(int?)minutes:null);
  return CommandResult.Success("桌面锁屏遮罩："+(overlay.Enabled?"开":"关")+"，闲置 "+IdleOverlay.Label(overlay.Minutes)+"。",
   new Dictionary<string,object>{{"enabled",overlay.Enabled},{"minutes",overlay.Minutes},{"active",overlay.Active}});
 }
 CommandResult CmdOverlayShow(CommandArgs a){
  if(a.Has("on")&&!a.IsFlag("on"))return CommandResult.Fail("on 应为 on 或 off。");
  bool want=a.Has("on")?a.Flag("on",true):!(overlay.Active||overlay.Staging);
  if(want){
   string error;
   if(!overlay.ShowNow(out error))return CommandResult.Fail(error);
   return CommandResult.Success("正在显示桌面锁屏遮罩。",new Dictionary<string,object>{{"active",overlay.Active},{"staging",overlay.Staging}});
  }
  overlay.Dismiss(true);
  return CommandResult.Success("已关闭桌面锁屏遮罩。",new Dictionary<string,object>{{"active",false}});
 }
 CommandResult CmdIcons(CommandArgs a){
  if(a.Has("visible")&&!a.IsFlag("visible"))return CommandResult.Fail("visible 应为 on 或 off。");
  bool visible=a.Has("visible")?a.Flag("visible",true):DesktopIcons.HiddenByAWall||!DesktopIcons.Visible;
  if(!DesktopIcons.SetVisible(visible))return CommandResult.Fail("找不到 Windows 桌面图标窗口，请稍后再试。");
  return CommandResult.Success(visible?"已显示桌面图标。":"已隐藏桌面图标（退出 AWall 时会恢复）。",new Dictionary<string,object>{{"visible",visible}});
 }
}
}
