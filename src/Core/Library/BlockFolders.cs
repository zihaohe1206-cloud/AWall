using System;
using System.IO;

namespace AWall {
// Where block packages live (docs/ARCHITECTURE.md §3). Built-in blocks ship next to AWall.exe (bin\blocks,
// copied from src\Render\blocks by build.ps1); user / AI-made blocks go to library\blocks. Pages see them
// under two virtual hosts so the wallpaper page can embed them as iframes.
public static class BlockFolders {
 public const string BuiltInHost="blocks.awall.local",UserHost="userblocks.awall.local";
 public static string BuiltIn {get {return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"blocks");}}
 public static string User {get {return Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","library","blocks"));}}
}
}
