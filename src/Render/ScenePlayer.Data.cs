using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Web.WebView2.Core;

namespace AWall {
public sealed partial class ScenePlayer {
  internal static Func<Item, string, bool> WebAllows;
  // The response also enforces the sandbox when an HTML wallpaper creates its own iframe.
  bool BlockDocument(CoreWebView2WebResourceRequestedEventArgs request, Uri url) {
    if (request.ResourceContext != CoreWebView2WebResourceContext.Document || url.Scheme != "https")
      return false;
    string root = url.Host == BlockFolders.UserHost      ? BlockFolders.User
                  : url.Host == BlockFolders.BuiltInHost ? BlockFolders.BuiltIn
                                                         : null;
    if (root == null)
      return false;
    string path = Path.GetFullPath(Path.Combine(root, Uri.UnescapeDataString(url.AbsolutePath.TrimStart('/'))));
    if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
        !File.Exists(path)) {
      Response(request, new byte[0], "text/plain", 404);
      return true;
    }
    string extension = Path.GetExtension(path).ToLowerInvariant();
    string mime = extension == ".svg" ? "image/svg+xml" : extension == ".xhtml" ? "application/xhtml+xml" : "text/html";
    var body = new MemoryStream(File.ReadAllBytes(path));
    request.Response = View.CoreWebView2.Environment.CreateWebResourceResponse(
        body, 200, "OK",
        "Content-Type: " + mime + "; charset=utf-8\r\nContent-Security-Policy: sandbox " +
        "allow-scripts\r\nCache-Control: no-store");
    return true;
  }
  sealed class Recipient {
    public string src { get; set; }
    public string[] data { get; set; }
  }
  readonly Dictionary<CoreWebView2Frame, string> frames = new Dictionary<CoreWebView2Frame, string>();
  Recipient[] recipients = new Recipient[0];
  void UpdateRecipients() {
    recipients = new JavaScriptSerializer().Deserialize<Recipient[]>(blocksJson) ?? new Recipient[0];
  }
  void TrackDataFrame(object sender, CoreWebView2FrameCreatedEventArgs args) {
    var frame = args.Frame;
    frame.NavigationStarting += delegate(object s, CoreWebView2NavigationStartingEventArgs e) {
      frames[frame] = e.Uri;
    };
    frame.Destroyed += delegate {
      frames.Remove(frame);
    };
    frame.DOMContentLoaded += async delegate {
      string url;
      if (!frames.TryGetValue(frame, out url))
        return;
      try {
        foreach (var pair in data.ToArray())
          if (DataPermissions.Restricted(pair.Key))
            await DeliverFrame(frame, url, pair.Key, pair.Value);
      } catch (Exception ex) {
        Write("FRAME DATA " + ex.Message);
      }
    };
  }
  Task DeliverFrame(CoreWebView2Frame frame, string url, string channel, string json) {
    if (!recipients.Any(r => r.src == url && r.data != null &&
                             r.data.Contains(channel, StringComparer.OrdinalIgnoreCase)))
      return Task.FromResult(false);
    var serialize = new JavaScriptSerializer();
    return frame.ExecuteScriptAsync("location.href===" + serialize.Serialize(url) +
                                    " && window.__awallPrivate && window.__awallPrivate(" +
                                    serialize.Serialize(channel) + "," + json + ")");
  }
  async Task DeliverData(string channel, string json) {
    if (!DataPermissions.Restricted(channel)) {
      await View.CoreWebView2.ExecuteScriptAsync(DataScript(channel, json));
      return;
    }
    // Private block values never pass through the surrounding wallpaper's JavaScript context.
    foreach (var pair in frames.ToArray())
      await DeliverFrame(pair.Key, pair.Value, channel, json);
    if (WebAllows != null && WebAllows(item, channel)) {
      string url = "https://" + MediaHost + "/" + Uri.EscapeDataString(System.IO.Path.GetFileName(item.File));
      await View.CoreWebView2.ExecuteScriptAsync(
          "location.href===" + new JavaScriptSerializer().Serialize(url) +
          " && window.dispatchEvent(new CustomEvent('awall:data',{detail:{channel:" +
          new JavaScriptSerializer().Serialize(channel) + ",value:" + json + "}}))");
    }
  }
}
}
