# 目录结构说明

本工作区于 2026-10-16 做过一次分类归档，根目录只保留 `README.md` 和一级子目录。
所有文件均为**移动归档，未删除任何内容**。

```
cscan/
├── README.md              项目说明（唯一留在根目录的文件）
├── src/                   源码
│   ├── CScan.cs           控制台版源码（110 个扫描位置）
│   ├── CScanUI.cs         GUI 版源码（179 个扫描位置，含确认式回收站操作）
│   ├── DiskUsageScanner.cs 目录层级快照与空间汇总
│   └── TreemapControl.cs  按大小布局的自绘矩形树图
├── build/                 可执行程序与启动脚本
│   ├── CScan.bat          双击运行控制台版
│   ├── CScan.exe          控制台版主程序
│   ├── CScanGUI_v3.exe    GUI 版主程序（当前最新）
│   └── CScan_new.exe      GUI 版构建产物
├── docs/                  文档
│   ├── STRUCTURE.md       本文件
│   └── TREEMAP.md         空间占用图操作与统计口径
├── reports/               工具运行输出样例
│   ├── cscan_report.html  报告（浏览器查看）
│   └── cscan_report.csv   明细（Excel 可打开）
├── shots/                 开发与验证截图
│   ├── ui_shot*.png       早期界面迭代截图
│   ├── ui_opt1 / ui_dlg*  优化与对话框截图
│   ├── ui_now / ui_final* 阶段性与最终界面
│   └── run_*.png          运行流程截图
├── scripts/
│   ├── build_gui.bat      GUI 编译脚本
│   ├── test_treemap.ps1   空间占用图测试入口
│   ├── test_stress.ps1    发布版布局和取消压力测试
│   ├── test_release.ps1   发布版真实目录、全盘和界面验证
│   ├── tests/            测试与发布版验证程序
│   └── debug/             调试辅助脚本（9 个 .ps1）
│       ├── shot*.ps1      界面截图脚本
│       ├── click.ps1      模拟点击
│       ├── grab.ps1       抓取
│       └── enum.ps1       枚举
└── archive/               旧版本与过程日志（可安全清理）
    ├── CScan.cs.bak       控制台版旧备份
    ├── CScanUI.cs.bak     GUI 版旧备份
    ├── CScanUI.cs.opt2~6.bak
    │                      优化过程备份 —— 5 份内容完全相同（MD5 一致），
    │                      仅保留作历史，实际只需 1 份即可
    ├── CScanGUI / _new / _v2.exe
    │                      旧版 GUI 可执行文件，已被 CScanGUI_v3.exe 取代
    └── *.out / log6.txt   运行输出与日志
```

## 备注

- `archive/` 内全部为冗余或历史文件，确认无用后可安全删除，其中
  5 份 `opt*.bak` 内容完全一致（`ebfe4d80…`）。
- 历史：2026-10-26 GUI 版改为纯只读扫描；当前已按要求加入受保护的单项回收站操作。原先的原「一键清理」删除逻辑
  （ShellTrash / CleanerForm 等）整体移除，旧源码与旧 exe 备份为
  `archive/CScanUI.cs.bak_pre_readonly_20261026` 与 `archive/CScanGUI_v3_cleaner.bak.exe`。
- 重新编译请参考根目录 `README.md` 的「重新编译」一节，注意源码路径已改为 `src/`。
- GUI 空间占用图的操作和统计口径见 `TREEMAP.md`；图形、目录表和大文件列表复用深度扫描快照。
