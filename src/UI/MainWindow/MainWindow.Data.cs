using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;

namespace AWall {
// Data channels (Features/Desktop/DataHub, roadmap 6.1): sources, wallpaper colours for fences and the
// theme channel, and the data.* commands. WallpaperService delivers the values to the pages.
public partial class MainWindow {
 readonly DataHub hub=new DataHub();
 ThemeSource themeSource;
 void StartData(){
  permissions=new DataPermissions(Path.Combine(data,"data-permissions.json"));
  blocks.Permissions=permissions;blocks.Authorize=AuthorizeBlock;
  wallpaper.Permissions=permissions;
  hub.Register(new SystemStatusSource());hub.Register(new AudioSource());hub.Register(mediaSource);
  themeSource=new ThemeSource();
  hub.Register(new TimeSource());hub.Register(new IdleSource());hub.Register(themeSource);
  hub.Status+=SetStatus;
  wallpaper.Data=hub;
  // Colours are picked once per wallpaper change (the new frame is up by then), not on every state change.
  themeTimer.Tick+=delegate{themeTimer.Stop();var t=UpdateTheme(true);};
  wallpaper.Changed+=delegate{if(wallpaper.Loading)return;string sig=ThemeSignature();if(sig!=themeSignature){themeSignature=sig;ScheduleTheme();}};
  blocks.Changed+=delegate(string d){if(wallpaper.DisplaysWanting("theme").Any(x=>!themeSource.Has(x)))ScheduleTheme();};
  ScheduleTheme();
 }
 readonly System.Windows.Threading.DispatcherTimer themeTimer=new System.Windows.Threading.DispatcherTimer(){Interval=TimeSpan.FromMilliseconds(900)};
 bool themeBusy;string themeSignature;
 string ThemeSignature(){return String.Join("|",wallpaper.Layout.OrderBy(x=>x.Key).Select(x=>x.Key+"="+(x.Value==null?"":x.Value.File)));}
 void ScheduleTheme(){themeTimer.Stop();themeTimer.Start();}
 // Displays with fences or with something subscribed to "theme": one palette each, from what the display shows.
 internal async Task UpdateTheme(bool animate){
  if(themeBusy){ScheduleTheme();return;}themeBusy=true;
  try{
   var displays=fences.FenceDisplays.Concat(wallpaper.DisplaysWanting("theme")).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
   foreach(var display in displays){
    var screen=Forms.Screen.AllScreens.FirstOrDefault(s=>s.DeviceName==display);if(screen==null)continue;
    string frame=Path.Combine(AppPaths.Data,"theme-"+display.Trim('\\','.')+".jpg");
    string image=await wallpaper.ThemeImageAsync(screen,frame);
    var palette=await Task.Run(delegate{return WallpaperPalette.FromImage(image);});
    fences.SetPalette(display,palette,animate&&fences.HasPalette(display));
    if(themeSource!=null)themeSource.Set(display,palette);
   }
  }catch(Exception e){SetStatus("按壁纸取色失败："+e.Message);}
  finally{themeBusy=false;}
 }
 static string DisplayNumber(string device){var list=WallpaperService.OrderedScreens();for(int i=0;i<list.Length;i++)if(list[i].DeviceName==device)return (i+1).ToString();return device;}
 void RegisterDataCommands(){
  RegisterPermissionCommands();RegisterSceneCommands();
  commands.Register("data.list","data.list","列出数据频道：是否在采集、推送次数、当前值",delegate(CommandArgs a){
   var list=new List<object>();
   foreach(var s in hub.Sources.OrderBy(x=>x.Name)){
    object value;
    if(s.PerDisplay){var per=new Dictionary<string,object>();foreach(var screen in WallpaperService.OrderedScreens())per[DisplayNumber(screen.DeviceName)]=s.Read(screen.DeviceName);value=per;}
    else value=DataPermissions.Restricted(s.Name)&&!hub.IsActive(s.Name)?null:s.Read(null);
    list.Add(new Dictionary<string,object>{{"channel",s.Name},{"active",hub.IsActive(s.Name)},{"perDisplay",s.PerDisplay},{"publishes",hub.PublishCount(s.Name)},{"value",value}});
   }
   var active=hub.Active.ToList();
   return CommandResult.Success(list.Count+" 个频道，正在采集："+(active.Count==0?"无":String.Join("、",active)),list);
  });
  commands.Register("data.get","data.get channel=<频道> [display=1..n]","读取一个数据频道的当前值",delegate(CommandArgs a){
   var s=hub.Source(a.Get("channel"));if(s==null)return CommandResult.Fail("没有这个频道："+a.Get("channel")+"，可用："+String.Join(" / ",hub.Sources.Select(x=>x.Name)));
   string device,error;if(!TryDisplay(a.Get("display"),out device,out error))return CommandResult.Fail(error);
   if(s.PerDisplay&&device==null)device=Forms.Screen.PrimaryScreen.DeviceName;
   if(DataPermissions.Restricted(s.Name)&&!hub.IsActive(s.Name))return CommandResult.Fail("该频道没有正在采集的已授权订阅者。");
   object value=s.Read(s.PerDisplay?device:null);
   return CommandResult.Success(s.Name+"："+hub.Serialize(value),value);
  });
 }
}
}
