using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace AWall {
internal sealed class DesktopReveal : IDisposable {
  internal const int HotkeyId = 0x4157, EscapeId = 0x4158;
  [DllImport("user32.dll", SetLastError = true)]
  static extern bool RegisterHotKey(IntPtr handle, int id, uint modifiers, uint key);
  [DllImport("user32.dll")]
  static extern bool UnregisterHotKey(IntPtr handle, int id);
  readonly IntPtr handle;
  readonly FenceService fences;
  readonly List<Window> shades = new List<Window>();
  readonly DispatcherTimer cornerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
  bool inCorner, registered;
  public bool Active {
    get { return shades.Count > 0; }
  }
  public bool Corner { get; private set; }
  public string Shortcut { get; private set; }
  public DesktopReveal(IntPtr handle, FenceService fences) {
    this.handle = handle;
    this.fences = fences;
    cornerTimer.Tick += delegate {
      var mouse = Forms.Cursor.Position;
      var bounds = Forms.Screen.FromPoint(mouse).Bounds;
      bool inside = mouse.X == bounds.Left && mouse.Y == bounds.Top;
      if (inside && !inCorner)
        Toggle();
      inCorner = inside;
    };
  }
  bool Register(string shortcut) {
    var converter = new Forms.KeysConverter();
    var keys = (Forms.Keys)converter.ConvertFromInvariantString(shortcut);
    uint modifiers = 0;
    if ((keys & Forms.Keys.Control) != 0)
      modifiers |= 2;
    if ((keys & Forms.Keys.Alt) != 0)
      modifiers |= 1;
    if ((keys & Forms.Keys.Shift) != 0)
      modifiers |= 4;
    var code = keys & Forms.Keys.KeyCode;
    if (modifiers == 0 || code == Forms.Keys.None)
      throw new ArgumentException("请提供含修饰键的快捷键。");
    return RegisterHotKey(handle, HotkeyId, modifiers | 0x4000, (uint)code);
  }
  public void Configure(string shortcut, bool corner) {
    if (String.IsNullOrWhiteSpace(shortcut))
      shortcut = "Ctrl+Alt+Space";
    if (!registered || shortcut != Shortcut) {
      if (registered)
        UnregisterHotKey(handle, HotkeyId);
      try {
        registered = Register(shortcut);
        if (!registered)
          throw new InvalidOperationException("快捷键已被占用：" + shortcut);
      } catch {
        registered = Shortcut != null && Register(Shortcut);
        throw;
      }
      Shortcut = shortcut;
    }
    Corner = corner;
    if (corner)
      cornerTimer.Start();
    else
      cornerTimer.Stop();
  }
  public void Toggle() {
    if (Active) {
      Hide();
      return;
    }
    var visible = fences.Views.Where(v => v.Window.IsVisible && !v.Window.IsClosed).ToList();
    if (visible.Count == 0)
      return;
    try {
      foreach (var screen in Forms.Screen.AllScreens) {
        var b = screen.Bounds;
        double scale = fences.Scale;
        var shade = new Window {
          WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
          ShowInTaskbar = false,          Topmost = true,
          AllowsTransparency = true,      Background = new SolidColorBrush(Color.FromArgb(135, 0, 0, 0)),
          Left = b.Left / scale,          Top = b.Top / scale,
          Width = b.Width / scale,        Height = b.Height / scale
        };
        shade.MouseLeftButtonDown += delegate {
          Hide();
        };
        shade.PreviewKeyDown += delegate(object s, KeyEventArgs e) {
          if (e.Key == Key.Escape)
            Hide();
        };
        shades.Add(shade);
        shade.Show();
      }
      RegisterHotKey(handle, EscapeId, 0x4000, (uint)Forms.Keys.Escape);
      foreach (var view in visible)
        view.Window.Reveal();
    } catch {
      Hide();
      throw;
    }
  }
  public void Hide() {
    if (Active) UnregisterHotKey(handle, EscapeId);
    foreach (var view in fences.Views.Where(v => v.Window.Revealed && !v.Window.IsClosed))
      view.Window.Unreveal();
    foreach (var shade in shades)
      shade.Close();
    shades.Clear();
  }
  public void Dispose() {
    cornerTimer.Stop();
    Hide();
    if (registered)
      UnregisterHotKey(handle, HotkeyId);
  }
}
}
