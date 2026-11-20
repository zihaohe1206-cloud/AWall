using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace AWall {
internal static class DesktopJson {
  public static T Read<T>(string path) {
    return new JavaScriptSerializer().Deserialize<T>(File.ReadAllText(path));
  }
  public static void Write(string path, object value) {
    Directory.CreateDirectory(Path.GetDirectoryName(path));
    string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
    try {
      File.WriteAllText(temp, new JavaScriptSerializer().Serialize(value));
      if (File.Exists(path))
        File.Replace(temp, path, null);
      else
        File.Move(temp, path);
    } finally {
      if (File.Exists(temp))
        File.Delete(temp);
    }
  }
}

public sealed class DataPermissions {
  readonly string path;
  readonly Dictionary<string, List<string>> grants;
  public DataPermissions(string path) {
    this.path = path;
    grants = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
    if (File.Exists(path))
      foreach (var pair in DesktopJson.Read<Dictionary<string, List<string>>>(path))
        grants[pair.Key] = pair.Value ?? new List<string>();
  }
  public static string SourceOf(string declaration) {
    if (String.IsNullOrWhiteSpace(declaration)) return null;
    string name = declaration.Trim();
    if (name.IndexOf(':') >= 0) return name;
    int dot = name.IndexOf('.');
    return (dot < 0 ? name : name.Substring(0,dot)).ToLowerInvariant();
  }
  public static bool Restricted(string channel) {
    return channel == "sys" || channel == "audio" || channel == "media" ||
           channel.StartsWith("folder:", StringComparison.OrdinalIgnoreCase);
  }
  public static string Channel(string declaration, string selectedFolder) {
    string name = SourceOf(declaration);
    if (name == null || !name.StartsWith("folder:", StringComparison.OrdinalIgnoreCase))
      return name;
    string folder = name.Substring(7);
    if (folder == "$selected")
      folder = selectedFolder;
    if (String.IsNullOrWhiteSpace(folder) || !Path.IsPathRooted(folder))
      return null;
    try {
      string full = Path.GetFullPath(folder);
      if (full.Length > Path.GetPathRoot(full).Length)
        full = full.TrimEnd('\\');
      return "folder:" + full;
    } catch (ArgumentException) {
      return null;
    }
  }
  public bool Allows(string owner, string channel) {
    List<string> list;
    return channel != null && (!Restricted(channel) || (owner != null && grants.TryGetValue(owner, out list) &&
                                                        list.Contains(channel, StringComparer.OrdinalIgnoreCase)));
  }
  public string[] Owners {
    get { return grants.Keys.OrderBy(x => x).ToArray(); }
  }
  public void Grant(string owner, IEnumerable<string> channels) {
    List<string> old;
    grants.TryGetValue(owner, out old);
    var updated = new Dictionary<string, List<string>>(grants, StringComparer.OrdinalIgnoreCase);
    updated[owner] =
        (old ?? new List<string>()).Concat(channels).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    DesktopJson.Write(path, updated);
    grants[owner] = updated[owner];
  }
  public string[] Channels(string owner) {
    List<string> list;
    return grants.TryGetValue(owner, out list) ? list.ToArray() : new string[0];
  }
  public void Revoke(string owner, string channel = null) {
    var updated = new Dictionary<string, List<string>>(grants, StringComparer.OrdinalIgnoreCase);
    var remaining =
        Channels(owner)
            .Where(c => channel != null && !String.Equals(c, channel, StringComparison.OrdinalIgnoreCase))
            .ToList();
    if (remaining.Count == 0)
      updated.Remove(owner);
    else
      updated[owner] = remaining;
    DesktopJson.Write(path, updated);
    if (remaining.Count == 0)
      grants.Remove(owner);
    else
      grants[owner] = remaining;
  }
}
}
