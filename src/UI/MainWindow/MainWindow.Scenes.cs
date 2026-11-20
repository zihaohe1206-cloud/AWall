using System;
using System.Linq;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;

namespace AWall {
public partial class MainWindow {
  SceneService scenes;
  DesktopReveal reveal;
  void StartScenes() {
    scenes = new SceneService(data, wallpaper, blocks, fences);
    scenes.Status += SetStatus;
    reveal = new DesktopReveal(windowHandle, fences);
    try {
      reveal.Configure(AppSettings.Get("revealHotkey") ?? "Ctrl+Alt+Space",
                       AppSettings.Get("revealCorner") == "on");
    } catch (Exception e) {
      SetStatus(e.Message);
    }
  }
  void RegisterSceneCommands() {
    commands.Register("scene.list", "scene.list", "列出桌面场景、当前场景和切换规则", delegate {
      return CommandResult.Success("当前场景：" + (scenes.Active ?? "未命名"),
                                   new { names = scenes.Names(), active = scenes.Active,
                                         rules = scenes.Preferences.Rules, idle = scenes.Preferences.Idle,
                                         minutes = scenes.Preferences.IdleMinutes, busy = scenes.Busy });
    });
    commands.Register("scene.save", "scene.save name=<名称>", "保存当前桌面，同名场景会更新",
                      delegate(CommandArgs a) {
                        scenes.Save(a.Get("name"));
                        return CommandResult.Success("已保存场景：" + scenes.Active);
                      });
    commands.Register("scene.apply", "scene.apply name=<名称>", "切换壁纸、装饰块与分区布局",
                      delegate(CommandArgs a) {
                        FinishScene(scenes.Switch(a.Get("name")));
                        return CommandResult.Success("正在切换场景：" + a.Get("name"));
                      });
    commands.Register("scene.rule", "scene.rule name=<名称> [time=HH:mm] [process=<程序名>]",
                      "设置自动切换规则，省略条件可清除", delegate(CommandArgs a) {
                        scenes.Rule(a.Get("name"), a.Get("time"), a.Get("process"));
                        return CommandResult.Success("已更新场景规则。");
                      });
    commands.Register("scene.idle", "scene.idle name=<场景> [minutes=5] | on=off", "离开时切换场景，回来恢复桌面",
                      delegate(CommandArgs a) {
                        int minutes;
                        if (!int.TryParse(a.Get("minutes") ?? "5", out minutes))
                          return CommandResult.Fail("分钟数无效。");
                        bool off = a.IsFlag("on") && !a.Flag("on", true);
                        string name = a.Get("name");
                        if (!off && String.IsNullOrWhiteSpace(name))
                          return CommandResult.Fail("请指定待机场景。");
                        scenes.SetIdle(off ? null : name, minutes);
                        return CommandResult.Success("已更新待机场景。");
                      });
    commands.Register("desktop.reveal", "desktop.reveal [hotkey=Ctrl+Alt+Space] [corner=on|off]",
                      "揭开或收回分区，或配置快捷键和左上热角", delegate(CommandArgs a) {
                        if (a.Has("hotkey") || a.Has("corner")) {
                          if (a.Has("corner") && !a.IsFlag("corner"))
                            return CommandResult.Fail("corner 应为 on 或 off。");
                          reveal.Configure(a.Get("hotkey") ?? reveal.Shortcut, a.Flag("corner", reveal.Corner));
                          AppSettings.Set("revealHotkey", reveal.Shortcut);
                          AppSettings.Set("revealCorner", reveal.Corner ? "on" : "off");
                        } else
                          reveal.Toggle();
                        return CommandResult.Success(reveal.Active ? "已揭开分区。"
                                                                   : "揭开快捷键：" + reveal.Shortcut);
                      });
  }
  async void FinishScene(Task change) {
    try {
      await change;
    } catch (Exception e) {
      SetStatus("场景切换失败：" + e.Message);
    }
  }
  void ConfigureReveal() {
    if (reveal == null)
      return;
    using (var dialog = new Forms.Form { Text = "揭开分区", Width = 360, Height = 195,
                                         StartPosition = Forms.FormStartPosition.CenterScreen,
                                         FormBorderStyle = Forms.FormBorderStyle.FixedDialog, MaximizeBox = false,
                                         MinimizeBox = false }) {
      var label = new Forms.Label { Text = "全局快捷键", Left = 12, Top = 12, AutoSize = true };
      var shortcut =
          new Forms.TextBox { Text = reveal.Shortcut ?? "Ctrl+Alt+Space", Left = 12, Top = 34, Width = 310 };
      var corner = new Forms.CheckBox { Text = "鼠标移到屏幕左上角时揭开", Checked = reveal.Corner, Left = 12,
                                        Top = 65, AutoSize = true };
      var save = new Forms.Button { Text = "保存", Left = 245, Top = 98, DialogResult = Forms.DialogResult.OK };
      dialog.Controls.AddRange(new Forms.Control[] { label, shortcut, corner, save });
      dialog.AcceptButton = save;
      if (dialog.ShowDialog() == Forms.DialogResult.OK)
        Run("desktop.reveal",
            new CommandArgs().Set("hotkey", shortcut.Text).Set("corner", corner.Checked ? "on" : "off"));
    }
  }
  void SaveSceneDialog() {
    using (var dialog = new Forms.Form {
      Text = "保存桌面场景", Width = 360, Height = 145,
      StartPosition = Forms.FormStartPosition.CenterScreen,
      FormBorderStyle = Forms.FormBorderStyle.FixedDialog, TopMost = true
    }) {
      var field = new Forms.TextBox { Left = 12, Top = 12, Width = 315, Text = scenes.Active ?? "" };
      var save = new Forms.Button { Text = "保存", Left = 250, Top = 45, DialogResult = Forms.DialogResult.OK };
      dialog.Controls.Add(field);
      dialog.Controls.Add(save);
      dialog.AcceptButton = save;
      if (dialog.ShowDialog() == Forms.DialogResult.OK)
        Run("scene.save", new CommandArgs().Set("name", field.Text));
    }
  }
  Forms.ToolStripMenuItem SceneMenu() {
    var menu = new Forms.ToolStripMenuItem("桌面场景");
    menu.DropDownItems.Add("保存当前桌面…");
    menu.DropDownOpening += delegate {
      menu.DropDownItems.Clear();
      menu.DropDownItems.Add("保存当前桌面…", null, delegate { SaveSceneDialog(); });
      foreach (string name in scenes.Names()) {
        string target = name;
        var entry = new Forms.ToolStripMenuItem(name, null, delegate {
          Run("scene.apply", new CommandArgs().Set("name", target));
        });
        entry.Checked = scenes.Active == name;
        menu.DropDownItems.Add(entry);
      }
      menu.DropDownItems.Add(new Forms.ToolStripSeparator());
      menu.DropDownItems.Add("揭开分区", null, delegate { Run("desktop.reveal"); });
    };
    return menu;
  }
}
}
