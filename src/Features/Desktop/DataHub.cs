using System;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AWall {
// Data channels for blocks and HTML wallpapers (docs/tasks/desktop.md "数据源频道", roadmap 6).
// One source per channel; the hub samples once and hands the same JSON to every subscriber.
// A source only runs while some visible page wants it (SetDemand, from WallpaperService.Tick).
public abstract class DataSource {
 public abstract string Name {get;}
 // Values differ per display (theme). Others publish with display = null.
 public virtual bool PerDisplay {get {return false;}}
 // A change re-renders static displays (theme, time zone). Continuous sources (idle) wait for the scheduled refresh.
 public virtual bool RefreshesStatic {get {return false;}}
 // The current value, also while stopped (static displays read it when they render).
 public abstract object Read(string display);
 public virtual System.Threading.Tasks.Task<object> ReadOnce(string display){return System.Threading.Tasks.Task.FromResult(Read(display));}
 public virtual void Start(){}
 public virtual void Stop(){}
 internal Action<string,object> Publish;
 protected void Raise(string display,object value){var h=Publish;if(h!=null)h(display,value);}
}

public sealed class DataHub {
 // "sys.cpu" -> "sys", "theme" -> "theme", "folder:C:\x" stays whole.
 public static string SourceOf(string declared){
  return DataPermissions.SourceOf(declared);
 }
 readonly Dictionary<string,DataSource> sources=new Dictionary<string,DataSource>(StringComparer.OrdinalIgnoreCase);
 readonly HashSet<string> active=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
 readonly Dictionary<string,string> last=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
 readonly Dictionary<string,int> counts=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
 readonly JavaScriptSerializer json=new JavaScriptSerializer();
 // channel, display (null = every display), value as JSON. Only raised when the value changed.
 public event Action<string,string,string> Published;
 public event Action<string> Status;

 public void Register(DataSource s){
  sources[s.Name]=s;
  s.Publish=delegate(string display,object value){Emit(s,display,value);};
 }
 public IEnumerable<DataSource> Sources {get {return sources.Values;}}
 public DataSource Source(string name){
  DataSource source;
  return name!=null && sources.TryGetValue(SourceOf(name)??"",out source)?source:null;
 }
 internal void EnsureFolder(string channel){
  if(channel!=null && channel.StartsWith("folder:",StringComparison.OrdinalIgnoreCase) && !sources.ContainsKey(channel))
   Register(new FolderSource(channel.Substring(7)));
 }
 public bool IsActive(string name){return active.Contains(SourceOf(name)??"");}
 public IEnumerable<string> Active {get {return active.ToList();}}
 public int PublishCount(string name){int n;return counts.TryGetValue(SourceOf(name)??"",out n)?n:0;}

 // Channels some visible page subscribes to: start the missing sources, stop the rest.
 public void SetDemand(IEnumerable<string> channels){
  var want=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  foreach(var c in channels??new string[0]){var s=SourceOf(c);EnsureFolder(s);if(s!=null&&sources.ContainsKey(s))want.Add(s);}
  foreach(var name in active.Where(x=>!want.Contains(x)).ToList()){
   active.Remove(name);try{sources[name].Stop();}catch(Exception e){Say("数据源 "+name+" 停止失败："+e.Message);}
  }
  foreach(var name in want.Where(x=>!active.Contains(x)).ToList()){
   active.Add(name);last.Remove(name+"|");try{sources[name].Start();}catch(Exception e){active.Remove(name);sources[name].Stop();Say("数据源 "+name+" 启动失败："+e.Message);}
  }
 }
 public void StopAll(){SetDemand(null);}

 public string Serialize(object value){try{return json.Serialize(value);}catch{return "null";}}
 // New live players get the last authorized sample without starting a stopped private source.
 public Dictionary<string,string> LiveSnapshot(string display,IEnumerable<string> channels){
  var set=channels.ToList();
  var result=Snapshot(display,set.Where(c=>!DataPermissions.Restricted(c)));
  foreach(var channel in set.Where(DataPermissions.Restricted)){
   string value;
   if(IsActive(channel)&&last.TryGetValue(channel+"|",out value))result[channel]=value;
  }
  return result;
 }
 // Current values of these channels for one display (a new page, a static render).
 public Dictionary<string,string> Snapshot(string display,IEnumerable<string> channels){
  var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  foreach(var c in channels??new string[0]){
   var name=SourceOf(c);EnsureFolder(name);DataSource s;if(name==null||result.ContainsKey(name)||!sources.TryGetValue(name,out s))continue;
   try{result[name]=Serialize(s.Read(s.PerDisplay?display:null));}catch(Exception e){Say("数据源 "+name+" 读取失败："+e.Message);}
  }
  return result;
 }
 void Emit(DataSource s,string display,object value){
  string text=Serialize(value),key=s.Name+"|"+(s.PerDisplay?display??"":"");string old;
  if(last.TryGetValue(key,out old)&&old==text)return;
  last[key]=text;int n;counts.TryGetValue(s.Name,out n);counts[s.Name]=n+1;
  var h=Published;if(h!=null)h(s.Name,s.PerDisplay?display:null,text);
 }
 void Say(string m){var h=Status;if(h!=null)h(m);}
}

// time: pages compute the clock themselves; the host only tells them about time-zone changes.
public sealed class TimeSource : DataSource {
 readonly Dispatcher dispatcher=Dispatcher.CurrentDispatcher;bool running;
 public override string Name {get {return "time";}}
 public override bool RefreshesStatic {get {return true;}}
 public override object Read(string display){
  var tz=TimeZoneInfo.Local;var now=DateTime.Now;
  return new Dictionary<string,object>{{"zone",tz.Id},{"name",tz.IsDaylightSavingTime(now)?tz.DaylightName:tz.StandardName},{"offset",(int)tz.GetUtcOffset(now).TotalMinutes}};
 }
 public override void Start(){if(running)return;running=true;SystemEvents.TimeChanged+=Changed;}
 public override void Stop(){if(!running)return;running=false;SystemEvents.TimeChanged-=Changed;}
 void Changed(object s,EventArgs e){dispatcher.BeginInvoke(new Action(delegate{TimeZoneInfo.ClearCachedData();if(running)Raise(null,Read(null));}));}
}

// idle: seconds since the last keyboard / mouse input, whether the session is locked, and "away"
// after AwaySeconds. Polled once a second while subscribed; only changes are published.
public sealed class IdleSource : DataSource {
 public const int AwaySeconds=300;
 readonly DispatcherTimer timer=new DispatcherTimer(){Interval=TimeSpan.FromSeconds(1)};
 bool locked;
 public IdleSource(){
  timer.Tick+=delegate{Raise(null,Read(null));};
  var d=Dispatcher.CurrentDispatcher;
  SystemEvents.SessionSwitch+=delegate(object s,SessionSwitchEventArgs e){
   d.BeginInvoke(new Action(delegate{
    if(e.Reason==SessionSwitchReason.SessionLock)locked=true;else if(e.Reason==SessionSwitchReason.SessionUnlock)locked=false;else return;
    if(timer.IsEnabled)Raise(null,Read(null));
   }));
  };
 }
 public override string Name {get {return "idle";}}
 public static int IdleSeconds(){
  var info=new Native.LastInputInfo(){Size=(uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.LastInputInfo))};
  if(!Native.GetLastInputInfo(ref info))return 0;
  return (int)(Math.Max(0,unchecked((uint)Environment.TickCount-info.Time))/1000);
 }
 public override object Read(string display){
  int idle=IdleSeconds();
  return new Dictionary<string,object>{{"idle",idle},{"locked",locked},{"away",locked||idle>=AwaySeconds}};
 }
 public override void Start(){timer.Start();Raise(null,Read(null));}
 public override void Stop(){timer.Stop();}
}

// theme: each display's colours, picked from its wallpaper (the same palette the fences use).
// MainWindow computes palettes after a wallpaper change and hands them in with Set.
public sealed class ThemeSource : DataSource {
 readonly Dictionary<string,FencePalette> palettes=new Dictionary<string,FencePalette>(StringComparer.OrdinalIgnoreCase);
 public override string Name {get {return "theme";}}
 public override bool PerDisplay {get {return true;}}
 public override bool RefreshesStatic {get {return true;}}
 public bool Has(string display){return display!=null&&palettes.ContainsKey(display);}
 public void Set(string display,FencePalette p){if(display==null||p==null)return;palettes[display]=p;Raise(display,Value(p));}
 public override object Read(string display){FencePalette p;return Value(display!=null&&palettes.TryGetValue(display,out p)?p:FencePalette.Default);}
 static string Hex(System.Windows.Media.Color c){return "#"+c.R.ToString("x2")+c.G.ToString("x2")+c.B.ToString("x2");}
 public static Dictionary<string,object> Value(FencePalette p){
  var a=p.Average;double lum=(0.2126*a.R+0.7152*a.G+0.0722*a.B)/255.0;
  return new Dictionary<string,object>{
   {"average",Hex(p.Average)},{"accent",Hex(p.Accent)},{"selected",Hex(p.Selected)},{"back",Hex(p.Back)},{"line",Hex(p.Line)},
   {"text",Hex(p.Text)},{"muted",Hex(p.Muted)},{"dark",lum<0.5},{"luminance",Math.Round(lum,3)}};
 }
}
}
