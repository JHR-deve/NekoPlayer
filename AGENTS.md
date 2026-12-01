# 项目约定

## 分支与提交

- `master` 与已发布的 Release 保持现状，**不直接在其上开发、不直接推送**。
- 日常开发在长期开发分支 `来源` 上进行；协作者从 `来源` 开自己的特性分支。
- **不要每改一点就提交/推送一次。** 一轮工作做完后先在本地累积，**等用户明确说「提交 PR」时才推送并提 PR**。用户未开口前不 push、不建 PR。
- PR 里说明改动范围、验证方式与未覆盖的盲区。
- 未经用户明确要求，不合并到 master、不发布 Release、不改动已发布产物。

## 工程结构

- 新工程在 `src/`：`NekoPlayer.App`（WinUI 主程序）、`NekoPlayer.Core`（平台无关核心，逐步下沉）、`NekoPlayer.Audio`（音频引擎子进程）、`NekoPlayer.Audio.Ipc`（共享协议）、`NekoPlayer.Audio.Analysis`（分析子进程）。
- 主程序代码命名空间暂仍为 `WinUIMusicPlayer`，统一改名前不要在新文件里混用两套命名空间。

## 非打包交付

- 本应用是非打包 WinUI 3 程序（`WindowsPackageType=None`），进程没有包标识。禁止使用依赖打包身份的 API：
  - 数据路径统一走 `Helper/AppPaths.cs`，不要用 `ApplicationData.Current`。
  - 语言覆盖用 `Microsoft.Windows.Globalization.ApplicationLanguages`，不要用 `Windows.Globalization.ApplicationLanguages`（会崩，HRESULT 0x80073D54）。
  - 随包资源按 `AppContext.BaseDirectory` 拼文件路径读取，不要用 `StorageFile.GetFileFromApplicationUriAsync` + `ms-appx:///`。
- 新增随包文件必须在 `NekoPlayer.App.csproj` 显式声明 `CopyToOutputDirectory`/`CopyToPublishDirectory`，Content 默认不进输出。

## 本地两套环境

- **开发版**：`src/NekoPlayer.App/bin/x64/Debug/net11.0-windows10.0.26100.0/win-x64/NekoPlayer.exe`，`dotnet build` 即更新。验证任何改动都跑这一份。
- **发布快照**：`D:\NekoPlayer\NekoPlayer-App\`（桌面快捷方式 NekoPlayer 指向此处），是某次 Release publish 产物的手动副本，**不随代码更新**，当前对应 v1.0.0。
- 报告或复现问题时必须先确认是哪一份；两份行为不一致优先怀疑快照过旧，不要据此判断代码有 bug。
- 两份共用用户数据目录，且单实例互斥：同时只能跑一份，后启动者转发激活后退出（表现为「进程立刻消失」，非崩溃）。

## 文件格式

- WinUI 项目中的代码、XAML、配置和文档编辑统一使用 Windows CRLF (\r\n) 行尾，不要混用 LF。

## WinUI 本地化：避免重复出现资源键直出

- `ToolUtils.GetString` 的调用使用独立、无属性后缀的资源键，例如 `DspAutoPreamp`；在各语言 `src/NekoPlayer.App/Strings/*/Resources.resw` 中定义同名资源。
- `DspAutoPreamp.Header`、`SomeLabel.Text` 等是供 `x:Uid` 属性本地化使用的资源名，不能直接作为本项目 `GetString` 的参数。此前反复出现界面显示原始键名的问题，修改 UI 时务必检查这一点。
- 控件移除 `x:Uid`、改用代码或 `x:Bind` 取词时，同步新增或改用独立资源键，不要直接复制原属性资源名。
- 提交修改前静态检查新增的 `GetString` 调用与全部语言资源是否匹配。构建成功不能证明运行时资源解析正确。

## 曲库迁移与备份

- 曲库建表、增列、批量重写和关系迁移统一从 `LibraryDatabaseMigration.OpenAsync` 进入。新增大规模数据库结构变更或数据改写时（包括仅改变行数据的迁移），必须递增 `LibraryDatabaseMigration.CurrentVersion`，同时保留各业务迁移自己的幂等条件。
- `PRAGMA main.user_version` 由统一入口在全部迁移和完整性检查成功后提交。新增迁移应在隔离旧库上验证备份可独立恢复、失败后重启可继续，以及同代重启不会重复备份。

## 发布剪裁与 XAML 绑定

- 新增或修改 XAML 绑定统一使用编译期可追踪的 `x:Bind`；禁止新增 `{Binding ...}`、`ElementName`/`DataContext` 运行时路径等基于反射的绑定，修改到旧写法时同步替换。
- DataTemplate 需要调用页面 ViewModel 命令时，沿用 `Music.PlayCommand`、`FolderCommands` 的模式：在数据项暴露可 `x:Bind` 的命令入口，由共享命令经 DI 调用对应 ViewModel；不要依赖页面 `DataContext` 或模板外元素名称解析。
- 提交前静态检查本次修改的 XAML 不含 `{Binding ...}`，并使用全新输出目录执行 Release/x64 剪裁发布及相关运行验证，不得把既有 AppX 或旧 DLL 当作本次证据；Debug 未剪裁，不能证明命令、转换器、Behavior 或模板成员在发布产物中仍然保留。
- 若功能仅在 Release 失效，先对比剪裁后的 AppX 程序集与源码绑定链，确认成员是否被移除，再决定修复或回滚；不得只用 Debug 回归代替发布验证。

## UI 风格

- 以用户当前布局为基准，保持 MVVM；设置状态和命令放在 ViewModel，视图负责布局和交互转发。
- SettingsCard 中并列的开关与数值输入优先同一行、垂直居中；不要给横向使用的 ToggleSwitch 添加 Header 导致卡片增高或标题重叠。

## 跨页面 MVVM 与桌面任务栏控件

- 新增或改造桌面歌词、任务栏媒体控件时，状态、命令和输入值必须复用现有 ViewModel；优先使用 `x:Bind` 的 `OneWay`/`TwoWay` 绑定，不在代码后置复制一份状态。事件处理器只转发指针、滚轮等交互到 ViewModel，控件命令沿用 `MainPage` 和 `PlaybackCommands` 的现有入口。
- 窗口使用 `Show(false)`、不激活显示或改为任务栏 `WS_CHILD` 后，不能依赖 `Window.Activated` 触发 `x:Bind` 初始化；构造完成后必须显式初始化绑定，并在关闭时停止跟踪，保证按钮命令、图标状态和双向输入仍可用。
- 同类控件优先复用 `View/MainPage.xaml` 的命令、图标转换器、Slider 范围和交互语义，保持透明背景、尺寸、间距、悬停行为一致；音量图标是状态展示时保持纯图标，不额外制造平行按钮或弹出层。
- `src/NekoPlayer.Audio/prebuilt/AudioPlayer.exe` 与 `src/NekoPlayer.Audio.Analysis/prebuilt/AudioAnalysisWorker.exe` 是与源码一致的 NativeAOT 预编译产物，构建时拷贝到输出目录。**改动引擎源码后必须手动重新 publish 到对应 prebuilt 目录**（需要 MSVC 工具链），否则运行的仍是旧二进制；发布后把 exe 与同名 `.hash` 一起提交。

## 功能变更记录（docs/Changelog.md）

- 每次功能修改（新功能、行为变更、默认值调整、面向用户的修复）在 `docs/Changelog.md` 顶部追加一条记录，方便 review；全部变更共用这一个文件，不按主题或日期另开新篇。
- 条目尽量简洁：`## 日期 标题` + 每个改动一行（文件 + 做了什么），仅在对 review 有影响时补充兼容性/验证说明（如默认值变更是否影响存量用户）。
- 纯注释、格式化、构建脚本等不改变运行行为的修改不记录。

## 默认代码质量与审查标准

后续功能实现、修复、重构和 code review 默认执行以下高标准，无需用户重复提醒。审查必须覆盖功能正确性、重构方案设计、性能、内存分配和代码可读性；按风险投入验证，不以“能编译”或“已拆分类”作为完成标准。

- **功能正确性**：沿真实调用链核对行为与兼容性，覆盖正常流程、空状态、失败、取消、重试、并发及启动中退出。多入口命令应统一可用条件和执行守卫；显式 Play/Pause 等用户意图不能因去重或单飞机制被静默丢弃。
- **重构设计**：先明确职责、依赖方向、状态来源和资源所有权，再确定拆分边界。保持 MVVM 和单一状态源；避免只搬移代码却继续隐藏依赖或副作用。构造函数保持轻量，服务启动与停止显式管理；优先构造注入，必要的延迟解析集中在明确边界并说明原因。
- **异步与生命周期**：UI 属性、绑定集合和命令通知必须在 UI 线程发布。取消等待不等于底层工作已停止；退出需要处理在途任务、迟到回调、订阅解绑和依赖释放顺序。清理应幂等，单项失败不能跳过其他资源；后台任务必须有明确的异常观察与收尾责任。
- **性能**：检查 UI 线程阻塞、重复 I/O、扫描复杂度、事件风暴、队列背压和不必要的启动工作。关闭功能时核对其后台活动是否也停止。区分冷路径与热路径，优先解决可感知延迟和规模增长问题，不为微优化引入不必要的复杂度。
- **内存分配**：检查热路径的闭包、装箱、LINQ/匿名对象、字符串和集合复制，以及定时器、CTS、事件订阅、原生句柄和缓冲区的生命周期。Span/Memory/ArrayPool 仅在收益明确且所有权、线程与异步边界安全时使用；池化缓冲区必须可靠归还。区分短期分配、长期保留与实际泄漏，没有测量不得宣称零分配或具体收益比例。
- **可读性**：命名准确、控制流清楚、方法职责集中；避免在一行压缩多个状态变更或清理操作。注释解释约束和原因，并随实现同步更新；移除迁移后无效的状态、重复守卫、过时注释和无用依赖。
- **验证证据**：运行与改动风险相称的构建、回归或最小复现。测试桩应保留真实边界的异步时序、线程切换、属性/集合通知与失败行为；涉及 WinUI、IPC、文件监视或原生资源时，桩测试通过不能代替集成验证。性能结论注明场景与测量依据，未执行的设备/UI 验证明确列出。
- **审查输出**：按严重性报告可定位、可复现或有完整调用链证据的问题，给出文件位置、触发条件、影响和修复方向。区分本次引入的回归、既有问题与设计建议；不得为了覆盖维度而凑问题。说明已执行验证及剩余盲区。仅请求 review 时默认交付审查结果，生产代码修复按用户授权范围执行。
