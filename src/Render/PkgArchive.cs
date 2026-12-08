using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AWall {
// Lightweight Wallpaper Engine PKGV archive header index (~few KB in memory).
// Allows WebWallGL to stream individual entries on demand via sceneDir instead of
// pinning the entire 50-300 MB .pkg in a WebView2 SharedBuffer and JS sceneCache.
public sealed class PkgArchive {
 public struct Entry {
  public long Offset;
  public int Size;
 }

 readonly string path;
 readonly long dataStart;
 readonly long fileSize;
 readonly Dictionary<string,Entry> entries=new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
 readonly List<string> fonts=new List<string>();

 public string FilePath {get {return path;}}
 public long FileSize {get {return fileSize;}}
 public IList<string> Fonts {get {return fonts;}}

 PkgArchive(string path,long dataStart,long fileSize){
  this.path=path;this.dataStart=dataStart;this.fileSize=fileSize;
 }

 public static PkgArchive Open(string path){
  if(String.IsNullOrEmpty(path)||!File.Exists(path))return null;
  using(var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
  using(var br=new BinaryReader(fs,Encoding.UTF8,true)){
   long fileLen=fs.Length;
   if(fileLen<16)return null;
   uint magicLen=br.ReadUInt32();
   if(magicLen<4||magicLen>16||4+magicLen+4>fileLen)return null;
   string magic=Encoding.ASCII.GetString(br.ReadBytes((int)magicLen));
   if(!magic.StartsWith("PKGV",StringComparison.Ordinal))return null;
   uint count=br.ReadUInt32();
   if(count>200000)return null;
   var list=new List<KeyValuePair<string,Entry>>((int)Math.Min(count,4096));
   for(uint i=0;i<count;i++){
    if(fs.Position+4>fileLen)return null;
    uint nameLen=br.ReadUInt32();
    if(nameLen==0||nameLen>4096||fs.Position+nameLen+8>fileLen)return null;
    string name=Encoding.UTF8.GetString(br.ReadBytes((int)nameLen)).Replace('\\','/');
    uint off=br.ReadUInt32();
    uint sz=br.ReadUInt32();
    list.Add(new KeyValuePair<string,Entry>(name,new Entry(){Offset=off,Size=(int)sz}));
   }
   long dataStart=fs.Position;
   var archive=new PkgArchive(path,dataStart,fileLen);
   foreach(var kv in list){
    long start=dataStart+kv.Value.Offset;
    if(kv.Value.Size<0||start<dataStart||start+kv.Value.Size>fileLen)continue;
    archive.entries[kv.Key]=kv.Value;
    string lower=kv.Key.ToLowerInvariant();
    if(lower.StartsWith("fonts/")&&(lower.EndsWith(".ttf")||lower.EndsWith(".otf")||lower.EndsWith(".woff")||lower.EndsWith(".woff2")))
     archive.fonts.Add(kv.Key);
   }
   return archive;
  }
 }

 public bool Has(string name){
  if(String.IsNullOrEmpty(name))return false;
  return entries.ContainsKey(Normalize(name));
 }

 public byte[] Read(string name){
  if(String.IsNullOrEmpty(name))return null;
  Entry entry;
  if(!entries.TryGetValue(Normalize(name),out entry))return null;
  if(entry.Size==0)return new byte[0];
  using(var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
   fs.Seek(dataStart+entry.Offset,SeekOrigin.Begin);
   var buffer=new byte[entry.Size];
   int read=0;
   while(read<entry.Size){
    int n=fs.Read(buffer,read,entry.Size-read);
    if(n<=0)throw new EndOfStreamException("PKG 条目读取不完整："+name);
    read+=n;
   }
   return buffer;
  }
 }

 static string Normalize(string name){
  string s=name.Replace('\\','/');
  while(s.StartsWith("/",StringComparison.Ordinal))s=s.Substring(1);
  return s;
 }
}
}
