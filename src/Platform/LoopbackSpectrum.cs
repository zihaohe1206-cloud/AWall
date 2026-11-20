using System;
using System.Runtime.InteropServices;

namespace AWall {
// Shared-mode WASAPI loopback on the default render endpoint. Only band levels leave this object.
internal sealed class LoopbackSpectrum : IDisposable {
  [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
  class Enumerator {}
  [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IDevices {
    void EnumAudioEndpoints(int flow, int state, out IntPtr devices);
    void GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
  }
  [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IDevice {
    void Activate(ref Guid iid, uint context, IntPtr parameters,
                  [MarshalAs(UnmanagedType.IUnknown)] out object instance);
  }
  [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IAudioClient {
    void Initialize(int mode, uint flags, long duration, long period, IntPtr format, IntPtr session);
    void GetBufferSize(out uint size);
    void GetStreamLatency(out long latency);
    void GetCurrentPadding(out uint padding);
    void IsFormatSupported(int mode, IntPtr format, out IntPtr closest);
    void GetMixFormat(out IntPtr format);
    void GetDevicePeriod(out long normal, out long minimum);
    void Start();
    void Stop();
    void Reset();
    void SetEventHandle(IntPtr handle);
    void GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
  }
  [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface ICapture {
    void GetBuffer(out IntPtr data, out uint frames, out uint flags, IntPtr devicePosition, IntPtr clock);
    void ReleaseBuffer(uint frames);
    void GetNextPacketSize(out uint size);
  }
  IAudioClient client;
  ICapture capture;
  int rate, stride, bits, encoding, position;
  const int WindowSize = 1024;
  readonly double[] taper = CreateWindow();
  static double[] CreateWindow() {
    var window = new double[WindowSize];
    for (int i = 0; i < window.Length; i++)
      window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (WindowSize - 1));
    return window;
  }
  readonly double[] samples = new double[WindowSize];
  public void Open() {
    var devices = (IDevices) new Enumerator();
    IDevice device = null;
    IntPtr format = IntPtr.Zero;
    try {
      devices.GetDefaultAudioEndpoint(0, 0, out device);
      object instance;
      var iid = typeof(IAudioClient).GUID;
      device.Activate(ref iid, 23, IntPtr.Zero, out instance);
      client = (IAudioClient)instance;
      client.GetMixFormat(out format);
      encoding = (ushort)Marshal.ReadInt16(format);
      rate = Marshal.ReadInt32(format, 4);
      stride = Marshal.ReadInt16(format, 12);
      bits = Marshal.ReadInt16(format, 14);
      if (encoding == 65534)
        encoding = Marshal.ReadInt32(format, 24);
      if (!(encoding == 3 && bits == 32) && !(encoding == 1 && (bits == 16 || bits == 24 || bits == 32)))
        throw new NotSupportedException("不支持的回环采样格式。");
      client.Initialize(0, 0x20000, 2000000, 0, format, IntPtr.Zero);
      iid = typeof(ICapture).GUID;
      client.GetService(ref iid, out instance);
      capture = (ICapture)instance;
      client.Start();
    } finally {
      if (format != IntPtr.Zero)
        Marshal.FreeCoTaskMem(format);
      if (device != null)
        Marshal.ReleaseComObject(device);
      Marshal.ReleaseComObject(devices);
    }
  }
  readonly float[] scalar = new float[1];
  double Decode(IntPtr address) {
    if (encoding == 3) {
      Marshal.Copy(address, scalar, 0, 1);
      return scalar[0];
    }
    if (bits == 16)
      return Marshal.ReadInt16(address) / 32768.0;
    if (bits == 24)
      return ((Marshal.ReadByte(address, 0) << 8) | (Marshal.ReadByte(address, 1) << 16) |
              (Marshal.ReadByte(address, 2) << 24)) /
             2147483648.0;
    return Marshal.ReadInt32(address) / 2147483648.0;
  }
  public double[] Read() {
    uint size;
    capture.GetNextPacketSize(out size);
    bool audible = false;
    while (size > 0) {
      IntPtr data;
      uint frames, flags;
      capture.GetBuffer(out data, out frames, out flags, IntPtr.Zero, IntPtr.Zero);
      try {
        for (int i = (int)Math.Max(0L, (long)frames - WindowSize); i < (int)frames; i++) {
          double value = 0;
          if ((flags & 2) == 0 && data != IntPtr.Zero) {
            for (int offset = 0; offset < stride; offset += bits / 8)
              value += Decode(IntPtr.Add(data, i * stride + offset));
            value /= stride / (bits / 8);
            audible = true;
          }
          samples[position] = value;
          position = (position + 1) % WindowSize;
        }
      } finally {
        capture.ReleaseBuffer(frames);
      }
      capture.GetNextPacketSize(out size);
    }
    var bands = new double[24];
    if (!audible) {
      Array.Clear(samples, 0, WindowSize);
      return bands;
    }
    for (int band = 0; band < bands.Length; band++) {
      double frequency = 55 * Math.Pow(2, band / 3.0), coefficient = 2 * Math.Cos(2 * Math.PI * frequency / rate);
      double a = 0, b = 0;
      for (int i = 0; i < WindowSize; i++) {
        double next = samples[(position + i) % WindowSize] * taper[i] + coefficient * a - b;
        b = a;
        a = next;
      }
      double magnitude = Math.Sqrt(Math.Max(0, a * a + b * b - coefficient * a * b)) / WindowSize;
      bands[band] = Math.Round(Math.Min(1, Math.Log10(1 + 100 * magnitude) / 1.4), 3);
    }
    return bands;
  }
  public void Dispose() {
    if (client != null)
      try {
        client.Stop();
      } catch (COMException) {
      }
    if (capture != null) {
      Marshal.ReleaseComObject(capture);
      capture = null;
    }
    if (client != null) {
      Marshal.ReleaseComObject(client);
      client = null;
    }
  }
}
}
