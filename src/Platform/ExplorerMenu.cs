using Microsoft.Win32;

namespace AWall {
// One-time cleanup for the old "编辑桌面（AWall）" Explorer desktop context-menu entry.
internal static class ExplorerMenu {
 const string Key=@"Software\Classes\DesktopBackground\Shell\AWall.EditDesktop";
 public static void Cleanup(){try{Registry.CurrentUser.DeleteSubKeyTree(Key,false);}catch{}}
}
}
