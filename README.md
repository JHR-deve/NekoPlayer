<div align="center">

<img width="200" height="200" alt="image" src="https://github.com/user-attachments/assets/5a60aa09-62f4-426e-bd4f-03c6af226620" />

# NekoPlayer

[![Release](https://img.shields.io/github/v/release/JHR-deve/NekoPlayer?style=flat&color=8234E9)](https://github.com/JHR-deve/NekoPlayer/releases/latest) [![Windows 10 / 11 x64](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078D4?style=flat)](#下载与运行) [![License](https://img.shields.io/github/license/JHR-deve/NekoPlayer?style=flat&color=24905C)](./LICENSE) [![官网](https://img.shields.io/badge/website-NekoPlayer-5865F2?style=flat)](https://jhr-deve.github.io/NekoPlayer/)

[下载与运行](#下载与运行) · [动态背景与歌词](#动态着色器背景与逐字歌词) · [专业音频处理](#专业音频处理) · [构建与开发](#构建与开发)

基于 WinUI 3 的 Windows 桌面音乐播放器，支持本地、网易云音乐，兼顾无损播放、专业音频处理和动态歌词。

**系统要求**：Windows 10 19041+ / Windows 11，仅 x64<br/>
**技术栈**：C# / .NET 11 / WinUI 3（Windows App SDK 2.6.5）/ Win2D / SQLite / FFmpeg

</div>

---

## 下载与运行

前往 [最新版本](https://github.com/JHR-deve/NekoPlayer/releases/latest) 下载 `NekoPlayer-vX.Y.Z-win-x64-setup.exe` 安装包，或下载 `NekoPlayer-vX.Y.Z-win-x64.zip` 后解压运行。

[![GitHub Releases 总下载量](https://img.shields.io/github/downloads/JHR-deve/NekoPlayer/total?style=flat&label=downloads&color=4C9B12)](https://github.com/JHR-deve/NekoPlayer/releases) · [更新日志](./docs/Changelog.md)

---

## 功能

### 音乐库浏览

- 按歌曲、艺术家、专辑、文件夹或收藏夹多维分类浏览
- 手动添加本地文件夹扫描，自动重新扫描实时同步文件变动
- 网易云全站搜索**音乐**与**歌单**

<p align="center">
  <img width="46%" alt="image" src="https://github.com/user-attachments/assets/09e6c0fa-e8ff-4933-84cb-2e4bee0b5e1e" />
  &nbsp;&nbsp;
  <img width="46%" alt="image" src="https://github.com/user-attachments/assets/9c69e80e-7fd6-47a9-b70a-180a053915d3" />
</p>

- 空库支持拖放导入
- 以文件夹的形式个性化展示
- 自动识别账号创建的歌单
- 支持**缓存与批量缓存，缓存按设置转码为本地音频文件转码为MP4等**，默认尝试账号支持的最高来源音质；选择 FLAC 时，仅无损音源保存为 FLAC，有损音源回退 MP3

<p align="center">
  <img width="92%" alt="image" src="https://github.com/user-attachments/assets/e76ba2cd-b7db-41be-815f-0eb493c54101" />
</p>

---

### 网易云多账号管理

- 支持多个网易云账号登录，按账号和云端歌单组织曲库，以主账号处理vip播放权限与云端读写操作
- 搜索结果可收藏到自己创建的云端歌单；歌单内支持取消收藏和转移收藏夹

<p align="center">
  <img width="92%" alt="image" src="https://github.com/user-attachments/assets/faff76b1-eed5-46e7-9d7e-9dc319f3d15b" />
</p>

---

### 播放控制

- 播放、暂停、切歌、随机播放、顺序播放、单曲循环
- 无缝播放（Gapless），曲目间不留空隙
- 0.25–5× 倍速播放，变速不变调
- 自定义全局快捷键
- **音量图标右键选择输出设备**，按当前活动设备去重，输出模式在设置中单独管理

---

### 动态着色器背景与逐字歌词

- 7 种动态着色器背景（流体、PS3 XMB、旋转网格、液态流、渐变流动、波动、色彩共振），按封面取色实时渲染，支持背景光波、雾化等氛围效果，也可使用 **自定义图片背景**

<p align="center">
  <img width="92%" alt="image" src="https://github.com/user-attachments/assets/35573b32-eabd-4d04-ad5d-2d853d5db3ca" />
</p>

- 播放页逐字歌词动效：逐字点亮、字符浮动与缩放，换行采用流波弹簧、逐行错峰等缓动曲线（可调），歌词字号、颜色与透明度均可自定义

<p align="center">
  <img width="92%" alt="image" src="https://github.com/user-attachments/assets/afb2ab7b-345c-403f-b8f6-b92bf4fe4426" />
</p>

- 独立桌面歌词窗口：逐字/逐行模式、双行显示（原文+翻译）、描边发光、雾化/飘雪/雨滴特效与自定义配色，锁定不挡操作
- 歌词翻译与音译：原文+翻译双语对照，兼容 TTML 双语歌词，内置本地发音音译引擎

<p align="center">
  <img width="92%" alt="image" src="https://github.com/user-attachments/assets/b512f5fe-17f4-4e76-b918-41eaad38cdcb" />
</p>

- 任务栏歌词与媒体控件：任务栏显示滚动歌词、实时频谱与播放控制

<p align="center">
  <img width="75%" alt="image" src="https://github.com/user-attachments/assets/621f2a52-fa5f-4507-b3c3-6c62ee3b9d6c" />
</p>

#### 自动配色与手动选色

**自动配色默认开启，手动关闭后会记住你的选择。** 切歌时，根据背景主色及其占比，从多个相近的配色池中挑选歌词颜色，优先避开上一首；差距过大时使用已选颜色按对比度兜底，不强行归到某一组。现有调色盘同步显示实际颜色，自动模式下不可手动编辑。遇到喜欢的配色可以点击（赞），不喜欢的可以点击（踩）

<p align="center">
  <img width="260" alt="image" src="https://github.com/user-attachments/assets/56ad2875-aa08-47b0-bc51-9fbb5a30133e" />
</p>

**想自己决定歌词颜色，关闭「自动匹配」后直接使用调色盘。** 关闭时会恢复上一次手选色；自动匹配始终保留该手选色，不会覆盖它。配色复用原有歌词渲染，不增加遮罩、描边或额外图层。

自动配色的候选也经过了**人工逐组预览、多选筛选**：当前包含 24 组背景、120 种不同的已选颜色。只使用已选原始色值，不随机生成额外颜色。以下是筛选默认配色池时使用的独立调色工具，支持逐组勾选、歌词进度预览及保存；播放器运行时使用已经固化的筛选结果。

<p align="center">
  <img width="92%" alt="歌词配色工坊：手动多选颜色并实时预览" src="docs/images/lyrics-color-workbench.png" />
</p>

动态着色器按主色槽位估算配色，不逐帧读取画面；未播放歌词的透明度仍由歌词设置控制。

---

### 音乐信息与歌词

- 实时展示歌曲标题、创作者、专辑名、时长、采样率、码率、文件类型
- 支持自动匹配专辑封面与歌词
- 歌曲/专辑属性标签编辑：专辑艺术家、流派、作曲、作词、指挥、目录编号可编辑并参与搜索与排序，专辑属性支持批量保存（仅写入改动字段）
- 歌曲详情频谱视图：整曲声谱图，支持缩放、平移、悬停读数与双击跳转，游标跟随播放

<p align="center">
  <img width="72%" alt="image" src="https://github.com/user-attachments/assets/31cfeae3-ab9d-4bf4-970d-1c70e22e665f" />
</p>

---

### 播放统计

- **播放时长可与计算进云端账号**
- 总时长、曲目数、活跃天数、时段分布与 Top 歌曲/歌手/专辑
- 时间范围可选，含「全部时间」

<p align="center">
  <img width="22%" alt="2e60870c0953a4cd3847131f78071209" src="https://github.com/user-attachments/assets/90c3e813-7383-44a3-b922-71a0dba5e0d8" />
  &nbsp;&nbsp;
  <img width="68%" alt="image" src="https://github.com/user-attachments/assets/fef342fd-a3b3-462a-b97d-9c8d06cce893" />
</p>

---

### 界面体验

- 7 种界面语言（简体中文、英语、德语、西班牙语、日语、俄语、土耳其语），默认跟随系统语言
- Mica、Acrylic 等 3 种应用样式；系统默认、深色、浅色 3 套主题
- 程序字体可更换；歌词与桌面歌词默认跟随程序字体，可各自开启独立字体
- 集成 SMTC 系统媒体传输控件、托盘图标与任务栏缩略图按钮
- 单实例运行，二次启动激活已有窗口；支持命令行传入音频文件直接播放

---

## 专业音频处理

<p align="center">
  <img width="420" alt="专业音频处理" src="https://github.com/user-attachments/assets/f29cef95-eeee-4193-9ae9-ab82314eeb43" />
</p>

### 输出引擎与格式

- **WASAPI 独占**：支持推送/事件模式绕过系统混音，自动协商独占格式与缓冲对齐，同格式切歌零设备重建
- **WASAPI 共享 / DirectSound**：源格式直传，跟随系统默认设备切换与热插拔，播放中切换设备不中断
- **ASIO / DSD**：支持 ASIO 驱动自动枚举、DoP（独占 PCM 封装）与 Native DSD 原生位流（LSB1/MSB1/NER8）
- **多声道输出**：支持 5.1 多声道 PCM 与 Atmos（E-AC-3/JOC）HDMI 位流直通
- **格式与转码**：支持 DSD、FLAC、WAV、MP3 等 12 种以上格式播放；内置 WAV、FLAC、ALAC、MP3、AAC、OGG、OPUS 音频转换
- **播放稳定性**：输出异常看门狗自动恢复进度，按设备管线真实排空判定曲末，不截尾音

### DSP 与音效管线

- **高精度管线**：全程 `float64` 处理，24-bit 源位透明；支持一键旁路，DoP / Native DSD 播放时自动旁路并保留配置
- **十段均衡器与卷积校正**：支持自定义十段 EQ（增益与 Q 可调）、绘制 2–32 点校正曲线或导入 WAV 脉冲响应（IR）生成最小相位 FIR 实时卷积；可按输出设备绑定独立曲线，附带 EQ + 卷积合成频响预览
- **前级增益与响度均一化**：支持手动或按合成频响峰值自动补偿前级增益（归一至 −1 dB）；内置 EBU R128 整曲响度分析与缓存（目标 −24～−12 LUFS）
- **动态与声场调节**：支持动态压限、输出重采样、左右平衡、声道互换、单声道合并、耳机 Crossfeed 与立体声宽度

---

## 其他特性

- **外置字体导入**：自动识别 `文档\NekoPlayer\Fonts\` 中的 `.ttf` / `.otf` / `.ttc` 字体，在「设置 → 常规 → 外置字体」支持一键导入与刷新，无需管理员权限
- **界面比例缩放**：支持 `Alt + +`（放大）、`Alt + -`（缩小）、`Alt + 0`（重置）在 80%–150% 间整体缩放界面，均可在快捷键设置中自定义
- **应用内更新**：自动检测 GitHub Releases 新版本（支持 ETag 缓存与网页重定向回退），便携/安装版采用版本目录与试启动失败回退机制

### 数据目录

| 内容 | 默认路径 |
| :--- | :--- |
| 曲库数据库、设置、日志 | `文档\NekoPlayer\` |
| 外置用户字体 | `文档\NekoPlayer\Fonts\` |
| 封面与音频缓存 | `%LOCALAPPDATA%\NekoPlayer\` |

---

## 构建与开发

[![官网部署状态](https://img.shields.io/github/actions/workflow/status/JHR-deve/NekoPlayer/website.yml?branch=master&label=website%20deploy&style=flat)](https://github.com/JHR-deve/NekoPlayer/actions/workflows/website.yml)

### 环境要求

| 项 | 要求 |
| :--- | :--- |
| 操作系统 | Windows 10 19041+ / Windows 11（仅 x64） |
| SDK | [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) |
| C++ 工具链 | 仅在修改并重编 NativeAOT 音频引擎时需要 |

### 目录结构

```text
NekoPlayer/
├─ NekoPlayer.slnx               解决方案
├─ Directory.Build.props         共享构建属性
├─ src/
│  ├─ NekoPlayer.App/            WinUI 3 主程序（非打包 x64）
│  ├─ NekoPlayer.Launcher/       版本目录启动器与更新切换器
│  ├─ NekoPlayer.Installer/      WPF 单文件安装与卸载向导
│  ├─ NekoPlayer.Core/           平台无关核心层
│  ├─ NekoPlayer.Sources.Netease/ 网易云音乐源客户端
│  ├─ NekoPlayer.Audio/          NativeAOT 音频引擎子进程（含 prebuilt）
│  ├─ NekoPlayer.Audio.Ipc/      进程间 IPC 协议
│  └─ NekoPlayer.Audio.Analysis/ NativeAOT 音频分析子进程（含 prebuilt）
├─ third_party/                  第三方源码（Lyricify、AnimatedWin2dControls）
├─ native/                       FFmpeg / WavPack 原生库与许可
├─ tools/                        打包与辅助脚本（Publish-Portable / Publish-Installer）
└─ docs/                         变更记录与设计文档
```

### 常用命令

```powershell
# 克隆并构建开发版
git clone https://github.com/JHR-deve/NekoPlayer.git
cd NekoPlayer
dotnet build src/NekoPlayer.App/NekoPlayer.App.csproj -c Debug -p:Platform=x64

# 运行开发版
.\src\NekoPlayer.App\bin\x64\Debug\net11.0-windows10.0.26100.0\win-x64\NekoPlayer.exe

# 构建便携包与单文件安装程序（含 SHA256SUMS.txt）
.\tools\Publish-Installer.ps1 -OutputDirectory artifacts\release
```

修改 `NekoPlayer.Audio` 或 `NekoPlayer.Audio.Analysis` 源码后，重新发布预编译二进制到 `prebuilt/`：

```powershell
dotnet publish src/NekoPlayer.Audio/NekoPlayer.Audio.csproj -c Release -r win-x64 -p:Platform=x64 -o src/NekoPlayer.Audio/prebuilt
dotnet publish src/NekoPlayer.Audio.Analysis/AudioAnalysisWorker.csproj -c Release -r win-x64 -o src/NekoPlayer.Audio.Analysis/prebuilt
```

更多编码与提交约定见 [AGENTS.md](AGENTS.md) 与 [docs/Changelog.md](docs/Changelog.md)。

---

## 许可证与致谢

本项目采用 **AGPL-3.0** 协议开源，全文见 [LICENSE](LICENSE)。

基于 [Johnwikix/original-sound-hq-player](https://github.com/Johnwikix/original-sound-hq-player)（AGPL-3.0）二次开发，感谢原作者的音频引擎与界面工作。

感谢 [Gemini](https://github.com/gemini-code-assist) 协助调整播放器界面。

| 主要第三方组件 | 用途 | 许可证 |
| :--- | :--- | :--- |
| [FFmpeg](https://ffmpeg.org/) 9.0.1（音频最小化构建） | 解码 / 重采样 / 转码 | LGPL-2.1+ |
| [WavPack](https://www.wavpack.com/) | DSD / WavPack 解码 | BSD |
| [Lyricify.Lyrics.Helper](https://github.com/WXRIW/Lyricify-Lyrics-Helper) | 歌词解析与在线搜索 | Apache-2.0 |
| [Windows App SDK](https://github.com/microsoft/WindowsAppSDK) / WinUI 3 | UI 框架 | Microsoft Software License |
| [Win2D](https://github.com/microsoft/Win2D) / ComputeSharp | 着色器与动效渲染 | MIT |
| [CommunityToolkit](https://github.com/CommunityToolkit) | MVVM 与控件 | MIT |
| [sqlite-net](https://github.com/praeclarum/sqlite-net) | 曲库存储 | MIT |
| [atldotnet](https://github.com/Zeugma440/atldotnet) | 音频元数据读写 | MIT |
| [Serilog](https://github.com/serilog/serilog) | 本地日志 | Apache-2.0 |
