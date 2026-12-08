using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AWall {
// Native Windows Media Foundation (IMFMediaEngine) + Direct3D 11 hardware-decoded MP4 player.
// Zero extra processes, zero external binaries, hardware DXVA decode directly into a DXGI swap chain
// on a pure Win32 HWND. All monitors share ONE persistent D3D11 device + DXGI Device Manager so
// switching MP4s never leaks GPU driver heaps, and all IMFMediaEngine calls execute on MTA threads.
public sealed class MfVideoPlayer : IDisposable {
 static readonly Guid CLSID_MFMediaEngineClassFactory=new Guid("b44392da-499b-446b-a4cb-005fead0e6d5");
 static readonly Guid IID_IMFMediaEngineClassFactory=new Guid("4d645ace-26aa-4688-9be1-df3516990b93");
 static readonly Guid MF_MEDIA_ENGINE_CALLBACK=new Guid(0xc60381b8,0x83a4,0x41f8,0xa3,0xd0,0xde,0x05,0x07,0x68,0x49,0xa9);
 static readonly Guid MF_MEDIA_ENGINE_DXGI_MANAGER=new Guid("065702da-1094-486d-8617-ee7cc4ee4648");
 static readonly Guid MF_MEDIA_ENGINE_VIDEO_OUTPUT_FORMAT=new Guid("5066893c-8cf9-42bc-8b8a-472212e52726");
 static readonly Guid IID_ID3D11Texture2D=new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
 static readonly Guid IID_IDXGIDevice=new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
 static readonly Guid IID_IDXGIFactory=new Guid("7b7166ec-21c7-44ae-b21a-c9ae321ae369");

 const uint DXGI_FORMAT_B8G8R8A8_UNORM=87;
 const uint DXGI_USAGE_RENDER_TARGET_OUTPUT=0x20;
 const uint DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL=3;
 const uint DXGI_SWAP_EFFECT_DISCARD=0;
 const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT=0x20;
 const uint D3D11_CREATE_DEVICE_VIDEO_SUPPORT=0x800;
 const uint D3D11_SDK_VERSION=7;
 const int DXGI_ERROR_DEVICE_REMOVED=unchecked((int)0x887A0005);
 const int DXGI_ERROR_DEVICE_RESET=unchecked((int)0x887A0007);

 [StructLayout(LayoutKind.Sequential)] struct MFVideoNormalizedRect {public float left,top,right,bottom;}
 [StructLayout(LayoutKind.Sequential)] struct RECT {public int left,top,right,bottom;}
 [StructLayout(LayoutKind.Sequential)] struct MFARGB {public byte rgbBlue,rgbGreen,rgbRed,rgbAlpha;}
 [StructLayout(LayoutKind.Sequential)] struct DXGI_RATIONAL {public uint Numerator,Denominator;}
 [StructLayout(LayoutKind.Sequential)] struct DXGI_MODE_DESC {public uint Width,Height;public DXGI_RATIONAL RefreshRate;public uint Format,ScanlineOrdering,Scaling;}
 [StructLayout(LayoutKind.Sequential)] struct DXGI_SAMPLE_DESC {public uint Count,Quality;}
 [StructLayout(LayoutKind.Sequential)] struct DXGI_SWAP_CHAIN_DESC {
  public DXGI_MODE_DESC BufferDesc;
  public DXGI_SAMPLE_DESC SampleDesc;
  public uint BufferUsage,BufferCount;
  public IntPtr OutputWindow;
  [MarshalAs(UnmanagedType.Bool)] public bool Windowed;
  public uint SwapEffect,Flags;
 }
 [StructLayout(LayoutKind.Sequential)] struct D3D11_TEXTURE2D_DESC {
  public uint Width,Height,MipLevels,ArraySize,Format;
  public DXGI_SAMPLE_DESC SampleDesc;
  public uint Usage,BindFlags,CPUAccessFlags,MiscFlags;
 }
 [StructLayout(LayoutKind.Sequential)] struct D3D11_MAPPED_SUBRESOURCE {
  public IntPtr pData;
  public uint RowPitch,DepthPitch;
 }

 [ComVisible(true),ComImport,Guid("fee7c112-e776-42b5-9bbf-0048524e2bd5"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IMFMediaEngineNotify {
  [PreserveSig] int EventNotify(uint ev,UIntPtr param1,uint param2);
 }

 [ComImport,Guid("4d645ace-26aa-4688-9be1-df3516990b93"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IMFMediaEngineClassFactory {
  [PreserveSig] int CreateInstance(uint dwFlags,IntPtr pAttr,out IMFMediaEngine ppPlayer);
  [PreserveSig] int CreateTimeRange(out IntPtr ppTimeRange);
  [PreserveSig] int CreateError(out IntPtr ppError);
 }

 [ComImport,Guid("98a1b0bb-03eb-4935-ae7c-93c1fa0e1c93"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IMFMediaEngine {
  [PreserveSig] int GetError(out IntPtr ppError);
  [PreserveSig] int SetErrorCode(int error);
  [PreserveSig] int SetSourceElements(IntPtr pSrcElements);
  [PreserveSig] int SetSource([MarshalAs(UnmanagedType.BStr)] string pUrl);
  [PreserveSig] int GetCurrentSource([MarshalAs(UnmanagedType.BStr)] out string ppUrl);
  [PreserveSig] ushort GetNetworkState();
  [PreserveSig] int GetPreload();
  [PreserveSig] int SetPreload(int Preload);
  [PreserveSig] int GetBuffered(out IntPtr ppBuffered);
  [PreserveSig] int Load();
  [PreserveSig] int CanPlayType([MarshalAs(UnmanagedType.BStr)] string type,out int pAnswer);
  [PreserveSig] ushort GetReadyState();
  [PreserveSig] [return:MarshalAs(UnmanagedType.Bool)] bool IsSeeking();
  [PreserveSig] double GetCurrentTime();
  [PreserveSig] int SetCurrentTime(double seekTime);
  [PreserveSig] double GetStartTime();
  [PreserveSig] double GetDuration();
  [PreserveSig] [return:MarshalAs(UnmanagedType.Bool)] bool IsPaused();
  [PreserveSig] double GetDefaultPlaybackRate();
  [PreserveSig] int SetDefaultPlaybackRate(double Rate);
  [PreserveSig] double GetPlaybackRate();
  [PreserveSig] int SetPlaybackRate(double Rate);
  [PreserveSig] int GetPlayed(out IntPtr ppPlayed);
  [PreserveSig] int GetSeekable(out IntPtr ppSeekable);
  [PreserveSig] [return:MarshalAs(UnmanagedType.Bool)] bool IsEnded();
  [PreserveSig] [return:MarshalAs(UnmanagedType.Bool)] bool GetAutoPlay();
  [PreserveSig] int SetAutoPlay([MarshalAs(UnmanagedType.Bool)] bool AutoPlay);
  [PreserveSig] [return:MarshalAs(UnmanagedType.Bool)] bool GetLoop();
  [PreserveSig] int SetLoop([MarshalAs(UnmanagedType.Bool)] bool Loop);
  [PreserveSig] int Play();
  [PreserveSig] int Pause();
  [PreserveSig] [return:MarshalAs(UnmanagedType.Bool)] bool GetMuted();
  [PreserveSig] int SetMuted([MarshalAs(UnmanagedType.Bool)] bool Muted);
  [PreserveSig] double GetVolume();
  [PreserveSig] int SetVolume(double Volume);
  [PreserveSig] [return:MarshalAs(UnmanagedType.Bool)] bool HasVideo();
  [PreserveSig] [return:MarshalAs(UnmanagedType.Bool)] bool HasAudio();
  [PreserveSig] int GetNativeVideoSize(out uint cx,out uint cy);
  [PreserveSig] int GetVideoAspectRatio(out uint cx,out uint cy);
  [PreserveSig] int Shutdown();
  [PreserveSig] int TransferVideoFrame(IntPtr pDstSurf,ref MFVideoNormalizedRect pSrc,ref RECT pDst,ref MFARGB pBorderClr);
  [PreserveSig] int OnVideoStreamTick(out long pPts);
 }

 [ComImport,Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IMFAttributes {
  void _0(); void _1(); void _2(); void _3(); void _4(); void _5(); void _6(); void _7();
  void _8(); void _9(); void _10(); void _11(); void _12(); void _13(); void _14();
  void _15(); void _16(); void _17();
  [PreserveSig] int SetUINT32([In] ref Guid guidKey,uint unValue);
  void _19(); void _20(); void _21(); void _22(); void _23();
  [PreserveSig] int SetUnknown([In] ref Guid guidKey,[MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
 }

 [ComImport,Guid("9b7e4e00-342c-4106-a19f-4f2704f689f0"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface ID3D10Multithread {
  void Enter();
  void Leave();
  [PreserveSig] [return:MarshalAs(UnmanagedType.Bool)] bool SetMultithreadProtected([MarshalAs(UnmanagedType.Bool)] bool bMTProtect);
  [PreserveSig] [return:MarshalAs(UnmanagedType.Bool)] bool GetMultithreadProtected();
 }

 [ComImport,Guid("eb533d5d-2db6-40f8-97a9-494692014f07"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IMFDXGIDeviceManager {
  [PreserveSig] int CloseDeviceHandle(IntPtr hDevice);
  [PreserveSig] int GetVideoService(IntPtr hDevice,ref Guid riid,out IntPtr ppService);
  [PreserveSig] int LockDevice(IntPtr hDevice,ref Guid riid,out IntPtr ppUnkDevice,[MarshalAs(UnmanagedType.Bool)] bool fBlock);
  [PreserveSig] int OpenDeviceHandle(out IntPtr phDevice);
  [PreserveSig] int ResetDevice([MarshalAs(UnmanagedType.IUnknown)] object pUnkDevice,uint resetToken);
  [PreserveSig] int TestDevice(IntPtr hDevice);
  [PreserveSig] int UnlockDevice(IntPtr hDevice,[MarshalAs(UnmanagedType.Bool)] bool fSaveState);
 }

 [DllImport("mfplat.dll")] static extern int MFStartup(uint version,uint flags);
 [DllImport("mfplat.dll")] static extern int MFCreateAttributes(out IMFAttributes ppMFAttributes,uint cInitialSize);
 [DllImport("mfplat.dll")] static extern int MFCreateDXGIDeviceManager(out uint resetToken,out IMFDXGIDeviceManager ppDeviceManager);
 [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(
  IntPtr pAdapter,uint driverType,IntPtr software,uint flags,
  uint[] pFeatureLevels,uint featureLevels,uint sdkVersion,
  out IntPtr ppDevice,out uint pFeatureLevel,out IntPtr ppImmediateContext);
 [DllImport("ole32.dll")] static extern int CoCreateInstance(ref Guid rclsid,IntPtr pUnkOuter,uint dwClsContext,ref Guid riid,[MarshalAs(UnmanagedType.IUnknown)] out object ppv);
 [DllImport("kernel32.dll",EntryPoint="RtlMoveMemory")] static extern void CopyMemory(IntPtr dest,IntPtr src,UIntPtr count);

 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DxgiDeviceGetAdapterFn(IntPtr self,out IntPtr adapter);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DxgiObjectGetParentFn(IntPtr self,ref Guid riid,out IntPtr parent);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DxgiFactoryCreateSwapChainFn(IntPtr self,IntPtr device,ref DXGI_SWAP_CHAIN_DESC desc,out IntPtr swapChain);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SwapPresentFn(IntPtr self,uint syncInterval,uint flags);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SwapGetBufferFn(IntPtr self,uint buffer,ref Guid riid,out IntPtr surface);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SwapResizeBuffersFn(IntPtr self,uint count,uint width,uint height,uint format,uint flags);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int D3dCreateTexture2DFn(IntPtr self,ref D3D11_TEXTURE2D_DESC desc,IntPtr initialData,out IntPtr texture);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void D3dCtxCopyResourceFn(IntPtr self,IntPtr dst,IntPtr src);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int D3dCtxMapFn(IntPtr self,IntPtr res,uint subresource,uint mapType,uint mapFlags,out D3D11_MAPPED_SUBRESOURCE mapped);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void D3dCtxUnmapFn(IntPtr self,IntPtr res,uint subresource);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void D3dCtxClearStateFn(IntPtr self);
 [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void D3dCtxFlushFn(IntPtr self);

 // ---- One shared D3D11 Device + DXGI Device Manager (reused across active MP4s & switches,
 // and released cleanly on MTA when no MP4 is playing so switching to HTML/PKG/idle reclaims ~200MB)
 static readonly object sharedLock=new object();
 static int sharedActiveCount;
 static int sharedReleaseGen;
 static bool mfStarted;
 static IntPtr sharedDevice,sharedContext,sharedFactory;
 static IMFDXGIDeviceManager sharedDxgiMgr;
 static object sharedDeviceObj;
 static D3dCtxClearStateFn sharedClearState;
 static D3dCtxFlushFn sharedFlush;

 static void AcquireSharedDevice(out IntPtr device,out IntPtr context,out IntPtr factory,out IMFDXGIDeviceManager dxgiMgr){
  lock(sharedLock){
   sharedReleaseGen++;
   if(sharedDevice==IntPtr.Zero){
    if(!mfStarted){
     int mhr=MFStartup(0x00020070,0);
     if(mhr<0)throw new InvalidOperationException("Media Foundation 初始化失败 (0x"+mhr.ToString("X")+")");
     mfStarted=true;
    }
    uint[] levels={0xb100,0xb000,0xa100,0xa000};
    IntPtr dev=IntPtr.Zero,ctx=IntPtr.Zero,dxgiDev=IntPtr.Zero,adapter=IntPtr.Zero,fac=IntPtr.Zero;
    uint fl;
    int hr=D3D11CreateDevice(IntPtr.Zero,1,IntPtr.Zero,D3D11_CREATE_DEVICE_BGRA_SUPPORT|D3D11_CREATE_DEVICE_VIDEO_SUPPORT,levels,(uint)levels.Length,D3D11_SDK_VERSION,out dev,out fl,out ctx);
    if(hr<0)throw new InvalidOperationException("D3D11 硬件视频设备初始化失败 (0x"+hr.ToString("X")+")");
    try{
     object devObj=Marshal.GetObjectForIUnknown(dev);
     ((ID3D10Multithread)devObj).SetMultithreadProtected(true);
     uint resetToken;IMFDXGIDeviceManager mgr;
     hr=MFCreateDXGIDeviceManager(out resetToken,out mgr);
     if(hr<0)throw new InvalidOperationException("DXGI DeviceManager 初始化失败 (0x"+hr.ToString("X")+")");
     hr=mgr.ResetDevice(devObj,resetToken);
     if(hr<0)throw new InvalidOperationException("DXGI ResetDevice 失败 (0x"+hr.ToString("X")+")");
     var gDxgiDev=IID_IDXGIDevice;
     hr=Marshal.QueryInterface(dev,ref gDxgiDev,out dxgiDev);
     if(hr<0)throw new InvalidOperationException("QueryInterface IDXGIDevice 失败 (0x"+hr.ToString("X")+")");
     IntPtr dVtbl=Marshal.ReadIntPtr(dxgiDev);
     var getAdapter=(DxgiDeviceGetAdapterFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(dVtbl,7*IntPtr.Size),typeof(DxgiDeviceGetAdapterFn));
     hr=getAdapter(dxgiDev,out adapter);
     if(hr<0)throw new InvalidOperationException("IDXGIDevice.GetAdapter 失败 (0x"+hr.ToString("X")+")");
     IntPtr aVtbl=Marshal.ReadIntPtr(adapter);
     var getParent=(DxgiObjectGetParentFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(aVtbl,6*IntPtr.Size),typeof(DxgiObjectGetParentFn));
     var gFac=IID_IDXGIFactory;
     hr=getParent(adapter,ref gFac,out fac);
     if(hr<0)throw new InvalidOperationException("IDXGIAdapter.GetParent 失败 (0x"+hr.ToString("X")+")");

     IntPtr ctxVtbl=Marshal.ReadIntPtr(ctx);
     sharedClearState=(D3dCtxClearStateFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(ctxVtbl,110*IntPtr.Size),typeof(D3dCtxClearStateFn));
     sharedFlush=(D3dCtxFlushFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(ctxVtbl,111*IntPtr.Size),typeof(D3dCtxFlushFn));

     sharedDevice=dev;sharedContext=ctx;sharedFactory=fac;sharedDxgiMgr=mgr;sharedDeviceObj=devObj;
     dev=IntPtr.Zero;ctx=IntPtr.Zero;fac=IntPtr.Zero;
    }finally{
     if(adapter!=IntPtr.Zero)Marshal.Release(adapter);
     if(dxgiDev!=IntPtr.Zero)Marshal.Release(dxgiDev);
     if(fac!=IntPtr.Zero)Marshal.Release(fac);
     if(ctx!=IntPtr.Zero)Marshal.Release(ctx);
     if(dev!=IntPtr.Zero)Marshal.Release(dev);
    }
   }
   sharedActiveCount++;
   Marshal.AddRef(sharedDevice);Marshal.AddRef(sharedContext);Marshal.AddRef(sharedFactory);
   device=sharedDevice;context=sharedContext;factory=sharedFactory;dxgiMgr=sharedDxgiMgr;
  }
 }

 static void DestroySharedLocked(){
  if(sharedClearState!=null&&sharedContext!=IntPtr.Zero)try{sharedClearState(sharedContext);sharedFlush(sharedContext);}catch{}
  if(sharedDxgiMgr!=null){try{Marshal.ReleaseComObject(sharedDxgiMgr);}catch{}sharedDxgiMgr=null;}
  if(sharedDeviceObj!=null){try{Marshal.ReleaseComObject(sharedDeviceObj);}catch{}sharedDeviceObj=null;}
  if(sharedFactory!=IntPtr.Zero){Marshal.Release(sharedFactory);sharedFactory=IntPtr.Zero;}
  if(sharedContext!=IntPtr.Zero){Marshal.Release(sharedContext);sharedContext=IntPtr.Zero;}
  if(sharedDevice!=IntPtr.Zero){Marshal.Release(sharedDevice);sharedDevice=IntPtr.Zero;}
  sharedClearState=null;sharedFlush=null;
 }

 static void ReleaseDeviceRefs(IntPtr device,IntPtr context,IntPtr factory,bool lost){
  int genToCheck=-1;
  lock(sharedLock){
   if(sharedClearState!=null&&sharedContext!=IntPtr.Zero)try{sharedClearState(sharedContext);sharedFlush(sharedContext);}catch{}
   if(factory!=IntPtr.Zero)Marshal.Release(factory);
   if(context!=IntPtr.Zero)Marshal.Release(context);
   if(device!=IntPtr.Zero)Marshal.Release(device);
   if(sharedActiveCount>0)sharedActiveCount--;
   if(lost){
    DestroySharedLocked();
   }else if(sharedActiveCount==0){
    // Wait briefly so rapid MP4->MP4 switches reuse the D3D11 device, while stopping or switching
    // to HTML/PKG/image releases the D3D11 device and reclaims GPU driver heaps.
    genToCheck=++sharedReleaseGen;
   }
  }
  if(genToCheck>=0){
   int captured=genToCheck;
   Task.Run(delegate{
    Thread.Sleep(2000);
    lock(sharedLock){
     if(sharedActiveCount==0&&sharedReleaseGen==captured&&sharedDevice!=IntPtr.Zero)DestroySharedLocked();
    }
    Native.TrimMemory(true);
   });
  }
 }

 [ComVisible(true)]
 public sealed class NotifyCallback : IMFMediaEngineNotify {
  readonly MfVideoPlayer owner;
  public NotifyCallback(MfVideoPlayer owner){this.owner=owner;}
  public int EventNotify(uint ev,UIntPtr param1,uint param2){
   owner.OnEngineEvent(ev,param1,param2);
   return 0;
  }
 }

 readonly string file;
 readonly IntPtr host;
 readonly object sync=new object();
 readonly ManualResetEventSlim loadedSignal=new ManualResetEventSlim(false);
 readonly ManualResetEventSlim wakeRender=new ManualResetEventSlim(true);
 SynchronizationContext reportContext;

 IntPtr d3dDevice,d3dContext,dxgiFactory,swapChain;
 IMFDXGIDeviceManager dxgiMgr;
 IMFMediaEngine engine;
 NotifyCallback notifyCallback;
 SwapPresentFn fnPresent;
 SwapGetBufferFn fnGetBuffer;
 SwapResizeBuffersFn fnResizeBuffers;
 D3dCreateTexture2DFn fnCreateTex;
 D3dCtxCopyResourceFn fnCopyRes;
 D3dCtxMapFn fnMap;
 D3dCtxUnmapFn fnUnmap;

 Thread renderThread;
 volatile bool disposed,ready,desiredPaused,appliedPaused,loadError,deviceLost,pendingResize;
 int targetW,targetH,pendingW,pendingH;
 uint videoW,videoH;
 long lastPts=long.MinValue;
 string loadErrorMsg;
 int failureReported;
 public Action<string> Report;

 public MfVideoPlayer(string file,IntPtr host,int width,int height){
  this.file=file;
  this.host=host;
  targetW=Math.Max(1,width);
  targetH=Math.Max(1,height);
 }

 void OnEngineEvent(uint ev,UIntPtr p1,uint p2){
  if(disposed)return;
  if(ev==5){ // MF_MEDIA_ENGINE_EVENT_ERROR
   loadError=true;
   loadErrorMsg="原生解码器无法播放该视频（错误码 "+p1+" / 0x"+p2.ToString("X")+"）";
   loadedSignal.Set();
   if(ready)Fail(loadErrorMsg);
  }else if(ev==11||ev==14){ // LOADEDDATA / CANPLAY
   loadedSignal.Set();
  }
 }

 void Fail(string message){
  if(disposed||Interlocked.Exchange(ref failureReported,1)!=0)return;
  ready=false;
  Action fire=delegate{if(!disposed&&Report!=null)Report(message);};
  if(reportContext!=null&&SynchronizationContext.Current!=reportContext)reportContext.Post(delegate{fire();},null);
  else fire();
 }

 void NotifyReady(){
  Action fire=delegate{if(!disposed&&Report!=null)Report(null);};
  if(reportContext!=null&&SynchronizationContext.Current!=reportContext)reportContext.Post(delegate{fire();},null);
  else fire();
 }

 public Task Initialize(){
  reportContext=SynchronizationContext.Current;
  // Run entirely on an MTA thread; all IMFMediaEngine calls happen on MTA threads to avoid RPC_E_WRONG_THREAD.
  return Task.Run(delegate{
   try{
    if(disposed)return;
    if(!File.Exists(file))throw new FileNotFoundException("视频文件不存在",file);
    IntPtr localDev,localCtx,localFac;IMFDXGIDeviceManager localMgr;
    AcquireSharedDevice(out localDev,out localCtx,out localFac,out localMgr);
    lock(sync){
     if(disposed){ReleaseDeviceRefs(localDev,localCtx,localFac,false);return;}
     d3dDevice=localDev;d3dContext=localCtx;dxgiFactory=localFac;dxgiMgr=localMgr;
    }

    var scd=new DXGI_SWAP_CHAIN_DESC();
    scd.BufferDesc.Width=(uint)targetW;
    scd.BufferDesc.Height=(uint)targetH;
    scd.BufferDesc.Format=DXGI_FORMAT_B8G8R8A8_UNORM;
    scd.SampleDesc.Count=1;
    scd.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;
    scd.BufferCount=2;
    scd.OutputWindow=host;
    scd.Windowed=true;
    scd.SwapEffect=DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;

    IntPtr localSc;
    IntPtr fVtbl=Marshal.ReadIntPtr(dxgiFactory);
    var createSc=(DxgiFactoryCreateSwapChainFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(fVtbl,10*IntPtr.Size),typeof(DxgiFactoryCreateSwapChainFn));
    int hr=createSc(dxgiFactory,d3dDevice,ref scd,out localSc);
    if(hr<0){
     scd.SwapEffect=DXGI_SWAP_EFFECT_DISCARD;
     hr=createSc(dxgiFactory,d3dDevice,ref scd,out localSc);
    }
    if(hr<0)throw new InvalidOperationException("DXGI SwapChain 创建失败 (0x"+hr.ToString("X")+")");
    lock(sync){
     if(disposed){Marshal.Release(localSc);return;}
     swapChain=localSc;
    }

    IntPtr scVtbl=Marshal.ReadIntPtr(swapChain);
    fnPresent=(SwapPresentFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(scVtbl,8*IntPtr.Size),typeof(SwapPresentFn));
    fnGetBuffer=(SwapGetBufferFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(scVtbl,9*IntPtr.Size),typeof(SwapGetBufferFn));
    fnResizeBuffers=(SwapResizeBuffersFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(scVtbl,13*IntPtr.Size),typeof(SwapResizeBuffersFn));

    IntPtr devVtbl=Marshal.ReadIntPtr(d3dDevice);
    fnCreateTex=(D3dCreateTexture2DFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(devVtbl,5*IntPtr.Size),typeof(D3dCreateTexture2DFn));
    IntPtr ctxVtbl=Marshal.ReadIntPtr(d3dContext);
    fnMap=(D3dCtxMapFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(ctxVtbl,14*IntPtr.Size),typeof(D3dCtxMapFn));
    fnUnmap=(D3dCtxUnmapFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(ctxVtbl,15*IntPtr.Size),typeof(D3dCtxUnmapFn));
    fnCopyRes=(D3dCtxCopyResourceFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(ctxVtbl,47*IntPtr.Size),typeof(D3dCtxCopyResourceFn));

    IMFAttributes attrs;
    hr=MFCreateAttributes(out attrs,4);
    if(hr<0)throw new InvalidOperationException("MFCreateAttributes 失败 (0x"+hr.ToString("X")+")");
    try{
     notifyCallback=new NotifyCallback(this);
     var gCb=MF_MEDIA_ENGINE_CALLBACK;hr=attrs.SetUnknown(ref gCb,notifyCallback);if(hr<0)throw new InvalidOperationException("SetUnknown CALLBACK 失败");
     var gDx=MF_MEDIA_ENGINE_DXGI_MANAGER;hr=attrs.SetUnknown(ref gDx,dxgiMgr);if(hr<0)throw new InvalidOperationException("SetUnknown DXGI 失败");
     var gFmt=MF_MEDIA_ENGINE_VIDEO_OUTPUT_FORMAT;hr=attrs.SetUINT32(ref gFmt,DXGI_FORMAT_B8G8R8A8_UNORM);if(hr<0)throw new InvalidOperationException("SetUINT32 FORMAT 失败");

     var clsid=CLSID_MFMediaEngineClassFactory;var iid=IID_IMFMediaEngineClassFactory;
     object facObj;
     hr=CoCreateInstance(ref clsid,IntPtr.Zero,1,ref iid,out facObj);
     if(hr<0)throw new InvalidOperationException("MediaEngineClassFactory 创建失败 (0x"+hr.ToString("X")+")");
     try{
      IMFMediaEngine localEngine;
      IntPtr pAttr=Marshal.GetIUnknownForObject(attrs);
      try{hr=((IMFMediaEngineClassFactory)facObj).CreateInstance(0,pAttr,out localEngine);}
      finally{Marshal.Release(pAttr);}
      if(hr<0||localEngine==null)throw new InvalidOperationException("IMFMediaEngine 创建失败 (0x"+hr.ToString("X")+")");
      lock(sync){
       if(disposed){try{localEngine.Shutdown();}catch{}try{Marshal.ReleaseComObject(localEngine);}catch{}return;}
       engine=localEngine;
      }
     }finally{Marshal.ReleaseComObject(facObj);}
    }finally{Marshal.ReleaseComObject(attrs);}

    engine.SetMuted(true);
    engine.SetLoop(true);
    hr=engine.SetSource(Path.GetFullPath(file));
    if(hr<0)throw new InvalidOperationException("视频源设置失败 (0x"+hr.ToString("X")+")");
    engine.Load();

    if(!loadedSignal.Wait(15000)){
     if(disposed)return;
     throw new TimeoutException("原生视频解码加载超时");
    }
    if(disposed)return;
    if(loadError)throw new InvalidOperationException(loadErrorMsg??"原生视频解码失败");
    if(!engine.HasVideo())throw new InvalidOperationException("文件不包含受支持的视频流");
    engine.GetNativeVideoSize(out videoW,out videoH);
    if(videoW==0||videoH==0)throw new InvalidOperationException("无法识别视频分辨率");

    engine.Play();
    var sw=Stopwatch.StartNew();
    bool gotFirst=false;
    while(!disposed&&!loadError&&sw.ElapsedMilliseconds<10000){
     if(TryRenderFrame(false)){gotFirst=true;break;}
     Thread.Sleep(10);
    }
    if(disposed)return;
    if(loadError)throw new InvalidOperationException(loadErrorMsg??"原生视频首帧解码失败");
    if(!gotFirst)throw new TimeoutException("原生视频首帧输出超时");

    ApplyPauseLocked();
    ready=true;
    renderThread=new Thread(RenderLoop){IsBackground=true,Name="AWall MF Render"};
    renderThread.SetApartmentState(ApartmentState.MTA);
    renderThread.Start();
    NotifyReady();
   }catch(Exception ex){
    if(!disposed)Fail(ex.Message);
   }
  });
 }

 void ApplyPauseLocked(){
  lock(sync){
   if(disposed||engine==null)return;
   if(desiredPaused==appliedPaused)return;
   appliedPaused=desiredPaused;
   try{
    if(appliedPaused){engine.Pause();wakeRender.Reset();}
    else{engine.Play();wakeRender.Set();}
   }catch{}
  }
 }

 MFVideoNormalizedRect CoverSourceRect(int dstW,int dstH){
  var r=new MFVideoNormalizedRect(){left=0f,top=0f,right=1f,bottom=1f};
  if(videoW==0||videoH==0||dstW<=0||dstH<=0)return r;
  double videoAspect=(double)videoW/videoH;
  double targetAspect=(double)dstW/dstH;
  if(videoAspect>targetAspect){
   float keep=(float)(targetAspect/videoAspect);
   float pad=(1f-keep)*0.5f;
   r.left=pad;r.right=1f-pad;
  }else if(videoAspect<targetAspect){
   float keep=(float)(videoAspect/targetAspect);
   float pad=(1f-keep)*0.5f;
   r.top=pad;r.bottom=1f-pad;
  }
  return r;
 }

 bool TryRenderFrame(bool vsync){
  lock(sync){
   if(disposed||engine==null||swapChain==IntPtr.Zero)return false;
   if(pendingResize){
    pendingResize=false;
    int nw=pendingW,nh=pendingH;
    if(nw>0&&nh>0&&(nw!=targetW||nh!=targetH)){
     int rhr=fnResizeBuffers(swapChain,0,(uint)nw,(uint)nh,DXGI_FORMAT_B8G8R8A8_UNORM,0);
     if(rhr>=0){targetW=nw;targetH=nh;}
    }
   }
   long pts;
   if(engine.OnVideoStreamTick(out pts)!=0)return false;
   if(pts==lastPts&&ready)return false;
   lastPts=pts;
   var gTex=IID_ID3D11Texture2D;
   IntPtr backBuf;
   int hr=fnGetBuffer(swapChain,0,ref gTex,out backBuf);
   if(hr<0)return false;
   int thr;
   try{
    var src=CoverSourceRect(targetW,targetH);
    var dst=new RECT(){left=0,top=0,right=targetW,bottom=targetH};
    var border=new MFARGB(){rgbAlpha=255};
    thr=engine.TransferVideoFrame(backBuf,ref src,ref dst,ref border);
   }finally{Marshal.Release(backBuf);}
   if(thr<0){
    if(thr==DXGI_ERROR_DEVICE_REMOVED||thr==DXGI_ERROR_DEVICE_RESET){deviceLost=true;Fail("显卡设备已重置，需要恢复视频播放器。");}
    return false;
   }
   int phr=fnPresent(swapChain,vsync?1u:0u,0u);
   if(phr==DXGI_ERROR_DEVICE_REMOVED||phr==DXGI_ERROR_DEVICE_RESET){deviceLost=true;Fail("显卡设备已重置，需要恢复视频播放器。");return false;}
   return true;
  }
 }

 void RenderLoop(){
  try{
   while(!disposed){
    if(desiredPaused!=appliedPaused)ApplyPauseLocked();
    if(appliedPaused){
     wakeRender.Wait();
     if(disposed)break;
     if(desiredPaused!=appliedPaused)ApplyPauseLocked();
     continue;
    }
    if(TryRenderFrame(true)){Thread.Sleep(4);continue;}
    Thread.Sleep(8);
   }
  }catch(Exception ex){
   if(!disposed)Fail("视频渲染线程异常："+ex.Message);
  }finally{
   // Shut down IMFMediaEngine on the MTA thread that owns it so COM never hits RPC_E_WRONG_THREAD.
   ShutdownComOnMta();
  }
 }

 void ShutdownComOnMta(){
  lock(sync){
   if(engine!=null){
    try{engine.Pause();}catch{}
    try{engine.Shutdown();}catch{}
    try{Marshal.ReleaseComObject(engine);}catch{}
    engine=null;
   }
   if(swapChain!=IntPtr.Zero){try{Marshal.Release(swapChain);}catch{}swapChain=IntPtr.Zero;}
   if(d3dDevice!=IntPtr.Zero||d3dContext!=IntPtr.Zero||dxgiFactory!=IntPtr.Zero){
    IntPtr dev=d3dDevice,ctx=d3dContext,fac=dxgiFactory;
    d3dDevice=d3dContext=dxgiFactory=IntPtr.Zero;dxgiMgr=null;
    try{ReleaseDeviceRefs(dev,ctx,fac,deviceLost);}catch{}
   }
   notifyCallback=null;
  }
 }

 public void Resize(int width,int height){
  if(disposed||width<=0||height<=0)return;
  pendingW=width;pendingH=height;pendingResize=true;
 }

 // Apply pause/resume on an MTA thread so IMFMediaEngine never rejects STA cross-apartment calls.
 public void Pause(bool value){
  if(disposed)return;
  desiredPaused=value;
  wakeRender.Set();
  Task.Run(delegate{ApplyPauseLocked();});
 }

 public Task<Bitmap> CaptureFrame(){
  return Task.Run(delegate{
   lock(sync){
    if(disposed||swapChain==IntPtr.Zero||d3dDevice==IntPtr.Zero||d3dContext==IntPtr.Zero)
     throw new ObjectDisposedException("MfVideoPlayer");
    int w=targetW,h=targetH;
    var gTex=IID_ID3D11Texture2D;
    IntPtr backBuf=IntPtr.Zero,staging=IntPtr.Zero;
    try{
     int hr=fnGetBuffer(swapChain,0,ref gTex,out backBuf);
     if(hr<0)throw new InvalidOperationException("获取视频帧缓冲失败 (0x"+hr.ToString("X")+")");
     var src=CoverSourceRect(w,h);
     var dst=new RECT(){left=0,top=0,right=w,bottom=h};
     var border=new MFARGB(){rgbAlpha=255};
     engine.TransferVideoFrame(backBuf,ref src,ref dst,ref border);

     var desc=new D3D11_TEXTURE2D_DESC(){
      Width=(uint)w,Height=(uint)h,MipLevels=1,ArraySize=1,Format=DXGI_FORMAT_B8G8R8A8_UNORM,
      SampleDesc=new DXGI_SAMPLE_DESC(){Count=1,Quality=0},
      Usage=3,BindFlags=0,CPUAccessFlags=0x20000,MiscFlags=0
     };
     hr=fnCreateTex(d3dDevice,ref desc,IntPtr.Zero,out staging);
     if(hr<0)throw new InvalidOperationException("创建截帧纹理失败 (0x"+hr.ToString("X")+")");
     fnCopyRes(d3dContext,staging,backBuf);
     D3D11_MAPPED_SUBRESOURCE mapped;
     hr=fnMap(d3dContext,staging,0,1,0,out mapped);
     if(hr<0)throw new InvalidOperationException("读取截帧纹理失败 (0x"+hr.ToString("X")+")");
     try{
      var bmp=new Bitmap(w,h,PixelFormat.Format32bppRgb);
      var data=bmp.LockBits(new Rectangle(0,0,w,h),ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
      try{
       int copyBytes=w*4;
       for(int y=0;y<h;y++){
        IntPtr sRow=new IntPtr(mapped.pData.ToInt64()+(long)y*mapped.RowPitch);
        IntPtr dRow=new IntPtr(data.Scan0.ToInt64()+(long)y*data.Stride);
        CopyMemory(dRow,sRow,(UIntPtr)copyBytes);
       }
      }finally{bmp.UnlockBits(data);}
      return bmp;
     }finally{fnUnmap(d3dContext,staging,0);}
    }finally{
     if(staging!=IntPtr.Zero)Marshal.Release(staging);
     if(backBuf!=IntPtr.Zero)Marshal.Release(backBuf);
    }
   }
  });
 }

 public async Task<string> Snapshot(string path){
  using(var bmp=await CaptureFrame()){
   string ext=Path.GetExtension(path??"").ToLowerInvariant();
   if(ext==".png"){bmp.Save(path,ImageFormat.Png);}
   else{
    var codec=Array.Find(ImageCodecInfo.GetImageEncoders(),c=>c.FormatID==ImageFormat.Jpeg.Guid);
    if(codec!=null){
     using(var ep=new EncoderParameters(1)){ep.Param[0]=new EncoderParameter(Encoder.Quality,90L);bmp.Save(path,codec,ep);}
    }else bmp.Save(path,ImageFormat.Jpeg);
   }
   return path;
  }
 }

 public Task SeekNearEnd(){
  return Task.Run(delegate{
   lock(sync){
    if(disposed||engine==null)return;
    double dur=engine.GetDuration();
    if(!Double.IsNaN(dur)&&!Double.IsInfinity(dur)&&dur>0.3){lastPts=long.MinValue;engine.SetCurrentTime(Math.Max(0,dur-0.2));}
   }
  });
 }

 public Task<string> Stats(){
  return Task.Run(delegate{
   ApplyPauseLocked();
   lock(sync){
    var d=new Dictionary<string,object>();
    d["backend"]="native";
    if(disposed||engine==null){
     d["paused"]=desiredPaused;d["mediaPaused"]=true;d["time"]=0.0;d["duration"]=0.0;d["width"]=0;d["height"]=0;d["loop"]=true;d["ended"]=false;
    }else{
     bool mp=engine.IsPaused();
     double dur=engine.GetDuration();if(Double.IsNaN(dur)||Double.IsInfinity(dur))dur=0;
     double cur=engine.GetCurrentTime();if(Double.IsNaN(cur)||Double.IsInfinity(cur))cur=0;
     d["paused"]=desiredPaused;d["mediaPaused"]=mp;d["time"]=cur;d["duration"]=dur;
     d["width"]=(int)videoW;d["height"]=(int)videoH;d["loop"]=engine.GetLoop();d["ended"]=engine.IsEnded();
    }
    return new JavaScriptSerializer().Serialize(d);
   }
  });
 }

 public void Dispose(){
  if(disposed)return;
  disposed=true;
  ready=false;
  Report=null;
  loadedSignal.Set();
  wakeRender.Set();
  var t=renderThread;renderThread=null;
  if(t!=null&&t!=Thread.CurrentThread){
   try{t.Join(1500);}catch{}
  }
  // If renderThread never started (disposed during init), clean up on an MTA thread synchronously.
  bool needsCleanup;
  lock(sync){needsCleanup=engine!=null||swapChain!=IntPtr.Zero||d3dDevice!=IntPtr.Zero;}
  if(needsCleanup){
   try{Task.Run(delegate{ShutdownComOnMta();}).Wait(1500);}catch{}
  }
  try{loadedSignal.Dispose();}catch{}
  try{wakeRender.Dispose();}catch{}
 }
}
}
