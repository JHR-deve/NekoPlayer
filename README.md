# NekoPlayer
<p align = "center">
<img width="256" height="256" alt="image" src="https://github.com/user-attachments/assets/5a60aa09-62f4-426e-bd4f-03c6af226620" />
</p>

基于 WinUI 3 的 Windows 桌面音乐播放器，支持本地、网易云音乐，兼顾无损播放、专业音频处理和动态歌词。

- **平台**：Windows 10 19041+ / Windows 11，仅 x64
- **技术栈**：C# / .NET 11 / WinUI 3（Windows App SDK 2.6.5）/ Win2D / SQLite / FFmpeg
- **许可证**：AGPL-3.0


## 下载与运行
从 [Releases](https://github.com/JHR-deve/NekoPlayer/releases) 下载 `NekoPlayer-vX.Y.Z-win-x64.setup.exe`，执行安装程序即可。也可以下载.zip进行构建开发


## 功能

### 音乐库浏览

- 按歌曲、艺术家、专辑、文件夹或收藏夹多维分类浏览
- 手动添加本地文件夹扫描，自动重新扫描实时同步文件变动
- 网易云全站搜索**音乐**与**歌单**\
<p align = "center">
<img width="500" alt="image" src="https://github.com/user-attachments/assets/09e6c0fa-e8ff-4933-84cb-2e4bee0b5e1e" 
 width="45%"> <img width="500"  alt="image" src="https://github.com/user-attachments/assets/9c69e80e-7fd6-47a9-b70a-180a053915d3" 
 width="45%">
</p>
- 空库支持拖放导入
- 以文件夹的形式个性化展示
- 自动识别账号创建的歌单
- 支持**缓存与批量缓存，缓存按设置转码为本地音频文件转码为MP4等**，默认尝试账号支持的最高来源音质；选择 FLAC 时，仅无损音源保存为 FLAC，有损音源回退 MP3
<p align = "center">
<img width="2327" height="1238" alt="image" src="https://github.com/user-attachments/assets/e76ba2cd-b7db-41be-815f-0eb493c54101" />
</p>

&nbsp;
### 网易云多账号管理

- 支持多个网易云账号登录，按账号和云端歌单组织曲库，以主账号处理vip播放权限与云端读写操作
- 搜索结果可收藏到自己创建的云端歌单；歌单内支持取消收藏和转移收藏夹
<p align = "center">
<img width="2333" height="416" alt="image" src="https://github.com/user-attachments/assets/faff76b1-eed5-46e7-9d7e-9dc319f3d15b" />
</p>


### 播放控制

- 播放、暂停、切歌、随机播放、顺序播放、单曲循环
- 无缝播放（Gapless），曲目间不留空隙
- 0.25–5× 倍速播放，变速不变调
- 自定义全局快捷键
- **音量图标右键选择输出设备**，按当前活动设备去重，输出模式在设置中单独管理
 

### 动态着色器背景与逐字歌词

- 7 种动态着色器背景（流体、PS3 XMB、旋转网格、液态流、渐变流动、波动、色彩共振），按封面取色实时渲染，支持背景光波、雾化等氛围效果，也可使用 **自定义图片背景**
<p align = "center">
<img width="2560" height="1392" alt="image" src="https://github.com/user-attachments/assets/35573b32-eabd-4d04-ad5d-2d853d5db3ca" />
</p>

&nbsp;
- 播放页逐字歌词动效：逐字点亮、字符浮动与缩放，换行采用流波弹簧、逐行错峰等缓动曲线（可调），歌词字号、颜色与透明度均可自定义
 <p align = "center">
 <img width="2560" height="1392" alt="image" src="https://github.com/user-attachments/assets/afb2ab7b-345c-403f-b8f6-b92bf4fe4426" />
 </p>

&nbsp;
- 独立桌面歌词窗口：逐字/逐行模式、双行显示（原文+翻译）、描边发光、雾化/飘雪/雨滴特效与自定义配色，锁定不挡操作
- 歌词翻译与音译：原文+翻译双语对照，兼容 TTML 双语歌词，内置本地发音音译引擎
 <p align = "center">
 <img width="2323" height="492" alt="image" src="https://github.com/user-attachments/assets/b512f5fe-17f4-4e76-b918-41eaad38cdcb" />
 </p>

&nbsp;
- 任务栏歌词与媒体控件：任务栏显示滚动歌词、实时频谱与播放控制
<p align = "center">
<img width="960" height="48" alt="image" src="https://github.com/user-attachments/assets/621f2a52-fa5f-4507-b3c3-6c62ee3b9d6c" />
</p>

&nbsp;
#### 自动配色与手动选色

**自动配色默认开启，手动关闭后会记住你的选择。** 切歌时，根据背景主色及其占比，从多个相近的配色池中挑选歌词颜色，优先避开上一首；差距过大时使用已选颜色按对比度兜底，不强行归到某一组。现有调色盘同步显示实际颜色，自动模式下不可手动编辑。遇到喜欢的配色可以点击（赞），不喜欢的可以点击（踩）
<p align = "center">
<img width="250"  alt="image" src="https://github.com/user-attachments/assets/56ad2875-aa08-47b0-bc51-9fbb5a30133e" />
</p>



**想自己决定歌词颜色，关闭「自动匹配」后直接使用调色盘。** 关闭时会恢复上一次手选色；自动匹配始终保留该手选色，不会覆盖它。配色复用原有歌词渲染，不增加遮罩、描边或额外图层。

自动配色的候选也经过了**人工逐组预览、多选筛选**：当前包含 24 组背景、120 种不同的已选颜色。只使用已选原始色值，不随机生成额外颜色。以下是筛选默认配色池时使用的独立调色工具，支持逐组勾选、歌词进度预览及保存；播放器运行时使用已经固化的筛选结果。

![歌词配色工坊：手动多选颜色并实时预览](docs/images/lyrics-color-workbench.png)

动态着色器按主色槽位估算配色，不逐帧读取画面；未播放歌词的透明度仍由歌词设置控制。

### 音乐信息与歌词

- 实时展示歌曲标题、创作者、专辑名、时长、采样率、码率、文件类型
- 支持自动匹配专辑封面与歌词
- 歌曲/专辑属性标签编辑：专辑艺术家、流派、作曲、作词、指挥、目录编号可编辑并参与搜索与排序，专辑属性支持批量保存（仅写入改动字段）
- 歌曲详情频谱视图：整曲声谱图，支持缩放、平移、悬停读数与双击跳转，游标跟随播放
<p align = "center">
<img width="700"  alt="image" src="https://github.com/user-attachments/assets/31cfeae3-ab9d-4bf4-970d-1c70e22e665f" />
</p>
&nbsp;
&nbsp;

### 播放统计

- **播放时长可与计算进云端账号**
- 总时长、曲目数、活跃天数、时段分布与 Top 歌曲/歌手/专辑
- 时间范围可选，含「全部时间」
<p align = "center">
<img width="150" alt="2e60870c0953a4cd3847131f78071209" src="https://github.com/user-attachments/assets/90c3e813-7383-44a3-b922-71a0dba5e0d8" 
 width="45%"> <img width="500" img width="2000"  alt="image" src="https://github.com/user-attachments/assets/fef342fd-a3b3-462a-b97d-9c8d06cce893" 
 width="45%">
</p>


### 界面体验

- 7 种界面语言（简体中文、英语、德语、西班牙语、日语、俄语、土耳其语），默认跟随系统语言
- Mica、Acrylic 等 3 种应用样式；系统默认、深色、浅色 3 套主题
- 程序字体可更换；歌词与桌面歌词默认跟随程序字体，可各自开启独立字体
- 集成 SMTC 系统媒体传输控件、托盘图标与任务栏缩略图按钮
- 单实例运行，二次启动激活已有窗口；支持命令行传入音频文件直接播放

## 专业音频处理\
<p align = "center">
<img width="400" alt="image" src="https://github.com/user-attachments/assets/f29cef95-eeee-4193-9ae9-ab82314eeb43" />
</p>

- **WASAPI 独占**：推送/事件两种驱动方式，绕过系统混音；独占格式自动协商与缓冲对齐重试；同格式换曲零设备交互
- **WASAPI 共享 / DirectSound**：源格式直传，采样率与声道转换交给音频引擎；跟随系统默认设备切换与热插拔，播放中静默换输出不中断
- **DSD**：DoP（独占模式下封装为 PCM 帧）与 Native（ASIO 原生位流）
- **ASIO**：自动枚举驱动并协商缓冲与采样率，支持原生 DSD 扩展（LSB1/MSB1/NER8）
- **5.1 多声道 PCM 输出**与 **Atmos（E-AC-3/JOC）HDMI 位流直通**（需兼容接收设备）
- **可靠性**：输出失效看门狗自动恢复并保持进度；曲尾按设备管线真实排空判定结束，不截尾音、不提前切歌；设备选择使用稳定端点 ID
- 支持 DSD、FLAC、WAV、MP3 等 12 种以上音乐格式
- 音频转换：WAV、FLAC、ALAC、MP3、AAC、OGG、OPUS，有损格式可指定码率
- 自定义十段均衡器（各频段增益与 Q 可调）与多种预设
- 卷积校正：绘制校正曲线（2–32 个可拖动控制点，支持保存、更新与删除命名预设）或导入耳机/房间校正 WAV 脉冲响应（IR），生成最小相位 FIR 实时卷积，按输出采样率自动重采样；支持按输出设备绑定独立校正曲线，插拔或切换输出设备时自动应用；编辑即时生效并自动保存，无音频输出时也可离线编辑草稿；编辑器内置 EQ 与卷积合成频响实时预览
- 统一前级增益：作用于 EQ 与卷积，手动设定或按合成频响峰值自动补偿（预留 1 dB 余量、归一至 −1 dB），避免校正提升造成削波
- 音量均一化：按 EBU R128 后台分析整曲响度，完成后平滑应用固定增益并缓存结果，不改文件、不压缩动态（目标 −24～−12 LUFS，默认 −18）
- 动态压限：动态范围压缩与限制，峰值保护上限可调
- 输出重采样：可指定目标采样率
- 声道与耳机效果：左右平衡、声道互换、单声道合并、耳机 Crossfeed、立体声宽度
- 音效总开关一键旁路全部音效；DoP / Native DSD 位流播放自动旁路并保留设置
- 全程 float64 高精度音频管线，24bit 源位透明处理

## 构建与开发

### 环境要求

| 项 | 要求 |
| --- | --- |
| 操作系统 | Windows 10 19041 或更高（构建目标 10.0.26100） |
| SDK | [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)（已验证 11.0.100） |
| 架构 | 仅 x64 |
| IDE | 可选。Visual Studio 2026+ 需装 WinUI 工作负载；只用 dotnet CLI 也完全够用 |
| C++ 工具链 | **仅当需要从源码重编音频引擎时**才需要，见下文 |

不需要 Windows SDK 独立安装，不需要私有 NuGet 源——所有依赖均来自 nuget.org。

### 目录结构

```
NekoPlayer/
├─ NekoPlayer.slnx              解决方案
├─ Directory.Build.props        共享构建属性（x64、legacy 排除）
├─ src/
│  ├─ NekoPlayer.App/           WinUI 3 主程序（非打包 WinExe）
│  ├─ NekoPlayer.Core/          平台无关核心层（为将来移动端预留，逐步下沉中）
│  ├─ NekoPlayer.Audio/         音频引擎子进程（FFmpeg + WASAPI/ASIO + DSP，NativeAOT）
│  ├─ NekoPlayer.Audio.Ipc/     主程序与引擎共享的 IPC 协议
│  └─ NekoPlayer.Audio.Analysis/ 音频分析子进程（响度/声谱）
├─ third_party/                 vendored 第三方源码（歌词库、Win2D 动效控件）
├─ native/                      FFmpeg / WavPack 原生 DLL 与许可证
├─ legacy/                      上游原始代码归档，不参与构建，供按需搬回参考
└─ docs/                        设计文档与变更记录
```

**进程模型**：主程序负责 UI、曲库与歌词；`AudioPlayer.exe` 负责解码与音频输出；`AudioAnalysisWorker.exe` 负责后台分析。三者通过命名管道 / 共享内存 IPC 通信，崩溃隔离。

### 构建与运行

```powershell
# 克隆
git clone https://github.com/JHR-deve/NekoPlayer.git
cd NekoPlayer

# 构建（Debug）
dotnet build src/NekoPlayer.App/NekoPlayer.App.csproj -c Debug -p:Platform=x64

# 运行
.\src\NekoPlayer.App\bin\x64\Debug\net11.0-windows10.0.26100.0\win-x64\NekoPlayer.exe

# 命令行直接播放某个文件（不入库的一次性播放）
.\...\NekoPlayer.exe "D:\Music\some.flac"
```

发布自包含绿色包：

```powershell
dotnet publish src/NekoPlayer.App/NekoPlayer.App.csproj -c Release -p:Platform=x64
# 产物：src\NekoPlayer.App\bin\x64\Release\net11.0-windows10.0.26100.0\win-x64\publish\
```

用 Visual Studio 的话，打开 `NekoPlayer.slnx`，把 `NekoPlayer.App` 设为启动项目，配置选 `Debug | x64`，F5 即可。

### 本地两套环境（务必区分）

开发机上同时存在两份可执行程序，用途不同、**不会互相同步**：

| | 开发版（Debug） | 发布快照（Release 绿色版） |
| --- | --- | --- |
| 路径 | `src\NekoPlayer.App\bin\x64\Debug\net11.0-windows10.0.26100.0\win-x64\NekoPlayer.exe` | `桌面\NekoPlayer-App\NekoPlayer.exe`（桌面快捷方式 **NekoPlayer** 指向这里） |
| 来源 | `dotnet build -c Debug` 每次构建覆盖 | 由某次 `dotnet publish -c Release` 的产物**手动复制**而来 |
| 用途 | 改代码后立刻验证 | 日常听歌、对照「发布版行为」 |
| 是否随代码更新 | **会**，构建即更新 | **不会**，是冻结快照，必须手动覆盖才更新 |
| 清理 `bin` 的影响 | 会被删掉，重新构建即可 | 不受影响，与仓库完全脱钩 |

**当前桌面快照对应 v1.0.0**，不含此后在 `来源` 分支上的修复。验证新改动请跑开发版；如果拖放、歌词之类的行为在两份里表现不一致，先确认自己打开的是哪一份——桌面快捷方式打开的永远是旧快照。

刷新桌面快照（确认 Release 验证通过后再做）：

```powershell
dotnet publish src/NekoPlayer.App/NekoPlayer.App.csproj -c Release -p:Platform=x64
$pub = "src\NekoPlayer.App\bin\x64\Release\net11.0-windows10.0.26100.0\win-x64\publish"
# 先关掉正在运行的快照实例，否则文件被占用
Get-Process NekoPlayer,AudioPlayer,AudioAnalysisWorker -EA SilentlyContinue | Stop-Process -Force
Copy-Item "$pub\*" "$env:USERPROFILE\Desktop\NekoPlayer-App\" -Recurse -Force
```

两份共用同一套用户数据（`文档\NekoPlayer\` 与 `%LOCALAPPDATA%\NekoPlayer\`），所以曲库、设置、播放统计是共享的；又因为单实例互斥，**同一时刻只能跑起一份**，后启动的会把激活请求转发给已在运行的那份然后退出。看到「启动后进程立刻消失」通常就是这个原因，不是崩溃。

### 音频引擎二进制

`src/NekoPlayer.Audio/prebuilt/AudioPlayer.exe` 与 `src/NekoPlayer.Audio.Analysis/prebuilt/AudioAnalysisWorker.exe` 是与当前源码一致的 **NativeAOT 预编译产物**，构建时自动拷到输出目录。这样克隆仓库后无需 C++ 工具链即可直接运行。

**改动了引擎源码后必须重新发布**，否则跑的还是旧二进制。重编需要 Visual Studio Build Tools 的「使用 C++ 的桌面开发」工作负载（NativeAOT 依赖 MSVC 链接器）：

```powershell
dotnet publish src/NekoPlayer.Audio/NekoPlayer.Audio.csproj -c Release -r win-x64 -p:Platform=x64 -o src/NekoPlayer.Audio/prebuilt
dotnet publish src/NekoPlayer.Audio.Analysis/AudioAnalysisWorker.csproj -c Release -r win-x64 -o src/NekoPlayer.Audio.Analysis/prebuilt
```

发布后请把 exe 与同名 `.hash` 文件一起提交。

### 常见问题

**`dotnet restore` 报 `Value cannot be null. (Parameter 'path1')`**
进程环境缺少 `ProgramFiles(x86)` 等变量（常见于精简过的 CI / 服务 shell），NuGet 拼机器级配置路径时拿到 null。补齐变量并关掉缓存了旧环境的 MSBuild 常驻节点：

```powershell
${env:ProgramFiles(x86)} = "C:\Program Files (x86)"
$env:ProgramFiles = "C:\Program Files"
dotnet build-server shutdown
```

**XAML 编译器报 `WMC9999` 且提示找不到 ErrorMessages 资源**
这是编译器在中文区域下格式化错误消息时自身崩了，真实错误被吞掉。去看 `src/NekoPlayer.App/obj/.../output.json` 里的 `MSBuildLogEntries`，里面有真正的绑定错误和文件行号。

**启动即崩，事件查看器显示 `Microsoft.UI.Xaml.dll` + `0x80073D54`**
非打包进程没有包标识，调用了打包专属 WinRT API。语言覆盖要用 `Microsoft.Windows.Globalization.ApplicationLanguages`，不是 `Windows.Globalization.ApplicationLanguages`；数据路径走 `Helper/AppPaths.cs`，不要用 `ApplicationData.Current`。

### 开发约定

详见 [AGENTS.md](AGENTS.md)，要点：

- **行尾统一 CRLF**，不要混用 LF
- **XAML 绑定一律用 `x:Bind`**，禁止新增 `{Binding}`、`ElementName`/`DataContext` 等反射绑定（发布会剪裁）
- **本地化**：`ToolUtils.GetString` 只能用独立资源键（如 `DspAutoPreamp`），不能用 `Foo.Header` 这类 `x:Uid` 属性名；新增取词要同步补齐 `src/NekoPlayer.App/Strings/` 下全部 7 种语言
- **保持 MVVM**：状态与命令放 ViewModel，视图只负责布局与交互转发
- **曲库迁移**统一从 `LibraryDatabaseMigration.OpenAsync` 进入，结构或数据改写要递增 `CurrentVersion`
- **功能变更**在 `docs/Changelog.md` 顶部追加一条记录
- 提交前做与改动风险相称的验证；涉及 UI 的改动要实际跑起来看，"能编译"不等于完成

### 协作流程

`master` 是稳定线，与已发布的 Release 保持一致，**不直接在其上开发**。日常开发在长期开发分支 **`来源`** 上进行。

1. 从 `来源` 开自己的特性分支：`git checkout 来源 && git pull && git checkout -b feat/your-feature`
2. 提交信息用中文，说清楚「为什么」而不只是「改了什么」
3. 功能做完后**统一提 PR 到 `来源`**，不要逐次直推；PR 说明改动范围、验证方式与未覆盖的盲区
4. 涉及音频引擎、IPC 协议、曲库结构的改动请在 PR 里显式标注，这些是三进程共用契约
5. `来源` 累积到一个阶段后，再统一提 PR 合入 `master` 并决定是否发版

### 已知待办

- 平台无关核心层尚未完全下沉到 `NekoPlayer.Core`（为将来移动端宿主预留）
- 代码命名空间仍为 `WinUIMusicPlayer`，待统一改名
- Release 目前**未开启剪裁**（`PublishTrimmed=false`）；开启前需要逐项验证 x:Bind 绑定链在剪裁后仍然保留
- `legacy/` 中的上游代码尚未清理，保留供参考

## 许可证与致谢

本项目采用 **AGPL-3.0**，全文见 [LICENSE](LICENSE)。

基于 [Johnwikix/original-sound-hq-player](https://github.com/Johnwikix/original-sound-hq-player)（AGPL-3.0）二次开发，感谢原作者的音频引擎与界面工作。

主要第三方组件：

| 组件 | 用途 | 许可证 |
| --- | --- | --- |
| [FFmpeg](https://ffmpeg.org/) 9.0.1（音频最小化构建） | 解码 / 重采样 / 转码 | LGPL-2.1+ |
| [WavPack](https://www.wavpack.com/) | DSD / WavPack 解码 | BSD |
| [Lyricify.Lyrics.Helper](https://github.com/WXRIW/Lyricify-Lyrics-Helper) | 歌词解析与在线搜索 | Apache-2.0 |
| [Windows App SDK](https://github.com/microsoft/WindowsAppSDK) / WinUI 3 | UI 框架 | MIT |
| [Win2D](https://github.com/microsoft/Win2D) / ComputeSharp | 着色器与动效渲染 | MIT |
| [CommunityToolkit](https://github.com/CommunityToolkit) | MVVM 与控件 | MIT |
| [sqlite-net](https://github.com/praeclarum/sqlite-net) | 曲库存储 | MIT |
| [atldotnet](https://github.com/Zeugma440/atldotnet) | 音频元数据读写 | MIT |
| [Serilog](https://github.com/serilog/serilog) | 本地日志 | Apache-2.0 |

随包分发的许可证全文位于程序目录 `Licenses\`。
