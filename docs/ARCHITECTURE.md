# AWall 架构

AWall 是给 Windows 桌面套上的一层：壁纸和桌面美化是两条产品线，共用一套模型、一套命令和一个常驻宿主。本文档只记录**已经实现或已拍板的**架构与约定；桌面美化中尚未实现的部分见 [桌面美化任务](tasks/desktop.md)。

## 1. 桌面模型：层、块和场景

| 概念 | 说明 | 代码 |
|---|---|---|
| 层 `DesktopLayer` | `Wallpaper`（最底层，Windows 所说的背景）、`BelowIcons`（图标下方的装饰，点击穿透到桌面）、`AboveIcons`（可交互的块，如分区、可点击的小组件） | `Features/Desktop/DesktopModel.cs` |
| 块 | 桌面上的一个东西：时钟、分区、数据生成图……每个块是一个**内容包** | `BlockManifest` |
| 场景 `DesktopScene` | 一整套桌面状态（每块屏的壁纸 + 放了哪些块、放在哪），用户在工作 / 游戏 / 夜间之间切换；可按时间、前台程序或命令切换 | `DesktopScene` / `SceneService` |

现有的 MP4 / PKG / HTML 壁纸就是 `Wallpaper` 层的实时内容；AI 生成的 HTML 壁纸已经是内容包的雏形。

已实现：数据模型和清单校验（`Features/Desktop/DesktopModel.cs`）、`AboveIcons` 层的挂载和图标显隐、分区、装饰块（`belowIcons` 层，画进壁纸）、编辑桌面、本机数据频道、场景和揭开分区。桌面美化的产品形态、交互和路线图见 [桌面美化任务](tasks/desktop.md)；实现并经用户验收后再写回本文档。

### AboveIcons 层与图标显隐

- **挂载**：`DesktopHost.AttachAboveIcons(hwnd, 屏幕像素矩形)` 把窗口设成 `SHELLDLL_DefView` 的子窗口，放在图标列表 `SysListView32` 之上，在所有应用窗口之下。它和壁纸复用同一套 WorkerW / DefView 查找与健康检查；Explorer 重启后 `DesktopHost.IsAboveIcons` 变为 false，需要重新挂载。块窗口是 `Features/Desktop/BlockWindow`，内容可以是原生 WPF 或 WebView2，自带 `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`，不抢焦点，也不进 Alt+Tab。
- **揭开**：`DesktopHost.Reveal` 让窗口脱离 DefView，成为置顶的弹出窗口；`BlockWindow.Unreveal` 再把它挂回去。实测带 WebView2 的块换父约 10 ms，没有闪烁帧，页面一直在渲染，可以反复揭开、收回。
- **透明**：DefView 的子窗口里，WebView2 页面做不了透明背景。`DefaultBackgroundColor=Transparent` 时透明处显示黑色；子窗口设 `WS_EX_LAYERED` 颜色键时，`SetLayeredWindowAttributes` 返回错误 87。所以 `AboveIcons` 的网页块是不透明的矩形。
- **图标显隐**：`Platform/DesktopIcons` 只对资源管理器的图标窗口调用 `ShowWindow`，不自己画图标。隐藏时写 `%LOCALAPPDATA%\AWall\icons-hidden.flag`，以下几种情况都会恢复图标：
  - 退出 AWall；
  - Explorer 重启：新的 Explorer 会自己显示图标，AWall 只清掉标记；
  - 异常退出后再次启动：看到标记就恢复。

  `Restore` 只撤销 AWall 自己做的隐藏：如果用户在资源管理器里关掉了“显示桌面图标”，AWall 不会把图标打开。
- **自检**：`--test-desktop` 覆盖以上各项，结果写入 `desktop-test.json`。有全屏程序时不切换“显示桌面”，屏幕取色项会跳过；块的像素改用 `PrintWindow(PW_RENDERFULLCONTENT)` 抓取桌面顶层窗口来读，桌面被挡住时也能读到。

### 分区（Fences）

- **实现位置**：模型、存盘和规则在 `Features/Desktop/FenceModel.cs`（`FenceConfig`、`FenceRule`、`FenceStore.Classify`）。控制器是 `FenceService`。每个分区是一个原生 WPF 块 `FenceView`，由 `BlockWindow` 挂在 `AboveIcons` 层，不用 WebView。和 Shell 打交道的部分在 `Platform/ShellItems`：列出桌面项、取 Explorer 的显示名和图标（`IShellItemImageFactory`，保留透明通道）、打开、`SHFileOperation` 文件操作（可撤销）、系统右键菜单（`IContextMenu3`）。
- **四种分区**：
  - `rule`：按扩展名、名称关键词、创建天数匹配，有内置预设；
  - `free`：显示用户拖进来的桌面项，保存的是路径和顺序；
  - `folder`：任意文件夹的实时镜像；
  - `other`：显示没被归入任何分区的桌面项。
- **归类顺序**：自由分区先认领自己的项目，再按规则分区的顺序匹配，剩下的全部进“其他”。系统虚拟图标（回收站、此电脑等，按“桌面图标设置”读取）不参与规则匹配。
- **只是视图**：除了用户主动拖放到桌面或文件夹分区，不移动任何文件。桌面上的文件被改名时，自由分区会跟着更新路径。
- **桌面接管**：有规则或自由分区时，隐藏系统图标，并显示“其他”分区；最后一个规则 / 自由分区删除后，恢复图标并移除“其他”。图标恢复沿用上面 `DesktopIcons` 的规则。
- **恢复**：每 2 秒做一次健康检查，两种情况都会处理：
  - 窗口还在但父窗口不对：重新挂载；
  - Explorer 重启后系统销毁了子窗口：用同一份内容重建窗口再挂载。

  重新挂载后，如果正处于接管状态，再隐藏一次系统图标。
- **外观**：子窗口不能透明，所以分区是不透明的深色卡片，圆角用 `SetWindowRgn` 实现。
- **按壁纸取色**（`Features/Desktop/WallpaperPalette`）：
  - 取色用的图片是每块屏当前显示的画面，依次尝试：静态 / 快照档的图片、动态播放器截一帧、素材预览图、Windows 系统壁纸（`WallpaperService.ThemeImageAsync`）。
  - 把图片缩到 64×36，求平均色；再按色相分成 24 组，按饱和度 × 亮度加权，取权重最大的一组作为强调色。
  - 卡片底色、边框、悬停色用平均色的色相，饱和度不超过 0.32，亮度固定在 0.13–0.24，所以壁纸再亮，卡片也保持深色，文字照样看得清。选中色和拖放提示用强调色。
  - 何时取色：壁纸切换完成后 0.9 秒（新画面已经出来），或者某块屏上出现分区但还没有配色时。每个分区有自己的一套画刷，换色时用 `ColorAnimation` 在 0.7 秒内渐变。
  - 同一块屏上的所有分区共用一套配色。
- **干净桌面**（`SetClean`）：隐藏所有分区；如果当时系统图标还显示着，也一并隐藏。再切换一次就恢复，健康检查和刷新都不会把分区重新显示出来。Explorer 重启时退出干净桌面。
- **双击**（`Platform/DesktopDoubleClick`）：
  - `WH_MOUSE_LL` 钩子装在独立线程上，那个线程有自己的消息循环，AWall 界面卡住也不会拖慢鼠标。回调里只做计时（`DoubleClickDetector`，用系统的双击时间和范围）。
  - 判断两次点击是否落在空白桌面，放到线程池里做（`DesktopHit`）：命中 Explorer 的 DefView / WorkerW / Progman，或者 AWall 自己的壁纸窗口，就算空白；命中 `SysListView32` 时再用 UI Automation 看是不是图标（`ListItem`），不往 Explorer 进程里写内存。点在分区或其他程序上，都不算空白。
  - 设置项 `doubleClickHide` 存在 `fences.json`，默认开启；关掉时钩子也会卸载。
- **开销**：只开分区时没有额外进程，自检测得 CPU 0.2–0.5%（3 秒采样）。文件变化由 `FileSystemWatcher` 通知，延迟 350 ms 合并后刷新。
- **存盘**：`%LOCALAPPDATA%\AWall\fences.json`，坐标是相对所在显示器左上角的像素。显示器不在时分区隐藏，配置保留。

## 2. 能静则静：三档呈现

开销主要来自“画面怎么渲染”，而不是窗口挂在哪一层。所以宿主按内容的变化频率选择最便宜的呈现方式（`PresentPolicy.Choose`）：

| 内容 `PresentMode` | 呈现方式 `PresentRoute` | 空闲开销 |
|---|---|---|
| `Static` 静态图片 | `SystemWallpaper`：通过官方 `IDesktopWallpaper` 接口设成 Windows 系统壁纸，由资源管理器 / DWM 绘制，AWall 不参与渲染 | ≈ 0 |
| `Interval` 几分钟变一次（数据生成图、天气、日历） | `SnapshotToSystemWallpaper`：每次更新时离屏渲染成 PNG → 设成系统壁纸 → 立刻释放渲染器 | 只在更新那一下 |
| `Realtime` 视频 / shader / 动画网页 | `LiveWindow`：WorkerW 下的桌面窗口 + 暂停 / 降帧策略（现有播放器） | 持续占用 |

壁纸已接通三档（`WallpaperService.RouteOf`，实现在 `Features/Wallpaper/WallpaperService.Static.cs`）：

| 素材 | 呈现档 | 说明 |
|---|---|---|
| 图片（`library/wallpapers/image/`，jpg / jpeg / png / bmp） | `SystemWallpaper` | 文件本身交给 Windows |
| HTML，`<head>` 里写 `<meta name="awall-present" content="interval=300">` | `SnapshotToSystemWallpaper` | 每 N 秒（≥ 60）离屏渲染一次 |
| HTML，`content="static"` | `SnapshotToSystemWallpaper` | 只渲染一次 |
| 其他 HTML、MP4、PKG | `LiveWindow` | 现有播放器 |

规则：

- 只有 `Wallpaper` 层、非交互的块才走系统壁纸；`BelowIcons` / `AboveIcons` 的块总是 `LiveWindow`。
- 设置系统壁纸会写文件、可能带淡入动画，所以快照档最短间隔是 **60 秒**（`PresentPolicy.MinSnapshotSeconds`），更快的更新自动降为实时档。
- **每块屏单独选档**：切换计划里，实时档的屏走原来的播放器流程；静态 / 快照档的屏没有播放器。这些屏同样先盖上旧画面，等图片准备好、所有新播放器就绪后，统一提交：先把图片设成该屏的系统壁纸，关掉该屏的旧播放器，再和实时屏一起淡出遮罩。任何一屏失败都整体回滚，系统壁纸只在提交时才改。
- **快照**：用一个从不挂到桌面的离屏播放器，按显示器的实际像素大小渲染。首帧到达后等 1 秒让开场动画稳定，截 PNG 存到 `%LOCALAPPDATA%\AWall\snapshots\`（每屏只保留当前一张），然后立刻关闭播放器。暂停、锁屏或桌面被窗口盖满时不刷新。快照在页面没有预览图时兼作素材库预览（同名 `.png`）。
- 所有屏都是静态档时，不预启动 PKG 待命播放器（AWall 不留任何浏览器进程），下一次切到 PKG 时冷启动。
- `system-wallpaper.set` 走同一条切换流程，可以只设一块屏，其他屏的动态壁纸不受影响。停止壁纸后系统壁纸保持最后一张。
- 系统壁纸的实现在 `Platform/SystemWallpaper.cs`（按显示器边界匹配 `Forms.Screen`）。过渡遮罩里的“旧画面”优先读该屏自己的系统壁纸（`StartupBackdrop`）。

## 3. 内容包格式（`awall.json`，草案）

一个块就是一个文件夹，里面放 `awall.json` 和入口文件。人写、从别处导入、AI 生成都用同一个格式。

```json
{
  "id": "clock",
  "name": "时钟",
  "version": "1.0",
  "kind": "web",
  "entry": "index.html",
  "layer": "belowIcons",
  "present": "realtime",
  "fps": 1,
  "interval": 300,
  "size": { "width": 320, "height": 160 },
  "anchor": "top-right",
  "data": ["time"],
  "interactive": false
}
```

| 字段 | 取值 | 说明 |
|---|---|---|
| `id` | 文件名安全的字符串 | 必填，唯一 |
| `kind` | `web` / `image` / `native` | `native` 是 AWall 内置的原生块（时钟、文字、系统状态），不需要 entry |
| `entry` | 包内相对路径 | 不能跳出包文件夹；`web` 默认为 `index.html` |
| `layer` | `wallpaper` / `belowIcons` / `aboveIcons` | 默认 `belowIcons` |
| `present` | `static` / `interval` / `realtime` | 决定呈现档位；`image` 不能是 `realtime` |
| `fps` | 1–60 | 实时档的帧率上限，由宿主统一调度（时钟 1 就够） |
| `interval` | 秒 | 快照档的更新间隔 |
| `size` / `anchor` | 像素 / 九宫格位置 | 默认放置方式，用户可以在编辑模式里拖动 |
| `data` | 数据源名列表 | 由宿主拉取后推送；**块自己不发网络请求** |
| `interactive` | bool | 需要点击的块必须放在 `aboveIcons` 层 |

校验逻辑在 `BlockManifest.Load` / `Validate`。

### 装饰块（已实现：`belowIcons` 层的 `web` / `image` 块）

- **块库**（`Features/Desktop/BlockService`）：
  - 内置块在 `bin\blocks`，由 `src\Render\blocks` 复制过去，目前有 `clock` 大时钟、`date` 日期卡、`calendar` 月历；用户块在 `library\blocks`，路径定义在 `Core/Library/BlockFolders`。
  - 用户块和内置块同 id 时，用户块优先。
  - 只接受 `layer: belowIcons`、`kind: web | image` 的块；`aboveIcons` 和 `native` 块尚未接入，扫描时会列入 `LibraryErrors`。
- **放置**：保存在 `%LOCALAPPDATA%\AWall\blocks.json`，记录块 id、显示器和相对该显示器左上角的像素坐标。默认大小取清单里的 `size`（CSS 像素）乘以缩放比例，位置按 `anchor` 放在工作区内。
- **怎么画出来**：子窗口不能透明（见 1 节），所以装饰块不是窗口，而是画在每块屏的壁纸里：
  - **实时档**：`ScenePlayer` 把两个虚拟主机 `blocks.awall.local` / `userblocks.awall.local` 映射到块目录，并在每个壁纸页面（视频页、PKG 页、HTML 壁纸）创建文档时注入 `scene/blocks-overlay.js`。这个脚本只在顶层页面生效，在页面最上层放一个 `position:fixed`、`pointer-events:none` 的容器。
    - 每个块是一个 `sandbox="allow-scripts"` 的透明 iframe，`image` 块用 `<img>`。
    - 主程序用 `window.__awallBlocks(list)` 下发位置（显示器像素，脚本里按 `devicePixelRatio` 换算）。每次页面导航完成都会重新下发。
    - 壁纸暂停时，用 `postMessage({awall:"pause"})` 通知块。
    - 新建的播放器通过 `Player.BlocksFor` 拿到这块屏的块；移动或增删块时，`WallpaperService.PushBlocks` 更新已有页面。
  - **静态档**（图片）：有装饰块的屏，用一个临时页面（`compose\compose-<屏>.html`，背景是图片的副本）加上这些块离屏渲染，再交给 Windows（`RenderComposite`）。
  - **快照档**（网页）：快照页本身就带着块。截图前会等所有块加载完（`BlocksReady`，最多 4 秒）。
  - **静态屏的刷新**：块里有 `realtime` 内容时每 60 秒重绘，对齐到整分后 1 秒；`interval` 块按它的间隔（最少 60 秒）；`static` 块只画一次。
- **限制**：
  - 块页面运行在沙箱里，不能联网，CDN 库也不行。本机数据通过下面的“数据频道”拿到。
  - mpv 后端没有页面，不显示装饰块，状态栏会提示。
  - 块的可调参数（`awall-properties`）还没接入。

### 本机数据频道

- **主程序**：`Features/Desktop/DataHub`，每个频道一个 `DataSource`。值变了才推，同一个 JSON 发给所有订阅者。
  - `time`：`{zone, name, offset}`。页面自己算时间，这个频道只在时区或系统时间改变时推送。
  - `theme`：按显示器分别取色，`{average, accent, selected, back, line, text, muted, dark, luminance}`，和分区用的是同一套配色（`WallpaperPalette`）。
    - 壁纸变了（每屏的壁纸文件不同了）才重新取色，时间在切换完成约 0.9 秒后；
    - 取色的显示器 = 有分区的显示器 + 有块或壁纸订阅了 `theme` 的显示器；
    - 图片壁纸用原图取色，不用合成了块的那张。
  - `idle`：`{idle 秒数, locked, away}`。有订阅时每秒读一次 `GetLastInputInfo`，离开满 300 秒算 `away`。
  - `sys`（含 `sys.*` 声明）共享 CPU、GPU、内存、电池百分比、磁盘字节速率和网络上下行字节速率。不可用的计数器为 `null`。
  - `folder:<绝对路径>` 按目录注册监听器，变化合并后推送最近修改的 24 个项目（名称、修改时间、是否目录）。块可以用 `folder:$selected` 绑定放置时选择的目录。
  - `media` 读取 WinRT 当前媒体会话的曲名、艺人、封面、进度和播放状态。`audio` 用 WASAPI 读取默认输出端的回环样本，页面只接收 24 个频段的幅值。
- 每个块包目录和每个 HTML 壁纸文件分别授权，文件夹按规范化绝对路径授权。授权保存在 `data-permissions.json`。撤销会更新现有块和采集需求。场景文件不携带授权。
- **谁订阅**：块在 `awall.json` 的 `data` 里声明；HTML 壁纸用 `<meta name="awall-data" content="theme, idle">` 声明（`WebPresent` 解析）。`sys.cpu` 这样的名字归到 `sys` 频道。
- **按需采集**：`WallpaperService.Tick`（每 2 秒）把未暂停、已就绪的实时播放器订阅的频道交给 `DataHub.SetDemand`，没人订阅的频道停止采集。壁纸暂停、被全屏窗口盖住、锁屏时，所有频道都停。
- **怎么送进页面**：
  - 对公开频道，主程序调用页面里的 `window.__awallData(频道, 值)`，`blocks-overlay.js` 记下最新值，再用 `postMessage({awallData:{channel, value}})` 发给声明了这个频道的块 iframe。块加载完成时，会补发一次已有的值。
  - 受限频道只投递到匹配入口 URL 且已经授权的块框架，或单独授权的壁纸入口。块的数据不经过壁纸的事件或缓存。
  - `ScenePlayer` 保存每个频道的最新值，页面每次导航完成后先重发数据，再下发块。新建的播放器通过 `Player.DataFor` 带上当前值。
  - 块里的 `window.awall` 由同一个脚本注入：在块的 iframe 里运行时，它提供 `awall.on(频道, 回调)`、`awall.data`、`awall.paused`。订阅时已经有值的话，回调会立刻执行一次。
  - HTML 壁纸用 `web-shim.js` 里同名的 `awall.on`，值来自 `awall:data` 事件。
- **静态屏**：图片和快照屏合成时，读一次当前值。`theme`、`time` 这类“变了才推”的频道变化时，会触发这块屏重新合成一次；`idle` 这类连续变化的频道只在下次定时刷新时更新。
- 内置的 `date` / `calendar` 块订阅了 `theme`：卡片底色、边框和强调色跟着壁纸变。

### 桌面场景

`SceneService` 将桌面写入 `%LOCALAPPDATA%\AWall\scenes\<名称>.json`，保存按设备名映射的壁纸、装饰块、分区的布局与启停、暂停状态和轮播列表。轮播沿用当前场景的列表。切换前写入恢复文件，切换失败或进程中断后用它还原原桌面。场景只修改视图和配置。

`scene-settings.json` 保存当前场景、时间和前台应用规则，以及待机场景和离开前的桌面。待机优先，回来时恢复之前的布局。前台程序匹配优先于时间规则，时间规则按当地时间循环，跨午夜延续前一条规则。

### 编辑桌面（`Features/Desktop/DesktopEditor`）

- **入口**：
  - `desktop.edit` 命令，以及托盘“编辑桌面”；
  - 桌面右键菜单“编辑桌面（AWall）”（`Platform/ExplorerMenu`）。它写在 `HKCU\Software\Classes\DesktopBackground\Shell\AWall.EditDesktop` 下，命令是 `AWall.exe --edit-desktop`：AWall 已在运行时，通过命令管道让它进入编辑模式；没有运行时，就先启动再进入。设置项是 `fences.json` 里的 `explorerMenu`，默认开启，每次启动都会把注册表里的路径更新为当前的 `AWall.exe`。
- **进入**：先用 Shell 的 `MinimizeAll` 最小化所有窗口（退出时用 `UndoMinimizeALL` 恢复），再在每块屏放一个置顶的透明 WPF 窗口，铺上 40 DIP 的网格，并留一层很淡的底色：完全透明的像素会让点击穿透过去。
  - 有全屏程序时（`SHQueryUserNotificationState` 返回 2 / 3 / 4）拒绝进入：游戏和演示没法被最小化，编辑层会盖在它们上面。
- **框**：分区和装饰块都显示成可拖动的框，拖动时按 10 像素对齐，右下角可以改大小。
  - 分区的窗口跟着鼠标实时移动（`FenceService.Preview`），松开鼠标时存盘（`Moved`）。
  - 装饰块拖动时只更新实时档的页面，松开时存盘，静态屏这时才重新合成。
  - 分区或块有增删时，编辑层会重建。
- **工具栏**：添加装饰块、新建分区、删除所选、完成。键盘上 Delete 删除，Esc / Enter 完成。

## 4. 开销原则

1. **所有 HTML 块共用一个 WebView2 环境**，不要一个块一个 WebView，这一条对内存影响最大。`BelowIcons` 装饰块画进壁纸本身：实时壁纸作为叠加层注入页面，静态 / 快照档合成进图片（子窗口里的网页做不了透明，见 1 节）。
2. **简单的块用原生实现**，只有需要复杂动画的块才用 HTML。
3. **暂停策略统一放在宿主**：全屏程序、桌面被完全挡住、锁屏、用电池时，自动暂停或降帧。
4. **刷新频率在 manifest 里声明**，由宿主统一调度。
5. **数据源只拉一次再分发**给所有订阅它的块。
6. 每个块的 CPU / GPU / 内存都能在自检里单独看到（扩展现有的 `PerfProbe`）；AI 生成的包先过一遍性能检查再安装。

## 5. 代码分层

```
App ──► UI ──► Features ──► Render / Platform ──► Core
         └───────────────► Core
```

依赖只能从左往右：上层可以用下层，下层不知道上层存在。

| 层 | 目录 | 负责 | 不允许 |
|---|---|---|---|
| App | `src/App` | 进程入口、单实例、路径、对外命令入口（`Program`、`AppPaths`、`CommandPipe`、`AWall.manifest`）；`src/Cli` 是单独编译的 `AWallCmd.exe` 入口 | 业务逻辑 |
| Core | `src/Core` | 纯数据与规则：素材模型与扫描（`Item`、`LibraryScanner`、`WeImport`）、设置（`AppSettings`）、布局模型（`SavedLayout`）、命令总线（`CommandBus`） | 引用 UI、Render、Platform；调用 Windows 窗口 API |
| Platform | `src/Platform` | Windows 相关能力：桌面宿主挂载（`DesktopHost`，含 `AboveIcons` 挂载与揭开）、图标显隐（`DesktopIcons`）、Shell 项目与右键菜单（`ShellItems`）、双击空白桌面（`DesktopDoubleClick`）、Win32 声明（`Native`）、系统壁纸（`SystemWallpaper`）、开机启动（`Autostart`）、锁屏（`LockScreen` + `Set-LockImage.ps1`）、系统静态背景截图（`StartupBackdrop`） | 引用 UI |
| Render | `src/Render` | 产生像素：WebView2 场景宿主（`ScenePlayer` + `scene/`）、mpv（`MpvPlayer`）、桌面播放窗口（`Player`）、切换遮罩（`TransitionCover`）、CDN 缓存（`WebCdn`） | 引用 UI |
| Features | `src/Features` | 产品线：`Wallpaper`（播放控制器 `WallpaperService`：每屏计划、切换遮罩与回滚、PKG 同页切换、预热播放器、暂停规则、桌面恢复、轮播、布局保存；HTML 参数 `WebProperties`）、`Desktop`（层 / 块 / 场景模型、呈现策略、块窗口 `BlockWindow`、分区 `FenceService` / `FenceView` / `FenceModel` / `WallpaperPalette`、数据频道 `DataHub`、收纳 `ShelfService` / `ShelfModel`） | 引用 UI |
| UI | `src/UI` | 展示和转发：主窗口（按关注点拆成 partial）、托盘、主题、参数窗口、导入窗口 | 自己实现业务规则；绕过命令表 |
| Diagnostics | `src/Diagnostics` | 自检和性能测量（`PerfProbe`、`MainWindow.SelfTest`、`MainWindow.DesktopTest`、`MainWindow.FenceTest`、`MainWindow.BlockTest`、`MainWindow.DataTest`、`MainWindow.ShelfTest`） | 被正式功能依赖 |

### 规则

- **命令优先**：新功能先在命令表里注册（`UI/MainWindow/MainWindow.Commands.cs`），按钮和托盘只调用命令。
- **一个文件一个关注点**；主窗口按 `Commands / Settings / Rotation / Tray / Library / Playback / Layout` 拆成 partial，其中 `Playback / Rotation / Layout` 只是转发到 `WallpaperService` 的薄层。
- **界面只订阅状态**：`WallpaperService` 不认识主窗口，通过事件（`Status`、`Changed`、`RotationChanged`、`DisplaysChanged`、`LibraryChanged`、`PreviewSaved`、`Restoring`）通知界面；素材库列表通过 `Library` 委托读取。
- **不接管资源管理器**：不自己画系统图标，默认不移动用户文件（分区只是视图），退出或崩溃后桌面必须能恢复原样。
- 编译器是 .NET Framework 4.x 自带的 C# 5：不能用字符串插值、`?.`、`nameof`、表达式体成员、`out var`。
- 源码文件用 UTF-8（带 BOM）。
- 只编译 `src/<层>/` 下的文件；`src/` 顶层的旧文件不参与编译（`tools/Finish-Restructure.ps1` 会把它们移进 `垃圾`）。

### 目前已知的例外（下一步要还的债）

- `Item` 为了缩略图引用了 WPF 的 `BitmapImage`；缩略图加载应移到 UI。
- `ScenePlayer`、`MpvPlayer`、`WebCdn`、`DesktopHost`、`WebProperties` 仍各自计算 `%LOCALAPPDATA%\AWall` 或 `library` 路径，应改用 `AppPaths`。
- 目前所有类型都在 `AWall` 命名空间里；分层靠目录和上面的规则保证，以后可以按层加子命名空间。

## 6. 命令层

所有可见操作都是一个有名字的命令，参数是 `key=value`。处理函数在 UI 线程运行；每次执行都记入 `%LOCALAPPDATA%\AWall\commands.log`。

| 命令 | 参数 | 说明 |
|---|---|---|
| `app.show` / `app.exit` / `app.commands` | | 打开窗口 / 退出 / 列出全部命令 |
| `wallpaper.status` | | 每块显示器的壁纸、暂停与加载状态 |
| `wallpaper.apply` | `file=<路径或标题> [display=all\|1..n]` | 设为动态壁纸（显示器按“应用到”从左到右编号） |
| `wallpaper.pause` / `resume` / `toggle-pause` | | 暂停 / 继续 |
| `wallpaper.next` | | 轮播到下一张 |
| `wallpaper.stop` | | 停止并清除恢复布局 |
| `wallpaper.lock-snapshot` | | 主显示器当前画面设为锁屏图片 |
| `library.scan` / `library.list` | | 重新扫描 / 列出素材 |
| `rotation.set` | `[on=on\|off] [minutes=5\|15\|30\|60\|180] [order=sequential\|random]` | 轮播设置 |
| `autostart.set` | `on=on\|off` | 开机自动启动 |
| `system-wallpaper.set` | `file=<图片> [display=all\|1..n]` | 静态档：任意位置的图片设为 Windows 系统壁纸，AWall 不参与渲染；其他屏不变 |
| `desktop.icons` | `[visible=on\|off]` | 显示图标时切到 Windows 页，隐藏图标时切到 AWall 页，无参数时翻页；托盘同名项也使用此命令 |
| `fence.list` / `fence.refresh` | | 列出分区（含外观和收纳来源）/ 重新读取桌面 |
| `fence.add` | `kind=rule preset=<预设>`、`kind=rule title= [ext=] [keywords=] [days=]`、`kind=free [title=]`、`kind=folder folder= [title=]` 或 `kind=shelf category=apps\|media\|files [group=] [title=]`，都可加 `[display=1..n]` | 新建分区；预设见 `fence.add` 的用法说明 |
| `fence.remove` / `fence.set` | `id=`；`set` 可改 `title` `collapsed` `x` `y` `width` `height` | 删除（文件不动）/ 修改分区 |
| `fence.source` | `id= kind=rule\|free\|folder\|shelf [folder=] [category=] [group=] [preset=] [ext=] [keywords=] [days=]` | 更改卡片数据来源 |
| `fence.style` | `id= [color=#RRGGBB\|auto] [opacity=] [icon=32\|40\|56\|72] [layout=grid\|list] [title=on\|off]` | 更改卡片外观 |
| `fence.lock` | `on=on\|off` | 锁定 / 解锁布局 |
| `fence.theme` | | 按当前壁纸重新取色（分区和 `theme` 频道） |
| `scene.list` / `scene.save` / `scene.apply` | 保存或应用时传 `name=` | 列出状态与规则、保存当前桌面、切换场景 |
| `scene.rule` / `scene.idle` | 见 `AWallCmd help` | 设置时间、前台应用和离开规则 |
| `desktop.reveal` / `fence.visible` | `[hotkey=] [corner=]` / `id= on=on或off` | 揭开分区、设置快捷键或热角，以及启停一个分区 |
| `data.permissions` / `data.revoke` | 撤销时用 `owner=`，可选 `channel=` | 列出权限、按频道或包撤销 |
| `media.control` | `action=toggle或next或previous` | 请求当前系统媒体会话执行播放控制 |
| `data.list` | | 列出数据频道：是否在采集、推送次数、当前值（`theme` 按显示器列出） |
| `data.get` | `channel=<频道> [display=1..n]` | 读取一个频道的当前值 |
| `desktop.page` | `[page=awall\|windows]` | 切换桌面页，无参数时翻页，返回当前页、`taskbarHidden` 和 `iconsHidden` |
| `desktop.taskbar` | `[on=on\|off]` | 查看或设置 AWall 页是否隐藏任务栏，默认开启，Windows 页显示任务栏 |
| `desktop.clean` | `[on=on\|off]` | 兼容别名，`on` 切到 Windows 页，`off` 切到 AWall 页，无参数时翻页 |
| `desktop.double-click` | `on=on\|off` | 双击桌面空白处切换页面，默认开启 |
| `desktop.corner-flip` | `on=on\|off` | 四角长按拖动翻页，默认开启 |
| `block.list` / `block.reload` | | 列出块库和已放置的装饰块 / 重新扫描块库 |
| `block.add` | `block=<块 id> [display=1..n] [x= y=]` | 放置装饰块 |
| `block.remove` / `block.set` | `id=`；`set` 可改 `x` `y` `width` `height` | 移除 / 移动装饰块（像素，相对所在显示器） |
| `desktop.edit` | `[on=on\|off]` | 进入 / 退出编辑桌面；有全屏程序时失败 |
| `desktop.explorer-menu` | `on=on\|off` | 桌面右键菜单里的“编辑桌面（AWall）”，默认开启 |
| `shelf.list` / `shelf.search` / `shelf.refresh` | `list`：`[category=apps\|media\|files] [items=on]`；`search`：`q= [limit=]` | 收纳：列出类别和小标题分组、按名称搜索、重新读取 |
| `shelf.source.add` / `shelf.source.remove` | `category=media\|files folder= [title=]` / `category= id=` | 给媒体、文件添加或移除来源文件夹（软件只收桌面） |
| `shelf.section.add` / `set` / `remove` | `category= title=` / `category= id= title=` / `category= id=` | 小标题分区：新建、重命名、删除（项目回到来源，文件不动） |
| `shelf.item.add` / `shelf.item.remove` | `category= path= [section=]` / `category= path=` | 手动添加项目或放进分区 / 移出（不移动文件） |
| `shelf.dock.list` | | 列出固定项、已记录的路径和自动隐藏设置 |
| `shelf.dock.pin` | `path= [index=]` | 固定项目或调整已有固定项的位置，序号从 0 开始 |
| `shelf.dock.unpin` | `path=` | 取消固定项目 |
| `shelf.dock.move` | `path= index=` | 调整固定项目的位置，序号从 0 开始 |
| `shelf.dock.autohide` | `on=on\|off` | 更改程序坞自动隐藏设置 |
| `wallpaper.snapshot` | `file=<图片> [display=1..n]` | 把显示器当前画面（含装饰块）存成图片，方便脚本和 agent 查看效果 |

`wallpaper.status` 的每块显示器带 `route`：`live` / `system-wallpaper` / `snapshot`。

### 对外入口：命令管道与命令行

外部程序通过本地 named pipe 调用同一张命令表（`App/CommandPipe.cs`）：

- **管道**：`\\.\pipe\AWall.Cmd.S<会话号>`，只在拥有单实例互斥量的正式实例里开启（自检模式不开）。访问控制只允许当前用户，拒绝网络登录。
- **协议**：一次连接一个请求。客户端写一行 UTF-8 JSON `{"command":"wallpaper.apply","args":{"file":"...","display":"2"}}`，服务端回一行 `{"ok":true,"message":"...","data":...}`。请求最长 65536 字符；参数值一律转成字符串。
- **执行**：管道线程收到请求后用 `Dispatcher.Invoke` 切到 UI 线程执行命令并序列化结果，最长等 30 秒，超时回“AWall 正忙”。执行同样记入 `commands.log`；管道自身的错误记入 `command-pipe.log`。
- **命令行**：`CommandLine.Run` 是唯一的命令行实现，有两个入口：控制台程序 `AWallCmd.exe`（`src/Cli/`，由 `build.ps1` 单独编译，只带 `CommandPipe.cs`、`AppPaths.cs`、`CommandBus.cs`）和 `AWall.exe --cmd`（窗口程序，先附着调用方的控制台；PowerShell / cmd 不等待窗口程序，所以终端里用 `AWallCmd.exe`）。

MCP 桥接尚未实现，见[任务页](tasks/desktop.md)路线图第 8 步。
