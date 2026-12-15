## 2026-12-15 v2.0.3 官网更新清单
- 播放器优先从官网读取更新说明、下载地址、大小和 SHA-256，官网不可用时回退到 GitHub Releases。
- 发布正式版本后自动刷新官网清单与下载链接。应用内更新沿用原有的校验和回退流程。

## 2026-12-15 v2.0.2 更新兼容与恢复
- 从本版开始，应用支持由已校验的目标包接管升级，确认支持当前曲库后才退出。新旧客户端可分别发现后续正式版和过渡版。
- 本版曲库保持 11:4，后续结构变化仍需在目标包中实现并验证对应迁移。修复安装中断时的版本目录恢复，补充旧过渡包清理。
- 跳过无效播放位置与空路径，私人雷达补歌完成后允许再次请求。

## 2026-12-15 自动清理旧程序版本
- 新版成功启动后，仅保留当前程序和可回退的上一版，自动清理未被引用的更早版本。清理范围为安装目录中的程序版本。

## 2026-12-15 常驻歌词页收起按钮
- 展开歌词详情时，左上角收起按钮始终可见。

## 2026-12-15 重开后等待手动播放
- 启动时恢复歌曲、进度和队列，点击播放后从保存的位置继续。

## 2026-12-15 延续上次选中的播放列表
- 记住正在播放的歌单或私人雷达队列。重开后私人雷达沿用原有顺序，继续获取新推荐。首页和搜索的单曲播完后，登录网易云时接入私人雷达。

## 2026-12-15 恢复退出前的播放状态
- 启动时恢复上次歌曲、进度和队列。等待手动播放。支持未入库的在线歌曲，并保留队列顺序与当前条目。

## 2026-12-15 独立控制歌词页天气特效
- 封面与背景设置、歌词页设置中的雾化、雨滴、飘雪可独立开关，支持叠加在着色器、静态壁纸或默认背景上。

## 2026-12-15 缓存歌词页静态背景的绘制结果
- `ImageBackgroundRenderer.cs`、`NowPlayingCanvas.cs`：复用静态图片的裁剪、模糊与遮罩结果，图片、设置、窗口尺寸或渲染设备变化时更新缓存；保留歌词和天气特效的绘制节奏。

## 2026-12-14 调整音量快捷键步进
- `HotKeyService.cs`：应用内和全局音量快捷键在当前音量 20% 及以下时每次加减 3 个百分点，超过 20% 时每次加减 5 个百分点。

## 2026-12-05 修复酷狗老账号歌单同步失败
- `CatalogApi.cs`、`AccountApi.cs`：跳过缺少可播放 `hash`/标识的失效曲目与无云端标识的本地占位歌单，改用整页签名防死循环并移除 `beginIdx < expectedCount` 误判，避免真实账号歌单同步被中断。
- `KugouSourceService.cs`、`KugouSourceViewModel.cs`：恢复单歌单与多账号级异常隔离，单歌单拉取失败时保留旧数据并记录详细日志，不阻断其余歌单同步。

## 2026-12-05 修复酷狗歌单同步与播放音质上限
- 云歌单同步和本地收藏会读取完整曲目列表。分页异常时保留原有歌单，支持超过 500 首的云歌单和超过 300 首的收藏。
- 在线播放仅尝试所选音质及以下档位。

## 2026-12-05 接入酷狗音乐音源、首页多平台切换与全站多平台搜索
- `NekoPlayer.Sources.Kugou`：新增平台无关的酷狗音乐协议与 API 库，实现设备注册（`dfid`）、扫码登录、VIP/账号信息查询、自建与收藏歌单分页同步、歌曲与歌单搜索、明文音频流取址（支持无损/高品/标准音质优雅降级与可用性判定，严守不解密 DRM 红线）、KRC 原生歌词解压以及每日推荐/随心听/榜单发现接口。
- `KugouAccount.cs`、`KugouTrackInfo.cs`、`KugouAccountStore.cs`、`KugouPlaylistStore.cs`、`KugouLibraryService.cs`、`KugouSourceService.cs`、`LibraryDatabaseMigration.cs`（v10→v11）、`MusicDatabaseService.cs`、`RemotePlaybackService.cs`、`WebDavText.cs`、`PlaybackRoute.cs`、`PlaybackStatsService.cs`、`LrcService.cs`、`ToolUtils.cs`、`RecentPlaybackStore.cs`：完成酷狗多账号 DPAPI 加密会话持久化、独立于网易云的平台主账号机制、流媒体播放取址路由（区分 VIP 试听限制与音源不可用提示）、封面 CDN 缓存、原生歌词直查、临时酷狗曲目播放时长统计以及跨平台最近播放持久化与重启后取址恢复。
- `AddFolderPage.xaml`、`KugouSourcesControl.xaml(.cs)`、`KugouSourceViewModel.cs`、`KugouLoginDialog.xaml(.cs)`、`FolderViewModel.cs`、`FolderBrowserIndex.cs`、`FolderBrowserNode.cs`、`FolderBrowsePage.xaml(.cs)`、`MusicBrowsePage.xaml`、`Assets/KugouMusic.png`：来源页新增酷狗音乐账号管理区（支持手动刷新账号/VIP 资料），歌单库来源下拉框与目录树按平台账号根目录并存展示酷狗与网易云歌单并标注平台图标与各平台主账号徽标。
- `HomePage.xaml`、`HomeViewModel.cs`、`SaveSettings.cs`、`GeneralPreferencesState.cs`：首页采用方案 A，在右上角新增「网易云 / 酷狗」平台切换器（持久化记忆）并在账号胶囊头像右下角显示当前首页遵循平台的角标图标；轮播、每日推荐、随心听、推荐歌单与歌单搜索随当前平台切换，最近播放保持全平台与本地聚合。
- `GlobalMusicSearchPage.xaml`、`GlobalMusicSearchViewModel.cs`、`Resources.resw`（7 语言）：全站搜索改为并发检索本地与全部已登录在线平台，新增「全部 / 本地 / 网易云 / 酷狗」即时平台筛选条（附各平台命中计数及未登录平台提示）并在每条结果中以平台图标标注来源，同时为在线搜索结果提供快捷缓存按钮。
- `NeteaseCacheService.cs`、`NeteaseCacheMarkers.cs`、`NeteaseCacheQueueViewModel.cs`、`NeteaseCacheQueuePage.xaml`、`FolderBrowserIndex.cs`、`FolderViewModel.cs`、`FolderBrowsePage.xaml`、`MusicListRowControl.xaml`、`MainPage.xaml`、`PlayingDetailPage.xaml`：打通网易云与酷狗跨平台统一缓存（支持单曲、歌单批量缓存、全局搜索缓存及主底栏/播放详情页底栏快捷缓存按钮，自动内嵌原曲高清封面，缓存队列显示平台图标，全局缓存浮层提示覆盖全部页面）；歌单库仅保留单个「我的缓存」目录，内置「全部 / 网易云 / 酷狗」平台筛选并默认按缓存时间倒序排列，歌曲缩略图右下角附平台图标角标。
- `DspSettingsControl.xaml`、`DspSettingsViewModel.cs`、`SaveSettings.cs`、`GeneralPreferencesState.cs`、`NeteaseSourceService.cs`、`KugouSourceService.cs`、`Resources.resw`（7 语言）：设置页「音效」分区升级为「音质与音效」，新增「在线播放最高音质」配置项（最高可用 / Hi-Res / 无损 / 高音质 / 标准），网易云与酷狗在线播放按所选最高档位自动逐级降级至可用明文流，确保无会员或低权益账号也可正常播放。
- `LyricsOnlineSearch.cs`、`LyricsRefreshService.cs`、`LrcService.cs`、`KugouSourceService.cs`：新增酷狗原生 KRC 逐字歌词检索通道（酷狗在线与酷狗缓存曲目优先走精确 hash 匹配 KRC，其余曲目在网易云/QQ 逐字缺失时自动回退 KRC，且存量 LRC 自动升级逐字），并在歌词投影阶段保留 KRC 原始精确逐字起止时序，修复部分歌曲回落普通 LRC 导致整句按平均时长播放的问题。

## 2026-12-05 修正更新包大小显示
- 更新提示和下载进度统一按 MiB 显示，保留一位小数。

## 2026-12-05 首页轮播在不同窗口宽度下完整显示原图
- `HomePage.xaml`：轮播图片按原比例缩放并居中显示，容器比例不同时保留留白。

## 2026-12-05 保留焦点控件的键盘操作并修复小键盘快捷键漏触发
- `MainWindow.xaml.cs`：空格和回车优先交给焦点按钮、开关和选择控件。
- `HotKeyHelper.cs`：全局快捷键去重按实际注册的虚拟键比较，小键盘别名仍可在应用内触发。

## 2026-12-04 新增任务栏歌词整体水平平移调节与修复首页轮播图比例
- `TaskbarDesktopLyricsHost.cs`、`DesktopLyricsManager.cs`、`DesktopLyricsWindow.xaml.cs`：新增任务栏歌词水平平移偏移（`DesktopLyricsTaskbarHorizontalOffset`，单位 DIP，负值左移、正值右移、0 居中），仅整体平移任务栏歌词窗口 X 坐标并自动限位在任务栏边界内，保持宽度、字号、封面、频谱与对齐方式等其他属性不变；重置桌面歌词窗口时同步归零偏移。
- `LyricsPreferencesState.cs`、`PreferencesState.cs`、`AppSettings.cs`、`SaveSettings.cs`、`SettingsSnapshotFactory.cs`、`MusicDatabaseService.cs`、`SettingsCoordinator.cs`、`AppViewModel(.Settings).cs`、`LyricsSettingsControl.xaml`、`Resources.resw`（7 语言）：新增持久化设置项及任务栏歌词设置区的「水平偏移」滑块、数值框与「归中」按钮。
- `HomeViewModel.cs`、`HomePage.xaml(.cs)`：修复首页 Banner 轮播图复用 `HomeViewModel.Cover` 时被追加方形 `?param=400y400` 参数导致横幅被裁成 1:1 并严重放大截断的问题（改为保留原图 1080×420 比例并维持 HTTPS 升级），同时让轮播容器高度随窗口宽度按 `1080:420` 自适应并与右侧快捷入口等高对齐；首页右上角账号按钮登录后同步展示圆形用户头像与昵称（未登录或无头像时保留默认人像图标）。

## 2026-12-04 应用内与全局快捷键独立配置与开关
- `HotKeyState.cs`、`GeneralPreferencesState.cs`、`PreferencesState.cs`、`AppSettings.cs`、`SaveSettings.cs`、`SettingsSnapshotFactory.cs`、`MusicDatabaseService.cs`、`SettingsCoordinator.cs`、`AppViewModel.Settings.cs`：新增独立的应用内快捷键开关（`EnableInAppHotKey`，默认开启）与 16 项应用内快捷键配置（默认使用单键/轻量组合键，如 `Space`、`Ctrl + Left/Right/Up/Down`、`F11`、`Ctrl + +/-/0` 等），保留原有全局快捷键字段及存量用户设置不变。
- `HotKeyHelper.cs`、`HotKeyService.cs`、`MainWindow.xaml.cs`：统一 16 项快捷键动作分发，支持应用内全量快捷键响应并保护文本输入框/下拉框按键输入不被误截；修复全局热键检测的引用比较问题并新增应用内重复快捷键冲突提示，同时支持分别重置应用内/全局默认键位。
- `ShortcutTextBox.xaml(.cs)`、`ShortcutsSettingsControl.xaml`、`Resources.resw`（7 语言）：设置页拆分为「应用内快捷键」与「全局快捷键」两个独立分组，各保留总开关与恢复默认按钮；修复输入框仅按修饰键即写入无效组合及 ViewModel 回写不刷新显示的问题，未开启全局快捷键时点击检测给出明确提示。

## 2026-12-01 发布 v1.0.1：更新限流回退、任务栏穿透、封面与时长统计修复、外置字体与界面缩放快捷键
- `AppUpdateService.cs`：为 GitHub Releases API 检测加入 `ETag` 条件缓存（304 不消耗限额），并在匿名 IP 触发 403/429 频率受限时自动回退到网页版 `/releases/latest` 302 重定向探测最新版本，消除公开仓库仍报限流的问题。
- `TaskbarDesktopLyricsHost.cs`、`DesktopLyricsWindow.xaml(.cs)`、`DesktopLyricsManager.cs`、`DesktopLyricsMode.cs`、`BtnStyle.xaml`、`Resources.resw`（7 语言）：移除任务栏歌词悬停控制按钮与拖动交互，保留原有封面、歌曲信息、频谱与歌词样式，窗口常驻分层穿透（`WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE`），覆盖任务栏按钮时不再遮挡点击。
- `ToolUtils.cs`、`NeteaseCoverDownloader.cs`、`HomeViewModel.cs`：封面磁盘缓存改用临时文件原子写入与容错读取，修复并发下载/读取时的用户映射区占用冲突；网易云 `music.126.net` 封面统一升级为 HTTPS 并增加单次重试与合理缩略图尺寸。
- `SaveSettings.cs`：同步当前使用中的主题、三处中英文字体、常规与任务栏歌词字号/配色/动效、缓存格式与快捷键为新用户默认配置（不包含本机路径）。
- `PlaybackStatsService.cs`、`ListeningClock.cs`、`RecentPlaybackStore.cs`、`PlaybackProgressService.cs`、`PlaybackCoordinator(.Gapless).cs`、`RemotePlaybackService.cs`、`BassPlayerCommandService.cs`、`HomeViewModel.cs`、`PlaybackApi.cs`、`NeteaseClient.cs`、`RequestThrottle.cs`：接入音频引擎起播确认与单调时钟计时（扣除暂停/缓冲/跳转，按真实经过时间统计），修复私人雷达、首页推荐及搜索播放等临时网易云曲目缺失本地时长统计、最近播放与云端 `startplay`/`play` 分段上报的问题。
- `UserFontService.cs`、`AppPaths.cs`、`MusicDatabaseService.cs`、`SettingsActions.cs`、`AppViewModel.Settings.cs`、`GeneralSettingsControl.xaml`、`Resources.resw`（7 语言）：新增 `文档\NekoPlayer\Fonts\` 外置用户字体目录自动扫描识别（解析 TrueType/OpenType/TTC `name` 表并以当前用户级注册到 DirectWrite/WinUI，无需管理员权限），在设置页提供「导入字体」「打开目录」「刷新列表」入口，导入匹配默认推荐字体时自动应用并刷新全部字体下拉框。
- `MainWindow.xaml(.cs)`、`HotKeyHelper.cs`、`HotKeyService.cs`、`ShortcutTextBox.xaml.cs`、`ShortcutsSettingsControl.xaml`、`AppearancePreferencesState.cs`、`HotKeyState.cs`、`SaveSettings.cs`：新增程序界面整体比例缩放（80%–150%，步长 10% 并持久化记忆），新增默认快捷键 `Alt + +`（界面放大）、`Alt + -`（界面缩小）与 `Alt + 0`（重置缩放）并列入设置页快捷键列表（应用内与全局热键双支持，兼容主键盘与小键盘）。

## 2026-12-01 新增方案 A 极简风格桌面安装程序与升级/卸载向导
- `NekoPlayer.Installer`、`NekoPlayer.slnx`、`tools/Publish-Installer.ps1`：基于当前 `master` 分支构建独立单文件安装程序（深色曜石绿极简风格），支持自由选择/校验安装目录、剩余磁盘空间提示、桌面与开始菜单快捷方式、AGPL-3.0 协议弹窗、运行中进程提醒与按需管理员提权。
- 安装与覆盖升级完全复用 `NekoPlayer.Launcher` 版本目录结构（保留用户歌单/设置/缓存及旧版本回退指针），内置同风格图形化卸载向导（默认保留本地配置与缓存，并在删除快捷方式时发送准确的 `SHCNE_DELETE` / `SHCNE_UPDATEDIR` 通知避免桌面残留幽灵图标，支持在 Windows「已安装的应用」注册管理），并随发布脚本同步产出 `NekoPlayer-v<version>-win-x64-setup.exe`、`NekoPlayer-v<version>-win-x64.zip` 与 `SHA256SUMS.txt`。

## 2026-12-01 移除无再分发授权记录的图标字体
- 移除随包的 Untamed Fluent Icons 字体、未使用的 XAML 资源和字体打包规则。界面图标继续使用现有 WinUI 资源。

## 2026-12-01 便携版更新支持启动验证与失败回退
- 便携包使用固定启动器和独立版本目录。新版完成曲库与音频引擎初始化后切换当前版本指针，试启动失败时恢复启动旧版。
- 更新准备加入退出等待。取消下载或解压后等待文件写入结束，再释放更新服务和清理临时目录。
- 曲库版本不同的更新改为打开发布页。试启动禁止迁移现有曲库，旧版可继续读取原数据。新增发布打包脚本。
- 验证：隔离 Windows 启动器验证成功切换、候选程序未就绪、曲库版本不匹配和版本指针占用。

## 2026-11-30 发布前静态审查修复
- 私人雷达在队列尾部只有不可播或失败曲目时先请求新的推荐。
- 应用内更新校验 Windows x64 附件的来源、大小和 SHA-256。缺少校验元数据时打开 GitHub Release 页面，下载内容校验失败时停止安装。更新脚本等待主进程退出，并按完整路径识别同一安装的音频子进程。
- 移除简体中文资源中重复的艺术家分隔符标签。

## 2026-11-30 修复任务栏字号手调、在线音乐频谱及托盘与快捷方式图标刷新
- `DesktopLyricsStyle.cs`、`DesktopLyricsViewModel.cs`：将 `TaskbarAutoFontSize` 与 `TaskbarFontSize` 纳入 `DesktopLyricsStyle` 值比较字段，修复关闭「字号（自动适配）」后手动调整任务栏字号不会触发 `Style` 变更推送的问题。
- `DesktopLyricsWindow.xaml.cs`：解除任务栏频谱对 `IsRemote: false` 的限制，使未缓存的在线云音乐与 WebDAV 流媒体也能同步输出 FFT 频谱柱状图；并在暂停或缓冲时平滑回落至基线。
- `WindowHelper.cs`、`MainWindow.xaml.cs`、`DesktopLyricsWindow.xaml.cs`、`AlbumDetailWindow.xaml.cs`、`MusicDetailsWindow.xaml.cs`、`NotifyIconControl.xaml(.cs)`：统一以基于程序目录的绝对路径加载 `Assets\icon.ico`，系统托盘按当前 DPI 尺寸直接加载 `.ico` 并绑定按程序路径派生的全新固定 `Id`，绕开 Windows 旧版蓝色猫耳托盘缓存与相对路径依赖。

## 2026-11-30 全面更换新版应用图标、重构关于页面与接入应用内自动更新
- `Assets/icon.ico`、`NekoPlayer.Audio` / `NekoPlayer.Audio.Analysis` 预编译二进制、`DesktopLyricsWindow.xaml.cs`、`MainPage.xaml`：基于新提供的绿白荧光黑底猫耳播放器图标重生成全套透明背景圆角矩形多尺寸 `.ico`（16–256 px）与磁贴/启动页 PNG 资源，并同步重写 `AudioPlayer.exe` 与 `AudioAnalysisWorker.exe` 的 Win32 图标资源，覆盖主窗口、任务栏、系统托盘、桌面快捷方式及系统音量合成器等全链路展示。
- `AboutSettingsControl.xaml(.cs)`、`SettingsActions.cs`、`NekoPlayer.App.csproj`、`Resources.resw`（7 种语言）：清理上游旧链接与品牌文案，重构为「品牌名片 + 软件更新卡片 + GitHub 仓库与本地免责/许可弹窗 + 日志/配置入口」现代设置页；新增版本属性定义与规范化展示。
- `AppUpdateModels.cs`、`AppUpdateService.cs`、`AppUpdateViewModel.cs`、`MarkdownChangelogRenderer.cs`、`UpdateReleaseDialog.cs`、`MainPage.xaml(.cs)`：新增基于 GitHub Releases（`JHR-deve/NekoPlayer`）的应用内自动检测、使用中后台推送提醒、Markdown 更新日志渲染、支持跳过版本以及便携包下载替换重启更新能力（不可写或无附件时回退打开 Release 页面）。

## 2026-11-30 任务栏歌词接入 Win2D 平滑逐字扫光与高亮动效
- `DesktopLyricsStyle.cs`、`DesktopLyricsViewModel.cs`：解除任务栏模式禁用 Win2D 逐字画布与高级特效的限制；开启逐字效果后，任务栏真机歌词与设置页任务栏预览统一接入 `CanvasLyricsRenderer`，并开放任务栏模式下的高级逐字动效调节。
- `LyricsLayoutManager.cs`、`RenderLyricsLine.cs`：为 `MeasureAndArrange` 增加 `noWrap` 参数以保证任务栏歌词单行不折行，并为逐字符区间查询补充空数组边界保护。
- `CanvasLyricsRenderer.cs`：任务栏模式支持自动适配任务栏高度与可用宽度、按实际垂直边距安全限制浮起/发光/缩放强度避免裁切，并为超出手动字号宽度的超长行提供跟随逐字扫光进度的平滑横向滚动。

## 2026-11-30 更新新用户默认配置（字体、歌词与外观）
- `SaveSettings.cs`、`MusicDatabaseService.cs`：在 `SaveSettings.CreateForNewUser()` 中将新下载首次启动的默认主题、背景特效、三处中英文字体、常规与桌面歌词参数及缓存格式同步为当前推荐配置（不包含任何本机路径；存量用户已有 `Settings.json` 不受影响，缺失字体时自动安全回退）。

## 2026-11-30 任务栏歌词字号自动适配与独立调节
- `DesktopLyricsAppearance.cs`、`DesktopLyricsStyle.cs`、`TaskbarDesktopLyricsHost.cs`、`TextBlockLyricsRenderer.cs`：移除任务栏模式 `10/13/18` 静态字号上限，改为默认按任务栏真实客户区 DIP 高度与当前歌词实际可见轨道数（单行/双行/三行）自动适配字号；任务栏模式改为不折行省略并收紧行距。
- `DesktopLyricsViewModel.cs`、`LyricsSettingsControl.xaml`、`DesktopLyricsPreview.xaml.cs`：任务栏模式提供独立的「自动适配」开关与手动字号调节（10–64），预览高度同步本机任务栏实际高度。

## 2026-11-30 字体列表按中英文自动分类、日文假名风格统一
- `ToolUtils.cs`、`AppViewModel.Settings.cs`、`MusicDatabaseService.cs`：通过 DirectWrite `CanvasFontSet` 实际字形覆盖将系统字体分为中文字体列表与纯英文字体列表（剔除纯符号字体、日韩专用字体和 `@` 竖排镜像项）；程序字体、常规歌词、桌面歌词与播放页快捷设置弹窗均改用分类后的独立列表。
- `CompositeFontHelper.cs`：日文平/片假名统一跟随所选中文字体区间（若所选中文字体缺假名则由 DirectWrite 自动回退系统日文字体），避免同一句日文歌词中汉字与假名画风割裂。

## 2026-11-30 悬浮窗按钮居中、任务栏防遮挡与三处中英文双字体
- `DesktopLyricsWindow.xaml(.cs)`、`WindowHelper.cs`、`TaskbarDesktopLyricsHost.cs`：悬浮窗顶部三个控制按钮改为水平居中并补齐悬停提示与淡入淡出；强化 `EnsureTopmost` 与任务栏子窗口 Z 序自愈，解决点击任务栏覆盖置顶歌词的问题，并允许恢复停靠在任务栏区域的悬浮窗位置。
- `CompositeFontHelper.cs`、`RenderLyricsLine.cs`、`RenderLyricsAuxiliaryLayer.cs`、`AnimatedTextBlock.*.cs`、`TextBlockLyricsRenderer.cs`、`CanvasLyricsRenderer.cs`：新增英文（非中文）与中文双字体组合和按中文字符区间 `SetFontFamily` 渲染。
- `GeneralSettingsControl.xaml`、`LyricsSettingsControl.xaml`、`PreferencesState.cs`、`SaveSettings.cs`：程序字体、常规歌词字体、桌面歌词字体三处均支持分别选择英文字体与中文字体（旧配置缺失中文字体字段时平滑兼容）。

## 2026-11-30 桌面歌词设置环绕布局、透明预览与默认项调整
- `LyricsSettingsControl.xaml`、`DesktopLyricsPreview.xaml(.cs)`：桌面歌词字体、字号、字粗、描边、排版和配色改为紧凑环绕布局；预览默认展开并移除实心背景，新增自动循环播放按钮与任务栏字号上限提示。
- `DesktopLyricsViewModel.cs`、`DesktopLyricsAppearance.cs`、`DesktopLyricsWindow.xaml.cs`：配色拆为「跟随背景 / 自动配色 / 自定义」三选一；逐字特效默认开启「复用常规歌词逐字效果」，关闭后展开独立微调；修改外观参数即时刷新预览。
- `AppSettings.cs`、`SaveSettings.cs`、`LyricsPreferencesState.cs`：桌面歌词阴影强度默认改为 `0`（存量已保存配置保持原值）。

## 2026-11-30 桌面与任务栏歌词预览
- 歌词设置新增可拖动进度的预览，随桌面或任务栏模式切换。加入独立的已播放、未播放颜色和自动配色，并扩充排版与置顶设置。
- 悬浮窗默认更紧凑，恢复旧窗口时按所在屏幕的工作区与缩放比例校正尺寸。任务栏维持紧凑横排布局。
- 验证：开发版走通两种预览及自动配色开关，实测旧 1800×280 悬浮窗恢复为 860×156。全新剪裁版启动后恢复竖排设置和 340×520 窗口大小。

## 2026-11-30 推荐歌单刷新换一批
- 首页刷新按钮只更新推荐歌单。扩大网易云推荐候选范围，轮换热门标签搜索并按歌单去重，排除当前显示的歌单。暂时无新结果时保留当前列表并原位提示。
- 验证：开发版实测刷新前后各 12 张歌单，标题无重叠。全新剪裁版连续刷新两次，初始页与两批结果共 36 张歌单，标题无重叠，每日推荐保持可见。

## 2026-11-30 精简分析与输出设置，统一歌词配色
- 后台音乐分析默认关闭，继续收在高级设置中。保留已保存的开关，关闭时取消扫描，首次启用前不启动后台分析循环。
- 移除缓冲区大小控件与持久化偏好，输出缓冲使用默认 300 ms，沿用现有引擎协议。
- 常规歌词设置和播放页设置都能独立切换自动配色与手动颜色，简版与逐字歌词使用同一匹配结果。
- 验证：隔离配置的 6 项回归通过，覆盖分析默认值、分析开关持久化和旧缓冲字段兼容。Debug 实跑缓存曲目，核对关闭逐字特效后自动色与手选色同步；剪裁版实跑常规输出和歌词设置。

## 2026-11-30 首次进入首页展开每日推荐
- 每次启动后的首次已登录首页加载直接显示完整每日推荐。沿用首页并行请求；未登录时显示原有内容，播放由用户触发。

## 2026-11-30 移除 WebDAV 导入
- 音乐来源的添加按钮直接选择本地文件夹。删除 WebDAV 新建、连接、目录选择、编辑和扫描界面，以及启动和手动重新扫描的执行入口。
- 保留已有曲库记录的读取和播放兼容，来源筛选改用统一来源目录。本轮执行静态检查。

## 2026-11-30 优化曲库切页与启动入口
- 页面淡入调至 190 ms，沿用系统动画开关。默认进入页面与当前侧栏同步，旧播放列表选项迁回首页。
- 歌单库先切页，再从本地读取目录数据并在后台建立索引。短时间内返回复用未变更的索引，重新进入保持折叠。
- 音乐库切页后再准备列表，分段处理大曲库。封面更新使用低优先级队列，离开页面时取消旧封面请求，并交由 XAML 管理位图生命周期。目录行过渡在离开歌单库时收尾。
- 验证：Debug/x64 与全新 Release/x64 剪裁版实跑，歌单库和音乐库往返正常，网易云歌单的 59 首曲目可加载，设置为缓存列表后重启进入对应页面，测试结束后恢复首页。40 项回归检查通过。排查期间没有新增应用崩溃记录。17:05 的转储确认 WinUI 访问已关闭对象，原始报错栈未保存在转储中。

## 2026-11-30 加快切页与精简设置
- 主窗口、音乐库及设置页签使用 100 ms 淡入，响应点击后直接切页。取消列表卡片的错峰过渡，尊重系统动画开关，记录超过 50 ms 的主页面同步导航。
- 音效页直显无缝播放、音效总开关、倍速、均衡器、音量标准化及重置。常规输出、歌词和封面背景的低频选项按需展开，保留既有偏好。
- 下载与缓存移除 WebDAV 设置、清理入口、来源加载和缓存扫描。封面统计与清理只处理应用封面，后台音乐分析说明同步简化。
- 验证：Debug/x64 构建 0 错误，实跑首页、音乐库及专辑页切换，确认常规与音效高级区正确折叠及展开，缓冲和 DSD 增益保留原值。全新 Release/x64 剪裁产物实跑常规高级输出、下载与缓存；未进行前后帧时间对比或专用音频硬件测试。

## 2026-11-29 私人雷达续播与歌单双选操作
- `HomeViewModel`、`PlaybackCoordinator.Radio`、`NeteaseSourceService`：私人雷达按当前主账号持续获取推荐，提前补充下一批；运行期间按账号保留最近 512 首推荐去重，最多重试 3 批，失败时停止等待重试，不回绕旧批次。账号/队列切换后丢弃迟到结果，退出时取消并等待后台任务。
- `BassPlayerCommandService`、`PlaybackCommands`、`PlaybackQueueState`：私人雷达自动/手动下一首走同一推荐顺序，上一首仅回看历史；独立于普通队列的随机/单曲循环偏好，最多保留 30 首已播历史。
- `HomePage`、`HomePlaylistItem`：推荐与搜索歌单点击显示「本地收藏」「播放」；收藏沿用三秒提示/跳转，播放仅读取内容并建立临时队列，不加入本地歌单库或云端收藏，不弹收藏提示。新增文案补齐七语言。
- 验证：Debug/x64 构建 0 错误；34 项真实推荐历史/队列/续播代码的异步回归通过，含去重、空批次、四种模式、快速切歌、迟到响应、取消与退出排空；引擎与 UI 边界使用桩，另已开发版实跑连续 4 首不同推荐、一次曲末自动续播，日志确认补入 2 首及 3 首新推荐。歌单菜单「播放」实跑起播，无收藏提示，前后本地歌单身份集合一致。全新 Release/x64 剪裁发布已实跑首页菜单、收藏与直接播放模板命令；长时间在线收听及真实账号切换 UI 未穷举。

## 2026-11-29 子歌单安全删除与默认折叠
- `FolderBrowserNode`、`FolderBrowsePage`、`FolderCommands`：以父子层级和歌单 ID 区分账号根与子歌单，修正网易云虚拟路径分类；子歌单右键使用独立本地移除命令与确认文案，删除来源只允许根节点。
- `NeteasePlaylistStore`、来源/曲库服务：按来源和歌单双重身份移除本地歌单关联，保留其他歌单与歌曲；保存隐藏标记防止同步重新加入，显式收藏可恢复。迁移版本升至 10，旧记录默认可见，已先备份真实库。
- `FolderViewModel`：普通进入时全部折叠，页面内刷新保留用户展开状态；指定歌单/歌曲定位才展开祖先路径，切页后旧请求不能影响新会话。
- `LibraryNavigationService`、页面：歌单跳转等待目标页加载就绪后再定位，避免首次跳转过早丢失。
- 新增删除确认与失败文案补齐七语言。
- 验证：Debug/x64 构建 0 错误；36 项真实 SQLite/迁移与节点索引回归通过，覆盖子歌单范围、共享歌曲保留、来源隔离、同步隐藏、显式恢复和备份续迁。开发版实跑确认子歌单菜单/确认框、取消不删除，以及再次进入默认折叠；真实库已迁至 v10，原本地收藏保留。未在真实曲库执行删除；指定跳转链路已修复首次加载等待，但 3 秒按钮自动收回导致本轮未完成 UI 点击验证；本次未重跑剪裁发布。

## 2026-11-29 收藏提示就近显示
- `HomePage.xaml`、`HomeViewModel`：移除右下角悬浮提示，推荐歌单的加入进度、结果和跳转按钮显示在推荐标题旁；搜索结果使用搜索标题旁的位置，始终只显示一处。
- 成功或失败提示沿用 3 秒自动收回，加入过程的进度原位显示；切页取消并收起提示。
- 验证：Debug/x64 构建 0 错误，实跑捕获推荐标题旁的加入进度、成功文案和跳转按钮，并确认自动收回；本次未重跑剪裁发布。

## 2026-11-29 首页歌单改为仅本地收藏
- `NeteaseSourceService`、`DiscoveryApi`：移除首页歌单的云端收藏请求，只读取歌单曲目并写入本地歌单库。
- `NeteasePlaylistStore`、`NeteaseLibraryService`：持久化本地收藏标记，账号全量同步保留本地收藏，云端更新和重复收藏不清除标记；普通云端歌单仍按原规则同步。
- `LibraryDatabaseMigration`：版本递增至 9，旧表幂等增列，既有记录默认非本地收藏；迁移前自动备份，另已创建真实曲库独立备份。
- `HomeViewModel`、七语言资源、`README.md`：提示改为本地加入/失败，保留 3 秒提示和跳转。
- 验证：21 项真实 SQLite/迁移回归覆盖旧库增列、备份独立恢复、失败重试、同代不重复备份、重复保存、账号隔离和云端同步保留本地标记。Debug 实跑导入 132 首歌的歌单，重启和重复点击后仍为 1 个本地收藏；真实库迁移至 v9 且仅生成 1 份 v8→v9 自动备份。收藏链路无云端订阅/取消订阅调用。

## 2026-11-29 简化 WebDAV 来源展示
- `WebDavSourcesControl.xaml`：移除 WebDAV 标题、数量和空列表连接说明卡片；已有来源条目与其操作沿用原有逻辑。
- 七语言资源同步删除不再使用的 `WebDavSourcesEmpty.Text`。
- 验证：Debug/x64 构建 0 错误，实跑音乐来源页确认该区域不再显示；XAML、七语言资源及旧键引用静态检查通过。

## 2026-11-29 首页发现与歌单收藏
- `HomePage`、`HomeViewModel`、`DiscoveryApi`：新增默认首页，保留音乐库；单曲轮播直接播放，私人雷达获取推荐后直接开播并展开播放页，展示推荐歌单、每日推荐、喜欢和本机最近播放。
- 歌单搜索默认展示热门标签，点击搜索入口才展开输入框；分页搜索支持取消和旧请求隔离，首页数据按主账号隔离并短时复用，离页取消读取、停止轮播。
- `NeteaseSourceService`：点击歌单先确认云端收藏，再增量同步该歌单到本地歌单库；重复收藏幂等，保留其他已同步歌单，提示与跳转按钮在 3 秒后收回。访客可浏览公开内容，账号操作引导登录。
- 侧栏增加首页、移除播放列表入口及快捷区；底栏播放队列保留。启动入口识别 Home，显式设置的其他旧入口保持；新增文字补齐七语言。
- 验证：访客真实接口返回 6 张单曲轮播、12 个歌单、10 个标签及 24 个搜索结果；Debug 实跑首页、标签搜索、轮播单曲及私人雷达直播放，本地 WAV 播放进度正常推进。全新 Release/x64 剪裁发布并实跑，首页和模板搜索命令有效；七语言资源键/作用域与 CRLF 检查通过。云端收藏成功/失败响应通过隔离 HTTP 测试，未用真实账号新增收藏；未退出用户账号测试访客 UI，也未覆盖最小窗口与浅色主题。

## 2026-11-29 全站搜索临时播放封面
- `Music.cs`、`NeteaseLibraryService.cs`、`GlobalMusicSearchViewModel.cs`：播放对象保留搜索结果的封面地址，已入库结果也可使用最新搜索地址；运行时字段忽略 SQLite，无需迁移或为播放强制入库。
- `ToolUtils.cs`：网易云封面优先使用对象携带的地址，库内曲目保留信息表回退；复用现有封面缓存，在 UI 线程发布图像标识，临时曲目不执行数据库更新，取消请求继续传播。
- 验证：Debug/x64 实跑，从全站搜索直接播放未入库的网易云结果，底部小封面、歌词页大封面及背景取色恢复；未遍历所有 CDN 失败与离线场景。

## 2026-11-29 网易云逐字歌词与失败回退
- `LyricsApi.cs`、`NeteaseSourceService.cs`、`LrcService.cs`：接入 YRC 只读接口，网易云曲目按歌曲 ID 获取，其他曲目按元数据匹配；复用主账号或独立访客客户端，并读取对应翻译与音译。
- `LyricsOnlineSearch.cs`：新增优先逐字通道及独立搜索记录、超时和熔断；无结果、异常或无效时间轴时，依次回退 QQ 逐字、网易云逐行和 QQ 逐行，调用方取消仍立即终止。
- `LyricsParser.cs`、`LyricsRefreshService.cs`、`LyricsDocument.cs`：保留 YRC 原始分段时间，不套用旧分词重排；格式枚举追加，不改变已有存储值。在线逐行缓存先显示后尝试升级，修订检查防止覆盖同时发生的编辑；手动、本地及已有精细歌词不自动替换。
- `LyricsFilePolicy.cs`：原格式导出使用 `.yrc`，支持重新读取 YRC 伴随文件；不批量迁移或改写曲库。
- 验证：279 项解析、SQLite、缓存、投影回归通过；通道测试覆盖空结果、网络异常、5 秒超时、取消、无效时间轴、旧记录与显式重试。真实接口取得 YRC（样本 57 行、558 段），Debug 应用实跑与临时播放缓存写入通过；未逐曲校验平台时间标注与人声的精度。

## 2026-11-29 歌词配色体验反馈与本地偏好
- `MainPage.xaml`、`PlayingDetailPage.xaml`、`AppViewModel.LyricsColorFeedback.cs`：底部音量附近增加两个纯图标反馈按钮，以图标变化确认操作，右键撤销；自动关闭时隐藏，不增加可见说明文字。
- `LyricsColorFeedbackStore.cs`、`LyricsColorFeedbackData.cs`：按背景模式与相近主色分布保存喜欢/不喜欢组合，原子写入本地 JSON 并保留备份；不保存曲目、账号或图片路径。
- `LyricsColorPalette.cs`：65% 从喜欢池选择，35% 从初版池探索未评价原色；无喜欢记录时使用初版池，始终排除当前背景的不喜欢组合，候选耗尽后可显式重置。
- `LyricsPresentationService`、`StartupCoordinator`、展示状态：不喜欢立即换色，支持撤销与切歌期间的异步保存，启动加载、退出等待在途写入；配色仍限定于初选原色。
- 七语言资源补齐按钮无障碍名称；`README.md` 补充操作方式、65/35 分配及本地偏好文件位置。
- 验证：10,000 次选择得到 6,506 次喜欢池、3,494 次探索池，排除、耗尽、撤销/重置、背景隔离、重启、备份恢复及写失败回滚通过；Debug 与全新 Release/x64 剪裁产物实跑，主界面/歌词页反馈、即时换色和右键撤销有效，1280 宽窗口无新增控件重叠。测试反馈记录已移出用户偏好库；未逐一遍历所有背景、主题和最小窗口尺寸。

## 2026-11-29 全局兜底随机与亮渐变平均色
- `LyricsColorPalette.cs`：无相近配色池时，从全部已选原色中等权随机并避开上一首，不再以最高对比度收窄全局兜底候选。
- `LyricsColorPalette.cs`：偏亮渐变以着色器主色槽位的线性 RGB 平均色作为明暗及对比度参考，重复槽位保留主色比例；配色池识别仍比较完整主色分布，暗背景相近池沿用原参考。
- `LyricsPresentationService.cs`：日志区分平均色与最差主色的对比度参考；平均色参考不代表每个渐变区域均达标。
- 验证：6,000 次全局选择覆盖全部 120 种原色且无连续重复；4,500 次暗背景相近池结果与修改前一致，2,700 次亮背景选择保留分布归类；线性平均、重复槽位比例及顺序无关性通过，Debug/x64 构建 0 错误。

## 2026-11-29 默认自动配色与使用说明
- `SaveSettings.cs`、`LyricsPreferencesState.cs`：新配置及缺失字段默认开启自动配色，显式保存的关闭状态继续生效，保留手选颜色。
- `README.md`、`docs/images/lyrics-color-workbench.png`：补充自动配色、多池匹配与手动选色说明，加入用户提供的调色工坊截图，并同步曲库、下载缓存与输出设备说明；开发版与已发布 Release 分开说明。

## 2026-11-29 保留主色分布并支持多池歌词配色
- `LyricsColorPalette.cs`：以七方向 OKLab 分布距离匹配最多四个相近配色池，设置绝对距离上限；无相近池时明确使用全部已选颜色按对比度兜底，禁止硬归组。
- `BaseBackgroundRenderer.cs`：配色匹配复用着色器实际四个颜色槽位及主色重复比例；不再只比较平均色。
- `LyricsColorPalette.cs`、`LyricsPresentationService.cs`：严格使用用户勾选的原始色值，移除明度微调；保留切歌避重、调色盘同步和手选色恢复，日志记录参与池数量、距离及兜底状态。
- 验证：11,600 次选择包含 2,600 次多池匹配，120 种已选原色可达，截图背景拒绝硬归组；Debug 0 错误，实播、调色盘同步及手选色恢复通过。着色器按主色槽位估算，不逐帧采样；未遍历全部封面和着色器组合。

## 2026-11-29 接入用户多选歌词配色
- `LyricsColorSelections.cs`：固化配色工具第 26 次保存的 24 组背景、230 个已选色位（120 种不同颜色），不依赖桌面工具运行或本机路径。
- `LyricsColorPalette.cs`：按背景取样匹配配色组，在已选颜色中按曲目随机挑选；优先避开上一首的颜色，对比度不足时仅微调明度。深浅混合背景无全域达标色时，从最优对比度 85% 以上的候选里随机，避免兜底固定为同一色。
- `LyricsColorMatcher.cs`、`LyricsPresentationService.cs`：同一曲目重复广播保持选择稳定，调色盘显示实际应用颜色，保留关闭自动恢复手选色；记录分组、所选色和实际色供排查。
- 验证：24 组的全部已选色位可达；14,400 次切换及 900 次混合背景兜底无连续重复；Debug 与全新 Release/x64 剪裁产物实跑，缓存曲目切歌、调色盘同步及手选色恢复通过。未逐一人工观看全部封面与着色器组合。

## 2026-11-28 扩充封面内存缓存
- `CoverLoadQueue.cs`：像素缓存上限从 32 MiB 提高到 100 MiB，条目上限从 256 提高到 2048；仍按最近使用顺序自动淘汰。
- `SettingsViewModel.Downloads.cs`：容量提示读取缓存实际上限，避免显示值与行为不一致。

## 2026-11-28 加载优化与下载缓存管理
- `CoverLoadQueue.cs`：封面增加 32 MiB / 256 项上限的解码像素 LRU；冷请求等待 100ms，取消快速滚过的条目，清理缓存同步释放内存条目。
- `SettingsPage`、设备设置：下载与缓存独立分页，迁入维护入口；设备按端点去重，输出模式单独选择，展开时刷新当前设备。
- `SettingsViewModel.Downloads`、`AppPaths`、歌单库：支持新下载目录与历史目录保留，显示下载、技术缓存、主程序内存及磁盘总量/可用量。
- `SourceRegistry.cs`：启动来源修复忽略已脱离历史曲目，避免删除来源后反复重建“已失效来源”。
- `LyricsColorPalette`、`LyricsPresentationService`：每次切歌在已选配色附近生成一次受对比度约束的偏移；图片背景偏移更大，关闭自动仍恢复手选色。
- 验证：Debug 0 错误、全新 Release/x64 剪裁发布实跑；本地缓存播放、设备菜单与缓存导航通过；换色 1200 次、LRU 上限/并发及隔离数据库重开通过。更换目录后的新下载、设备热插拔和滚动帧率未完整实测。

## 2026-11-28 精简输出设备快捷菜单

- `OutputDeviceChoices`、`AppViewModel.Settings`：快捷选择按 Windows 活动端点去重，默认设备仅一项，切换实体设备时保留当前 WASAPI 输出模式；高级模式仍在设置中选择。
- `OutputDeviceFlyout`：每次打开重新枚举，菜单打开期间监听设备增删、状态及系统默认变化；关闭后释放监听，刷新期间禁用旧条目，失败显示可恢复提示。
- 七语言资源新增跟随系统默认、刷新中和刷新失败文案。

## 2026-11-28 按已选配色自动匹配歌词

- `LyricsColorPalette`、`LyricsColorMatcher`：将预览中确认的 12 组背景与歌词颜色写入匹配表，按 OKLab 色差选择配色，仅在需要时小幅调整明度，保留色相。
- 自动颜色沿用现有调色盘与歌词着色流程，切歌取色后同步色块；手选色单独保存，关闭自动后恢复，不添加描边、遮罩或渲染层。

## 2026-11-28 歌词自动匹配背景配色

- `SettingsDialog.xaml`、`LyricsSettingsControl.xaml` 与七语言资源：自定义颜色开关改为“自动匹配”，默认关闭并启用手选调色盘。
- 歌词偏好与设置持久化：使用独立自动配色开关，旧配置默认手选，保留原有颜色；自动模式不覆盖手选值。
- `LyricsColorMatcher`、`LyricsPresentationService`、背景渲染器：共享背景明暗处理，切歌和切换背景时以柔和互补色调整明度，优先满足调色板样本 4.5:1 对比度。
- `LyricsPickerColor`：自动模式直接选中并展示现有调色盘颜色，禁用调色盘；关闭后恢复原来的手选色，复用原有歌词着色流程。

## 2026-11-28 恢复滑块调整时的完整设置面板

- `SettingsDialog.xaml` 和代码后置移除滑块拖动时隐藏面板的效果，拖动过程中始终显示完整设置。

## 2026-11-28 随机起播、输出设备快捷选择和设置预览

- 全部播放从当前播放模式生成的队列起播，随机模式首曲直接随机选择，保留歌单出现项和来源。
- 主界面与沉浸播放页的音量图标支持右键选择输出设备，复用设置页的设备状态和保存逻辑。
- 播放页设置改为可拖动浮窗。拖动滑块时隐藏其他设置和背景，松开后恢复，实时预览歌词效果。

## 2026-11-28 网易云播放上报与实际收听计时

- `NeteaseClient`、`PlaybackApi`、`NeteaseSourceService`、`PlaybackStatsService`：网易云曲目结算后通过 clientlog 上报实际收听秒数，绑定起播主账号，退出时等待在途上报；失败记录日志且不自动重发不确定请求。
- `PlaybackStatsService`、`PlaybackProgressService`：快进、回跳、暂停和缓冲不再虚增收听时长，保留本地半曲入库规则。
- `StatsPage.xaml`、七语言资源：总时长卡片增加网易云同步及云端统计延迟说明。

## 2026-11-28 统一 Windows 音量混音器图标

- 音频引擎使用 NekoPlayer 猫咪图标，并为每次创建的 WASAPI 会话显式设置图标，切歌和重启后保持一致。

## 2026-11-28 修复切歌音量突跳和混音器重复滑杆

- 播放引擎在渲染首帧前应用播放器音量。共享输出保留 Windows 混音器音量，设备重建和切歌时不再重写该值。
- 系统媒体键直接绑定到主窗口，避免额外创建一个不出声的音频会话。

## 2026-11-27 网易云多账号：环境隔离、主账号权限与来源管理

- 账号隔离：`NeteaseSourceService` 由单账号改为每账号一套独立 `NeteaseSession`（Cookie/deviceId）
  与独立 `NeteaseClient`（节流桶），互不污染；新增登录使用全新待登录会话，不覆盖已有凭证。
  扫码成功按网易云 userId 认领已有账号行，复用其来源与曲目归属。
- 主账号：`NeteaseAccount.IsPrimary` 列（`CurrentVersion` 7→8）。`EnsurePrimaryAsync` 幂等补标，
  按凭证字节长度判定已登录——原迁移用 `IS NOT NULL` 漏判 sqlite-net 写入的空 BLOB。
  取址、播放权限查询与云端写操作统一走主账号，故任何账号的歌单都享受主账号 VIP 权限。
- 云端写操作守卫：非主账号发起收藏/取消收藏抛 `NeteasePrimaryAccountRequiredException`，
  歌曲详情面板与全局搜索两处捕获并提示需切换主账号，不再是通用失败文案。
- 来源页：改为多账号卡片列表（头像、昵称、VIP 角标、主账号标记与说明、设为主账号、退出、添加账号）。
- 歌单库：云端根按各自账号昵称命名（原为所有来源共用一个通用标签），网易云用音符角标区分于 WebDAV；
  云端根右键「删除来源」，确认后按既有软删除约定解绑其曲目（云端歌单不动，重登同步可恢复）。
- 主账号来源在树上加标记；主账号来源 Id 直接查库获得，避免文件夹页先于来源页打开时读到 0。
- 来源筛选隐藏 `RefId=0` 的失效来源（修复孤儿时补登记的，无对应账号）。
- 新增 11 条资源键 ×7 语言。

验证：Debug 与 Release 均 0 错误；迁移前已备份真实曲库，v8 迁移后主账号标记正确；
应用启动无异常、引擎子进程存活；来源页多账号卡片与歌单库按账号命名均截图确认。
**未验证**：主账号标记在树主账号根上的显示效果（该根在可视区下方未滚动到）；
多账号并行同步与切换主账号后的取址权限差异未做实跑对比；Release 未做剪裁验证。
## 2026-11-27 修复孤儿来源导致的播放/封面瘫痪，并提升远程封面并发

问题：退出登录注销了来源登记却保留其曲目，重新登录另发新号后，旧曲目成为孤儿
（实测 1970 首指向已不存在的 SourceId=1）。`SourceRegistry.KindOf` 原设计为未登记即抛异常，
一处数据不一致被放大成封面全线失败、可播性判定失败、引擎首推失败与 UI 未处理异常闪退。

- `Services/Netease/NeteaseSourceService`：退出登录改为 `SetEnabledAsync(false)` 只停用不注销，
  曲目保留可解析，不再产生孤儿。
- `Services/SourceRegistry`：新增 `RepairOrphansAsync`，把曲库中存在但目录未登记的 SourceId
  按路径前缀推断类型重新登记为停用来源，幂等；`KindOf` 未命中改为按 id 去重告警一次并降级，
  不再在热路径抛异常。`CurrentVersion` 6→7。
- `Utils/CoverLoadQueue`：远程封面原为单线程（`SingleReader=true`），本地 4 线程。
  远程封面是网络等待型，串行时吞吐仅约 3.4 张/秒。新增 `RemoteWorkerCount=4` 并放开多读者。

验证：动手前备份真实曲库；迁移后孤儿数 1970→0；应用启动正常、引擎子进程存活，
实测播放走通（日志 `Phase="Playing"`）。封面吞吐同条件滚动实测 3.4→20.5 张/秒（约 6 倍），
下载平均等待 176ms→51ms。未做 Release 剪裁验证。
## 2026-11-27 歌单定位与排序

- 播放队列记录来源目录，定位键跨页打开对应歌单或文件夹并滚动到正在播放的曲目。
- 排序菜单保留默认、A–Z、创建时间和修改日期，已移除的存量排序设置回退到默认排序。

## 2026-11-27 精简网易云歌单右键菜单

- `MusicGroupDetailViewModel.Netease.cs` 保留播放、排队、缓存和歌单管理入口，低频操作收进「更多」，去掉重复转码和针对本地文件的操作。

## 2026-11-27 网易云播放权限与歌单管理

- `GlobalMusicSearchViewModel.cs` 和 `GlobalMusicSearchPage.xaml` 按账号实际取址结果显示整首、试听、会员限制和可用档位；播放与状态检查共用标准音质回退。
- `MusicGroupDetailViewModel.Netease.cs` 和 `NeteaseSongCollections.cs` 为自建歌单增加取消收藏和转移；目标收录确认后才移除原歌单。
- `ToolUtils.cs` 修复重复打开含网易云操作的歌曲右键菜单时的菜单标识类型错误。

## 2026-11-27 全站搜索音乐

- `MainPage.xaml` 和 `GlobalMusicSearchPage.xaml` 提供独立结果页，为本地、WebDAV 和网易云结果显示来源图标与名称。
- `GlobalMusicSearchViewModel.cs` 搜索本地文件和已启用 WebDAV 的索引，并查询已登录网易云的在线曲库。支持追加在线结果、新搜索取消旧请求和结果直接播放。
- `NeteaseSongCollections.cs` 和搜索结果页按自建歌单成员显示收藏标志，支持将歌曲添加到云端并定向同步本地歌单。

## 2026-11-27 缓存格式回退、分组和全选

- `NeteaseCacheService.cs` 和 `FFmpegMetadataProbe.cs` 在所选音质范围内优先无损音源；只有确认无损的输入才转为 FLAC，有损输入转为 MP3。
- `NeteaseCacheQueuePage.xaml` 与 `NeteaseCacheQueueViewModel.cs` 分组显示正在进行和已完成的项目，从本地文件恢复完成记录，入队提示在三秒后收回。
- `FolderBrowsePage.xaml` 的批量缓存增加全选和取消全选。

## 2026-11-26 缓存队列、批量缓存与来源标记

- `NeteaseCacheQueuePage.xaml` 与 `NeteaseCacheQueueViewModel.cs` 新增侧栏缓存列表、下载和转码进度，以及通往已完成文件的入口。
- `FolderBrowsePage.xaml` 与曲目行、卡片控件新增网易云歌单多选缓存、下载图标和缓存状态；侧栏文件夹更名为歌单库，并为在线目录加云标记。
- `LibraryProjectionService.cs` 恢复全部来源的曲库展示，来源筛选用账号名称和平台图标识别。
- `GeneralSettingsControl.xaml` 新增 MP3、Ogg Vorbis 与 Opus 缓存格式，`FFmpegAudioConverter.cs` 按声道数限制 Opus 码率。

## 2026-11-26 网易云缓存入口与预缓冲

- `MusicListRowControl.xaml` 和 `SongGridCardControl.xaml` 增加可见的缓存按钮，完成下载和转码后在网易云缓存文件夹中显示。
- `GeneralSettingsControl.xaml` 和 `NeteaseCacheService.cs` 支持选择 MP4（AAC）或 FLAC 及来源音质。默认 MP4 和最高可完整播放的音质，旧缓存文件继续可用。
- `FolderBrowserIndex.cs`、`LibraryProjectionService.cs` 和 `AppViewModel.cs` 让本地缓存入口在按来源筛选时保持可见，并按本地文件播放。
- `RemotePlaybackService.cs` 将网易云首播目标预缓冲调整为 5 秒、重新缓冲目标调整为 6 秒、缓冲区上限调整为 20 秒。

## 2026-11-26 网易云断流恢复

- 播放服务将网易云接入流会话。读流失败或完整曲目提前结束时保留当前曲目，再点播放可重新取址并从断点继续。
- 播放诊断记录网易云取址结果、缓冲状态变化、流会话和中断位置，同时记录音频引擎报告的 HTTP 状态码、超时和重连事件。

## 2026-11-26 网易云歌单与本地缓存

- 网易云来源和目录浏览保留每个歌单及其曲目顺序，同一首歌可在多个歌单中出现。默认歌曲列表按本地及其他来源浏览，网易云曲目可通过歌单、全局搜索和来源筛选进入。
- 网易云来源和文件夹按需触发增量同步，手动同步也复用未变更的歌单和已入库的曲目详情。
- 歌曲右键菜单可将获准完整播放的音频保存为 MP4，在「文件夹 → 网易云缓存」中离线播放或打开目录。
- 曲库迁移到第 6 版，添加歌单关系和同步时间表，旧歌单关系在下次同步时补齐。
- 网易云会话 JSON 使用源生成序列化，剪裁发布可继续使用现有的 DPAPI 加密凭证。

## 2026-11-25 沉浸式播放页极简化视觉重构

- `View/PlayingDetailPage.xaml` / `PlayingDetailPage.xaml.cs`：按极简沉浸布局重构横屏播放详情页——左侧居中大圆角封面（`CornerRadiusAmount="16"`）+ 标题/歌手/专辑与同行收藏按钮，右侧纯净大间距歌词视口，右上角无框轻量化工具图标（设置、歌词偏移、翻译/音译），底部通栏细进度条与三段式极简播控栏（左队列/音效、中纯图标播控、右内联音量条）；竖屏仍自动切回悬浮折叠底栏。

## 2026-11-25 修复合并后的侧栏导航失效与共享样式缺失

- `View/MainPage.xaml` / `MainPage.xaml.cs`：新版侧栏以内联 `ListViewItem` 作为项，
  实测 `ItemClick` 不抬起（选中态改变但事件不触发），导航代码从未被调用。
  改由 `SelectionChanged` 驱动 `NavigateBySidebarTag`，`ItemClick` 保留。
  验证：依次点击统计/音乐来源/音乐库，导航目标与当前页面逐条对应切换。
- `Style/ModernUiStyles.xaml`、`App.xaml`：恢复被 PR#3 回退删除的共享 Surface 样式并重新挂入
  合并字典。PR#4 的新侧栏依赖 `SettingsSurfaceBrush`，缺失导致 MainPage 初始化抛
  `XamlParseException`、应用启动即失败。迷你播放器功能本身仍保持回退。
- 合并冲突处置：7 语言资源两侧新增键全部保留（网易云 22 条 + 新 UI 键），XML 均校验合法；
  `MainPage.xaml` 取新版侧栏（同样不含首页项，与原意图一致）；Changelog 双方条目并存。

## 2026-11-25 UI 视觉重设计与桌面迷你播放器

- `Assets/icon.ico` 及应用 Logo PNG：替换为手绘猫咪听歌圆角透明底新图标。
- `View/MainPage.xaml` / `.cs`：左侧导航栏重构为常驻半透明毛玻璃侧边栏（顶部返回+圆角搜索框、主导航胶囊、我的歌单快捷封面列表、底部猫咪品牌与设置入口）；底部播控栏改造成居中悬浮圆角磨砂胶囊并新增桌面迷你播放器快捷开关。
- `View/MusicBrowsePage/MusicBrowsePage.xaml` / `.cs`、`MusicBrowseViewModel`、`SongListPage.xaml` / `.cs`、`SongListViewModel`、`SongGridCardControl`：音乐库顶部新增日期星期与分时段问候语（早上好/中午好/下午好/晚上好），歌曲页支持「列表视图 / 网格封面视图」自由切换，7 语种资源键同步补齐。
- `Style/ModernUiStyles.xaml`、`App.xaml`：新增自适应明暗与高对比度的半透明磨砂胶囊、卡片、按钮与细进度条样式，完整保留原有亚克力/云母/壁纸/着色器背景链路。
- `View/PlayingDetailPage.xaml` / `.cs`：重构横屏沉浸式播放页为左侧专辑主控叠层 + 顶部轻量胶囊工具条 + 右侧居中大间距歌词视口，增加歌词当前行圆角磨砂底衬高亮（覆盖 `SimpleLyricsControl` 与 Win2D `LyricsRenderCoordinator`），并兼容竖屏自适应折叠控制栏。
- `View/SettingsPage.xaml` / `.cs`、`SettingsViewModel`、`AlbumGridCardControl`、`ArtistGridCardControl`、`PlayListPage`、`MusicGroupDetailControl`、`PlaylistDetailControl`、`MusicListRowControl`：设置页升级为左侧垂直导航列表 + 右侧圆角磨砂卡片容器，媒体卡片与详情头部统一采用圆角半透明卡片语言。
- `DesktopMiniPlayer/`、`SaveDesktopMiniPlayerState`、`MusicDatabaseService`、`WindowHelper`、`TrayViewModel`、`NotifyIconControl`、`GeneralSettingsControl`、`StartupCoordinator`：新增无框圆角桌面迷你播放器浮窗，支持自由拖拽与屏幕边界吸附、坐标持久化、置顶开关、切歌、音量滑块及滚轮调节、底部交互进度条跳转、一键展开主窗口及关闭隐藏；补充 7 语言资源键。

## 2026-11-25 修复批量拖放导入漏歌和重复刷新

- `AddFolderViewModel`：后台逐文件读取并入库，单项失败时继续导入后续曲目，完成后记录跳过数量。
- `AddFolderViewModel`：按数据库记录 ID 去重后批量发布曲目，文件夹计数在批次结束时刷新。

## 2026-11-24 拖放导入覆盖音乐库整页，音乐来源页同时支持音频文件

- `View/MusicBrowsePage/MusicBrowsePage.xaml`：`AllowDrop` 与 DragOver/DragLeave/Drop/Unloaded 从空库占位 `EmptyLibraryGrid` 上移到页面根 Grid。原实现只在占位上接收，库内只要有一首歌占位即折叠，整页再无拖放目标，拖入毫无反应。`DropOverlay` 同步移到根 Grid 末尾，库空与非空共用反馈层。
- `View/AddFolderPage.xaml.cs`：`Grid_Drop` 原先只筛 `StorageItemTypes.Folder`，拖音频文件时 `folders.Count == 0` 静默返回。改为按 `IsOfType` 分流，与音乐库页同一语义。
- `MusicBrowseViewModel`：`DropFoldersFromEmptyCommand` 改为 `DropItemsCommand`，文件夹与音频文件分别转交 `DropFoldersAsync` / `DropFilesAsync`，扩展名取自 `MusicFileTypes`。
- `AddFolderViewModel`：新增 `DropFilesAsync`，复用 `AddExternalFileAsync` + `PublishImportedAsync`，与双击打开固定盘文件同一「外部导入」语义；不自动播放，避免多文件拖入反复切歌。
- 资源：两页语义统一后共用 `AddFolderPageDragHint` / `AddFolderPageDropOverlayText`，7 语言文案改为含音频文件；未新增重复键。
- 验证：Debug/x64 构建 0 错误。音乐库页人工实测通过——日志记录 `Drop: 条目数=1 ...Love Story.flac (Folder=False)`，曲目入库并归入「外部导入」、封面正常。音乐来源页改动待人工确认。
## 2026-11-24 重建为 NekoPlayer：非打包交付，移除商店许可与账号体系

- 目录：应用源码经 `git mv` 迁入 `src/NekoPlayer.App`，引擎与 IPC 迁入 `src/NekoPlayer.Audio` / `NekoPlayer.Audio.Ipc`，分析进程迁入 `src/NekoPlayer.Audio.Analysis`，第三方源码与原生库分别迁入 `third_party/` 与 `native/`；上游其余代码归档至 `legacy/`，不参与构建。新增 `NekoPlayer.slnx` 与平台无关核心工程 `NekoPlayer.Core`（暂空，待下沉）。
- 交付：`NekoPlayer.App.csproj` 改为非打包（`WindowsPackageType=None` + 自包含），移除 MSIX 清单与商店签名配置；新增 `Helper/AppPaths` 统一数据目录，替换全部 `ApplicationData.Current`；语言覆盖改用 `Microsoft.Windows.Globalization`；SMTC 与图片资源改按文件路径读取；通知按可执行文件注册。数据目录品牌名改为 NekoPlayer。
- 移除：`LicenseService` / `LicensePolicy` 及 `IpcService`、`AppViewModel`、`DspSettingsViewModel`、`ConvolutionCurveViewModel`、`FrequencyResponseViewModel` 中的全部门控与购买提示，DSD/5.1/Atmos/卷积无条件可用；Last.fm 全套、首页推荐与轮播、首启用户协议门禁、更新日志弹窗、WER 崩溃上报。默认入口改为音乐库。
- `MusicDatabaseService`：收藏与收藏排序的本地事务从 `LastFmService` 下沉至此，收藏不再依赖账号体系。
- `AudioAnalysisService`：剥离仅供推荐使用的邻居/偏好评分（删除 `AudioNeighborProfile`、`AudioPreferenceScorer`），响度与声谱分析链路保持不变。
- `NekoPlayer.App.csproj`：新增 `IncludeAppPriInPublish` 目标。WinUI 非打包发布默认不把应用自身的 PRI 纳入发布项，缺失会导致 `x:Uid` 与 `ResourceLoader` 全部取不到词、界面显示资源键名。
- 依赖：不再引用私有 CsWinRT 包与 Satori GC SDK，全部依赖来自 nuget.org；歌词库下沉为 `net11.0` 跨平台 TFM。
- 验证：Debug/x64 构建 0 错误；非打包 exe 实际启动，主进程与 AudioPlayer 子进程 IPC 连通，启动链与后台扫描完成；命令行传入 8 秒 48kHz WAV 实测播放，日志记录收听 7549ms 并入库统计，界面显示正确格式与进度。未验证真实音乐文件的歌词、封面、DSP 听感与 DSD/Atmos 输出；Release 未开启剪裁。
