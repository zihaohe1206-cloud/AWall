using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Forms = System.Windows.Forms;

namespace AWall {
public partial class MainWindow {
  DataPermissions permissions;
  readonly MediaSource mediaSource = new MediaSource();
  bool RequestChannels(string owner, string title, IEnumerable<string> declarations, string folder) {
    var missing = declarations.Select(d => DataPermissions.Channel(d, folder))
                      .Where(c => c != null && DataPermissions.Restricted(c) && !permissions.Allows(owner, c))
                      .Distinct(StringComparer.OrdinalIgnoreCase)
                      .ToArray();
    if (missing.Length == 0)
      return true;
    var result =
        Forms.MessageBox.Show("允许「" + title + "」读取以下数据？\n\n" + String.Join("\n", missing) +
                                  "\n\n可在托盘的“数据授权”中撤销。",
                              "AWall 数据授权", Forms.MessageBoxButtons.YesNo, Forms.MessageBoxIcon.Question,
                              Forms.MessageBoxDefaultButton.Button2, Forms.MessageBoxOptions.DefaultDesktopOnly);
    if (result != Forms.DialogResult.Yes)
      return false;
    permissions.Grant(owner, missing);
    return true;
  }
  bool AuthorizeBlock(LibraryBlock block, BlockPlacement placement) {
    if (block.Manifest.Data.Contains("folder:$selected")) {
      if (String.IsNullOrEmpty(placement.Folder)) {
        using (var picker = new Forms.FolderBrowserDialog { Description = "选择这个块可以读取的文件夹" }) {
          if (picker.ShowDialog() != Forms.DialogResult.OK)
            return false;
          placement.Folder = picker.SelectedPath;
        }
      }
      if (!Directory.Exists(placement.Folder))
        throw new DirectoryNotFoundException("文件夹不存在：" + placement.Folder);
      placement.Folder = Path.GetFullPath(placement.Folder);
    }
    return RequestChannels(block.Manifest.Folder, block.Manifest.Name, block.Manifest.Data, placement.Folder);
  }
  bool AuthorizeWeb(Item item) {
    return item.Type != "web" || RequestChannels(item.File, item.Title, WebPresent.Of(item.File).Data, null);
  }
  async void ReloadPermissionPage(){
    try { await wallpaper.ReloadAsync(); } catch(Exception e) { SetStatus("授权已撤销，刷新壁纸失败："+e.Message); }
  }
  void RegisterPermissionCommands() {
    commands.Register(
        "data.revoke", "data.revoke owner=<块目录或壁纸路径> [channel=<频道>]", "撤销该块或壁纸的数据授权",
        delegate(CommandArgs a) {
          string owner = a.Get("owner");
          if (permissions == null || !permissions.Owners.Contains(owner, StringComparer.OrdinalIgnoreCase))
            return CommandResult.Fail("找不到该授权。");
          string channel = a.Get("channel");
          if (channel != null && !permissions.Channels(owner).Contains(channel, StringComparer.OrdinalIgnoreCase))
            return CommandResult.Fail("没有该频道的授权。");
          permissions.Revoke(owner, channel);
          blocks.Reload();
          wallpaper.Tick();
          if(wallpaper.Layout.Values.Any(item=>String.Equals(item.File,owner,StringComparison.OrdinalIgnoreCase)))ReloadPermissionPage();
          return CommandResult.Success("已撤销 " + owner + " 的数据授权。");
        });
    commands.Register("data.permissions", "data.permissions", "列出已授权的块与壁纸", delegate {
      return CommandResult.Success("数据授权",
                                   permissions.Owners.ToDictionary(owner => owner, permissions.Channels));
    });
    commands.Register("media.control", "media.control action=toggle|previous|next", "控制系统当前媒体会话",
                      delegate(CommandArgs a) {
                        string action = a.Get("action");
                        if (!new[] { "toggle", "previous", "next" }.Contains(action))
                          return CommandResult.Fail("无效的媒体控制操作。");
                        ControlMedia(action);
                        return CommandResult.Success("已请求媒体控制。");
                      });
  }
  async void ControlMedia(string action) {
    try {
      if (!await mediaSource.Control(action))
        SetStatus("当前媒体会话不支持此操作。");
    } catch (Exception e) {
      SetStatus("媒体控制失败：" + e.Message);
    }
  }
  Forms.ToolStripMenuItem PermissionMenu() {
    var menu = new Forms.ToolStripMenuItem("数据授权");
    menu.DropDownOpening += delegate {
      menu.DropDownItems.Clear();
      foreach (string owner in permissions.Owners) {
        string captured = owner;
        var entry = new Forms.ToolStripMenuItem(owner);
        foreach (var channel in permissions.Channels(owner)) {
          string selected = channel;
          entry.DropDownItems.Add("撤销 " + channel, null, delegate {
            Run("data.revoke", new CommandArgs().Set("owner", captured).Set("channel", selected));
          });
        }
        entry.DropDownItems.Add("全部撤销", null,
                                delegate { Run("data.revoke", new CommandArgs().Set("owner", captured)); });
        menu.DropDownItems.Add(entry);
      }
      if (menu.DropDownItems.Count == 0)
        menu.DropDownItems.Add(new Forms.ToolStripMenuItem("暂无授权") { Enabled = false });
    };
    menu.DropDownItems.Add("暂无授权");
    return menu;
  }
}
}
