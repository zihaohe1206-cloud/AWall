using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace AWall {
public sealed class SceneRule {
  public string Name, Time, Process;
}
internal sealed class SceneRollback {
  public DesktopScene Desktop;
  public DesktopScene BeforeIdle;
}
public sealed class ScenePreferences {
  public string Active, Idle;
  public int IdleMinutes = 5;
  public List<SceneRule> Rules = new List<SceneRule>();
  public DesktopScene BeforeIdle;
}
public sealed class SceneService {
  readonly WallpaperService wallpaper;
  readonly BlockService blocks;
  readonly FenceService fences;
  readonly string directory, settings, journal;
  readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
  ScenePreferences prefs;
  string lastRule;
  bool busy, started;
  public event Action<string> Status;
  public string Active {
    get { return prefs.Active; }
  }
  public bool Busy {
    get { return busy; }
  }
  public ScenePreferences Preferences {
    get { return prefs; }
  }
  public SceneService(string root, WallpaperService wallpaper, BlockService blocks, FenceService fences) {
    this.wallpaper = wallpaper;
    this.blocks = blocks;
    this.fences = fences;
    directory = Path.Combine(root, "scenes");
    settings = Path.Combine(root, "scene-settings.json");
    journal = Path.Combine(root, "scene-rollback.json");
    Directory.CreateDirectory(directory);
    prefs = File.Exists(settings) ? DesktopJson.Read<ScenePreferences>(settings) : new ScenePreferences();
    timer.Tick += delegate {
      Evaluate();
    };
  }
  public void Start() {
    started = true;
    UpdateTimer();
  }
  void UpdateTimer() {
    timer.IsEnabled = started && (prefs.Idle != null || prefs.BeforeIdle != null || prefs.Rules.Count > 0 || File.Exists(journal));
  }
  public void Stop() {
    started = false;
    timer.Stop();
  }
  public string[] Names() {
    return Directory.GetFiles(directory, "*.json")
        .Select(Path.GetFileNameWithoutExtension)
        .OrderBy(x => x)
        .ToArray();
  }
  string ScenePath(string name) {
    if (String.IsNullOrWhiteSpace(name) || name != name.Trim() || name.EndsWith(".") ||
        name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
        System.Text.RegularExpressions.Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",
                                                     System.Text.RegularExpressions.RegexOptions.IgnoreCase))
      throw new ArgumentException("场景名不能用作文件名。");
    return Path.Combine(directory, name + ".json");
  }
  public DesktopScene Capture(string name) {
    var backgrounds = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    foreach(var screen in WallpaperService.OrderedScreens()){
      if(wallpaper.Layout.ContainsKey(screen.DeviceName)) continue;
      string image=SystemWallpaper.Get(screen);
      if(!String.IsNullOrEmpty(image)) backgrounds[screen.DeviceName]=image;
    }
    return new DesktopScene {
      Name = name,
      SystemWallpapers = backgrounds,
      Paused = wallpaper.Paused,
      Clean = fences.Clean,
      Unlocked = fences.Store.Unlocked,
      Wallpapers = wallpaper.Layout
                       .Select(p => new SavedScreen { Device = p.Key, Title = p.Value.Title, File = p.Value.File,
                                                      Preview = p.Value.Preview, Type = p.Value.Type })
                       .ToList(),
      Blocks = blocks.Placements.ToList(),
      Fences = fences.Store.Fences.ToList(),
      Rotation = wallpaper.CaptureRotation()
    };
  }
  void Available() {
    if (busy || wallpaper.Loading || File.Exists(journal))
      throw new InvalidOperationException("场景或壁纸正在切换。");
  }
  public void Save(string name) {
    Available();
    DesktopJson.Write(ScenePath(name), Capture(name));
    SelectActive(name, null);
  }
  void UpdatePreferences(Action<ScenePreferences> change) {
    var next = new ScenePreferences { Active = prefs.Active, BeforeIdle = prefs.BeforeIdle, Idle = prefs.Idle,
                                      IdleMinutes = prefs.IdleMinutes, Rules = new List<SceneRule>(prefs.Rules) };
    change(next);
    DesktopJson.Write(settings, next);
    prefs = next;
    UpdateTimer();
  }
  void SelectActive(string name, DesktopScene beforeIdle) {
    UpdatePreferences(next => {
      next.Active = name;
      next.BeforeIdle = beforeIdle;
    });
  }
  void Require(string name) {
    if (!File.Exists(ScenePath(name)))
      throw new FileNotFoundException("场景不存在：" + name);
  }
  public void SetIdle(string name, int minutes) {
    Available();
    if (name != null)
      Require(name);
    if (minutes < 1 || minutes > 1440)
      throw new ArgumentException("待机分钟数应为 1–1440。");
    UpdatePreferences(next => {
      next.Idle = name;
      next.IdleMinutes = minutes;
    });
  }
  public void Rule(string name, string time, string process) {
    Available();
    Require(name);
    if (time != null) {
      TimeSpan value;
      if (!TimeSpan.TryParseExact(time, @"hh\:mm", null, out value))
        throw new ArgumentException("时间应为 HH:mm。");
    }
    UpdatePreferences(next => {
      next.Rules.RemoveAll(r => String.Equals(name, r.Name, StringComparison.OrdinalIgnoreCase));
      if (time != null || process != null)
        next.Rules.Add(new SceneRule { Name = name, Time = time, Process = process });
    });
    lastRule = null;
  }
  async Task Apply(DesktopScene scene) {
    if (scene == null || scene.Version != 1 || scene.Wallpapers == null || scene.Blocks == null ||
        scene.Fences == null || scene.Rotation == null)
      throw new InvalidDataException("场景格式不完整。");
    await wallpaper.ApplySceneWallpapers(scene.Wallpapers);
    if(scene.Wallpapers.Count==0 && scene.SystemWallpapers!=null){
      foreach(var screen in WallpaperService.OrderedScreens()){
        string path;
        if(scene.SystemWallpapers.TryGetValue(screen.DeviceName,out path) &&
           !String.Equals(SystemWallpaper.Get(screen),path,StringComparison.OrdinalIgnoreCase))
          SystemWallpaper.Set(path,screen);
      }
    }
    blocks.ReplacePlacements(scene.Blocks);
    fences.ReplaceLayout(scene.Fences, scene.Unlocked, scene.Clean);
    wallpaper.RestoreRotation(scene.Rotation);
    wallpaper.SetPaused(scene.Paused);
  }
  public Task Switch(string name) {
    Available();
    Require(name);
    return SwitchTo(DesktopJson.Read<DesktopScene>(ScenePath(name)), false);
  }
  async Task SwitchTo(DesktopScene target, bool idle) {
    var old = Capture(prefs.Active);
    busy = true;
    var oldReturn = prefs.BeforeIdle;
    try {
      DesktopJson.Write(journal, new SceneRollback { Desktop = old, BeforeIdle = oldReturn });
      Exception failure = null;
      try {
        await Apply(target);
        SelectActive(target.Name, idle ? DesktopJson.Read<SceneRollback>(journal).Desktop : null);
      } catch (Exception e) {
        failure = e;
      }
      if (failure != null) {
        await Apply(DesktopJson.Read<SceneRollback>(journal).Desktop);
        SelectActive(old.Name, oldReturn);
        File.Delete(journal);
        throw new IOException("切换失败，已恢复原桌面。", failure);
      }
      File.Delete(journal);
      Say("已切换场景：" + (target.Name ?? "上次桌面"));
    } finally {
      busy = false;
      UpdateTimer();
    }
  }
  [DllImport("user32.dll")]
  static extern uint GetWindowThreadProcessId(IntPtr handle, out uint pid);
  static string Foreground() {
    uint pid;
    GetWindowThreadProcessId(Native.GetForegroundWindow(), out pid);
    try {
      using (var process = Process.GetProcessById((int)pid)) return process.ProcessName;
    } catch (ArgumentException) {
      return null;
    } catch (InvalidOperationException) {
      return null;
    }
  }
  internal static string SelectRule(IEnumerable<SceneRule> rules, DateTime now, string foreground) {
    var process = rules.LastOrDefault(r => r.Process != null &&
                                           String.Equals(Path.GetFileNameWithoutExtension(r.Process), foreground,
                                                         StringComparison.OrdinalIgnoreCase));
    if (process != null)
      return process.Name;
    var timed = rules.Where(r => r.Time != null).OrderBy(r => r.Time, StringComparer.Ordinal).ToList();
    var current = timed.LastOrDefault(r => String.CompareOrdinal(r.Time, now.ToString("HH:mm")) <= 0) ??
                  timed.LastOrDefault();
    return current == null ? null : current.Name;
  }
  async void Evaluate() {
    if (busy || wallpaper.Loading)
      return;
    try {
      if (File.Exists(journal)) {
        busy = true;
        try {
          var previous = DesktopJson.Read<SceneRollback>(journal);
          await Apply(previous.Desktop);
          SelectActive(previous.Desktop.Name, previous.BeforeIdle);
          File.Delete(journal);
          UpdateTimer();
        } finally {
          busy = false;
        }
        return;
      }
      await EvaluateRules((prefs.BeforeIdle != null || prefs.Idle != null) ? IdleSource.IdleSeconds() : 0,
                          prefs.Rules.Any(r => r.Process != null) ? Foreground() : null, DateTime.Now);
    } catch (Exception e) {
      Say("场景自动切换失败：" + e.Message);
    }
  }
  internal async Task EvaluateRules(int idleSeconds, string process, DateTime now) {
    if (prefs.BeforeIdle != null || prefs.Idle != null) {
      bool away = idleSeconds >= prefs.IdleMinutes * 60;
      if (prefs.BeforeIdle != null) {
        if (!away || prefs.Idle == null)
          await SwitchTo(prefs.BeforeIdle, false);
        return;
      }
      if (away) {
        if (prefs.Active != prefs.Idle) await SwitchTo(DesktopJson.Read<DesktopScene>(ScenePath(prefs.Idle)), true);
        return;
      }
    }
    if (prefs.Rules.Count == 0)
      return;
    string rule = SelectRule(prefs.Rules, now, process);
    if (rule != null && rule != lastRule && rule != Active)
      await Switch(rule);
    lastRule = rule;
  }
  void Say(string text) {
    var handler = Status;
    if (handler != null)
      handler(text);
  }
}
}
