using System;
using System.IO;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace AWall {
// How often wallpaper content changes. Decides how it is shown and therefore what it costs.
public enum PresentMode {
 Static,   // never changes
 Interval, // changes every few minutes (data-driven art, calendars)
 Realtime  // animates (video, shader, live HTML)
}
// How the host actually shows a wallpaper (see PresentPolicy).
public enum PresentRoute {
 SystemWallpaper,           // hand the image to Windows; AWall renders nothing
 SnapshotToSystemWallpaper, // render offscreen on each update, hand the image to Windows, release the renderer
 LiveWindow                 // a live renderer in a desktop window, with pause / frame-rate rules
}
// "能静则静": pick the cheapest route that still shows the content correctly.
public static class PresentPolicy {
 // Setting the system wallpaper writes a file and may fade, so snapshots are for minutes, not seconds.
 public const int MinSnapshotSeconds=60;
 public static PresentRoute Choose(PresentMode present,int intervalSeconds){
  if(present==PresentMode.Static)return PresentRoute.SystemWallpaper;
  if(present==PresentMode.Interval&&intervalSeconds>=MinSnapshotSeconds)return PresentRoute.SnapshotToSystemWallpaper;
  return PresentRoute.LiveWindow;
 }
}
// How often an HTML wallpaper changes, declared in its <head>:
//   <meta name="awall-present" content="interval=300">   re-render every 300 s (>= 60) and hand the image to Windows
//   <meta name="awall-present" content="static">         render once and hand the image to Windows
//   (no tag, or content="realtime")                       live window, as before
// Pages that only change every few minutes (data art, calendars, weather) then cost nothing between updates.
public sealed class WebPresent {
 public PresentMode Mode=PresentMode.Realtime;
 public int IntervalSeconds;
 static readonly Regex Meta=new Regex("<meta\\b[^>]*\\bname\\s*=\\s*[\"']awall-present[\"'][^>]*>",RegexOptions.IgnoreCase);
 static readonly Regex Content=new Regex("\\bcontent\\s*=\\s*[\"']([^\"']*)[\"']",RegexOptions.IgnoreCase);
 static readonly Dictionary<string,Tuple<DateTime,WebPresent>> cache=new Dictionary<string,Tuple<DateTime,WebPresent>>(StringComparer.OrdinalIgnoreCase);

 // Cached by file and modification time; unreadable files count as realtime.
 public static WebPresent Of(string file){
  var result=new WebPresent();
  try{
   if(String.IsNullOrEmpty(file)||!File.Exists(file))return result;
   var stamp=File.GetLastWriteTimeUtc(file);Tuple<DateTime,WebPresent> hit;
   lock(cache){if(cache.TryGetValue(file,out hit)&&hit.Item1==stamp)return hit.Item2;}
   result=Parse(ReadHead(file));
   lock(cache){cache[file]=Tuple.Create(stamp,result);}
  }catch{}
  return result;
 }
 // <meta name="awall-present"> lives in <head>; avoid reading multi-MB embedded HTML into RAM.
 static string ReadHead(string file){
  using(var fs=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
  using(var reader=new StreamReader(fs,System.Text.Encoding.UTF8,true,4096)){
   var buf=new char[16384];
   int n=reader.ReadBlock(buf,0,buf.Length);
   return new string(buf,0,n);
  }
 }
 public static WebPresent Parse(string html){
  var result=new WebPresent();
  var meta=Meta.Match(html??"");if(!meta.Success)return result;
  var content=Content.Match(meta.Value);if(!content.Success)return result;
  string value=content.Groups[1].Value.Trim().ToLowerInvariant();
  if(value=="static"){result.Mode=PresentMode.Static;return result;}
  if(value.StartsWith("interval")){
   int seconds;string number=value.Substring("interval".Length).TrimStart('=',':',' ');
   if(int.TryParse(number,out seconds)&&seconds>0){result.Mode=PresentMode.Interval;result.IntervalSeconds=seconds;}
  }
  return result;
 }
}
}
