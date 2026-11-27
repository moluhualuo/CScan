// CScan.cs - read-only C: drive disk-usage scanner (no deletion)
// Build: csc /target:exe /platform:anycpu /optimize+ /codepage:65001 /out:CScan.exe CScan.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Diagnostics;

namespace CScan
{
    class Target
    {
        public string Label;
        public string Path;
        public string Category;   // safe | caution | review | danger | keep
        public long Bytes;
        public long Files;
        public bool Exists;
        public bool IsFile;       // 单个文件型目标(如 MEMORY.DMP)
        public double Seconds;
    }

    class Program
    {
        static readonly string[] CatOrder = { "safe", "caution", "review", "danger", "keep" };

        static int Main(string[] args)
        {
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }

            string outDir = args.Length > 0 ? args[0] : AppDomain.CurrentDomain.BaseDirectory;
            var sw = Stopwatch.StartNew();

            Console.WriteLine("==================================================");
            Console.WriteLine("  C: Drive Space Scanner  (read-only, no delete)");
            Console.WriteLine("==================================================");

            string up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string ra = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string tmp = Path.GetTempPath().TrimEnd('\\');

            // ---------- disk overview ----------
            var disk = DriveInfo.GetDrives().FirstOrDefault(d => d.Name.StartsWith("C:"));
            if (disk != null)
            {
                double totalGB = disk.TotalSize / 1073741824.0;
                double freeGB = disk.TotalFreeSpace / 1073741824.0;
                Console.WriteLine(string.Format("C: total {0:N1} GB | free {1:N1} GB | used {2:N1} GB ({3:P0})",
                    totalGB, freeGB, totalGB - freeGB, (totalGB - freeGB) / totalGB));
            }

            // ---------- system files ----------
            Console.WriteLine();
            Console.WriteLine("System files:");
            foreach (string sf in new string[] { @"C:\hiberfil.sys", @"C:\pagefile.sys", @"C:\swapfile.sys" })
            {
                try
                {
                    var fi = new FileInfo(sf);
                    if (fi.Exists) Console.WriteLine(string.Format("  {0,-14} {1,10:N0} MB", fi.Name, fi.Length / 1048576.0));
                }
                catch { }
            }

            // ---------- targets ----------
            var targets = new List<Target>();
            Add(targets, "用户 Temp 临时目录", tmp, "safe");
            Add(targets, "Windows Temp", @"C:\Windows\Temp", "safe");
            Add(targets, "Windows 更新下载缓存", @"C:\Windows\SoftwareDistribution\Download", "safe");
            Add(targets, "传递优化缓存", @"C:\Windows\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache", "safe");
            Add(targets, "传递优化缓存 (PD)", pd + @"\Microsoft\Windows\DeliveryOptimization\Cache", "safe");
            Add(targets, "错误报告 (系统)", pd + @"\Microsoft\Windows\WER", "safe");
            Add(targets, "错误报告 (用户)", la + @"\Microsoft\Windows\WER", "safe");
            Add(targets, "崩溃转储", la + @"\CrashDumps", "safe");
            Add(targets, "内核报告", @"C:\Windows\LiveKernelReports", "safe");
            Add(targets, "蓝屏 Minidump", @"C:\Windows\Minidump", "safe");
            Add(targets, "缩略图缓存", la + @"\Microsoft\Windows\Explorer", "safe");
            Add(targets, "IE/Edge 传统缓存", la + @"\Microsoft\Windows\INetCache", "safe");
            Add(targets, "回收站", @"C:\$Recycle.Bin", "safe");
            Add(targets, "npm 缓存 (Local)", la + @"\npm-cache", "safe");
            Add(targets, "npm 缓存 (Roaming)", ra + @"\npm", "safe");
            Add(targets, "uv 缓存", la + @"\uv", "safe");
            Add(targets, "pip 缓存", la + @"\pip\cache", "safe");
            Add(targets, "Yarn 缓存", la + @"\Yarn\Cache", "safe");
            Add(targets, "pnpm 存储", la + @"\pnpm\store", "safe");
            Add(targets, "Chrome 缓存", la + @"\Google\Chrome\User Data\Default\Cache", "safe");
            Add(targets, "Edge 缓存", la + @"\Microsoft\Edge\User Data\Default\Cache", "safe");
            Add(targets, "Edge 用户数据", la + @"\Microsoft\Edge", "caution");
            Add(targets, "VSCode 缓存", la + @"\Code", "safe");
            Add(targets, "Discord 缓存", la + @"\Discord\Cache", "safe");
            Add(targets, "Slack 缓存", la + @"\Slack\Cache", "safe");
            Add(targets, "Cargo 注册表缓存", up + @"\.cargo\registry", "safe");
            Add(targets, "Go 模块缓存", up + @"\go\pkg\mod", "safe");
            Add(targets, "Gradle 缓存", up + @"\.gradle\caches", "caution");
            Add(targets, "Maven 仓库", up + @"\.m2\repository", "caution");
            Add(targets, "Codex CLI 数据", up + @"\.codex", "review");
            Add(targets, "VS Code 扩展", up + @"\.vscode\extensions", "keep");
            Add(targets, "Tencent 数据", ra + @"\Tencent", "review");
            Add(targets, "BaiduNetdisk", ra + @"\BaiduNetdisk", "review");
            Add(targets, "Downloads 下载目录", up + @"\Downloads", "review");
            Add(targets, "HP 打印驱动残留", @"C:\HP_LJ4101-4104", "safe");
            Add(targets, "Windows.old", @"C:\Windows.old", "caution");
            Add(targets, "Windows Installer 缓存", @"C:\Windows\Installer", "danger");
            Add(targets, "VS Package Cache", pd + @"\Package Cache", "danger");
            Add(targets, "WinSxS 组件存储", @"C:\Windows\WinSxS", "danger");

            // ---- 系统日志(逐个列出,便于定位大日志) ----
            Add(targets, "DPX 驱动日志", @"C:\Windows\Logs\DPX", "safe");
            Add(targets, "MoSetup 升级日志", @"C:\Windows\Logs\MoSetup", "safe");
            Add(targets, "WaaS 更新日志", @"C:\Windows\Logs\waasmedic", "safe");
            Add(targets, "度量启动日志", @"C:\Windows\Logs\MeasuredBoot", "safe");
            Add(targets, "网络安装日志", @"C:\Windows\Logs\NetSetup", "safe");
            Add(targets, "WinRE 恢复日志", @"C:\Windows\Logs\WinREAgent", "safe");
            Add(targets, "Windows 安装跟踪", @"C:\Windows\Panther", "caution");
            Add(targets, "IIS/系统日志目录", @"C:\Windows\System32\LogFiles", "safe");
            Add(targets, "事件日志 (evtx)", @"C:\Windows\System32\winevt\Logs", "caution");
            Add(targets, "更新数据存储", @"C:\Windows\SoftwareDistribution\DataStore", "caution");
            Add(targets, "Installer 补丁缓存", @"C:\Windows\Installer\$PatchCache$", "danger");

            // ---- .NET 原生映像 ----
            Add(targets, ".NET 原生映像 (64)", @"C:\Windows\assembly\NativeImages_v4.0.30319_64", "caution");
            Add(targets, ".NET 原生映像 (32)", @"C:\Windows\assembly\NativeImages_v4.0.30319_32", "caution");

            // ---- 浏览器深度缓存 ----
            Add(targets, "Edge 代码缓存", la + @"\Microsoft\Edge\User Data\Default\Code Cache", "safe");
            Add(targets, "Edge GPU 缓存", la + @"\Microsoft\Edge\User Data\Default\GPUCache", "safe");
            Add(targets, "Edge Service Worker", la + @"\Microsoft\Edge\User Data\Default\Service Worker", "safe");
            Add(targets, "Chrome 代码缓存", la + @"\Google\Chrome\User Data\Default\Code Cache", "safe");
            Add(targets, "WebCache 系统缓存", la + @"\Microsoft\Windows\WebCache", "safe");
            Add(targets, "系统缓存 (Caches)", la + @"\Microsoft\Windows\Caches", "safe");

            // ---- 编辑器 / 应用深度缓存 ----
            Add(targets, "VSCode 扩展安装包", ra + @"\Code\CachedExtensionVSIXs", "safe");
            Add(targets, "VSCode 缓存", ra + @"\Code\Cache", "safe");
            Add(targets, "VSCode CachedData", ra + @"\Code\CachedData", "safe");
            Add(targets, "VSCode 日志", ra + @"\Code\logs", "safe");
            Add(targets, "Visual Studio 缓存", la + @"\Microsoft\VisualStudio", "caution");
            Add(targets, "npm 缓存 (用户目录)", up + @"\.npm", "safe");
            Add(targets, "通用缓存目录 (~/.cache)", up + @"\.cache", "caution");
            Add(targets, "Windows 错误报告队列", pd + @"\Microsoft\Windows\WER\ReportQueue", "safe");
            Add(targets, "Windows 错误报告归档", pd + @"\Microsoft\Windows\WER\ReportArchive", "safe");
            Add(targets, "应用仓库数据库", pd + @"\Microsoft\Windows\AppRepository", "danger");
            Add(targets, "客户端缓存 (CSC)", @"C:\Windows\CSC", "danger");

            // ---- 系统文件(单个文件,按文件长度统计) ----
            AddFile(targets, "休眠文件 hiberfil.sys", @"C:\hiberfil.sys", "caution");
            AddFile(targets, "页面文件 pagefile.sys", @"C:\pagefile.sys", "danger");
            AddFile(targets, "交换文件 swapfile.sys", @"C:\swapfile.sys", "danger");
            AddFile(targets, "内核内存转储", @"C:\Windows\MEMORY.DMP", "safe");

            // ---- 驱动 / 安装包残留 ----
            Add(targets, "驱动解压残留 (DrvPath)", @"C:\DrvPath", "safe");
            Add(targets, "AMD 驱动解压残留", @"C:\AMD", "caution");
            Add(targets, "Edge 更新包缓存", @"C:\Program Files (x86)\Microsoft\EdgeUpdate\Download", "safe");
            Add(targets, "打印驱动 (spool)", @"C:\Windows\System32\spool\drivers", "caution");

            // ---- 远程桌面缓存 ----
            Add(targets, "远程桌面位图缓存", la + @"\Microsoft\Terminal Server Client\Cache", "safe");

            // ---- 用户安装的程序与运行时 ----
            Add(targets, "用户安装程序", la + @"\Programs", "review");
            Add(targets, "uv Python 运行时", ra + @"\uv", "caution");
            Add(targets, "pnpm 元数据缓存", la + @"\pnpm-cache", "safe");

            // ---- 更多应用数据 ----
            Add(targets, "QQ 数据", ra + @"\QQ", "review");
            Add(targets, "WPS 数据", ra + @"\kingsoft", "review");
            Add(targets, "Claude CLI 数据", up + @"\.claude", "review");
            Add(targets, "用户 node_modules", up + @"\node_modules", "caution");
            Add(targets, "LocalLow 低权限数据", up + @"\AppData\LocalLow", "review");

            // ---- 系统组件(仅报告,禁止删除) ----
            Add(targets, "驱动仓库 DriverStore", @"C:\Windows\System32\DriverStore", "danger");
            Add(targets, ".NET 运行时目录", @"C:\Windows\Microsoft.NET", "danger");
            Add(targets, "系统字体", @"C:\Windows\Fonts", "danger");
            Add(targets, "系统驱动目录", @"C:\Windows\System32\drivers", "danger");
            Add(targets, "驱动签名目录 (CatRoot)", @"C:\Windows\System32\CatRoot", "danger");
            Add(targets, "WMI 库", @"C:\Windows\System32\wbem", "danger");
            Add(targets, "组件服务 (servicing)", @"C:\Windows\servicing", "danger");
            Add(targets, "系统应用 (SystemApps)", @"C:\Windows\SystemApps", "danger");
            Add(targets, "系统资源", @"C:\Windows\SystemResources", "danger");
            Add(targets, "输入法 (InputMethod)", @"C:\Windows\InputMethod", "danger");
            Add(targets, "语音识别 (Speech)", @"C:\Windows\Speech", "danger");
            Add(targets, "语音组件 (OneCore)", @"C:\Windows\Speech_OneCore", "danger");
            Add(targets, "全球化数据", @"C:\Windows\Globalization", "danger");
            Add(targets, "驱动安装信息 (INF)", @"C:\Windows\INF", "danger");
            Add(targets, "启动文件 (Boot)", @"C:\Windows\Boot", "danger");

            // ---- 已安装程序本体(仅报告,勿删) ----
            Add(targets, "Edge 核心", @"C:\Program Files (x86)\Microsoft\EdgeCore", "keep");
            Add(targets, "Edge WebView2", @"C:\Program Files (x86)\Microsoft\EdgeWebView", "keep");
            Add(targets, ".NET 运行时 (64)", @"C:\Program Files\dotnet", "keep");
            Add(targets, ".NET 运行时 (32)", @"C:\Program Files (x86)\dotnet", "keep");
            Add(targets, "HP 打印机软件", @"C:\Program Files (x86)\HP", "keep");
            Add(targets, "AMD 显卡驱动", @"C:\Program Files\AMD", "keep");
            Add(targets, "Chrome 浏览器", @"C:\Program Files\Google\Chrome", "keep");
            Add(targets, "Git", @"C:\Program Files\Git", "keep");
            Add(targets, "NVIDIA 组件", @"C:\Program Files (x86)\NVIDIA Corporation", "keep");

            Console.WriteLine();
            Console.WriteLine("Scanning " + targets.Count + " locations in parallel...");

            object gate = new object();
            Parallel.ForEach(targets,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount) },
                t =>
                {
                    var ts = Stopwatch.StartNew();
                    if (t.IsFile)
                    {
                        try
                        {
                            var fi = new FileInfo(t.Path);
                            t.Exists = fi.Exists;
                            if (t.Exists) { t.Bytes = fi.Length; t.Files = 1; }
                        }
                        catch { t.Exists = false; }
                    }
                    else
                    {
                        t.Exists = SafeExists(t.Path);
                        if (t.Exists)
                        {
                            long b, f;
                            SizeDir(t.Path, out b, out f);
                            t.Bytes = b; t.Files = f;
                        }
                    }
                    ts.Stop();
                    t.Seconds = ts.Elapsed.TotalSeconds;
                });

            // ---------- table ----------
            var ordered = targets.OrderByDescending(t => t.Bytes).ToList();
            Console.WriteLine();
            Console.WriteLine(string.Format("{0,-26} {1,10} {2,9} {3,8}", "Location", "MB", "Files", "Class"));
            Console.WriteLine(new string('-', 58));
            foreach (var t in ordered)
            {
                if (t.Bytes == 0 && !t.Exists) continue;
                Console.WriteLine(string.Format("{0,-26} {1,10:N1} {2,9:N0} {3,8}",
                    Trunc(t.Label, 26), t.Bytes / 1048576.0, t.Files, t.Category));
            }

            // ---------- category totals ----------
            Console.WriteLine();
            Console.WriteLine("Totals by class:");
            foreach (string c in CatOrder)
            {
                long sum = targets.Where(t => t.Category == c).Sum(t => t.Bytes);
                Console.WriteLine(string.Format("  {0,-8} {1,8:N2} GB", c, sum / 1073741824.0));
            }

            // ---------- C:\ top level ----------
            Console.WriteLine();
            Console.WriteLine(@"C:\ top-level directories (>=100 MB):");
            var topDirs = ScanChildren(@"C:\", 100L * 1048576L);
            foreach (var kv in topDirs) Console.WriteLine(string.Format("  {0,8:N1} MB  {1}", kv.Value / 1048576.0, kv.Key));

            // ---------- user profile top level ----------
            Console.WriteLine();
            Console.WriteLine(@"User profile top-level directories (>=200 MB):");
            var userDirs = ScanChildren(up, 200L * 1048576L);
            foreach (var kv in userDirs) Console.WriteLine(string.Format("  {0,8:N1} MB  {1}", kv.Value / 1048576.0, kv.Key));

            // ---------- large files ----------
            Console.WriteLine();
            Console.WriteLine("Large files (>=500 MB) under user profile:");
            var big = FindLargeFiles(up, 500L * 1048576L, 30);
            foreach (var kv in big) Console.WriteLine(string.Format("  {0,8:N2} GB  {1}", kv.Value / 1073741824.0, kv.Key));
            if (big.Count == 0) Console.WriteLine("  (none)");

            // ---------- reports ----------
            string html = Path.Combine(outDir, "cscan_report.html");
            string csv = Path.Combine(outDir, "cscan_report.csv");
            try
            {
                WriteHtml(html, disk, targets, topDirs, userDirs, big);
                WriteCsv(csv, targets);
                Console.WriteLine();
                Console.WriteLine("Report written:");
                Console.WriteLine("  " + html);
                Console.WriteLine("  " + csv);
            }
            catch (Exception ex)
            {
                Console.WriteLine("Report write failed: " + ex.Message);
            }

            sw.Stop();
            Console.WriteLine();
            Console.WriteLine(string.Format("Done in {0:N1} s.", sw.Elapsed.TotalSeconds));
            return 0;
        }

        static void Add(List<Target> list, string label, string path, string cat)
        {
            list.Add(new Target { Label = label, Path = path, Category = cat });
        }

        // 单个文件型目标:按文件长度统计,不走目录遍历
        static void AddFile(List<Target> list, string label, string path, string cat)
        {
            list.Add(new Target { Label = label, Path = path, Category = cat, IsFile = true });
        }

        static bool SafeExists(string p)
        {
            try { return Directory.Exists(p); } catch { return false; }
        }

        static string Trunc(string s, int n)
        {
            if (s.Length <= n) return s;
            return s.Substring(0, n - 1) + "~";
        }

        // iterative, skips reparse points (symlinks/junctions) to avoid double counting
        static void SizeDir(string root, out long bytes, out long files)
        {
            long b = 0, f = 0;
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                try
                {
                    foreach (string sd in Directory.GetDirectories(dir))
                    {
                        try
                        {
                            if ((new DirectoryInfo(sd).Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        }
                        catch { continue; }
                        stack.Push(sd);
                    }
                }
                catch { }
                try
                {
                    foreach (string file in Directory.GetFiles(dir))
                    {
                        try { b += new FileInfo(file).Length; f++; }
                        catch { }
                    }
                }
                catch { }
            }
            bytes = b; files = f;
        }

        static List<KeyValuePair<string, long>> ScanChildren(string root, long minBytes)
        {
            var res = new List<KeyValuePair<string, long>>();
            try
            {
                foreach (string d in Directory.GetDirectories(root))
                {
                    try
                    {
                        if ((new DirectoryInfo(d).Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    }
                    catch { continue; }
                    long b, f;
                    SizeDir(d, out b, out f);
                    if (b >= minBytes) res.Add(new KeyValuePair<string, long>(d, b));
                }
            }
            catch { }
            return res.OrderByDescending(k => k.Value).ToList();
        }

        static List<KeyValuePair<string, long>> FindLargeFiles(string root, long minBytes, int top)
        {
            var res = new List<KeyValuePair<string, long>>();
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                try
                {
                    foreach (string sd in Directory.GetDirectories(dir))
                    {
                        try
                        {
                            if ((new DirectoryInfo(sd).Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        }
                        catch { continue; }
                        stack.Push(sd);
                    }
                }
                catch { }
                try
                {
                    foreach (string file in Directory.GetFiles(dir))
                    {
                        try
                        {
                            long len = new FileInfo(file).Length;
                            if (len >= minBytes) res.Add(new KeyValuePair<string, long>(file, len));
                        }
                        catch { }
                    }
                }
                catch { }
            }
            return res.OrderByDescending(k => k.Value).Take(top).ToList();
        }

        static string H(string s)
        {
            if (s == null) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        }

        static void WriteHtml(string path, DriveInfo disk, List<Target> targets,
            List<KeyValuePair<string, long>> topDirs,
            List<KeyValuePair<string, long>> userDirs,
            List<KeyValuePair<string, long>> big)
        {
            var sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html><html lang='zh-CN'><head><meta charset='utf-8'>");
            sb.AppendLine("<title>C 盘空间扫描报告</title>");
            sb.AppendLine("<style>");
            sb.AppendLine("body{font-family:'Microsoft YaHei',Segoe UI,sans-serif;margin:24px;background:#f6f7f9;color:#1a1a1a}");
            sb.AppendLine("h1{font-size:22px} h2{font-size:16px;margin-top:28px;border-bottom:1px solid #ddd;padding-bottom:6px}");
            sb.AppendLine("table{border-collapse:collapse;width:100%;background:#fff;box-shadow:0 1px 3px rgba(0,0,0,.08)}");
            sb.AppendLine("th,td{padding:7px 10px;border-bottom:1px solid #eee;text-align:left;font-size:13px}");
            sb.AppendLine("th{background:#f0f2f5;font-weight:600}");
            sb.AppendLine("td.n{text-align:right;font-variant-numeric:tabular-nums}");
            sb.AppendLine(".safe{color:#1a7f37}.caution{color:#9a6700}.review{color:#0969da}.danger{color:#cf222e}.keep{color:#6e7781}");
            sb.AppendLine(".warn{background:#fff8c5;padding:12px;border-left:4px solid #d4a72c;border-radius:4px;font-size:13px}");
            sb.AppendLine("</style></head><body>");
            sb.AppendLine("<h1>C 盘空间扫描报告</h1>");
            sb.AppendLine("<p>生成时间: " + H(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")) + " &nbsp;|&nbsp; 本报告为只读扫描,未删除任何文件。</p>");

            if (disk != null)
            {
                double totalGB = disk.TotalSize / 1073741824.0;
                double freeGB = disk.TotalFreeSpace / 1073741824.0;
                double usedGB = totalGB - freeGB;
                sb.AppendLine("<div class='warn'>C 盘总容量 <b>" + totalGB.ToString("N1") + " GB</b>,已用 <b>" +
                    usedGB.ToString("N1") + " GB</b> (" + (usedGB / totalGB).ToString("P0") + "),可用 <b>" +
                    freeGB.ToString("N1") + " GB</b></div>");
            }

            sb.AppendLine("<h2>按分类统计</h2><table><tr><th>分类</th><th>含义</th><th class='n'>合计 (GB)</th></tr>");
            var meaning = new Dictionary<string, string> {
                {"safe","安全 - 缓存/临时文件,可放心清理"},
                {"caution","谨慎 - 清理后可能需重新下载或影响小功能"},
                {"review","待确认 - 含个人数据,请自行判断"},
                {"danger","禁止直接删除 - 系统/安装关键文件"},
                {"keep","保留 - 程序本体,勿删"}
            };
            foreach (string c in CatOrder)
            {
                long sum = targets.Where(t => t.Category == c).Sum(t => t.Bytes);
                sb.AppendLine("<tr><td class='" + c + "'>" + H(c) + "</td><td>" + H(meaning[c]) +
                    "</td><td class='n'>" + (sum / 1073741824.0).ToString("N2") + "</td></tr>");
            }
            sb.AppendLine("</table>");

            sb.AppendLine("<h2>各位置占用明细</h2><table><tr><th>位置</th><th class='n'>大小 (MB)</th><th class='n'>文件数</th><th>分类</th><th>路径</th></tr>");
            foreach (var t in targets.OrderByDescending(t => t.Bytes))
            {
                if (t.Bytes == 0 && !t.Exists) continue;
                sb.AppendLine("<tr><td>" + H(t.Label) + "</td><td class='n'>" + (t.Bytes / 1048576.0).ToString("N1") +
                    "</td><td class='n'>" + t.Files.ToString("N0") + "</td><td class='" + t.Category + "'>" + H(t.Category) +
                    "</td><td style='font-size:11px;color:#666'>" + H(t.Path) + "</td></tr>");
            }
            sb.AppendLine("</table>");

            AppendKv(sb, @"C:\ 一级目录 (>=100 MB)", topDirs, false);
            AppendKv(sb, "用户目录一级子目录 (>=200 MB)", userDirs, false);
            AppendKv(sb, "大文件 (>=500 MB)", big, true);

            sb.AppendLine("</body></html>");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        static void AppendKv(StringBuilder sb, string title, List<KeyValuePair<string, long>> items, bool asGB)
        {
            if (items == null || items.Count == 0) return;
            sb.AppendLine("<h2>" + H(title) + "</h2><table><tr><th>路径</th><th class='n'>大小</th></tr>");
            foreach (var kv in items)
            {
                string size = asGB ? (kv.Value / 1073741824.0).ToString("N2") + " GB"
                                   : (kv.Value / 1048576.0).ToString("N1") + " MB";
                sb.AppendLine("<tr><td style='font-size:12px'>" + H(kv.Key) + "</td><td class='n'>" + size + "</td></tr>");
            }
            sb.AppendLine("</table>");
        }

        static void WriteCsv(string path, List<Target> targets)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Label,Category,SizeMB,Files,Path");
            foreach (var t in targets.OrderByDescending(t => t.Bytes))
            {
                string label = "\"" + t.Label.Replace("\"", "\"\"") + "\"";
                string p = "\"" + t.Path.Replace("\"", "\"\"") + "\"";
                sb.AppendLine(label + "," + t.Category + "," + (t.Bytes / 1048576.0).ToString("F1") + "," + t.Files + "," + p);
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }
    }
}