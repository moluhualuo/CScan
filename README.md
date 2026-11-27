# CScan — Windows 磁盘与内存占用分析工具

仓库名：`cscan`。使用 C# / WinForms / .NET Framework 开发，支持磁盘空间分析、Treemap、进程内存占用扫描与确认式回收站操作。

空间分析工具，扫描默认只读，不会自动清理。GUI 的“空间占用图”支持选中项目后确认移入回收站；控制台版保持只读。
清理由用户自行决定:工具把可清理项和 PowerShell 命令列出来,执行与否、何时执行都由用户手动完成。

## 目录结构

```
cscan/
├─ README.md          ← 本文件
├─ src/               源码
├─ build/             可执行程序与启动脚本
├─ docs/              文档
├─ reports/           运行输出样例(html/csv)
├─ shots/             开发过程截图
├─ scripts/debug/     调试辅助脚本
└─ archive/           旧版本与过程日志(可安全清理)
```

详见 `docs/STRUCTURE.md`。

## 文件说明

| 文件 | 说明 |
|---|---|
| `build/CScan.exe` | 控制台版主程序(.NET Framework 4.x,Windows 自带运行时,无需安装任何环境) |
| `build/CScan.bat` | 双击运行控制台版,扫描完自动用浏览器打开报告 |
| `build/CScanGUI_v3.exe` | GUI 版主程序(当前最新) |
| `src/CScan.cs` | 控制台版源码(110 个扫描位置) |
| `src/CScanUI.cs` | GUI 版源码(179 个扫描位置、空间图和确认式删除) |
| `src/DiskUsageScanner.cs` | 目录层级快照、大小汇总与按需读取文件明细 |
| `src/TreemapControl.cs` | 按大小分配矩形面积的空间占用图 |
| `reports/cscan_report.html` | 运行后生成的报告,浏览器查看 |
| `reports/cscan_report.csv` | 运行后生成的明细,Excel 可打开 |

> GUI 版由 `CScanUI.cs`、`DiskUsageScanner.cs`、`TreemapControl.cs`、`RecycleBinAction.cs`、`MemoryScanner.cs` 编译,控制台版由 `CScan.cs` 编译,两者分别维护扫描与分类代码。
> GUI 版目标更全(多出显卡缓存、系统日志、浏览器深度缓存、开发/应用缓存等),详见下方「扫描位置」。
> 旧的 `CScanGUI.exe / _new / _v2`、旧 GUI 主程序与带「一键清理」的源码备份已移入 `archive/`。

## 用法

### 内存占用扫描

当前内存功能构建为 `build/CScanGUI_memory.exe`（旧版 EXE 被运行中的进程占用）。可用 `scripts\build_gui.bat build\CScanGUI_memory.exe` 重新编译。

GUI 新增“内存占用”页：首次进入自动读取系统物理内存总量、已用、可用与使用率，并列出各进程的名称、PID、工作集和专用内存。默认按工作集从大到小排序，点击列头可切换排序，输入进程名或 PID 可筛选，点击“扫描 / 刷新内存”更新快照。

工作集包含共享物理页，不能把各进程工作集直接相加当作系统已用内存；专用内存是 Private Bytes，不等于独占物理内存。受限或已退出进程会标记状态，无法读取的值显示“—”。内存扫描仅读取占用信息。

实现位于 `src/MemoryScanner.cs`，编译请运行 `scripts/build_gui.bat`；验证运行 `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test_treemap.ps1 -IncludeUi`。

```
CScan.exe              # 报告生成到 exe 所在目录
CScan.exe D:\out       # 指定报告输出目录
```

扫描耗时取决于目录数量和访问权限。GUI 深度扫描会缓存 C 盘目录汇总,复用到常见位置明细、空间占用图和大文件列表;扫描过程中可取消。

## 空间占用图

运行 `build/CScanGUI_v3.exe`,保留「深度扫描(占用图/大文件)」勾选后点击「开始扫描」,在「空间占用图」页查看矩形树图(Treemap)。也可以直接点击该页的「扫描文件夹…」,只分析指定目录。

- 文件或目录的区块面积与其大小成比例,较大的项目优先排列。
- 单击查看大小、占比与完整路径,双击目录进入下一层;使用「返回上级」或「返回根目录」导航。
- 右侧列表显示当前层的全部项目,包含零字节文件和图中合并的细小项目;双击文件可在资源管理器中定位。
- 图形按同层直属项目统计,避免父目录与子目录重复计入面积。深度扫描表格的大小筛选阈值不影响图形。
- 大小采用文件逻辑长度,不等同于 NTFS 实际分配空间;硬链接、压缩、稀疏文件等可能导致它与磁盘已用空间不同。目录链接不跟随,权限不足或内容变化会提示统计不完整。

详细说明见 `docs/TREEMAP.md`。

## 报告内容

1. **磁盘概况** —— 总容量 / 已用 / 可用
2. **按分类统计** —— safe / caution / review / danger / keep 五类合计
3. **各位置占用明细** —— 179 个常见垃圾位置的大小、文件数、路径
4. **C:\ 一级目录占用**
5. **用户目录一级子目录占用**
6. **大文件列表**(≥500 MB)

## 分类含义

| 分类 | 含义 | 建议 |
|---|---|---|
| `safe` | 缓存 / 临时文件 | 可放心清理 |
| `caution` | 清理后需重新下载,或影响小功能 | 视情况 |
| `review` | 含个人数据 | 自行判断 |
| `danger` | 系统 / 安装关键文件 | **禁止直接删除** |
| `keep` | 程序本体 | 保留 |

## 扫描位置(GUI 版 179 个 / 控制台版 110 个)

| 分组 | 内容 |
|---|---|
| 系统临时区 | 用户/Windows Temp、更新下载缓存、传递优化、错误报告、崩溃转储、内核报告、Minidump、回收站 |
| 系统日志 | DPX 驱动日志、MoSetup、WaaS、度量启动、网络安装、SIH、WinRE、CBS、DISM、WindowsUpdate、事件日志(evtx)、IIS 日志 |
| 系统缓存 | 缩略图、INetCache、WebCache、系统 Caches、字体缓存、Prefetch、SettingSync、更新数据存储 |
| .NET | 原生映像(NGen) v4/v2 的 32/64 位目录、运行时目录 |
| 显卡缓存 | DirectX / NVIDIA(DXCache+GLCache) / AMD / Intel 着色器缓存 |
| 浏览器 | Chrome 与 Edge 的 Cache、Code Cache、GPUCache、Service Worker、IndexedDB |
| 开发工具 | npm、uv、pip、Yarn、pnpm、Cargo、Go、NuGet、Maven、Gradle、Conda、JetBrains、HuggingFace、PyTorch、Android SDK |
| 编辑器 | VSCode 扩展/缓存/VSIX 安装包/工作区存储、Visual Studio 缓存 |
| 应用缓存 | Discord、Slack、Spotify、网易云、Adobe、Unity、Teams、飞书、钉钉、迅雷、百度网盘、腾讯、微信、QQ、WPS、WorkBuddy |
| 驱动/安装残留 | `C:\DrvPath`、`C:\AMD`、Edge 更新包缓存、打印驱动 spool、Google 更新器 |
| 远程桌面 | RDP 位图缓存 |
| 隐私记录 | 最近使用的文档、跳转列表 |
| 单个大文件 | `hiberfil.sys`、`pagefile.sys`、`swapfile.sys`、`C:\Windows\MEMORY.DMP`(按文件长度统计) |
| 系统关键(禁删) | WinSxS、Windows\Installer、Package Cache、MSOCache、Installer 补丁缓存、应用仓库、CSC、DriverStore、CatRoot、catroot2、wbem、servicing、SystemApps、Fonts、INF、Boot 等 |
| 程序本体(keep) | Edge 核心/WebView2、.NET 运行时(32/64)、HP、AMD、Chrome、Git、NVIDIA、Clash Verge、雷电模拟器等 |

> 单个大文件用独立的文件分支统计(`ScanItem.IsFile`),不再依赖目录遍历 —— 否则 `Directory.Exists`
> 对文件恒为 false,这类目标会永远显示「不存在」。

---

## 清理计划(工具只扫描,清理需手动执行)

### 第 1 步 · 零风险,约 11 GB
```powershell
# 1. 用户 Temp 临时目录
Remove-Item "$env:TEMP\*" -Recurse -Force -ErrorAction SilentlyContinue

# 2. 清空回收站
Clear-RecycleBin -Force

# 3. Windows 更新下载缓存(需临时停服务)
Stop-Service wuauserv, bits -Force
Remove-Item "C:\Windows\SoftwareDistribution\Download\*" -Recurse -Force -ErrorAction SilentlyContinue
Start-Service wuauserv, bits

# 4. 崩溃转储
Remove-Item "$env:LOCALAPPDATA\CrashDumps\*" -Recurse -Force -ErrorAction SilentlyContinue

# 5. HP 打印驱动残留
Remove-Item "C:\HP_LJ4101-4104" -Recurse -Force -ErrorAction SilentlyContinue
```

### 第 2 步 · 低风险缓存,约 2.5 GB
```powershell
npm cache clean --force          # npm 缓存 (Local + Roaming,约 1.7 GB)
uv cache clean                   # uv 缓存
```
Edge 缓存需先关闭 Edge 再清 `%LOCALAPPDATA%\Microsoft\Edge\User Data\Default\Cache`。

### 第 3 步 · 需确认
- `.codex`(约 2.3 GB)—— 不再用 Codex CLI 可整个删除
- `.gradle\caches`(约 1.7 GB)—— 不写 Java/Android 可删,删后下次构建重新下载
- `%APPDATA%\Tencent`(约 1 GB)—— QQ/微信数据,**勿盲删**,先确认里面是否为聊天记录

### 第 4 步 · 系统瘦身(可选,1–3 GB)
```powershell
Dism /Online /Cleanup-Image /StartComponentCleanup
```
不带 `/ResetBase`,保留卸载更新的回滚能力。耗时 10–30 分钟,需管理员权限。

### 不要碰
- `C:\Windows\Installer`、`C:\ProgramData\Package Cache` —— 程序安装 / 修复 / 卸载的依赖
- `C:\Windows\WinSxS` 目录本身 —— 只能通过上面的 DISM 清理
- `Program Files*\dotnet`、`.vscode\extensions`、`%APPDATA%\Code` —— 程序本体

---

## 重新编译

```bat
:: 控制台版
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe ^
  /target:exe /platform:anycpu /optimize+ /codepage:65001 ^
  /out:build\CScan.exe src\CScan.cs

:: GUI 版
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe ^
  /target:winexe /platform:anycpu /optimize+ /codepage:65001 ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll ^
  /out:build\CScanGUI_v3.exe src\CScanUI.cs src\DiskUsageScanner.cs src\TreemapControl.cs src\RecycleBinAction.cs src\MemoryScanner.cs
```

> 在 `cscan/` 目录下执行(路径相对项目根目录)。
> GUI 版也可直接双击运行 `scripts\build_gui.bat` 一键编译。

## 验证

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\test_treemap.ps1
# 可选:在后台控件上验证绘制、选择与主窗体集成,不启动全盘扫描
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\test_treemap.ps1 -IncludeUi
# 保存测试目录的占用图预览
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\test_treemap.ps1 -IncludeUi -ScreenshotPath shots\treemap_preview.png
```

测试使用临时目录中的已知大小文件,覆盖层级合计、根文件、取消、文件变化、布局面积与小项合并。
界面测试还覆盖文件夹扫描、下钻、返回、选择同步和取消后重扫;环境不支持设置目录 ACL 时,权限拒绝用例会明确标记跳过。

进一步验证发布的 `build/CScanGUI_v3.exe`:

```powershell
# 随机矩形布局、大量目录与扫描中取消的压力测试
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\test_stress.ps1
# 在隐藏的应用窗口中扫描真实项目目录,验证导航和两种窗口尺寸
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\test_release.ps1
# 增加真实 C 盘完整深度扫描(只读,耗时随文件数量变化)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\test_release.ps1 -FullDrive
```

发布版验证从 exe 加载应用代码,结果与界面截图保存在 `reports/release-validation/`;该目录中的大小表示本机本次扫描结果。

## 删除功能

运行 `build/CScanGUI_v3.exe`，在“空间占用图”中扫描目录，选中文件或文件夹，点击“删除（回收站）”。确认框显示完整路径和扫描时大小，默认选择取消；非空文件夹会连同内容一起移走。

- 支持本地固定磁盘，只允许操作当前目录的直接子项。
- 系统和安装目录、用户配置根目录、当前程序目录、磁盘根目录、链接及含链接的目录均受保护。
- 目录检查和回收站操作在后台执行；系统操作开始后不能由应用强行中断。Windows 若提示永久删除，请取消。
- 完成后刷新当前目录占用；旧扫描报告失效，需要重新扫描后导出。文件仍在回收站时一般不会释放磁盘空间。
- 测试：`powershell -NoProfile -ExecutionPolicy Bypass -File scripts\test_treemap.ps1 -IncludeUi -IncludeRecycle`。实际回收站测试仅移动临时生成的测试文件和目录。

## 历史问题

- ~~**「一键清理」会崩溃**~~ —— 已于 2026-10-16 修复。
  原因:`CScanUI.cs` 中 `CleanerForm` 构造函数里 `_list.Items.Add(文本, true)` 会同步触发
  `ItemCheck`,而该处理器调用 `BeginInvoke` —— 此时窗体尚未创建窗口句柄,抛出
  `InvalidOperationException`(在创建窗口句柄之前,不能在控件上调用 Invoke 或 BeginInvoke),
  程序随之退出。`--cleaner-demo` 同样受影响。

  修复方式(`src/CScanUI.cs`):
  1. 填充列表时先 `Items.Add(文本)`(不带勾选),避免 Add 阶段触发 `ItemCheck`;
  2. 循环结束后统一 `SetItemChecked(i, true)`;
  3. 最后才挂 `ItemCheck` 处理器,并加 `IsHandleCreated` 保护:
     `_list.ItemCheck += delegate { if (IsHandleCreated) BeginInvoke(...); };`

- **历史：原「一键清理」功能于 2026-10-26 移除；当前按用户要求增加单项确认式回收站操作**。
  代码审计发现 GUI 内嵌了真实的删除逻辑(SHFileOperation 移入回收站、
  `rd /s /q C:\$Recycle.Bin` 清空回收站、自动提权重启),与「只读工具」定位冲突:
  误点两个按钮即可批量删除文件且默认全选。按用户决定改为**纯只读扫描**:
  - 删除 `ShellTrash` / `CleanerForm` / `ShellTrashEmpty` / `RunCleaner` /
    `RelaunchElevated` / `--cleaner-demo` 及 `ScanItem.Cleanable/Mode` 字段;
  - 工具栏保留「复制清理命令」(只写剪贴板,命令由用户检查后手动执行);
  - 顺带修复:扫描项 `C:\Windows\Logs\CBS` 重复注册(大小被双计)、
    MEMORY.DMP 被当成目录扫描(死条目,已有 AddFile 正确版本)。
  - 旧版(带清理功能)备份:`archive/CScanUI.cs.bak_pre_readonly_20261026`、
    `archive/CScanGUI_v3_cleaner.bak.exe`。
  已用 `--autoquick` 验证(退出码 0,扫描 36.9 s),并对新 exe 做字符串扫描确认
  `SHFileOperation` / `ShellTrashEmpty` / `CleanerForm` / 「一键清理」不再存在。
