using System;
using System.Linq;
using System.Collections.Generic;
using Forms = System.Windows.Forms;

namespace AWall {
// Data channels (DataHub, roadmap 6.1) for the pages this service runs:
//   live display     -> each player page gets the channels its blocks and its HTML wallpaper subscribe to
//   static display   -> values are read once per render; a "changed" channel (theme, time zone) re-renders it
// Sources only run while a visible, unpaused player wants them (UpdateDemand, every Tick).
public partial class WallpaperService {
 public DataPermissions Permissions;
 internal bool WebAllows(Item item,string channel){
  return item!=null && item.Type=="web" && WebPresent.Of(item.File).Data.Any(d=>
   String.Equals(DataPermissions.Channel(d,null),channel,StringComparison.OrdinalIgnoreCase)) &&
   (!DataPermissions.Restricted(channel) || (Permissions!=null && Permissions.Allows(item.File,channel)));
 }
 DataHub hub;
 public DataHub Data {
  get {return hub;}
  set {
   if(hub!=null){hub.Published-=DataPublished;hub.StopAll();}
   hub=value;ScenePlayer.WebAllows=WebAllows;
   if(value==null)Player.DataFor=null;
   else{Player.DataFor=delegate(Forms.Screen s,Item item){return value.LiveSnapshot(s.DeviceName,ChannelsFor(s.DeviceName,item));};value.Published+=DataPublished;}
  }
 }
 // Channels (source names) wanted on a display showing this item: its blocks plus an HTML wallpaper's <meta name="awall-data">.
 public HashSet<string> ChannelsFor(string device,Item item){
  var set=blocks==null?new HashSet<string>(StringComparer.OrdinalIgnoreCase):blocks.ChannelsFor(device);
  if(item!=null&&item.Type=="web")foreach(var d in WebPresent.Of(item.File).Data){var s=DataPermissions.Channel(d,null);if(s!=null&&WebAllows(item,s))set.Add(s);}
  return set;
 }
 HashSet<string> ChannelsFor(Player p){return p.Monitor==null?new HashSet<string>():ChannelsFor(p.Monitor.DeviceName,p.Item);}
 // Displays that show something subscribing to this channel (MainWindow picks theme colours for them).
 public List<string> DisplaysWanting(string channel){
  var result=new List<string>();
  foreach(var s in Forms.Screen.AllScreens){Item item;layout.TryGetValue(s.DeviceName,out item);if(ChannelsFor(s.DeviceName,item).Contains(channel))result.Add(s.DeviceName);}
  return result;
 }
 // Called from Tick with the pause decision: nothing visible means nothing is sampled.
 void UpdateDemand(bool hidden){
  if(hub==null)return;
  var want=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  if(!hidden)foreach(var p in players)if(!p.IsClosed&&p.Ready&&p.Scene.SupportsBlocks)want.UnionWith(ChannelsFor(p));
  hub.SetDemand(want);
 }
 internal void TestDemand(bool hidden){UpdateDemand(hidden);}
 void DataPublished(string channel,string device,string json){
  foreach(var p in players.Concat(previousPlayers).Concat(standbys.Values).ToList()){
   if(p.IsClosed||p.Monitor==null||(device!=null&&p.Monitor.DeviceName!=device))continue;
   if(DataPermissions.Restricted(channel)&&(!players.Contains(p)||manualPause||locked||coveredNow))continue;
   if(ChannelsFor(p).Contains(channel))p.Scene.SetData(channel,json);
  }
  var source=hub==null?null:hub.Source(channel);
  if(source==null||!source.RefreshesStatic)return;
  foreach(var pair in statics.ToArray()){
   if(device!=null&&pair.Key!=device)continue;
   if(!ChannelsFor(pair.Key,pair.Value.Item).Contains(channel))continue;
   var s=pair.Value;InvalidateStatic(pair.Key,s);
  }
 }
}
}
