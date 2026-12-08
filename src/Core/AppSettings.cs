using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AWall {
// %LOCALAPPDATA%\AWall\settings.ini: one key=value per line.
// In-memory cache synchronized with file mtime + atomic replacement on write.
public static class AppSettings {
 static readonly object gate=new object();
 static Dictionary<string,string> cache;
 static DateTime cachedMtime=DateTime.MinValue;

 public static string FilePath {get {return Path.Combine(AppPaths.Data,"settings.ini");}}

 static Dictionary<string,string> LoadLocked(){
  string path=FilePath;
  if(!File.Exists(path)){cache=new Dictionary<string,string>(StringComparer.Ordinal);cachedMtime=DateTime.MinValue;return cache;}
  DateTime mtime=File.GetLastWriteTimeUtc(path);
  if(cache!=null&&mtime==cachedMtime)return cache;
  var map=new Dictionary<string,string>(StringComparer.Ordinal);
  foreach(var line in File.ReadAllLines(path)){
   int eq=line.IndexOf('=');
   if(eq<=0)continue;
   map[line.Substring(0,eq)]=line.Substring(eq+1).Trim();
  }
  cache=map;cachedMtime=mtime;
  return cache;
 }

 // Null when the key is missing or the file cannot be read.
 public static string Get(string key){
  if(String.IsNullOrEmpty(key))return null;
  try{
   lock(gate){
    string val;
    return LoadLocked().TryGetValue(key,out val)?val:null;
   }
  }catch{return null;}
 }

 // Atomically replaces the key's line. Throws on I/O failure so the caller decides how to report it.
 public static void Set(string key,string value){
  if(String.IsNullOrEmpty(key))throw new ArgumentException("设置键名不能为空。","key");
  string clean=(value??"").Replace('\r',' ').Replace('\n',' ').Trim();
  lock(gate){
   Directory.CreateDirectory(AppPaths.Data);
   var map=new Dictionary<string,string>(LoadLocked(),StringComparer.Ordinal);
   map[key]=clean;
   var lines=map.Select(p=>p.Key+"="+p.Value).ToList();
   string path=FilePath;
   string temp=path+".tmp";
   File.WriteAllLines(temp,lines);
   if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
   cache=map;
   cachedMtime=File.GetLastWriteTimeUtc(path);
  }
 }
}
}
