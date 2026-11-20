using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace AWall {
public sealed class SystemStatusSource : DataSource {
  [StructLayout(LayoutKind.Sequential)]
  struct MemoryStatus {
    public uint Length, Load;
    public ulong Total, Available, PageTotal, PageFree, VirtualTotal, VirtualFree, Extended;
  }
  [DllImport("kernel32.dll")]
  static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
  [DllImport("kernel32.dll")]
  static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
  readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
  long previousIdle, previousTotal, previousReceived, previousSent;
  readonly Stopwatch interval = new Stopwatch();
  PerformanceCounter disk;
  readonly List<PerformanceCounter> gpu = new List<PerformanceCounter>();
  object latest;
  public override string Name {
    get { return "sys"; }
  }
  public SystemStatusSource() {
    timer.Tick += delegate {
      latest = Sample();
      Raise(null, latest);
    };
  }
  public override object Read(string display) {
    return timer.IsEnabled ? latest : Sample();
  }
  public override async System.Threading.Tasks.Task<object> ReadOnce(string display) {
    if (timer.IsEnabled)
      return latest;
    var one = new SystemStatusSource();
    try {
      one.Start();
      await System.Threading.Tasks.Task.Delay(200);
      return one.Sample();
    } finally {
      one.Stop();
    }
  }
  public override void Start() {
    try {
      disk = new PerformanceCounter("PhysicalDisk", "Disk Bytes/sec", "_Total", true);
    } catch (Exception) {
      disk = null;
    }
    try {
      var category = new PerformanceCounterCategory("GPU Engine");
      foreach (string instance in category.GetInstanceNames().Where(
                   n => n.EndsWith("engtype_3D", StringComparison.OrdinalIgnoreCase)))
        gpu.Add(new PerformanceCounter("GPU Engine", "Utilization Percentage", instance, true));
    } catch (InvalidOperationException) {
    } catch (UnauthorizedAccessException) {
    }
    latest = Sample();
    timer.Start();
    Raise(null, latest);
  }
  static double? Counter(PerformanceCounter counter) {
    if (counter == null)
      return null;
    try {
      return Math.Round(counter.NextValue(), 1);
    } catch (InvalidOperationException) {
      return null;
    }
  }
  double? GpuUsage() {
    // Windows exposes an engine instance per process. Sum each physical engine, then take the busiest.
    var totals = new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase);
    foreach(var counter in gpu) {
      double? usage = Counter(counter);
      if(!usage.HasValue) continue;
      string instance = counter.InstanceName;
      int adapter = instance.IndexOf("_luid_", StringComparison.OrdinalIgnoreCase);
      string key = adapter >= 0 ? instance.Substring(adapter) : instance;
      double total;
      totals.TryGetValue(key, out total);
      totals[key] = total + usage.Value;
    }
    return totals.Count == 0 ? (double?)null : Math.Min(100,totals.Values.Max());
  }
  object Sample() {
    long idle, kernel, user;
    double? cpu = null;
    if (GetSystemTimes(out idle, out kernel, out user)) {
      long total = kernel + user, delta = total - previousTotal;
      if (previousTotal != 0 && delta > 0)
        cpu = Math.Round(100.0 * (delta - idle + previousIdle) / delta, 1);
      previousTotal = total;
      previousIdle = idle;
    }
    var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
    bool hasMemory = GlobalMemoryStatusEx(ref memory);
    long received = 0, sent = 0;
    foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces().Where(
                 n => n.OperationalStatus == OperationalStatus.Up &&
                      n.NetworkInterfaceType != NetworkInterfaceType.Loopback)) {
      try {
        var stats = adapter.GetIPStatistics();
        received += stats.BytesReceived;
        sent += stats.BytesSent;
      } catch (NetworkInformationException) {
      }
    }
    double seconds = interval.Elapsed.TotalSeconds;
    var power = Forms.SystemInformation.PowerStatus;
    bool hasBattery = power.BatteryChargeStatus != Forms.BatteryChargeStatus.NoSystemBattery &&
                      power.BatteryLifePercent >= 0 && power.BatteryLifePercent <= 1;
    var result = new {
      cpu = cpu,
      gpu = GpuUsage(),
      memoryPercent = hasMemory ? (uint?)memory.Load : null,
      availableBytes = memory.Available,
      totalBytes = memory.Total,
      diskBytesPerSecond = Counter(disk),
      receiveBytesPerSecond = seconds > 0 ? Math.Max(0, (long)((received - previousReceived) / seconds)) : 0,
      sendBytesPerSecond = seconds > 0 ? Math.Max(0, (long)((sent - previousSent) / seconds)) : 0,
      batteryPercent = hasBattery ? (int?)Math.Round(100 * power.BatteryLifePercent) : null
    };
    previousReceived = received;
    previousSent = sent;
    interval.Restart();
    return result;
  }
  public override void Stop() {
    timer.Stop();
    interval.Reset();
    previousTotal = 0;
    if (disk != null) {
      disk.Dispose();
      disk = null;
    }
    foreach (var counter in gpu)
      counter.Dispose();
    gpu.Clear();
  }
}

public sealed class FolderSource : DataSource {
  readonly string path;
  System.Threading.CancellationTokenSource lifetime;
  object latest = new { entries = new object[0] };
  bool scanning, rescan;
  int refreshQueued;
  readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
  readonly DispatcherTimer debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
  FileSystemWatcher watcher;
  bool running;
  public FolderSource(string path) {
    this.path = path;
    debounce.Tick += delegate {
      debounce.Stop();
      if (running) {
        Watch();
        Scan();
      }
    };
  }
  public override string Name {
    get { return "folder:" + path; }
  }
  public override object Read(string display) { return latest; }
  public override System.Threading.Tasks.Task<object> ReadOnce(string display) {
    return running ? System.Threading.Tasks.Task.FromResult(latest) : System.Threading.Tasks.Task.Run(() => ListEntries(System.Threading.CancellationToken.None));
  }
  object ListEntries(System.Threading.CancellationToken token) {
    try {
      var entries = new DirectoryInfo(path)
                        .EnumerateFileSystemInfos()
                        .Select(entry => { token.ThrowIfCancellationRequested(); return entry; })
                        .OrderByDescending(f => f.LastWriteTimeUtc)
                        .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                        .Take(24)
                        .Select(f => new { name = f.Name, modified = f.LastWriteTimeUtc.ToString("o"),
                                           directory = (f.Attributes & FileAttributes.Directory) != 0 })
                        .ToArray();
      return new { entries = entries };
    } catch (IOException) {
      return new { entries = new object[0], unavailable = true };
    } catch (UnauthorizedAccessException) {
      return new { entries = new object[0], unavailable = true };
    }
  }
  async void Scan() {
    if (scanning) { rescan = true; return; }
    scanning = true;
    var token = lifetime.Token;
    try {
      var snapshot = await System.Threading.Tasks.Task.Run(() => ListEntries(token), token);
      if (!token.IsCancellationRequested) { latest = snapshot; Raise(null, latest); }
    } catch (OperationCanceledException) {
      // The last subscriber disappeared during enumeration.
    } finally {
      scanning = false;
      if (rescan && running) { rescan = false; Scan(); }
    }
  }
  void Changed(object sender, EventArgs args) {
    if (System.Threading.Interlocked.Exchange(ref refreshQueued, 1) != 0) return;
    dispatcher.BeginInvoke(new Action(delegate {
      System.Threading.Interlocked.Exchange(ref refreshQueued, 0);
      if (running) {
        debounce.Stop();
        debounce.Start();
      }
    }));
  }
  void Watch() {
    if (watcher != null)
      return;
    try {
      watcher = new FileSystemWatcher(path);
      watcher.Created += Changed;
      watcher.Deleted += Changed;
      watcher.Changed += Changed;
      watcher.Renamed += Changed;
      watcher.Error += delegate {
        dispatcher.BeginInvoke(new Action(delegate {
          if (watcher != null) {
            watcher.Dispose();
            watcher = null;
          }
          if (running)
            Changed(this, EventArgs.Empty);
        }));
      };
      watcher.EnableRaisingEvents = true;
      debounce.Interval = TimeSpan.FromMilliseconds(250);
    } catch (Exception) {
      if (watcher != null)
        watcher.Dispose();
      watcher = null;
      debounce.Interval = TimeSpan.FromSeconds(3);
      debounce.Start();
    }
  }
  public override void Start() {
    running = true;
    lifetime = new System.Threading.CancellationTokenSource();
    Watch();
    Scan();
  }
  public override void Stop() {
    running = false; rescan = false;
    if (lifetime != null) { lifetime.Cancel(); lifetime.Dispose(); lifetime = null; }
    latest = new { entries = new object[0] };
    debounce.Stop();
    if (watcher != null) {
      watcher.Dispose();
      watcher = null;
    }
  }
}
}
