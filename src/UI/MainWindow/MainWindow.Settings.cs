using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace AWall {
// Settings: MP4 backend, theme, autostart, settings.ini access (AppSettings).
public partial class MainWindow {
 // ---- MP4 backend (settings.ini videoBackend=builtin|webview2|mpv; --video-backend=... overrides for tests)
 void LoadVideoBackend(){
  string value=LoadSetting("videoBackend");
  var arg=Environment.GetCommandLineArgs().FirstOrDefault(x=>x.StartsWith("--video-backend="));if(arg!=null)value=arg.Substring(16);
  ScenePlayer.VideoBackend=value=="mpv"?"mpv":value=="webview2"?"webview2":"builtin";
 }
 // What new MP4 players actually use: mpv only when chosen and its files are present.
 static bool MpvActive {get {return ScenePlayer.VideoBackend=="mpv"&&ScenePlayer.MpvAvailable;}}
 void SetVideoBackend(string backend){
  if(backend==ScenePlayer.VideoBackend)return;
  ScenePlayer.VideoBackend=backend=="mpv"&&ScenePlayer.MpvAvailable?"mpv":backend=="webview2"?"webview2":"builtin";
  SaveSetting("videoBackend",ScenePlayer.VideoBackend);UpdateSettingsUi();
  var selected=library.SelectedItem as Item;if(selected!=null)ShowDetail(selected);
  string label=MpvActive?"mpv":ScenePlayer.VideoBackend=="webview2"?"WebView2":"原生硬解";
  if(!wallpaper.Loading&&wallpaper.HasVideo){SetStatus("正在用 "+label+" 重新加载 MP4…");ReloadVideos();}
  else SetStatus("MP4 播放器已切换为 "+label+"，下次播放 MP4 时生效。");
 }
 async void ReloadVideos(){try{await wallpaper.ReloadAsync();}catch(Exception e){SetStatus(e.Message);}}
 // ---- PKG quality (settings.ini pkgQuality=high|medium|low|off; WebWallGL post-processing resolution)
 static readonly string[] PkgQualityLevels={"high","medium","low","off"};
 static string PkgQualityLabel(string level){return level=="medium"?"均衡":level=="low"?"省电":level=="off"?"关闭特效":"原画质";}
 void LoadPkgQuality(){
  string value=LoadSetting("pkgQuality");
  ScenePlayer.PkgQuality=PkgQualityLevels.Contains(value)?value:"high";
 }
 // Saves the level and reloads PKG wallpapers that are showing now. Returns the status message.
 string SetPkgQuality(string level){
  ScenePlayer.PkgQuality=level;SaveSetting("pkgQuality",level);UpdateSettingsUi();
  string message;
  if(!wallpaper.Loading&&wallpaper.HasScene){message="PKG 画质：正在用“"+PkgQualityLabel(level)+"”重新加载…";ReloadVideos();}
  else message="PKG 画质已切换为“"+PkgQualityLabel(level)+"”，下次播放 PKG 时生效。";
  SetStatus(message);return message;
 }
 void UpdateSettingsUi(){
  bool rotationOn=wallpaper.RotationOn;int listCount=wallpaper.RotationListCount;
  bool overlayOn=overlay!=null&&overlay.Enabled;
  if(overlaySwitch!=null)overlaySwitch.IsChecked=overlayOn;
  SetPopupText(rotationIntervalButton,"每 "+WallpaperService.RotationLabel(wallpaper.RotationMinutes));
  SetPopupText(rotationOrderButton,wallpaper.RotationRandom?"随机":"按素材库顺序");
  SetPopupText(videoBackendButton,ScenePlayer.VideoBackend=="mpv"?(ScenePlayer.MpvAvailable?"mpv":"mpv（未找到，用原生）"):ScenePlayer.VideoBackend=="webview2"?"WebView2":"原生硬解");
  SetPopupText(pkgQualityButton,PkgQualityLabel(ScenePlayer.PkgQuality));
  if(pkgQualityButton!=null)pkgQualityButton.ToolTip="后处理特效分辨率：原画质 1.0 倍、均衡 0.7 倍、省电 0.4 倍，或关闭特效。";
  if(overlay!=null)SetPopupText(overlayMinutesButton,IdleOverlay.Label(overlay.Minutes));
  SetPopupText(themePopup,themeMode=="light"?"浅色":themeMode=="dark"?"深色":"跟随系统");
  if(rotationIntervalButton!=null)rotationIntervalButton.IsEnabled=rotationOn;
  if(rotationOrderButton!=null)rotationOrderButton.IsEnabled=rotationOn;
  if(overlayMinutesButton!=null)overlayMinutesButton.IsEnabled=overlayOn;
  if(settingsHint!=null)settingsHint.Text=rotationOn?"正在轮播"+(listCount==0?"整个素材库":"轮播列表中的 "+listCount+" 项")+"。暂停、锁屏或被全屏窗口遮挡时不切换。":"在素材详情里点“加入轮播”建立轮播列表；列表为空时轮播整个素材库。";
 }
 // ---- Start with Windows (registry details in Platform/Autostart.cs)
 void SetAutostart(bool on){
  try{Autostart.Set(on);
   SetStatus(on?"已开启开机自动启动：登录后只在托盘运行，并恢复上次的壁纸。":"已关闭开机自动启动。");
  }catch(Exception e){SetStatus("设置开机自动启动失败："+e.Message);}
  autostartSwitch.IsChecked=Autostart.Enabled;
 }
 void RepairAutostart(){try{string old=Autostart.Repair();if(old!=null)TransitionLog("autostart-repaired "+old+" -> "+Autostart.ExePath);}catch(Exception e){TransitionLog("autostart-repair-failed "+e.Message);}}
 // ---- settings.ini (AppSettings) and the library folder
 void LoadLibraryRoot(){
  try{string value=AppSettings.Get("libraryRoot");if(String.IsNullOrEmpty(value)||!Path.IsPathRooted(value))return;value=Path.GetFullPath(value).TrimEnd('\\');
   // Older builds saved library\wallpaper-engine; the typed layout lives one level up.
   if(Path.GetFileName(value).Equals("wallpaper-engine",StringComparison.OrdinalIgnoreCase)&&!Directory.Exists(Path.Combine(value,"pkg")))value=Path.GetDirectoryName(value);
   if(Path.GetFileName(value).Equals("library",StringComparison.OrdinalIgnoreCase)&&Directory.Exists(Path.Combine(value,"wallpapers")))value=Path.Combine(value,"wallpapers");
   if(Directory.Exists(value))root=value;}catch(Exception e){TransitionLog("load-library-failed: "+e.Message);}
 }
 void SaveSettings(){try{AppSettings.Set("theme",themeMode);AppSettings.Set("libraryRoot",root);}catch(Exception e){SetStatus("保存设置失败："+e.Message);}}
 string LoadThemeMode(){string v=AppSettings.Get("theme");return v=="light"||v=="dark"||v=="system"?v:"system";}
 string LoadSetting(string key){return AppSettings.Get(key);}
 void SaveSetting(string key,string value){try{AppSettings.Set(key,value);}catch(Exception e){TransitionLog("save-setting-failed: "+e.Message);}}
 // ---- Theme: follow Windows (default) -> light -> dark, remembered in settings.ini.
 bool ResolveDark(){return themeMode=="dark"||(themeMode=="system"&&Theme.SystemPrefersDark());}
 void SetThemeMode(string mode){
  if(mode==themeMode)return;
  themeMode=mode;SaveSettings();ApplyTheme();
 }
 // Acrylic behind the window when Windows allows it (palette already chosen for it); if DWM refuses,
 // fall back to the opaque palette so the window never shows black.
 void ApplyBackdrop(){
  bool on=Theme.Backdrop(windowHandle,darkNow,glassNow);
  if(glassNow&&!on&&windowHandle!=IntPtr.Zero){glassNow=false;Resources.MergedDictionaries[0]=Theme.Palette(darkNow,false);}
 }
 void ApplyTheme(){
  darkNow=ResolveDark();glassNow=Theme.GlassAvailable();Resources.MergedDictionaries[0]=Theme.Palette(darkNow,glassNow);
  ApplyBackdrop();ApplyMenuTheme();UpdateSettingsUi();
  if(propsWindow!=null)propsWindow.UpdateTitleBar(darkNow);
 }
 void PreferenceChanged(object s,UserPreferenceChangedEventArgs e){
  if(e.Category!=UserPreferenceCategory.General&&e.Category!=UserPreferenceCategory.Color&&e.Category!=UserPreferenceCategory.Accessibility)return;
  Dispatcher.BeginInvoke(new Action(delegate{if((themeMode=="system"&&ResolveDark()!=darkNow)||Theme.GlassAvailable()!=glassNow)ApplyTheme();}));
 }
}
}
