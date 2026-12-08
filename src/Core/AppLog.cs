using System;
using System.IO;
using System.Text;

namespace AWall {
// Safe append-only log helper with automatic size rotation so logs never grow unbounded
// and transient file locks or disk-full errors never crash the application.
public static class AppLog {
 const long MaxLogBytes=512L*1024L;
 static readonly object gate=new object();

 public static void Write(string filePath,string line){
  if(String.IsNullOrEmpty(filePath))return;
  try{
   lock(gate){
    string dir=Path.GetDirectoryName(filePath);
    if(!String.IsNullOrEmpty(dir)&&!Directory.Exists(dir))Directory.CreateDirectory(dir);
    if(File.Exists(filePath)){
     try{
      if(new FileInfo(filePath).Length>MaxLogBytes){
       string old=filePath+".old";
       try{if(File.Exists(old))File.Delete(old);}catch{}
       try{File.Move(filePath,old);}catch{try{File.WriteAllText(filePath,"");}catch{}}
      }
     }catch{}
    }
    File.AppendAllText(filePath,line+Environment.NewLine,Encoding.UTF8);
   }
  }catch{}
 }
}
}
