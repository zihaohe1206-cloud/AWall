using System;
using System.Drawing;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;

namespace AWall {
// Per-monitor wallpaper host backed by a pure-Win32 NativeHostWindow (zero WPF Window overhead).
public class Player : IDisposable {
 readonly NativeHostWindow host;
 bool presented,closed,hostFailed;
 string hostError="";

 public IntPtr Handle {get {return host.Handle;}}
 public IntPtr ParentHandle {get {return host.ParentHandle;} set {host.ParentHandle=value;}}
 public Forms.Screen Monitor;
 public Item Item;
 public ScenePlayer Scene;

 public bool Ready {get {return !hostFailed&&Scene.Ready;}}
 public bool Failed {get {return hostFailed||Scene.Failed;}}
 public string LastError {get {return hostFailed?hostError:Scene.LastError;}}
 public bool IsClosed {get {return closed;}}
 public Action<string> Report;

 public Player(Item item,Forms.Screen monitor){
  Monitor=monitor;
  Item=item;
  var b=monitor.Bounds;
  host=new NativeHostWindow(b.Width,b.Height);
  Scene=new ScenePlayer(item,monitor.DeviceName);
  Scene.Report+=ForwardReport;
  host.Resized+=delegate(int w,int h){if(!closed)Scene.Resize(w,h);};
 }

 public async void Show(){
  if(closed)return;
  host.ShowOffscreen();
  try{await Scene.Initialize(Handle,host.Width,host.Height);}
  catch(Exception e){HostFailure(e.Message);}
 }

 void HostFailure(string message){if(closed)return;hostFailed=true;hostError=message;if(Report!=null)Report(message);}
 void ForwardReport(string message){if(!closed&&Report!=null)Report(message);}

 public void Pause(bool value){if(!closed)Scene.Pause(value);}
 public void SetOccluded(bool value){if(!closed)Scene.SetOccluded(value);}
 public Task<string> Stats(){return Scene.Stats();}
 public Task SeekNearEnd(){return Scene.SeekNearEnd();}
 public Task<string> Snapshot(string path){return Scene.Snapshot(path);}
 public Task<Bitmap> CaptureFrame(){return Scene.CaptureFrame();}

 public void Attach(){
  if(closed)throw new ObjectDisposedException("Player");
  DesktopHost.Attach(Handle,Monitor,!presented);
  ParentHandle=DesktopHost.Parent();
  Scene.Resize(Monitor.Bounds.Width,Monitor.Bounds.Height);
 }

 public void Present(){
  if(!Ready)throw new InvalidOperationException("播放器尚未就绪。");
  presented=true;
  host.Presented=true;
  Attach();
  DesktopHost.Raise(Handle);
 }

 public void Close(){Dispose();}

 public void Dispose(){
  if(closed)return;
  closed=true;
  Report=null;
  Scene.Report-=ForwardReport;
  try{Scene.Dispose();}catch{}
  try{host.Dispose();}catch{}
 }
}
}
