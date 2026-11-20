using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using Forms = System.Windows.Forms;

namespace AWall {
public partial class MainWindow {
  async Task VerifySceneData(string dir, string blockDir, BlockService library, DataHub channels,
                             Action<string, bool, object> check) {
    var permissions = new DataPermissions(Path.Combine(dir, "permissions.json"));
    library.Permissions = permissions;
    wallpaper.Permissions = permissions;
    string channel = "folder:" + dir;
    var fixture = library.Block("__awall-data-test");
    fixture.Manifest.Data.Add(channel);
    var placement = library.Placements.First();
    check("private.default-denied", !library.ChannelsFor(placement.Display).Contains(channel), null);
    permissions.Grant(blockDir, new[] { channel });
    check("private.remember-path",
          new DataPermissions(Path.Combine(dir, "permissions.json")).Allows(blockDir, channel) &&
              !permissions.Allows(blockDir, channel + "-other"),
          null);
    File.AppendAllText(
        Path.Combine(blockDir, "index.html"),
        "<script>awall.on(" + channels.Serialize(channel) +
            ",function(v){if(v.entries.length)document.body.style.background='#05b761';});</script>");
    string html = Path.Combine(dir, "private.html");
    File.WriteAllText(html, "<html><head><meta name='awall-data' content='" +
      System.Net.WebUtility.HtmlEncode(channel) + "'></head><body>private test</body></html>");
    var page = new Item { Title = "private", Type = "web", File = html };
    var screen = Forms.Screen.PrimaryScreen;
    var player = await TestPlayer(page, screen, 30);
    try {
      wallpaper.Players.Add(player);
      wallpaper.TestDemand(false);
      await player.Scene.BlocksReady(6000);
      await Task.Delay(600);
      string image = Path.Combine(dir, "private.png");
      await player.Scene.SnapshotPng(image);
      var color = PixelAt(image, placement.X + placement.Width / 2, placement.Y + placement.Height / 2);
      check("private.block-only",
            Near(color, 5, 183, 97) &&
                await player.Scene.Eval("Object.keys(window.__awallDataStore).some(k=>k.startsWith('folder:'))") ==
                    "false",
            Hex(color));
      int count = channels.PublishCount(channel);
      File.WriteAllText(Path.Combine(dir, "recent.txt"), "test");
      await Task.Delay(1000);
      check("folder.watcher", channels.PublishCount(channel) > count, null);
      permissions.Revoke(blockDir);
      library.Reload();
      wallpaper.TestDemand(false);
      check("private.revoked", !channels.IsActive(channel) && !permissions.Allows(blockDir, channel), null);
      permissions.Grant(html, new[]{channel});
      wallpaper.TestDemand(false);
      await Task.Delay(600);
      string pageValue = await player.Scene.Eval("awall.data[" + channels.Serialize(channel) + "].entries.length");
      int entries;
      check("private.wallpaper-own-grant", int.TryParse(pageValue, out entries) && entries > 0, null);
      permissions.Revoke(html);
      wallpaper.TestDemand(false);
      channels.Register(new AudioSource());
      channels.Register(new SystemStatusSource());
      channels.Register(new MediaSource());
      channels.SetDemand(new[] { "sys", "media", "audio" });
      await Task.Delay(2600);
      foreach (string name in new[] { "sys", "media", "audio" }) {
        string value = channels.Serialize(channels.Source(name).Read(null));
        check("source." + name, channels.PublishCount(name) > 0 && !value.Contains("\"error\""),
              name == "media" ? "媒体会话读取完成" : value);
      }
      wallpaper.Tick(true);
      bool stoppedWhenCovered = !channels.Active.Any();
      var covered = await PerfProbe.Measure(5);
      wallpaper.SetPaused(true);
      var paused = await PerfProbe.Measure(5);
      check("sources.covered-vs-paused",
            stoppedWhenCovered && !channels.Active.Any() &&
                Math.Abs(Convert.ToDouble(covered["cpuPercent"]) - Convert.ToDouble(paused["cpuPercent"])) <= 1,
            new { covered = covered["cpuPercent"], paused = paused["cpuPercent"] });
      wallpaper.SetPaused(false);
    } finally {
      channels.StopAll();
      wallpaper.Players.Remove(player);
      player.Close();
    }
    var sceneFences = new FenceService();
    try {
      sceneFences.Start(Path.Combine(dir, "scene-fences.json"));
      var service = new SceneService(dir, wallpaper, library, sceneFences);
      var workItem = new Item { Title = "工作壁纸", Type = "web", File = Path.Combine(dir, "bg.html") };
      await wallpaper.ApplyItemAsync(workItem, null);
      await wallpaper.WaitForTransition();
      var folderFence = sceneFences.AddFolder(dir, "测试文件夹", screen.DeviceName);
      if(!DesktopEditor.FullScreenAppRunning){
        using(var overlay = new DesktopReveal(windowHandle, sceneFences)){
          overlay.Toggle();
          bool raised = overlay.Active && sceneFences.View(folderFence.Id).Window.Revealed;
          overlay.Hide();
          check("scene.reveal-return", raised && !sceneFences.View(folderFence.Id).Window.Revealed, null);
        }
      }
      sceneFences.SetEnabled(folderFence.Id, false);
      service.Save("工作");
      sceneFences.SetEnabled(folderFence.Id, true);
      library.ReplacePlacements(new BlockPlacement[0]);
      await wallpaper.ApplyItemAsync(page, null);
      await wallpaper.WaitForTransition();
      service.Save("待机");
      await service.Switch("工作");
      check("scene.restore-wallpaper", WallpaperService.SameItem(wallpaper.Current, workItem), null);
      check("scene.restore-blocks", library.Placements.Count == 1 && service.Active == "工作", null);
      check("scene.fence-switch",
            !sceneFences.Store.Find(folderFence.Id).Enabled && sceneFences.View(folderFence.Id) == null, null);
      service.SetIdle("待机", 1);
      await service.EvaluateRules(65, null, DateTime.Now);
      bool away = service.Active == "待机" && library.Placements.Count == 0 &&
                  WallpaperService.SameItem(wallpaper.Current, page);
      await service.EvaluateRules(0, null, DateTime.Now);
      check("scene.idle-return", away && service.Active == "工作" && library.Placements.Count == 1, null);
      service.Rule("工作", "09:00", null);
      service.Rule("待机", "19:00", "test-app");
      check("scene.rule-priority",
            SceneService.SelectRule(service.Preferences.Rules, DateTime.Today.AddHours(12), "test-app") ==
                    "待机" &&
                SceneService.SelectRule(service.Preferences.Rules, DateTime.Today.AddHours(3), null) == "待机",
            null);
      var broken = service.Capture("缺失壁纸");
      broken.Wallpapers[0].Title = "__missing_scene_fixture";
      broken.Wallpapers[0].File = Path.Combine(dir, "missing.html");
      DesktopJson.Write(Path.Combine(dir, "scenes", "缺失壁纸.json"), broken);
      bool recovered = false;
      try {
        await service.Switch("缺失壁纸");
      } catch (IOException) {
        recovered = service.Active == "工作" && WallpaperService.SameItem(wallpaper.Current, workItem) &&
                    library.Placements.Count == 1;
      }
      check("scene.failed-switch-rollback", recovered && !File.Exists(Path.Combine(dir, "scene-rollback.json")),
            null);
      bool invalid = false;
      try {
        service.Save("../invalid");
      } catch (ArgumentException) {
        invalid = true;
      }
      check("scene.name-validation", invalid, null);
    } finally {
      sceneFences.Stop();
      wallpaper.Permissions = null;
    }
  }
}
}
