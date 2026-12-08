# AWall 架构

AWall 是 Windows 轻量动态桌面壁纸工具，聚焦壁纸播放与管理（MP4、PKG 场景、HTML、静态图片、多屏与轮播、静态锁屏快照、闲置动态壁纸锁屏遮罩、手动显隐桌面图标与命令行控制）。桌面美化（分区、装饰块、编辑桌面、揭开、收纳、桌面场景、数据频道、双击隐藏图标）已按用户决定精简移除，历史记录见 [桌面美化任务](tasks/desktop.md)。

## 1. 能静则静：三档呈现

开销主要来自“画面怎么渲染”，宿主按内容变化频率选择最便宜的呈现方式（`PresentPolicy.Choose`，定义在 `Features/Wallpaper/WebPresent.cs`）：

| 素材 | 呈现方式 `PresentRoute` | 空闲开销 |
|---|---|---|
| 图片（`library/wallpapers/image/`，jpg / jpeg / png / bmp） | `SystemWallpaper`：通过 `IDesktopWallpaper` 设成 Windows 系统壁纸，AWall 不参与渲染 | ≈ 0 |
| HTML，`<head>` 写 `<meta name="awall-present" content="interval=300">` 或 `content="static"` | `SnapshotToSystemWallpaper`：离屏渲染 PNG 设为系统壁纸并释放渲染器（最短间隔 60 秒） | 仅更新时 |
| 其他 HTML、MP4、PKG | `LiveWindow`：WorkerW 下的纯 Win32 桌面窗口 + 暂停 / 遮挡挂起 / 降帧策略 | 持续占用 |

规则：
- **每块屏单独选档**：实时屏走播放器流程，静态 / 快照屏由 Windows 绘制；切换时统一盖上纯 Win32 分层过渡遮罩（`TransitionCover`），全部就绪后淡出，任一屏失败则整体回滚。
- **快照**：离屏播放器按显示器像素大小渲染，截 PNG 存到 `%LOCALAPPDATA%\AWall\snapshots\`（每屏只保留当前一张），暂停、锁屏、全屏遮挡或锁屏遮罩显示时不刷新。
- **零常驻待命浏览器**：不再在后台预启动空闲 PKG Standby 浏览器进程树；空闲、静态图与原生 MP4 场景均保持 0 个 `msedgewebview2` 进程。
- **原生低开销渲染管线**：
  - **主进程瘦身**：启用 Per-Monitor V2 DPI 感知，管理界面 WPF 采用 `RenderMode.SoftwareOnly`，避免在主进程加载 150–350 MB 独立显卡 D3D9 驱动堆；隐藏到托盘后释放预览图与缩略图缓存并修剪工作集。
  - **纯 Win32 宿主**：`Player`（`NativeHostWindow`）、`TransitionCover` 与 `IdleOverlay` 均采用纯 Win32 窗口（物理像素精确布局，无 WPF 全屏 MIL 渲染目标与 DPI 过分配）。
  - **MP4 默认原生硬解**：`MfVideoPlayer` 通过 Windows 原生 Media Foundation (`IMFMediaEngine`) + 共享 `ID3D11Device` / DXGI SwapChain 直接硬解呈递（0 额外进程、0 外部体积），遇缺少系统解码器的编码自动回退 WebView2，全部 MP4 停止后延迟回收 D3D11 设备。
  - **WebView2 共享环境 + PKG 按需流式读取**：多屏与切换共享单一精简 `CoreWebView2Environment`（共用 Browser / GPU / Network 进程）。环境按槽位独立计引用（`ScenePlayer.EnvSlot`）：在已有 WebView 存活的环境里新建控制器会间歇性返回 `0x8007139F`（ERROR_INVALID_STATE，根因未明），此时作废该环境，在另一个 `WebView2\shared-N` 目录新建环境重试一次；作废的环境在最后一个播放器释放后回收。共享环境启用 `MemoryUsageTargetLevel.Low`、`IsMuted = true` 与遮挡后延迟 `TrySuspendAsync()`；PKG 通过 `PkgArchive` 头部索引按需流式读取（通过 `pkg.awall.local` 路由）并关闭整包 `SharedBuffer` / `sceneCache` 常驻，后处理档位由 `settings.ini` 的 `pkgQuality`（`high` 默认 / `medium` / `low` / `off`，对应 WebWallGL `postProcessing` 的 1.0 / 0.7 / 0.4 倍分辨率或关闭）决定，随 `load` / `swap` 消息传给场景页；2560×1600 下 6 个最大 PKG 平均私有内存 high 约 947MB、medium 约 713MB。

## 2. 桌面锁屏遮罩（`Features/Wallpaper/IdleOverlay.cs`）

- 电脑闲置达到设定时间（默认 5 分钟，可选 1 / 3 / 5 / 10 / 15 / 30 分钟，支持 `overlay.set minutes=1..1440`）后，在每块显示器上创建无边框置顶全屏遮罩窗口，用当前壁纸盖住整个屏幕。
- **默认关闭**，通过主界面开关、托盘菜单或 `overlay.set on=on|off` 控制，持久化在 `settings.ini`（`idleOverlay` / `idleOverlayMinutes`）。
- 静态图片 / 快照屏直接用 WPF `Image` 显示，动态壁纸先在屏外预加载首帧就绪后再置顶显示，避免黑屏闪烁。
- 遮罩显示期间，通过 `WallpaperService.SetOverlayActive(true)` 自动暂停底层桌面播放器并延后轮播，避免双份解码开销。
- 通过 `GetLastInputInfo` 监测键鼠闲置，动态拉长轮询间隔（活跃时最长每 15 秒仅做一次轻量查询），并在接近阈值时检查 XInput 手柄状态；达到阈值后再核对是否处于独占全屏（`SHQueryUserNotificationState`）、无边框全屏（`ForegroundCoversAnyScreen`）或播放视频保持屏幕常亮（`CallNtPowerInformation(SystemExecutionState)` 的 `ES_DISPLAY_REQUIRED`）——因此看视频（含窗口播放）和玩游戏均不弹出，纯音频播放仍可正常弹出。
- 遮罩弹出后，任意按键、鼠标点击、滚轮或 ≥ 8 像素的鼠标移动立即关闭遮罩并恢复底层壁纸；系统锁屏或显示器拓扑变化时自动关闭。

## 3. 桌面图标显隐（`Platform/DesktopIcons.cs`）

- 仅对资源管理器的 `SysListView32` 调用 `ShowWindow`，不接管图标绘制。
- 隐藏时写 `%LOCALAPPDATA%\AWall\icons-hidden.flag`；退出 AWall、Explorer 重启或异常退出后再次启动时都会恢复。
- 启动时还会执行旧版遗留清理：`Taskbar.RecoverAfterCrash()` 和 `ExplorerMenu.Cleanup()`。

## 4. 代码分层

```
App ──► UI ──► Features ──► Render / Platform ──► Core
         └───────────────► Core
```

依赖只能从左往右：上层可以用下层，下层不知道上层存在。

| 层 | 目录 | 负责 | 不允许 |
|---|---|---|---|
| App | `src/App` | 进程入口、单实例、路径、对外命令入口（`Program`、`AppPaths`、`CommandPipe`、`AWall.manifest`）；`src/Cli` 是单独编译的 `AWallCmd.exe` 入口 | 业务逻辑 |
| Core | `src/Core` | 纯数据与规则：素材模型与扫描（`Item`、`LibraryScanner`、`WeImport`）、设置（`AppSettings`）、布局模型（`SavedLayout`）、命令总线（`CommandBus`）、安全轮转日志（`AppLog`） | 引用 UI、Render、Platform；调用 Windows 窗口 API |
| Platform | `src/Platform` | Windows 相关能力：桌面宿主挂载（`DesktopHost`）、图标显隐（`DesktopIcons`）、Win32 声明（`Native`）、系统壁纸（`SystemWallpaper`）、开机启动（`Autostart`）、锁屏（`LockScreen` + `Set-LockImage.ps1`）、系统静态背景截图（`StartupBackdrop`）、旧版任务栏与右键菜单清理（`Taskbar`、`ExplorerMenu`） | 引用 UI |
| Render | `src/Render` | 产生像素：纯 Win32 宿主（`NativeHostWindow`）、原生硬解视频（`MfVideoPlayer`）、PKG 按需流式索引（`PkgArchive`）、WebView2 场景宿主（`ScenePlayer` + `scene/`）、mpv（`MpvPlayer`）、桌面播放窗口（`Player`）、纯 Win32 分层切换遮罩（`TransitionCover`）、CDN 缓存（`WebCdn`） | 引用 UI |
| Features | `src/Features/Wallpaper` | 壁纸播放控制器（`WallpaperService`：每屏计划、切换遮罩与回滚、PKG 同页切换、按屏暂停与遮挡挂起规则、电源/会话恢复、按需指针转发、轮播、静态/快照呈现、布局保存）、闲置锁屏遮罩（`IdleOverlay`）、HTML 参数与呈现声明（`WebProperties`、`WebPresent`） | 引用 UI |
| UI | `src/UI` | 展示和转发：主窗口（按关注点拆成 partial）、托盘、主题、参数窗口、导入窗口 | 自己实现业务规则；绕过命令表 |
| Diagnostics | `src/Diagnostics` | 自检和性能测量（`PerfProbe`、`MainWindow.SelfTest`） | 被正式功能依赖 |

### 规则

- **命令优先**：新功能先在命令表里注册（`UI/MainWindow/MainWindow.Commands.cs`），按钮和托盘只调用命令。
- **界面只订阅状态**：`WallpaperService` 与 `IdleOverlay` 不认识主窗口，通过事件通知界面更新。
- 编译器是 .NET Framework 4.x 自带的 C# 5：不能用字符串插值、`?.`、`nameof`、表达式体成员、`out var`。
- 只编译 `src/<层>/` 下的文件；`src/` 顶层的旧文件不参与编译。

## 5. 命令层

所有可见操作都是一个有名字的命令，参数是 `key=value`。处理函数在 UI 线程运行；每次执行都记入 `%LOCALAPPDATA%\AWall\commands.log`。

| 命令 | 参数 | 说明 |
|---|---|---|
| `app.show` / `app.exit` / `app.commands` | | 打开窗口 / 退出 / 列出全部命令 |
| `wallpaper.status` | | 每块显示器的壁纸、暂停与加载状态（含 `route`：`live` / `system-wallpaper` / `snapshot`） |
| `wallpaper.apply` | `file=<路径或标题> [display=all\|1..n]` | 设为动态壁纸（显示器按“应用到”从左到右编号） |
| `wallpaper.pause` / `resume` / `toggle-pause` | | 暂停 / 继续 |
| `wallpaper.next` | | 轮播到下一张 |
| `wallpaper.stop` | | 停止并清除恢复布局 |
| `wallpaper.lock-snapshot` | | 主显示器当前画面设为锁屏图片 |
| `wallpaper.snapshot` | `file=<图片> [display=1..n]` | 把显示器当前壁纸画面存成图片 |
| `library.scan` / `library.list` | | 重新扫描 / 列出素材 |
| `rotation.set` | `[on=on\|off] [minutes=5\|15\|30\|60\|180] [order=sequential\|random]` | 轮播设置 |
| `pkg.quality` | `[level=high\|medium\|low\|off]` | 查看或设置 PKG 画质（后处理分辨率）；正在播放 PKG 时立即重新加载 |
| `autostart.set` | `on=on\|off` | 开机自动启动 |
| `overlay.status` | | 查看桌面锁屏遮罩的开关、闲置时间和当前状态 |
| `overlay.set` | `[on=on\|off] [minutes=1..1440]` | 开启 / 关闭桌面锁屏遮罩，或设置闲置分钟数 |
| `overlay.show` | `[on=on\|off]` | 立即显示或关闭桌面锁屏遮罩（不带参数时切换） |
| `desktop.icons` | `[visible=on\|off]` | 手动显示 / 隐藏系统桌面图标，无参数时切换；托盘同名项也使用此命令 |
| `system-wallpaper.set` | `file=<图片> [display=all\|1..n]` | 静态档：任意位置的图片设为 Windows 系统壁纸，AWall 不参与渲染；其他屏不变 |

### 对外入口：命令管道与命令行

外部程序通过本地 named pipe 调用同一张命令表（`App/CommandPipe.cs`）：

- **管道**：`\\.\pipe\AWall.Cmd.S<会话号>`，只在拥有单实例互斥量的正式实例里开启（自检模式不开）。访问控制只允许当前用户，拒绝网络登录。
- **协议**：一次连接一个请求。客户端写一行 UTF-8 JSON `{"command":"wallpaper.apply","args":{"file":"...","display":"2"}}`，服务端回一行 `{"ok":true,"message":"...","data":...}`。请求最长 65536 字符；参数值一律转成字符串。
- **执行**：管道线程收到请求后用 `Dispatcher.Invoke` 切到 UI 线程执行命令并序列化结果，最长等 30 秒，超时回“AWall 正忙”。
- **命令行**：`CommandLine.Run` 是唯一的命令行实现，有两个入口：控制台程序 `AWallCmd.exe`（`src/Cli/`）和 `AWall.exe --cmd`。
