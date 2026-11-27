// CScanUI.cs - WinForms disk usage scanner with explicit recycle-bin actions.
// Build: csc /target:winexe /platform:anycpu /optimize+ /codepage:65001 ^
//        /r:System.Windows.Forms.dll /r:System.Drawing.dll /out:CScanGUI.exe CScanUI.cs DiskUsageScanner.cs TreemapControl.cs
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CScanUI
{
    // ---------------- data ----------------
    class ScanItem
    {
        public string Label = "";
        public string Path = "";
        public string Category = "safe";
        public string Advice = "";
        public long Bytes;
        public long Files;
        public bool Exists;
        public bool IsFile;             // 目标是单个文件而非目录(如 pagefile.sys)
        public double Mb { get { return Bytes / 1048576.0; } }
    }

    class ScanResult
    {
        public List<ScanItem> Items = new List<ScanItem>();
        public bool HasDisk;
        public double TotalGB, FreeGB;
        public List<KeyValuePair<string, long>> TopDirs = new List<KeyValuePair<string, long>>();
        public List<KeyValuePair<string, long>> UserDirs = new List<KeyValuePair<string, long>>();
        public List<KeyValuePair<string, long>> BigFiles = new List<KeyValuePair<string, long>>();
        public UsageSnapshot Usage;
        public UsageView UsageRoot;
        public double Seconds;
    }

    class UsageRequest
    {
        public string Path;
        public UsageSnapshot Snapshot;
        public bool Scan;
        public string RecyclePath;
    }

    class UsageResponse
    {
        public UsageSnapshot Snapshot;
        public UsageView View;
    }

    // ---------------- usage bar ----------------
    class UsageBar : Control
    {
        public double Fraction = 0;
        public Color BarColor = Color.FromArgb(9, 105, 218);

        public UsageBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = 14;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var b = new SolidBrush(Color.FromArgb(232, 234, 238)))
                g.FillRectangle(b, r);
            double f = Fraction; if (f < 0) f = 0; if (f > 1) f = 1;
            int w = (int)Math.Round((Width - 1) * f);
            if (w > 0)
            {
                Color c = BarColor;
                if (f > 0.90) c = Color.FromArgb(207, 34, 46);
                else if (f > 0.75) c = Color.FromArgb(154, 103, 0);
                using (var b = new SolidBrush(c))
                    g.FillRectangle(b, 0, 0, w, Height - 1);
            }
            using (var p = new Pen(Color.FromArgb(208, 215, 222)))
                g.DrawRectangle(p, r);
        }
    }

    // ---------------- main form ----------------
    partial class MainForm : Form
    {
        static readonly Color C_BG = Color.FromArgb(246, 247, 249);
        static readonly Color C_ACCENT = Color.FromArgb(9, 105, 218);
        static readonly Color C_TEXT = Color.FromArgb(26, 26, 26);
        static readonly Color C_MUTED = Color.FromArgb(110, 119, 129);
        static readonly Color C_LINE = Color.FromArgb(208, 215, 222);
        static readonly Color C_DANGER_MAIN = Color.FromArgb(207, 34, 46);
        static readonly Color C_ROW_ALT = Color.FromArgb(250, 251, 252);
        static readonly Color C_SEL_BG = Color.FromArgb(219, 234, 254);

        Panel _header;
        Label _lblTitle, _lblDisk, _lblDiskSub, _lblBarCaption;
        UsageBar _bar;

        Panel _toolbar;
        FlowLayoutPanel _toolsLeft;
        Button _btnScan, _btnExport, _btnOpen, _btnCopy, _btnCancel;
        CheckBox _chkDeep;

        // 筛选栏自绘所需:与 _filter 的条目一一对应
        string[] _filterMain = new string[0];
        string[] _filterSub = new string[0];

        TabControl _tabs;
        TabPage _tabResults, _tabDeep, _tabUsage, _tabPlan;

        TreemapControl _treemap;
        TextBox _usagePath, _usageSelection;
        Label _usageSummary;
        ListView _usageList;
        Button _btnUsageUp, _btnUsageRoot, _btnUsageChoose, _btnUsageLocate, _btnUsageDelete;
        UsageSnapshot _usageSnapshot;
        UsageView _usageView;
        UsageEntry _usageSelected;
        BackgroundWorker _usageWorker;
        bool _syncUsageSelection;
        volatile bool _closing;

        ListBox _filter;
        bool[] _filterChecked = new bool[5];
        DataGridView _grid, _gridTop, _gridUser, _gridBig;
        RichTextBox _plan;

        StatusStrip _status;
        ToolStripProgressBar _progress;
        ToolStripStatusLabel _statusLabel, _statusSize;

        BackgroundWorker _worker;
        ScanResult _result;
        bool _suppressFilter;

        static readonly string[] CATS = { "safe", "caution", "review", "danger", "keep" };
        static readonly Font F_BOLD9 = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
        static readonly Font F_CONS85 = new Font("Consolas", 8.5F);

        static string CatMeaning(string c)
        {
            switch (c)
            {
                case "safe": return "安全 · 缓存/临时文件";
                case "caution": return "谨慎 · 清理后需重下";
                case "review": return "待确认 · 含个人数据";
                case "danger": return "禁删 · 系统关键";
                case "keep": return "保留 · 程序本体";
            }
            return c;
        }

        static Color CatColor(string c)
        {
            switch (c)
            {
                case "safe": return Color.FromArgb(26, 127, 55);
                case "caution": return Color.FromArgb(154, 103, 0);
                case "review": return Color.FromArgb(9, 105, 218);
                case "danger": return Color.FromArgb(207, 34, 46);
                case "keep": return Color.FromArgb(110, 119, 129);
            }
            return Color.Black;
        }

        readonly bool _autoScan;
        readonly bool _autoQuick;

        public MainForm(string[] args)
        {
            _autoScan = args != null && args.Any(a => a == "--autoscan");
            _autoQuick = args != null && args.Any(a => a == "--autoquick");
            Text = "C 盘空间扫描工具";
            ClientSize = new Size(1180, 740);
            MinimumSize = new Size(900, 560);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = C_BG;
            Font = new Font("Microsoft YaHei UI", 9F);
            AutoScaleMode = AutoScaleMode.Font;

            BuildHeader();
            BuildToolbar();
            BuildBody();
            BuildStatus();

            // order matters for docking
            Controls.Add(_tabs);
            Controls.Add(_toolbar);
            Controls.Add(_header);
            Controls.Add(_status);

            if (_autoScan)
                Shown += delegate { StartScan(); };
            if (_autoQuick)
                Shown += delegate { _chkDeep.Checked = false; StartScan(); };
            FormClosing += delegate
            {
                _closing = true;
                if (_worker != null && _worker.IsBusy) _worker.CancelAsync();
                if (_usageWorker != null && _usageWorker.IsBusy) _usageWorker.CancelAsync();
            };
        }

        // ---- header ----
        void BuildHeader()
        {
            _header = new Panel();
            _header.Dock = DockStyle.Top;
            _header.Height = 104;
            _header.BackColor = Color.White;
            _header.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var p = new Pen(C_LINE))
                    e.Graphics.DrawLine(p, 0, _header.Height - 1, _header.Width, _header.Height - 1);
            };

            _lblTitle = new Label();
            _lblTitle.Text = "C 盘空间扫描";
            _lblTitle.Font = new Font("Microsoft YaHei UI", 14F, FontStyle.Bold);
            _lblTitle.ForeColor = C_TEXT;
            _lblTitle.AutoSize = true;
            _lblTitle.Location = new Point(20, 14);

            _lblDisk = new Label();
            _lblDisk.Text = "尚未扫描";
            _lblDisk.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
            _lblDisk.ForeColor = C_TEXT;
            _lblDisk.AutoSize = true;
            _lblDisk.Location = new Point(22, 50);

            _lblDiskSub = new Label();
            _lblDiskSub.Text = "扫描不会自动清理 · 在空间占用图中选中项目可移入回收站";
            _lblDiskSub.ForeColor = C_MUTED;
            _lblDiskSub.AutoSize = true;
            _lblDiskSub.Location = new Point(22, 74);

            // 容量条放在右侧,用锚定 + 文字实测宽度定位,窄窗口也不会压住磁盘信息
            _lblBarCaption = new Label();
            _lblBarCaption.Text = "C: 使用率";
            _lblBarCaption.ForeColor = C_MUTED;
            _lblBarCaption.AutoSize = true;

            _bar = new UsageBar();
            _bar.Height = 16;

            _header.Controls.Add(_lblTitle);
            _header.Controls.Add(_lblDisk);
            _header.Controls.Add(_lblDiskSub);
            _header.Controls.Add(_lblBarCaption);
            _header.Controls.Add(_bar);
            _header.Resize += delegate { LayoutHeaderBar(); };
            LayoutHeaderBar();
        }

        // 表头容量条布局:左侧给磁盘文字留出安全边距,右侧留 20px
        void LayoutHeaderBar()
        {
            if (_bar == null || _lblBarCaption == null) return;
            int left = Math.Max(440, _lblDisk.Right + 28);
            int right = 20;
            int capW = _lblBarCaption.Width + 8;
            int avail = _header.ClientSize.Width - left - right - capW;
            if (avail < 120) { _bar.Visible = false; _lblBarCaption.Visible = false; return; }
            _bar.Visible = true; _lblBarCaption.Visible = true;
            _lblBarCaption.Location = new Point(left, 54);
            _bar.Location = new Point(left + capW, 52);
            _bar.Width = avail;
        }

        // ---- toolbar ----
        void BuildToolbar()
        {
            _toolbar = new Panel();
            _toolbar.Dock = DockStyle.Top;
            _toolbar.Height = 52;
            _toolbar.BackColor = Color.White;
            _toolbar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var p = new Pen(C_LINE))
                    e.Graphics.DrawLine(p, 0, _toolbar.Height - 1, _toolbar.Width, _toolbar.Height - 1);
            };

            _btnScan = MakeButton("开始扫描", C_ACCENT, Color.White);
            _btnScan.Click += delegate { StartScan(); };
            _btnCancel = MakeButton("取消", Color.White, C_TEXT);
            _btnCancel.Enabled = false;
            _btnCancel.Click += delegate
            {
                if (_worker != null && _worker.IsBusy) _worker.CancelAsync();
                if (_usageWorker != null && _usageWorker.IsBusy) _usageWorker.CancelAsync();
                _statusLabel.Text = "正在取消...";
            };

            _chkDeep = new CheckBox();
            _chkDeep.Text = "深度扫描(占用图/大文件)";
            _chkDeep.AutoSize = true;
            _chkDeep.ForeColor = C_TEXT;
            _chkDeep.Margin = new Padding(6, 8, 14, 0);
            // 默认开启:否则「深度扫描」页签会是三个空表,容易让人以为功能坏了
            _chkDeep.Checked = true;

            _btnExport = MakeButton("导出报告", Color.White, C_TEXT);
            _btnExport.Enabled = false;
            _btnExport.Click += delegate { ExportReport(); };

            _btnOpen = MakeButton("打开报告", Color.White, C_TEXT);
            _btnOpen.Enabled = false;
            _btnOpen.Click += delegate { OpenReport(); };

            _btnCopy = MakeButton("复制清理命令", Color.White, C_TEXT);
            _btnCopy.Click += delegate { CopyPlan(); };

            // 流式布局:窗口变窄时自动换行,不再依赖绝对坐标
            _toolsLeft = new FlowLayoutPanel();
            _toolsLeft.Dock = DockStyle.Fill;
            _toolsLeft.FlowDirection = FlowDirection.LeftToRight;
            _toolsLeft.WrapContents = false;
            _toolsLeft.AutoScroll = true;
            _toolsLeft.Padding = new Padding(20, 10, 16, 8);
            _toolsLeft.BackColor = Color.White;
            _toolsLeft.Controls.Add(_btnScan);
            _toolsLeft.Controls.Add(_btnCancel);
            _toolsLeft.Controls.Add(_chkDeep);
            _toolsLeft.Controls.Add(_btnExport);
            _toolsLeft.Controls.Add(_btnOpen);
            _toolsLeft.Controls.Add(_btnCopy);

            _toolbar.Controls.Add(_toolsLeft);
        }

        Button MakeButton(string text, Color back, Color fore)
        {
            var b = new Button();
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = back == Color.White ? 1 : 0;
            b.FlatAppearance.BorderColor = C_LINE;
            b.BackColor = back;
            b.ForeColor = fore;
            // 按文字实际宽度定尺寸,避免中文被截断(如「复制清理命令」)
            Size need = TextRenderer.MeasureText(text, new Font("Microsoft YaHei UI", 9F));
            b.Size = new Size(Math.Max(96, need.Width + 26), 32);
            b.Margin = new Padding(0, 0, 8, 0);
            b.Cursor = Cursors.Hand;
            b.UseVisualStyleBackColor = false;
            return b;
        }

        // ---- body ----
        void BuildBody()
        {
            _tabs = new TabControl();
            _tabs.Dock = DockStyle.Fill;
            _tabs.Padding = new Point(14, 6);

            _tabResults = new TabPage("扫描结果");
            _tabResults.BackColor = C_BG;
            BuildResultsTab();

            _tabDeep = new TabPage("深度扫描");
            _tabDeep.BackColor = C_BG;
            BuildDeepTab();

            _tabUsage = new TabPage("空间占用图");
            _tabUsage.BackColor = C_BG;
            BuildUsageTab();

            _tabPlan = new TabPage("清理计划");
            _tabPlan.BackColor = C_BG;
            BuildPlanTab();

            _tabs.TabPages.Add(_tabResults);
            _tabs.TabPages.Add(_tabUsage);
            _tabs.TabPages.Add(_tabDeep);
            _tabs.TabPages.Add(_tabPlan);
            BuildMemoryTab();
        }

        void BuildResultsTab()
        {
            // 用 ListBox 自绘,而不是 CheckedListBox:后者由系统原生绘制复选框,
            // 会盖掉 DrawItem 里画的内容(大小文字丢失、对勾不显示)。
            _filter = new ListBox();
            _filter.Dock = DockStyle.Fill;
            _filter.BorderStyle = BorderStyle.None;
            _filter.BackColor = Color.White;
            _filter.Font = new Font("Microsoft YaHei UI", 9F);
            _filter.IntegralHeight = false;
            _filter.ItemHeight = 36;
            _filter.DrawMode = DrawMode.OwnerDrawFixed;
            _filter.SelectionMode = SelectionMode.One;
            _filter.MouseDown += delegate(object s, MouseEventArgs e)
            {
                int idx = _filter.IndexFromPoint(e.Location);
                if (idx < 0 || idx >= CATS.Length) return;
                // 点在复选框附近或整行任意处都切换勾选
                _filterChecked[idx] = !_filterChecked[idx];
                _filter.Invalidate();
                if (!_suppressFilter) RefreshGrid();
            };
            _filter.DrawItem += delegate(object s, DrawItemEventArgs e)
            {
                if (e.Index < 0 || e.Index >= CATS.Length) return;
                bool chk = _filterChecked[e.Index];
                bool hover = (e.State & DrawItemState.Selected) != 0;
                using (var bg = new SolidBrush(hover ? C_SEL_BG : Color.White))
                    e.Graphics.FillRectangle(bg, e.Bounds);

                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                var box = new Rectangle(e.Bounds.Left + 10, e.Bounds.Top + (e.Bounds.Height - 14) / 2, 14, 14);
                if (chk)
                {
                    using (var b = new SolidBrush(C_ACCENT)) e.Graphics.FillRectangle(b, box);
                    using (var pen = new Pen(Color.White, 2f))
                    {
                        e.Graphics.DrawLines(pen, new Point[] {
                            new Point(box.Left + 3, box.Top + 7),
                            new Point(box.Left + 6, box.Top + 10),
                            new Point(box.Left + 11, box.Top + 4) });
                    }
                }
                else
                {
                    using (var pen = new Pen(C_LINE, 1.4f)) e.Graphics.DrawRectangle(pen, box);
                }

                string main = _filterMain[e.Index];
                string sub = _filterSub[e.Index];
                Color catCol = chk ? CatColor(CATS[e.Index]) : Color.FromArgb(170, 176, 184);

                var fMain = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
                var fSub = new Font("Microsoft YaHei UI", 8F);
                int textLeft = box.Right + 9;
                TextRenderer.DrawText(e.Graphics, main, fMain,
                    new Point(textLeft, e.Bounds.Top + 3), catCol, TextFormatFlags.NoPadding);
                TextRenderer.DrawText(e.Graphics, sub, fSub,
                    new Point(textLeft, e.Bounds.Top + 19), C_MUTED, TextFormatFlags.NoPadding);

                using (var pen = new Pen(Color.FromArgb(242, 244, 246)))
                    e.Graphics.DrawLine(pen, e.Bounds.Left + 8, e.Bounds.Bottom - 1,
                        e.Bounds.Right - 8, e.Bounds.Bottom - 1);
            };

            var lbl = new Label();
            lbl.Text = "按分类筛选";
            lbl.Dock = DockStyle.Top;
            lbl.Height = 34;
            lbl.TextAlign = ContentAlignment.MiddleLeft;
            lbl.Padding = new Padding(10, 0, 0, 0);
            lbl.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            lbl.ForeColor = C_TEXT;
            lbl.BackColor = Color.White;

            var lblHint = new Label();
            lblHint.Text = "点击行可显示/隐藏该分类";
            lblHint.Dock = DockStyle.Bottom;
            lblHint.Height = 30;
            lblHint.TextAlign = ContentAlignment.MiddleLeft;
            lblHint.Padding = new Padding(10, 0, 0, 0);
            lblHint.Font = new Font("Microsoft YaHei UI", 8F);
            lblHint.ForeColor = C_MUTED;
            lblHint.BackColor = Color.White;

            var leftWrap = new Panel();
            leftWrap.Dock = DockStyle.Left;
            leftWrap.Width = 208;
            leftWrap.Padding = new Padding(10, 10, 6, 10);
            leftWrap.BackColor = C_BG;

            var card = new Panel();
            card.Dock = DockStyle.Fill;
            card.BackColor = Color.White;
            card.Controls.Add(_filter);
            card.Controls.Add(lblHint);
            card.Controls.Add(lbl);
            card.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var p = new Pen(C_LINE))
                    e.Graphics.DrawRectangle(p, 0, 0, card.Width - 1, card.Height - 1);
            };
            leftWrap.Controls.Add(card);

            _grid = new DataGridView();
            _grid.Dock = DockStyle.Fill;
            _grid.BackgroundColor = Color.White;
            _grid.BorderStyle = BorderStyle.None;
            _grid.AllowUserToAddRows = false;
            _grid.AllowUserToDeleteRows = false;
            _grid.ReadOnly = true;
            _grid.RowHeadersVisible = false;
            _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _grid.MultiSelect = false;
            _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
            _grid.AllowUserToResizeRows = false;
            _grid.EnableHeadersVisualStyles = false;
            _grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(243, 245, 248);
            _grid.ColumnHeadersDefaultCellStyle.ForeColor = C_TEXT;
            _grid.ColumnHeadersDefaultCellStyle.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            _grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 0, 0, 0);
            _grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            _grid.ColumnHeadersHeight = 36;
            _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            _grid.RowTemplate.Height = 28;
            _grid.GridColor = Color.FromArgb(238, 240, 243);
            _grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            _grid.DefaultCellStyle.SelectionBackColor = C_SEL_BG;
            _grid.DefaultCellStyle.SelectionForeColor = C_TEXT;
            _grid.DefaultCellStyle.Padding = new Padding(6, 0, 6, 0);
            _grid.CellDoubleClick += delegate(object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0) return;
                object v = _grid.Rows[e.RowIndex].Cells["path"].Value;
                if (v != null) OpenInExplorer(v.ToString());
            };
            _grid.CellFormatting += delegate(object s, DataGridViewCellFormattingEventArgs e)
            {
                if (e.RowIndex < 0) return;
                if (_grid.Columns[e.ColumnIndex].Name == "cat")
                {
                    string key = e.Value as string;
                    if (key != null) e.Value = CatLabel(key);
                }
            };
            // 斑马纹:奇数行浅底,便于横向读长路径
            _grid.RowPrePaint += delegate(object s, DataGridViewRowPrePaintEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= _grid.Rows.Count) return;
                if ((e.State & DataGridViewElementStates.Selected) != 0) return;
                Color c = (e.RowIndex % 2 == 1) ? C_ROW_ALT : Color.White;
                using (var b = new SolidBrush(c))
                {
                    e.Graphics.FillRectangle(b, new Rectangle(0, e.RowBounds.Top,
                        _grid.Width, e.RowBounds.Height));
                }
            };

            AddCol("cat", "分类", 74, DataGridViewContentAlignment.MiddleLeft);
            AddCol("label", "位置", 176, DataGridViewContentAlignment.MiddleLeft);
            AddCol("mb", "大小 (MB)", 100, DataGridViewContentAlignment.MiddleRight);
            AddCol("files", "文件数", 84, DataGridViewContentAlignment.MiddleRight);
            AddCol("path", "路径(双击打开)", 560, DataGridViewContentAlignment.MiddleLeft);
            _grid.Columns["mb"].DefaultCellStyle.Format = "N1";
            _grid.Columns["files"].DefaultCellStyle.Format = "N0";
            // 位置列与路径列按比例吃掉剩余宽度,窗口变宽自动伸展
            _grid.Columns["label"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            _grid.Columns["label"].FillWeight = 60;
            _grid.Columns["path"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            _grid.Columns["path"].FillWeight = 140;
            _grid.Columns["path"].MinimumWidth = 200;

            var pad = new Panel();
            pad.Dock = DockStyle.Fill;
            pad.Padding = new Padding(6, 10, 10, 10);
            pad.BackColor = C_BG;
            pad.Controls.Add(_grid);

            _tabResults.Controls.Add(pad);
            _tabResults.Controls.Add(leftWrap);
        }

        // 中文分类名(界面显示用)与英文标识(数据用)的映射
        static string CatLabel(string c)
        {
            switch (c)
            {
                case "safe": return "安全";
                case "caution": return "谨慎";
                case "review": return "待确认";
                case "danger": return "禁删";
                case "keep": return "保留";
            }
            return c;
        }

        void AddCol(string name, string header, int width, DataGridViewContentAlignment align)
        {
            var c = new DataGridViewTextBoxColumn();
            c.Name = name;
            c.HeaderText = header;
            c.Width = width;
            c.SortMode = DataGridViewColumnSortMode.Automatic;
            c.DefaultCellStyle.Alignment = align;
            if (name == "mb" || name == "files") c.ValueType = typeof(double);
            _grid.Columns.Add(c);
        }

        void BuildDeepTab()
        {
            var split = new SplitContainer();
            split.Dock = DockStyle.Fill;
            split.Orientation = Orientation.Horizontal;
            split.BackColor = C_BG;
            split.SplitterWidth = 6;
            _gridTop = MakeDeepGrid();
            _gridUser = MakeDeepGrid();
            _gridBig = MakeDeepGrid();
            var topPane = new Panel();
            topPane.Dock = DockStyle.Fill;
            topPane.Padding = new Padding(10, 10, 10, 5);
            topPane.BackColor = C_BG;
            var lbl1 = MakeSectionLabel("C 盘一级目录 (≥100 MB) · 双击打开");
            topPane.Controls.Add(_gridTop);
            topPane.Controls.Add(lbl1);
            var mid = new SplitContainer();
            mid.Dock = DockStyle.Fill;
            mid.Orientation = Orientation.Horizontal;
            mid.BackColor = C_BG;
            mid.SplitterWidth = 6;
            var midPane = new Panel();
            midPane.Dock = DockStyle.Fill;
            midPane.Padding = new Padding(10, 5, 10, 5);
            midPane.BackColor = C_BG;
            var lbl2 = MakeSectionLabel("用户目录一级子目录 (≥200 MB) · 双击打开");
            midPane.Controls.Add(_gridUser);
            midPane.Controls.Add(lbl2);
            var botPane = new Panel();
            botPane.Dock = DockStyle.Fill;
            botPane.Padding = new Padding(10, 5, 10, 10);
            botPane.BackColor = C_BG;
            var lbl3 = MakeSectionLabel("大文件 (≥500 MB) · 双击定位");
            botPane.Controls.Add(_gridBig);
            botPane.Controls.Add(lbl3);
            mid.Panel1.Controls.Add(midPane);
            mid.Panel2.Controls.Add(botPane);
            split.Panel1.Controls.Add(topPane);
            split.Panel2.Controls.Add(mid);
            _tabDeep.Controls.Add(split);

            // 三块等高分配,窗口缩放时保持比例(避免写死像素导致小窗口挤压)
            EventHandler relayout = delegate
            {
                if (split.Height < 200 || mid.Height < 150) return;
                try
                {
                    split.SplitterDistance = Math.Max(120, (int)(split.Height * 0.34));
                    mid.SplitterDistance = Math.Max(100, (int)(mid.Height * 0.52));
                }
                catch { }
            };
            split.Resize += relayout;
            mid.Resize += relayout;
        }

        void BuildUsageTab()
        {
            var layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.Padding = new Padding(10);
            layout.ColumnCount = 1;
            layout.RowCount = 5;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));

            var tools = new FlowLayoutPanel();
            tools.Dock = DockStyle.Fill;
            tools.AutoSize = true;
            tools.WrapContents = true;
            _btnUsageUp = MakeButton("返回上级", Color.White, C_TEXT);
            _btnUsageRoot = MakeButton("返回根目录", Color.White, C_TEXT);
            _btnUsageChoose = MakeButton("扫描文件夹…", Color.White, C_TEXT);
            _btnUsageLocate = MakeButton("资源管理器定位", Color.White, C_TEXT);
            _btnUsageDelete = MakeButton("删除（回收站）", Color.FromArgb(207, 34, 46), Color.White);
            _btnUsageDelete.Enabled = false;
            tools.Controls.AddRange(new Control[] { _btnUsageUp, _btnUsageRoot, _btnUsageChoose, _btnUsageLocate, _btnUsageDelete });
            _btnUsageUp.Click += delegate
            {
                if (_usageView == null) return;
                var parent = Directory.GetParent(_usageView.Path);
                if (parent != null) LoadUsageView(parent.FullName);
            };
            _btnUsageRoot.Click += delegate { if (_usageSnapshot != null) LoadUsageView(_usageSnapshot.RootPath); };
            _btnUsageChoose.Click += delegate
            {
                using (var dialog = new FolderBrowserDialog())
                {
                    dialog.Description = "选择要查看空间占用的文件夹（只读扫描）";
                    dialog.ShowNewFolderButton = false;
                    if (_usageView != null) dialog.SelectedPath = _usageView.Path;
                    if (dialog.ShowDialog(this) == DialogResult.OK) StartUsageScan(dialog.SelectedPath);
                }
            };
            _btnUsageLocate.Click += delegate
            {
                if (_usageSelected != null && !string.IsNullOrEmpty(_usageSelected.Path))
                    OpenInExplorer(_usageSelected.Path);
            };
            _btnUsageDelete.Click += delegate { MoveSelectedToRecycleBin(); };

            _usagePath = new TextBox();
            _usagePath.Dock = DockStyle.Fill;
            _usagePath.ReadOnly = true;
            _usagePath.BackColor = Color.White;
            _usagePath.Font = F_CONS85;
            _usagePath.Text = "扫描后在此显示当前目录路径";

            _usageSummary = new Label();
            _usageSummary.Dock = DockStyle.Fill;
            _usageSummary.ForeColor = C_MUTED;
            _usageSummary.TextAlign = ContentAlignment.MiddleLeft;
            _usageSummary.Text = "勾选「深度扫描」后开始扫描，或点击「扫描文件夹…」。\r\n区块越大，占用越大；双击目录可进入下一层。";

            _treemap = new TreemapControl();
            _treemap.Dock = DockStyle.Fill;
            _treemap.EmptyText = "扫描完成后，在这里按大小显示文件和目录区块";
            _treemap.SelectionChanged += delegate(object sender, TreemapEntryEventArgs e)
            {
                if (_syncUsageSelection) return;
                SelectUsageEntry(e.Entry, true);
            };
            _treemap.EntryActivated += delegate(object sender, TreemapEntryEventArgs e)
            {
                if (e.Entry != null && e.Entry.IsDirectory && !e.IsAggregate)
                    LoadUsageView(e.Entry.Path);
            };

            _usageList = new ListView();
            _usageList.Dock = DockStyle.Fill;
            _usageList.View = View.Details;
            _usageList.VirtualMode = true;
            _usageList.FullRowSelect = true;
            _usageList.HideSelection = false;
            _usageList.MultiSelect = false;
            _usageList.BorderStyle = BorderStyle.FixedSingle;
            _usageList.Columns.Add("名称", 190);
            _usageList.Columns.Add("大小", 92, HorizontalAlignment.Right);
            _usageList.RetrieveVirtualItem += delegate(object sender, RetrieveVirtualItemEventArgs e)
            {
                if (_usageView == null || e.ItemIndex >= _usageView.Entries.Count)
                {
                    e.Item = new ListViewItem("");
                    return;
                }
                var entry = _usageView.Entries[e.ItemIndex];
                string name = (entry.IsDirectory ? "[目录] " : "") + entry.Name + (entry.IsComplete ? "" : " *");
                e.Item = new ListViewItem(new string[] { name, FormatUsageSize(entry.Bytes) });
                e.Item.ForeColor = entry.IsComplete ? C_TEXT : Color.FromArgb(154, 103, 0);
            };
            _usageList.SelectedIndexChanged += delegate
            {
                if (_syncUsageSelection || _usageView == null) return;
                if (_usageList.SelectedIndices.Count == 0) { SelectUsageEntry(null, false); return; }
                int index = _usageList.SelectedIndices[0];
                if (index < _usageView.Entries.Count) SelectUsageEntry(_usageView.Entries[index], false);
            };
            _usageList.ItemActivate += delegate
            {
                if (_usageSelected == null) return;
                if (_usageSelected.IsDirectory) LoadUsageView(_usageSelected.Path);
                else if (!string.IsNullOrEmpty(_usageSelected.Path)) OpenInExplorer(_usageSelected.Path);
            };

            var split = new SplitContainer();
            split.Dock = DockStyle.Fill;
            split.Size = new Size(900, 400);
            split.SplitterDistance = 600;
            split.Panel1MinSize = 160;
            split.Panel2MinSize = 100;
            split.FixedPanel = FixedPanel.Panel2;
            split.Panel1.Controls.Add(_treemap);
            split.Panel2.Controls.Add(_usageList);
            bool positioned = false;
            split.SizeChanged += delegate
            {
                if (!positioned && split.Width >= 600)
                {
                    split.SplitterDistance = Math.Max(160, split.Width - 295);
                    positioned = true;
                }
            };

            _usageSelection = new TextBox();
            _usageSelection.Dock = DockStyle.Fill;
            _usageSelection.Multiline = true;
            _usageSelection.ReadOnly = true;
            _usageSelection.ScrollBars = ScrollBars.Vertical;
            _usageSelection.BackColor = Color.White;
            _usageSelection.Text = "单击区块查看详情；右侧列表可查看包括小项在内的全部直属文件和目录。";

            layout.Controls.Add(tools, 0, 0);
            layout.Controls.Add(_usagePath, 0, 1);
            layout.Controls.Add(_usageSummary, 0, 2);
            layout.Controls.Add(split, 0, 3);
            layout.Controls.Add(_usageSelection, 0, 4);
            _tabUsage.Controls.Add(layout);
            UpdateUsageNavigation();
        }

        static string FormatUsageSize(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB", "PB", "EB" };
            double size = bytes;
            int unit = 0;
            while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
            return size.ToString(unit == 0 ? "N0" : "N2") + " " + units[unit];
        }

        // Windows can return an empty Known Folder under a restricted process token.
        // Use the inherited profile path before constructing any scan targets.
        internal static string ResolveUserProfilePath(string knownPath, string environmentPath)
        {
            foreach (string candidate in new[] { knownPath, environmentPath })
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                try
                {
                    string root = Path.GetPathRoot(candidate);
                    if (!Path.IsPathRooted(candidate) || string.IsNullOrEmpty(root) || root == "\\" ||
                        (root.Length == 2 && root[1] == ':')) continue;
                    return Path.GetFullPath(candidate);
                }
                catch (ArgumentException) { }
                catch (NotSupportedException) { }
            }
            throw new InvalidOperationException("无法确定用户目录，请检查 USERPROFILE 环境变量。");
        }

        static string UserProfilePath()
        {
            return ResolveUserProfilePath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetEnvironmentVariable("USERPROFILE"));
        }

        bool UsageBusy()
        {
            return (_worker != null && _worker.IsBusy) || (_usageWorker != null && _usageWorker.IsBusy);
        }

        void UpdateUsageNavigation()
        {
            bool ready = !UsageBusy() && !_closing;
            bool hasView = _usageView != null && _usageSnapshot != null;
            bool atRoot = !hasView || string.Equals(_usageView.Path.TrimEnd('\\'),
                _usageSnapshot.RootPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            _btnUsageChoose.Enabled = ready;
            _btnUsageUp.Enabled = ready && hasView && !atRoot;
            _btnUsageRoot.Enabled = ready && hasView && !atRoot;
            _btnUsageLocate.Enabled = ready && _usageSelected != null && !string.IsNullOrEmpty(_usageSelected.Path);
            string protectedPathReason;
            _btnUsageDelete.Enabled = ready && _usageView != null && _usageSelected != null
                && _usageSelected.IsComplete
                && RecycleBinAction.CanMove(_usageSelected.Path, _usageView.Path, out protectedPathReason);
            _treemap.Enabled = ready;
            _usageList.Enabled = ready;
        }

        void ApplyUsageView(UsageView view)
        {
            _syncUsageSelection = true;
            _usageList.SelectedIndices.Clear();
            _usageList.VirtualListSize = 0;
            _usageView = view;
            _usageSelected = null;
            _treemap.SetView(view);
            if (view != null) _usageList.VirtualListSize = view.Entries.Count;
            _syncUsageSelection = false;
            if (view != null)
            {
                _usagePath.Text = view.Path;
                _usageSummary.Text = string.Format("已统计 {0} · {1:N0} 个直属项目 · 面积表示文件逻辑大小，非磁盘实际分配空间\r\n{2}",
                    FormatUsageSize(view.TotalBytes), view.Entries.Count,
                    view.IsComplete ? "双击目录下钻；返回上级可继续比较；右侧列表包含全部小项。" :
                    "统计不完整：部分内容无法读取或已变化；列表中带 * 的项目未完整统计。");
            }
            _usageSelection.Text = "单击区块或列表项查看大小、占比和完整路径。";
            UpdateUsageNavigation();
        }

        void SelectUsageEntry(UsageEntry entry, bool fromMap)
        {
            _usageSelected = entry;
            _syncUsageSelection = true;
            if (!fromMap) _treemap.SelectEntry(entry);
            else
            {
                _usageList.SelectedIndices.Clear();
                if (entry != null && _usageView != null)
                {
                    int index = _usageView.Entries.IndexOf(entry);
                    if (index >= 0) { _usageList.SelectedIndices.Add(index); _usageList.EnsureVisible(index); }
                }
            }
            _syncUsageSelection = false;
            if (entry != null)
            {
                double fraction = _usageView != null && _usageView.TotalBytes > 0 ? (double)entry.Bytes / _usageView.TotalBytes : 0;
                _usageSelection.Text = string.Format("{0}  |  {1}  |  当前目录占比 {2:P2}{3}\r\n{4}",
                    entry.Name, FormatUsageSize(entry.Bytes), fraction,
                    entry.IsComplete ? "" : "  |  统计不完整", string.IsNullOrEmpty(entry.Path) ? "在右侧列表中选择小项可查看详情。" : entry.Path);
            }
            else _usageSelection.Text = "单击区块或列表项查看大小、占比和完整路径。";
            UpdateUsageNavigation();
        }

        void MoveSelectedToRecycleBin()
        {
            if (UsageBusy() || _usageView == null || _usageSelected == null) return;
            if (!_usageSelected.IsComplete)
            {
                MessageBox.Show(this, "此项目统计不完整。为避免误移含未统计内容的文件夹，请先重新扫描。",
                    "无法移入回收站", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string reason;
            if (!RecycleBinAction.CanMove(_usageSelected.Path, _usageView.Path, out reason))
            {
                MessageBox.Show(this, reason, "无法移入回收站", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                UpdateUsageNavigation();
                return;
            }
            string kind = _usageSelected.IsDirectory ? "文件夹及其内容" : "文件";
            string message = string.Format("将所选{0}移入 Windows 回收站：\r\n\r\n{1}\r\n\r\n扫描时大小：{2}\r\n文件夹内的全部内容也会一起移走。\r\n\r\n可从回收站尝试还原；如 Windows 提示永久删除，请取消。是否继续？",
                kind, _usageSelected.Path, FormatUsageSize(_usageSelected.Bytes));
            if (MessageBox.Show(this, message, "确认移入回收站", MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            BeginUsageWork(new UsageRequest { Path = _usageView.Path, Scan = true, RecyclePath = _usageSelected.Path });
        }

        void LoadUsageView(string path)
        {
            if (_usageSnapshot == null || UsageBusy()) return;
            if (!_usageSnapshot.ContainsDirectory(path))
            {
                _usageSummary.Text = "该目录不在本次扫描快照中，可能在扫描后新增；请重新扫描后查看。";
                _statusLabel.Text = "需要重新扫描目录";
                return;
            }
            BeginUsageWork(new UsageRequest { Path = path, Snapshot = _usageSnapshot });
        }

        void StartUsageScan(string path)
        {
            if (UsageBusy()) return;
            _tabs.SelectedTab = _tabUsage;
            BeginUsageWork(new UsageRequest { Path = path, Scan = true });
        }

        void BeginUsageWork(UsageRequest request)
        {
            // Deletion refreshes the original tree, while keeping the current view.
            // Otherwise the current directory becomes a new root and loses its parents.
            string scanRoot = !string.IsNullOrEmpty(request.RecyclePath) && _usageSnapshot != null
                ? _usageSnapshot.RootPath : request.Path;
            var worker = new BackgroundWorker();
            _usageWorker = worker;
            worker.WorkerSupportsCancellation = true;
            worker.WorkerReportsProgress = true;
            worker.DoWork += delegate(object sender, DoWorkEventArgs e)
            {
                try
                {
                    Func<bool> cancelled = delegate { return worker.CancellationPending || _closing; };
                    if (!string.IsNullOrEmpty(request.RecyclePath))
                    {
                        string deleteError;
                        if (!RecycleBinAction.TryMove(request.RecyclePath, request.Path, delegate { return cancelled(); }, out deleteError))
                            throw new IOException(deleteError);
                    }
                    var snapshot = request.Scan ? UsageSnapshot.Scan(scanRoot, cancelled,
                        delegate(string path) { worker.ReportProgress(0, "正在统计目录：" + path); }) : request.Snapshot;
                    var view = snapshot.GetView(request.Path, cancelled);
                    if (cancelled()) { e.Cancel = true; return; }
                    e.Result = new UsageResponse { Snapshot = snapshot, View = view };
                }
                catch (OperationCanceledException) { e.Cancel = true; }
            };
            worker.ProgressChanged += delegate(object sender, ProgressChangedEventArgs e)
            {
                if (!_closing && !IsDisposed) _statusLabel.Text = (string)e.UserState;
            };
            worker.RunWorkerCompleted += delegate(object sender, RunWorkerCompletedEventArgs e)
            {
                _usageWorker = null;
                worker.Dispose();
                if (_closing || IsDisposed) return;
                if (!string.IsNullOrEmpty(request.RecyclePath))
                {
                    // A shell operation can partially complete even when it reports an error.
                    // Never export or navigate using the old scan after attempting a delete.
                    _result = null;
                    _btnExport.Enabled = false;
                    _btnOpen.Enabled = false;
                    _grid.Rows.Clear();
                    _gridTop.Rows.Clear();
                    _gridUser.Rows.Clear();
                    _gridBig.Rows.Clear();
                    _statusSize.Text = "内容已变化；请重新扫描以更新完整报告";
                    _usageSnapshot = null;
                    ApplyUsageView(null);
                }
                _btnScan.Enabled = true;
                _chkDeep.Enabled = true;
                _btnCancel.Enabled = false;
                _progress.Visible = false;
                _progress.Style = ProgressBarStyle.Continuous;
                if (e.Cancelled)
                {
                    if (_usageView != null) ApplyUsageView(_usageView);
                    else _usageSummary.Text = "扫描已取消，可以重新扫描文件夹或开始深度扫描。";
                    _statusLabel.Text = "已取消";
                }
                else if (e.Error != null)
                {
                    _usageSummary.Text = (string.IsNullOrEmpty(request.RecyclePath) ? "无法读取目录：" : "删除或刷新失败，请重新扫描并检查回收站：") + e.Error.Message;
                    _statusLabel.Text = string.IsNullOrEmpty(request.RecyclePath) ? "目录读取失败" : "删除或刷新失败";
                }
                else
                {
                    var response = (UsageResponse)e.Result;
                    _usageSnapshot = response.Snapshot;
                    ApplyUsageView(response.View);
                    _statusLabel.Text = string.IsNullOrEmpty(request.RecyclePath)
                        ? "空间占用图已更新" : "已移入回收站；当前目录统计已刷新，可从回收站尝试还原";
                    if (!string.IsNullOrEmpty(request.RecyclePath))
                        _usageSummary.Text = "项目已移入回收站；当前目录统计已刷新。可从回收站尝试还原。\r\n" + _usageSummary.Text;
                }
                UpdateUsageNavigation();
            };
            _btnScan.Enabled = false;
            _chkDeep.Enabled = false;
            _btnCancel.Enabled = string.IsNullOrEmpty(request.RecyclePath);
            _progress.Style = ProgressBarStyle.Marquee;
            _progress.Visible = true;
            _usageSummary.Text = !string.IsNullOrEmpty(request.RecyclePath) ? "正在检查项目并移入回收站，完成后刷新统计…" : request.Scan ? "正在扫描目录，完成后显示占用图…" : "正在读取当前目录…";
            _statusLabel.Text = !string.IsNullOrEmpty(request.RecyclePath) ? "正在删除所选项目，请等待 Windows 完成…" : request.Scan ? "正在统计文件夹空间…" : "正在读取目录…";
            worker.RunWorkerAsync();
            UpdateUsageNavigation();
        }

        static Label MakeSectionLabel(string text)
        {
            var l = new Label();
            l.Text = text;
            l.Dock = DockStyle.Top;
            l.Height = 26;
            l.ForeColor = C_TEXT;
            l.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            l.TextAlign = ContentAlignment.MiddleLeft;
            return l;
        }
        DataGridView MakeDeepGrid()
        {
            var g = new DataGridView();
            g.Dock = DockStyle.Fill;
            g.BackgroundColor = Color.White;
            g.BorderStyle = BorderStyle.FixedSingle;
            g.AllowUserToAddRows = false;
            g.AllowUserToDeleteRows = false;
            g.ReadOnly = true;
            g.RowHeadersVisible = false;
            g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            g.MultiSelect = false;
            g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            g.RowTemplate.Height = 26;
            g.EnableHeadersVisualStyles = false;
            g.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(243, 245, 248);
            g.ColumnHeadersDefaultCellStyle.ForeColor = C_TEXT;
            g.ColumnHeadersDefaultCellStyle.Font = F_BOLD9;
            g.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 0, 0, 0);
            g.ColumnHeadersHeight = 32;
            g.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            g.DefaultCellStyle.SelectionBackColor = C_SEL_BG;
            g.DefaultCellStyle.SelectionForeColor = C_TEXT;
            g.DefaultCellStyle.Padding = new Padding(6, 0, 6, 0);
            var c1 = new DataGridViewTextBoxColumn();
            c1.Name = "dpath"; c1.HeaderText = "路径(双击打开)"; c1.FillWeight = 76;
            c1.DefaultCellStyle.Font = F_CONS85;
            c1.DefaultCellStyle.ForeColor = C_MUTED;
            c1.DefaultCellStyle.SelectionForeColor = C_MUTED;
            var c2 = new DataGridViewTextBoxColumn();
            c2.Name = "dsize"; c2.HeaderText = "大小"; c2.FillWeight = 24;
            c2.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            c2.DefaultCellStyle.Font = F_BOLD9;
            g.Columns.Add(c1); g.Columns.Add(c2);
            g.CellDoubleClick += delegate(object s, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0) return;
                var gv = (DataGridView)s;
                object v = gv.Rows[e.RowIndex].Cells["dpath"].Value;
                if (v != null) OpenInExplorer(v.ToString());
            };
            g.RowPrePaint += delegate(object s, DataGridViewRowPrePaintEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= g.Rows.Count) return;
                if ((e.State & DataGridViewElementStates.Selected) != 0) return;
                Color c = (e.RowIndex % 2 == 1) ? C_ROW_ALT : Color.White;
                using (var b = new SolidBrush(c))
                    e.Graphics.FillRectangle(b, new Rectangle(0, e.RowBounds.Top, g.Width, e.RowBounds.Height));
            };
            return g;
        }
        void RefreshDeep()
        {
            if (_result == null) return;
            FillDeep(_gridTop, _result.TopDirs, false, "未采集数据 · 请勾选「深度扫描」后重新扫描");
            FillDeep(_gridUser, _result.UserDirs, false, "未采集数据 · 请勾选「深度扫描」后重新扫描");
            FillDeep(_gridBig, _result.BigFiles, true, "没有 ≥500 MB 的文件");
        }

        static void FillDeep(DataGridView g, List<KeyValuePair<string, long>> items, bool asGB, string emptyHint)
        {
            g.Rows.Clear();
            if (items == null || items.Count == 0)
            {
                // 空表给出说明,避免看起来像功能失效
                if (!string.IsNullOrEmpty(emptyHint))
                {
                    int r0 = g.Rows.Add();
                    g.Rows[r0].Cells["dpath"].Value = emptyHint;
                    g.Rows[r0].Cells["dsize"].Value = "";
                    g.Rows[r0].DefaultCellStyle.ForeColor = C_MUTED;
                    g.Rows[r0].DefaultCellStyle.SelectionForeColor = C_MUTED;
                    g.Rows[r0].DefaultCellStyle.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Italic);
                }
                return;
            }
            foreach (var kv in items)
            {
                int r = g.Rows.Add();
                g.Rows[r].Cells["dpath"].Value = kv.Key;
                g.Rows[r].Cells["dsize"].Value = asGB ? (kv.Value / 1073741824.0).ToString("N2") + " GB" : (kv.Value / 1048576.0).ToString("N1") + " MB";
            }
        }
        void BuildPlanTab()
        {
            _plan = new RichTextBox();
            _plan.Dock = DockStyle.Fill;
            _plan.ReadOnly = true;
            _plan.BorderStyle = BorderStyle.None;
            _plan.BackColor = Color.White;
            _plan.Font = new Font("Consolas", 9.5F);
            _plan.WordWrap = false;
            _plan.DetectUrls = false;
            _plan.Text = PlanText();
            // 让计划正文与卡片之间有呼吸感
            _plan.Padding = new Padding(6);

            var card = new Panel();
            card.Dock = DockStyle.Fill;
            card.BackColor = Color.White;
            card.Controls.Add(_plan);
            card.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var p = new Pen(C_LINE))
                    e.Graphics.DrawRectangle(p, 0, 0, card.Width - 1, card.Height - 1);
            };

            var pad = new Panel();
            pad.Dock = DockStyle.Fill;
            pad.Padding = new Padding(10);
            pad.BackColor = C_BG;
            pad.Controls.Add(card);

            _tabPlan.Controls.Add(pad);
        }

        static string PlanText()
        {
            var sb = new StringBuilder();
            sb.AppendLine("清理计划(本页命令需手动运行;空间占用图另有确认式回收站操作)");
            sb.AppendLine("==================================================");
            sb.AppendLine();
            sb.AppendLine("提示:扫描不会自动清理。下面的命令请复制后");
            sb.AppendLine("      在 PowerShell 中自行检查并手动执行;工具栏「复制清理命令」");
            sb.AppendLine("      可把第 1-2 步命令放入剪贴板。");
            sb.AppendLine();
            sb.AppendLine("【第 1 步 · 零风险,约 11 GB】");
            sb.AppendLine();
            sb.AppendLine("# 1. 用户 Temp 临时目录(含 7-Zip 解压残留,约 6 GB)");
            sb.AppendLine("Remove-Item \"$env:TEMP\\*\" -Recurse -Force -ErrorAction SilentlyContinue");
            sb.AppendLine();
            sb.AppendLine("# 2. 清空回收站(约 4.8 GB)");
            sb.AppendLine("Clear-RecycleBin -Force");
            sb.AppendLine();
            sb.AppendLine("# 3. Windows 更新下载缓存(约 0.87 GB,需管理员,临时停服务)");
            sb.AppendLine("Stop-Service wuauserv, bits -Force");
            sb.AppendLine("Remove-Item \"C:\\Windows\\SoftwareDistribution\\Download\\*\" -Recurse -Force -ErrorAction SilentlyContinue");
            sb.AppendLine("Start-Service wuauserv, bits");
            sb.AppendLine();
            sb.AppendLine("# 4. 崩溃转储");
            sb.AppendLine("Remove-Item \"$env:LOCALAPPDATA\\CrashDumps\\*\" -Recurse -Force -ErrorAction SilentlyContinue");
            sb.AppendLine();
            sb.AppendLine("# 5. HP 打印驱动残留(约 0.12 GB)");
            sb.AppendLine("Remove-Item \"C:\\HP_LJ4101-4104\" -Recurse -Force -ErrorAction SilentlyContinue");
            sb.AppendLine();
            sb.AppendLine();
            sb.AppendLine("【第 2 步 · 低风险缓存,约 2.5 GB】");
            sb.AppendLine();
            sb.AppendLine("npm cache clean --force      # npm 缓存 (Local + Roaming,约 1.7 GB)");
            sb.AppendLine("uv cache clean               # uv 缓存");
            sb.AppendLine();
            sb.AppendLine("# Edge 缓存:先完全退出 Edge,再执行(约 0.37 GB)");
            sb.AppendLine("Remove-Item \"$env:LOCALAPPDATA\\Microsoft\\Edge\\User Data\\Default\\Cache\\*\" -Recurse -Force -ErrorAction SilentlyContinue");
            sb.AppendLine();
            sb.AppendLine();
            sb.AppendLine("【第 3 步 · 需人工确认】");
            sb.AppendLine();
            sb.AppendLine(".codex           约 2.3 GB   不再用 Codex CLI 可整个删除");
            sb.AppendLine(".gradle\\caches   约 1.7 GB   不写 Java/Android 可删,删后下次构建重新下载");
            sb.AppendLine("%APPDATA%\\Tencent 约 1 GB   QQ/微信数据 —— 务必先确认是否为聊天记录,勿盲删");
            sb.AppendLine();
            sb.AppendLine();
            sb.AppendLine("【第 4 步 · 系统瘦身(可选,1-3 GB,需管理员)】");
            sb.AppendLine();
            sb.AppendLine("# 不带 /ResetBase,保留卸载更新的回滚能力;耗时 10-30 分钟");
            sb.AppendLine("Dism /Online /Cleanup-Image /StartComponentCleanup");
            sb.AppendLine();
            sb.AppendLine();
            sb.AppendLine("【不要碰】");
            sb.AppendLine();
            sb.AppendLine("C:\\Windows\\Installer            程序安装/修复/卸载的依赖");
            sb.AppendLine("C:\\ProgramData\\Package Cache    同上");
            sb.AppendLine("C:\\Windows\\WinSxS               只能通过上面的 DISM 清理,切勿手动删");
            sb.AppendLine("C:\\MSOCache                      Office 安装/修复依赖");
            sb.AppendLine("Program Files*\\dotnet            .NET 运行时");
            sb.AppendLine(".vscode\\extensions              编辑器扩展本体");
            sb.AppendLine("%APPDATA%\\Code                  编辑器用户数据");
            sb.AppendLine();
            sb.AppendLine();
            sb.AppendLine("【需人工确认的内容(工具只统计,不自动清理)】");
            sb.AppendLine();
            sb.AppendLine("隐私记录   Recent / 跳转列表     最近打开文档与任务栏记录,清理可保护隐私");
            sb.AppendLine("开发缓存   .nuget / HuggingFace / torch / .conda / JetBrains / Unity");
            sb.AppendLine("                                 依赖与模型缓存,删后需重新下载(可能很大)");
            sb.AppendLine("设备备份   MobileSync\\Backup     iPhone/iPad 本地备份,含个人数据,勿盲删");
            sb.AppendLine("模拟器镜像 .android\\avd          模拟器虚拟磁盘,含个人数据");
            sb.AppendLine("聊天数据   Tencent / DingTalk / xwechat_files");
            sb.AppendLine("                                 聊天记录与接收文件,务必先确认再清");
            sb.AppendLine("应用数据   %LOCALAPPDATA%\\Packages   UWP 应用设置与登录态");
            sb.AppendLine("Microsoft Teams / Firefox 配置   含登录态,仅可清其中的 Cache 子目录");
            return sb.ToString();
        }

        static void OpenInExplorer(string path)
        {
            try
            {
                if (Directory.Exists(path)) Process.Start("explorer.exe", "\"" + path + "\"");
                else if (File.Exists(path)) Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else MessageBox.Show("路径不存在:\r\n" + path, "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "无法打开", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        void CopyPlan()
        {
            try
            {
                Clipboard.SetText("Remove-Item \"$env:TEMP\\*\" -Recurse -Force -ErrorAction SilentlyContinue\r\n" +
                    "Clear-RecycleBin -Force\r\n" +
                    "Stop-Service wuauserv, bits -Force\r\n" +
                    "Remove-Item \"C:\\Windows\\SoftwareDistribution\\Download\\*\" -Recurse -Force -ErrorAction SilentlyContinue\r\n" +
                    "Start-Service wuauserv, bits\r\n" +
                    "Remove-Item \"$env:LOCALAPPDATA\\CrashDumps\\*\" -Recurse -Force -ErrorAction SilentlyContinue\r\n" +
                    "Remove-Item \"C:\\HP_LJ4101-4104\" -Recurse -Force -ErrorAction SilentlyContinue\r\n" +
                    "npm cache clean --force\r\n" +
                    "uv cache clean");
                _statusLabel.Text = "第 1-2 步命令已复制到剪贴板 —— 请以管理员身份在 PowerShell 中粘贴执行";
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "复制失败", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        // ---- status ----
        void BuildStatus()
        {
            _status = new StatusStrip();
            _status.BackColor = Color.FromArgb(240, 242, 245);
            _status.SizingGrip = false;

            _progress = new ToolStripProgressBar();
            _progress.Size = new Size(220, 14);
            _progress.Visible = false;
            _progress.Style = ProgressBarStyle.Continuous;

            _statusLabel = new ToolStripStatusLabel();
            _statusLabel.Text = "就绪";
            _statusLabel.Spring = true;
            _statusLabel.TextAlign = ContentAlignment.MiddleLeft;

            _statusSize = new ToolStripStatusLabel();
            _statusSize.Text = "";

            _status.Items.Add(_progress);
            _status.Items.Add(_statusLabel);
            _status.Items.Add(_statusSize);
        }

        // =============== scanning ===============
        void StartScan()
        {
            if (UsageBusy()) return;
            _btnScan.Enabled = false;
            _btnExport.Enabled = false;
            _btnOpen.Enabled = false;
            _grid.Rows.Clear();
            _filter.Items.Clear();
            _gridTop.Rows.Clear();
            _gridUser.Rows.Clear();
            _gridBig.Rows.Clear();
            _usageSnapshot = null;
            ApplyUsageView(null);
            _usagePath.Text = "正在扫描…";
            _usageSummary.Text = _chkDeep.Checked ? "正在统计目录，完成后生成空间占用图…" : "快速扫描仅统计常见位置；开启深度扫描或点击「扫描文件夹…」生成占用图。";
            _statusLabel.Text = "正在扫描...";
            _statusSize.Text = "";
            _progress.Visible = true;
            _progress.Style = ProgressBarStyle.Continuous;
            _progress.Value = 0;
            _chkDeep.Enabled = false;
            _btnCancel.Enabled = true;

            _worker = new BackgroundWorker();
            _worker.WorkerReportsProgress = true;
            _worker.WorkerSupportsCancellation = true;
            _worker.DoWork += Worker_DoWork;
            _worker.ProgressChanged += Worker_ProgressChanged;
            _worker.RunWorkerCompleted += Worker_Completed;
            _worker.RunWorkerAsync(_chkDeep.Checked);
            UpdateUsageNavigation();
        }

        void Worker_ProgressChanged(object sender, ProgressChangedEventArgs e)
        {
            if (_closing || IsDisposed) return;
            _progress.Style = _chkDeep.Checked && e.ProgressPercentage < 70
                ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
            _progress.Value = Math.Max(0, Math.Min(100, e.ProgressPercentage));
            if (e.UserState != null) _statusLabel.Text = e.UserState.ToString();
        }

        void Worker_Completed(object sender, RunWorkerCompletedEventArgs e)
        {
            ((BackgroundWorker)sender).Dispose();
            _worker = null;
            if (_closing || IsDisposed) return;
            _progress.Visible = false;
            _progress.Style = ProgressBarStyle.Continuous;
            _btnScan.Enabled = true;
            _chkDeep.Enabled = true;
            _btnCancel.Enabled = false;
            UpdateUsageNavigation();
            if (e.Cancelled)
            {
                _statusLabel.Text = "已取消扫描";
                _usagePath.Text = "扫描已取消";
                _usageSummary.Text = "扫描已取消，可以重新开始扫描。";
                return;
            }

            if (e.Error != null)
            {
                _statusLabel.Text = "扫描出错";
                _usagePath.Text = "尚未生成空间占用图";
                _usageSummary.Text = "本次扫描出错，请重新扫描或选择文件夹重试。";
                MessageBox.Show(e.Error.Message, "扫描出错", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            _result = (ScanResult)e.Result;
            ShowDiskInfo(_result);
            PopulateFilter(_result);
            RefreshGrid();
            RefreshDeep();
            _usageSnapshot = _result.Usage;
            if (_result.UsageRoot != null) ApplyUsageView(_result.UsageRoot);
            else
            {
                _usagePath.Text = "尚未生成空间占用图";
                UpdateUsageNavigation();
            }

            _btnExport.Enabled = true;
            _btnOpen.Enabled = true;
            long totalBytes = _result.Items.Sum(i => i.Bytes);
            _statusLabel.Text = string.Format("扫描完成,用时 {0:N1} 秒", _result.Seconds);
            _statusSize.Text = string.Format("共 {0} 个位置 / {1:N2} GB", _result.Items.Count, totalBytes / 1073741824.0);
            if (_autoQuick) { try { System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cscan_quick.txt"), _result.Seconds.ToString("N1")); } catch { } Application.Exit(); return; }
        }

        void Worker_DoWork(object sender, DoWorkEventArgs e)
        {
            var w = (BackgroundWorker)sender;
            Func<bool> cancelled = delegate { return w.CancellationPending || _closing; };
            try
            {
                bool deep = (bool)e.Argument;
                var res = new ScanResult();
                var sw = Stopwatch.StartNew();

                // disk info
                try
                {
                    var d = DriveInfo.GetDrives().FirstOrDefault(x => x.Name.StartsWith("C:"));
                    if (d != null)
                    {
                        res.HasDisk = true;
                        res.TotalGB = d.TotalSize / 1073741824.0;
                        res.FreeGB = d.TotalFreeSpace / 1073741824.0;
                    }
                }
                catch { }

                BuildTargets(res.Items);

                if (deep)
                {
                    w.ReportProgress(2, @"正在统计 C:\ 目录层级和文件大小...");
                    res.Usage = UsageSnapshot.Scan(@"C:\", cancelled,
                        delegate(string path) { w.ReportProgress(5, "正在统计目录：" + path); });
                    w.ReportProgress(70, "目录汇总完成，正在匹配常见扫描位置...");
                }

                int done = 0;
                int n = res.Items.Count;
                var po = new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, Math.Max(2, Environment.ProcessorCount)) };
                Parallel.ForEach(res.Items, po, it =>
                {
                    if (cancelled()) return;
                    try
                    {
                        if (it.IsFile)
                        {
                            var fi = new FileInfo(it.Path);
                            it.Exists = fi.Exists;
                            if (it.Exists) { it.Bytes = fi.Length; it.Files = 1; }
                        }
                        else
                        {
                            long cachedBytes, cachedFiles;
                            bool cachedComplete;
                            it.Exists = Directory.Exists(it.Path);
                            if (res.Usage != null && res.Usage.TryGetDirectory(it.Path, out cachedBytes, out cachedFiles, out cachedComplete))
                            {
                                it.Bytes = cachedBytes;
                                it.Files = cachedFiles;
                            }
                            else if (it.Exists)
                            {
                                long b, f;
                                SizeDir(it.Path, out b, out f, cancelled);
                                it.Bytes = b; it.Files = f;
                            }
                        }
                    }
                    catch (OperationCanceledException) { return; }
                    catch { it.Exists = false; }
                    int d = System.Threading.Interlocked.Increment(ref done);
                    if (d % 4 == 0 || d == n)
                        w.ReportProgress((deep ? 70 : 0) + (int)(d * (deep ? 18.0 : 99.0) / n), "正在扫描 " + d + "/" + n + ":" + it.Label);
                });

                if (cancelled()) { e.Cancel = true; return; }
                if (deep)
                {
                    string up = UserProfilePath();
                    w.ReportProgress(90, "正在生成目录明细...");
                    res.TopDirs = res.Usage.GetChildrenSummary(res.Usage.RootPath, 100L * 1048576L);
                    var userUsage = res.Usage;
                    if (!userUsage.ContainsDirectory(up))
                        userUsage = UsageSnapshot.Scan(up, cancelled,
                            delegate(string path) { w.ReportProgress(92, "正在统计用户目录：" + path); });
                    res.UserDirs = userUsage.GetChildrenSummary(up, 200L * 1048576L);
                    res.BigFiles = userUsage.GetLargestFiles(up, 500L * 1048576L, 40);
                    w.ReportProgress(98, "正在生成空间占用图...");
                    res.UsageRoot = res.Usage.GetView(res.Usage.RootPath, cancelled);
                }

                if (cancelled()) { e.Cancel = true; return; }
                sw.Stop();
                res.Seconds = sw.Elapsed.TotalSeconds;
                w.ReportProgress(100, "完成");
                e.Result = res;
            }
            catch (OperationCanceledException) { e.Cancel = true; }
        }

        void BuildTargets(List<ScanItem> list)
        {
            string up = UserProfilePath();
            string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string ra = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string tmp = Path.GetTempPath().TrimEnd('\\');

            Add(list, "用户 Temp 临时目录", tmp, "safe", "缓存/临时文件,可放心清理");
            Add(list, "Windows Temp", @"C:\Windows\Temp", "safe", "系统临时文件,可清理");
            Add(list, "Windows 更新下载缓存", @"C:\Windows\SoftwareDistribution\Download", "safe", "已安装更新的残留,可清理");
            Add(list, "传递优化缓存", @"C:\Windows\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache", "safe", "P2P 更新缓存,可清理");
            Add(list, "传递优化缓存 (PD)", pd + @"\Microsoft\Windows\DeliveryOptimization\Cache", "safe", "P2P 更新缓存,可清理");
            Add(list, "错误报告 (系统)", pd + @"\Microsoft\Windows\WER", "safe", "错误报告,可清理");
            Add(list, "错误报告 (用户)", la + @"\Microsoft\Windows\WER", "safe", "错误报告,可清理");
            Add(list, "崩溃转储", la + @"\CrashDumps", "safe", "程序崩溃转储文件,可清理");
            Add(list, "内核报告", @"C:\Windows\LiveKernelReports", "safe", "内核诊断报告,可清理");
            Add(list, "蓝屏 Minidump", @"C:\Windows\Minidump", "safe", "蓝屏转储,可清理");
            Add(list, "缩略图缓存", la + @"\Microsoft\Windows\Explorer", "safe", "缩略图缓存,自动重建");
            Add(list, "IE/Edge 传统缓存", la + @"\Microsoft\Windows\INetCache", "safe", "浏览器缓存,自动重建");
            Add(list, "回收站", @"C:\$Recycle.Bin", "safe", "回收站内容,清空即释放");
            Add(list, "npm 缓存 (Local)", la + @"\npm-cache", "safe", "npm cache clean --force");
            Add(list, "npm 缓存 (Roaming)", ra + @"\npm", "safe", "npm cache clean --force");
            Add(list, "uv 缓存", la + @"\uv", "safe", "uv cache clean");
            Add(list, "pip 缓存", la + @"\pip\cache", "safe", "pip cache purge");
            Add(list, "Yarn 缓存", la + @"\Yarn\Cache", "safe", "yarn cache clean");
            Add(list, "pnpm 存储", la + @"\pnpm\store", "safe", "pnpm store prune");
            Add(list, "Chrome 缓存", la + @"\Google\Chrome\User Data\Default\Cache", "safe", "浏览器缓存,自动重建");
            Add(list, "Edge 缓存", la + @"\Microsoft\Edge\User Data\Default\Cache", "safe", "浏览器缓存,需先关闭 Edge");
            Add(list, "Edge 用户数据", la + @"\Microsoft\Edge", "caution", "含配置/书签/登录态,只清 Cache 子目录");
            Add(list, "VSCode 缓存", la + @"\Code", "safe", "编辑器缓存,自动重建");
            Add(list, "Discord 缓存", la + @"\Discord\Cache", "safe", "应用缓存,自动重建");
            Add(list, "Slack 缓存", la + @"\Slack\Cache", "safe", "应用缓存,自动重建");
            Add(list, "Cargo 注册表缓存", up + @"\.cargo\registry", "safe", "Rust 依赖缓存,可重下");
            Add(list, "Go 模块缓存", up + @"\go\pkg\mod", "safe", "Go 依赖缓存,可重下");
            Add(list, "Gradle 缓存", up + @"\.gradle\caches", "caution", "不写 Java/Android 可删,删后重下依赖");
            Add(list, "Maven 仓库", up + @"\.m2\repository", "caution", "删后下次构建重新下载依赖");
            Add(list, "Codex CLI 数据", up + @"\.codex", "review", "含个人配置,不再使用方可整体删除");
            Add(list, "VS Code 扩展", up + @"\.vscode\extensions", "keep", "编辑器扩展本体,勿删");
            Add(list, "Tencent 数据", ra + @"\Tencent", "review", "QQ/微信数据,先确认是否聊天记录");
            Add(list, "BaiduNetdisk", ra + @"\BaiduNetdisk", "review", "网盘客户端数据,自行判断");
            Add(list, "Downloads 下载目录", up + @"\Downloads", "review", "个人下载文件,自行清理");
            Add(list, "HP 打印驱动残留", @"C:\HP_LJ4101-4104", "safe", "驱动解压残留,可删除");
            Add(list, "Windows.old", @"C:\Windows.old", "caution", "系统升级备份,确认无需回滚后可删");
            Add(list, "Windows Installer 缓存", @"C:\Windows\Installer", "danger", "程序安装/修复依赖,禁止删除");
            Add(list, "VS Package Cache", pd + @"\Package Cache", "danger", "程序修复依赖,禁止删除");
            Add(list, "WinSxS 组件存储", @"C:\Windows\WinSxS", "danger", "仅可用 DISM 清理,禁止手动删");

            // ---- 显卡 / 系统级缓存 ----
            Add(list, "DirectX 着色器缓存", la + @"\D3DSCache", "safe", "游戏/图形着色器缓存,自动重建");
            Add(list, "NVIDIA 着色器缓存", la + @"\NVIDIA\DXCache", "safe", "显卡着色器缓存,自动重建");
            Add(list, "NVIDIA OpenGL 缓存", la + @"\NVIDIA\GLCache", "safe", "OpenGL 着色器缓存,自动重建");
            Add(list, "AMD 着色器缓存", la + @"\AMD\DxCache", "safe", "显卡着色器缓存,自动重建");
            Add(list, "Intel 着色器缓存", la + @"\Intel\ShaderCache", "safe", "显卡着色器缓存,自动重建");
            Add(list, "字体缓存", @"C:\Windows\ServiceProfiles\LocalService\AppData\Local\FontCache", "safe", "系统字体缓存,自动重建");
            Add(list, "Prefetch 预读取", @"C:\Windows\Prefetch", "caution", "加速启动的预读数据,清理后首次开机略慢");
            Add(list, "Windows 更新日志", @"C:\Windows\Logs\WindowsUpdate", "safe", "更新安装日志,可清理");
            Add(list, "CBS 组件安装日志", @"C:\Windows\Logs\CBS", "safe", "组件安装日志,可清理");
            Add(list, "DISM 安装日志", @"C:\Windows\Logs\DISM", "safe", "镜像/更新日志,可清理");
            Add(list, "系统升级残留 (~BT)", @"C:\$Windows.~BT", "caution", "系统升级临时文件,升级完成后可删");
            Add(list, "系统升级残留 (~WS)", @"C:\$Windows.~WS", "caution", "系统升级临时文件,升级完成后可删");
            Add(list, "Office 文档缓存", la + @"\Microsoft\Office\16.0\OfficeFileCache", "safe", "Office 文件缓存,自动重建");
            Add(list, "OneDrive 日志", la + @"\Microsoft\OneDrive\logs", "safe", "同步日志,可清理");
            Add(list, "Defender 扫描历史", pd + @"\Microsoft\Windows Defender\Scans", "caution", "扫描记录与隔离区,勿误删隔离项");
            Add(list, "MSOCache 安装缓存", @"C:\MSOCache", "danger", "Office 安装/修复依赖,禁止删除");

            // ---- 系统日志(逐个列出,便于定位大日志) ----
            Add(list, "DPX 驱动日志", @"C:\Windows\Logs\DPX", "safe", "驱动安装/升级日志,可清理");
            Add(list, "MoSetup 升级日志", @"C:\Windows\Logs\MoSetup", "safe", "系统升级日志,可清理");
            Add(list, "WaaS 更新日志", @"C:\Windows\Logs\waasmedic", "safe", "Windows 更新修复日志,可清理");
            Add(list, "WaaS 胶囊日志", @"C:\Windows\Logs\waasmediccapsule", "safe", "更新组件日志,可清理");
            Add(list, "度量启动日志", @"C:\Windows\Logs\MeasuredBoot", "safe", "安全启动度量记录,可清理");
            Add(list, "网络安装日志", @"C:\Windows\Logs\NetSetup", "safe", "网络配置日志,可清理");
            Add(list, "SIH 服务日志", @"C:\Windows\Logs\SIH", "safe", "系统健康日志,可清理");
            Add(list, "WinRE 恢复日志", @"C:\Windows\Logs\WinREAgent", "safe", "恢复环境日志,可清理");
            Add(list, "Windows 安装跟踪", @"C:\Windows\Panther", "caution", "系统安装/升级跟踪文件,确认无需回滚后可清");
            Add(list, "IIS/系统日志目录", @"C:\Windows\System32\LogFiles", "safe", "系统组件日志,可清理");
            Add(list, "事件日志 (evtx)", @"C:\Windows\System32\winevt\Logs", "caution", "系统事件日志,清理后历史记录丢失,需管理员");
            Add(list, "更新数据存储", @"C:\Windows\SoftwareDistribution\DataStore", "caution", "更新历史数据库,清理后更新记录丢失");
            Add(list, "Installer 补丁缓存", @"C:\Windows\Installer\$PatchCache$", "danger", "补丁回滚依赖,禁止删除");
            Add(list, "Huorong 安全软件", pd + @"\Huorong", "review", "火绒安全软件数据,勿盲删");

            // ---- .NET 原生映像与程序集缓存 ----
            Add(list, ".NET 原生映像 (64)", @"C:\Windows\assembly\NativeImages_v4.0.30319_64", "caution", "NGen 预编译映像,删后首次运行变慢,由系统重建");
            Add(list, ".NET 原生映像 (32)", @"C:\Windows\assembly\NativeImages_v4.0.30319_32", "caution", "NGen 预编译映像,删后首次运行变慢,由系统重建");
            Add(list, ".NET 原生映像 v2 (64)", @"C:\Windows\assembly\NativeImages_v2.0.50727_64", "caution", "旧版 NGen 映像,可重建");
            Add(list, ".NET 原生映像 v2 (32)", @"C:\Windows\assembly\NativeImages_v2.0.50727_32", "caution", "旧版 NGen 映像,可重建");

            // ---- 系统文件(单个文件,按文件长度统计) ----
            AddFile(list, "休眠文件 hiberfil.sys", @"C:\hiberfil.sys", "caution", "休眠/快速启动文件,用 powercfg /h off 关闭休眠才会释放");
            AddFile(list, "页面文件 pagefile.sys", @"C:\pagefile.sys", "danger", "虚拟内存页面文件,禁止直接删除");
            AddFile(list, "交换文件 swapfile.sys", @"C:\swapfile.sys", "danger", "UWP 应用交换文件,禁止直接删除");
            AddFile(list, "内核内存转储", @"C:\Windows\MEMORY.DMP", "safe", "完整内存转储,仅崩溃时生成,可清理");

            // ---- 浏览器深度缓存 ----
            Add(list, "Edge 代码缓存", la + @"\Microsoft\Edge\User Data\Default\Code Cache", "safe", "JS/WASM 编译缓存,自动重建");
            Add(list, "Edge GPU 缓存", la + @"\Microsoft\Edge\User Data\Default\GPUCache", "safe", "图形渲染缓存,自动重建");
            Add(list, "Edge Service Worker", la + @"\Microsoft\Edge\User Data\Default\Service Worker", "safe", "后台服务缓存,自动重建");
            Add(list, "Edge IndexedDB", la + @"\Microsoft\Edge\User Data\Default\IndexedDB", "review", "网页本地数据库,含站点数据,勿盲删");
            Add(list, "Chrome 代码缓存", la + @"\Google\Chrome\User Data\Default\Code Cache", "safe", "JS/WASM 编译缓存,自动重建");
            Add(list, "Chrome GPU 缓存", la + @"\Google\Chrome\User Data\Default\GPUCache", "safe", "图形渲染缓存,自动重建");
            Add(list, "Chrome IndexedDB", la + @"\Google\Chrome\User Data\Default\IndexedDB", "review", "网页本地数据库,含站点数据,勿盲删");
            Add(list, "WebCache 系统缓存", la + @"\Microsoft\Windows\WebCache", "safe", "WinINet/系统 Web 缓存,自动重建");
            Add(list, "系统缓存 (Caches)", la + @"\Microsoft\Windows\Caches", "safe", "系统图标/缩略图缓存,自动重建");
            Add(list, "设置同步缓存", la + @"\Microsoft\Windows\SettingSync", "safe", "设置同步缓存,自动重建");

            // ---- 编辑器 / 应用深度缓存 ----
            Add(list, "VSCode 扩展安装包", ra + @"\Code\CachedExtensionVSIXs", "safe", "已安装扩展的 VSIX 安装包,可清理");
            Add(list, "VSCode 缓存", ra + @"\Code\Cache", "safe", "编辑器缓存,自动重建");
            Add(list, "VSCode CachedData", ra + @"\Code\CachedData", "safe", "编辑器编译数据,自动重建");
            Add(list, "VSCode 日志", ra + @"\Code\logs", "safe", "编辑器日志,可清理");
            Add(list, "VSCode 工作区存储", ra + @"\Code\User\workspaceStorage", "caution", "工作区状态(未保存编辑/撤销历史),清理会丢失");
            Add(list, "WorkBuddy 更新器", la + @"\@genieworkbuddy-desktop-updater", "review", "第三方应用更新缓存,自行判断");
            Add(list, "WorkBuddy 数据", up + @"\.workbuddy-ai", "review", "第三方 AI 应用数据,含配置,自行判断");

            // ---- 隐私记录(含个人痕迹) ----
            Add(list, "最近使用的文档", ra + @"\Microsoft\Windows\Recent", "review", "最近文档快捷方式记录,清理可保护隐私");
            Add(list, "跳转列表", ra + @"\Microsoft\Windows\Recent\AutomaticDestinations", "review", "任务栏最近项记录,清理可保护隐私");

            // ---- 开发 / 运行时缓存 ----
            Add(list, "NuGet 包缓存", up + @"\.nuget\packages", "caution", ".NET 依赖缓存,可重下");
            Add(list, "HuggingFace 缓存", up + @"\.cache\huggingface", "caution", "AI 模型缓存,可重下(可能很大)");
            Add(list, "PyTorch 缓存", up + @"\.cache\torch", "caution", "模型/编译缓存,可重下");
            Add(list, "Conda 包缓存", up + @"\.conda\pkgs", "caution", "conda 依赖缓存,可重下");
            Add(list, "JetBrains 缓存", la + @"\JetBrains", "caution", "IDE 索引/缓存,删后重建较慢");
            Add(list, "Unity 缓存", la + @"\Unity\cache", "caution", "Unity 资源缓存,可重下");
            Add(list, "Android 模拟器镜像", up + @"\.android\avd", "review", "模拟器虚拟磁盘,含个人数据");
            Add(list, "iOS 设备备份", ra + @"\Apple Computer\MobileSync\Backup", "review", "iPhone/iPad 本地备份,勿误删");

            // ---- 应用缓存 ----
            Add(list, "Firefox 配置缓存", la + @"\Mozilla\Firefox\Profiles", "caution", "含配置/书签/登录态,只清 Cache 子目录");
            Add(list, "Microsoft Teams 数据", ra + @"\Microsoft\Teams", "review", "含登录态与缓存,自行判断");
            Add(list, "Spotify 缓存", la + @"\Spotify\Storage", "safe", "音乐缓存,自动重建");
            Add(list, "网易云音乐缓存", la + @"\Netease\CloudMusic\Cache", "safe", "音乐缓存,自动重建");
            Add(list, "Adobe 公共缓存", la + @"\Adobe", "caution", "Adobe 组件缓存,可重建");
            Add(list, "Windows 商店应用数据", la + @"\Packages", "review", "UWP 应用数据,含个人设置,勿盲删");
            Add(list, "钉钉数据", ra + @"\DingTalk", "review", "含聊天/文件缓存,先确认再清");
            Add(list, "微信文件目录", up + @"\Documents\xwechat_files", "review", "聊天接收的文件/图片,勿盲删");
            Add(list, "Windows 应用日志", la + @"\Microsoft\Windows\WER\ReportArchive", "safe", "应用崩溃报告归档,可清理");

            // ---- 更多常见应用 / 运行时缓存 ----
            Add(list, "npm 缓存 (用户目录)", up + @"\.npm", "safe", "npm 缓存/日志,可清理");
            Add(list, "Gradle 分发缓存", up + @"\.gradle\wrapper\dists", "caution", "Gradle 各版本发行包,删后下次构建重新下载");
            Add(list, "通用缓存目录 (~/.cache)", up + @"\.cache", "caution", "各类工具缓存(pip/huggingface 等),可重下");
            Add(list, "Android SDK 缓存", up + @"\.android", "review", "模拟器与调试数据,含个人数据");
            Add(list, "微信文件 (旧版)", up + @"\Documents\WeChat Files", "review", "聊天接收的文件/图片,勿盲删");
            Add(list, "Visual Studio 缓存", la + @"\Microsoft\VisualStudio", "caution", "VS 组件缓存与 MEF 缓存,删后首次启动变慢");
            Add(list, "VS 共享组件缓存", la + @"\Microsoft\VSCommon", "caution", "VS 公共组件缓存,可重建");
            Add(list, "Discord 数据", la + @"\Discord", "review", "含登录态与缓存,自行判断");
            Add(list, "Slack 数据", la + @"\Slack", "review", "含登录态与缓存,自行判断");
            Add(list, "Spotify 数据", la + @"\Spotify", "review", "含登录态与离线歌曲,自行判断");
            Add(list, "Netease 数据", la + @"\Netease", "review", "含登录态与缓存,自行判断");
            Add(list, "飞书数据", ra + @"\Feishu", "review", "含聊天/文件缓存,先确认再清");
            Add(list, "迅雷数据", ra + @"\Thunder Network", "review", "含下载任务记录,自行判断");
            Add(list, "Windows 错误报告队列", pd + @"\Microsoft\Windows\WER\ReportQueue", "safe", "待上传的错误报告,可清理");
            Add(list, "Windows 错误报告归档", pd + @"\Microsoft\Windows\WER\ReportArchive", "safe", "已归档错误报告,可清理");
            Add(list, "应用仓库数据库", pd + @"\Microsoft\Windows\AppRepository", "danger", "UWP 应用注册数据库,禁止删除");
            Add(list, "客户端缓存 (CSC)", @"C:\Windows\CSC", "danger", "脱机文件缓存,禁止删除");

            // ---- 驱动 / 安装包残留 ----
            Add(list, "驱动解压残留 (DrvPath)", @"C:\DrvPath", "safe", "驱动解压残留,安装完成后可删");
            Add(list, "AMD 驱动解压残留", @"C:\AMD", "caution", "AMD 驱动解压残留,驱动已装好可删");
            Add(list, "Edge 更新包缓存", @"C:\Program Files (x86)\Microsoft\EdgeUpdate\Download", "safe", "Edge 更新安装包缓存,可清理");
            Add(list, "Google 更新器", @"C:\Program Files (x86)\Google\GoogleUpdater", "caution", "Google 更新器组件,清理后可能重新下载");
            Add(list, "打印驱动 (spool)", @"C:\Windows\System32\spool\drivers", "caution", "已安装打印机驱动,删除会导致打印失效");

            // ---- 远程桌面 / 终端缓存 ----
            Add(list, "远程桌面位图缓存", la + @"\Microsoft\Terminal Server Client\Cache", "safe", "RDP 位图缓存,自动重建");

            // ---- 用户安装的程序与运行时 ----
            Add(list, "用户安装程序", la + @"\Programs", "review", "用户级安装的软件(如 Python/VSCode),勿盲删");
            Add(list, "uv Python 运行时", ra + @"\uv", "caution", "uv 安装的 Python 解释器,删除后相关工具失效");
            Add(list, "pnpm 元数据缓存", la + @"\pnpm-cache", "safe", "pnpm 元数据缓存,可重建");

            // ---- 更多应用数据(含个人数据) ----
            Add(list, "QQ 数据", ra + @"\QQ", "review", "QQ 聊天记录与缓存,勿盲删");
            Add(list, "WPS 数据", ra + @"\kingsoft", "review", "WPS 配置/备份/云文档缓存,自行判断");
            Add(list, "Claude CLI 数据", up + @"\.claude", "review", "Claude CLI 配置与会话记录,自行判断");
            Add(list, "DSH 数据", up + @"\.dsh", "review", "DeepSeek Harness 配置与附件缓存,自行判断");
            Add(list, "用户 node_modules", up + @"\node_modules", "caution", "用户目录下的 npm 依赖,项目不用后可删");
            Add(list, "Flutter WebView 数据", la + @"\flutter_webview_windows", "review", "第三方应用 WebView 数据,含缓存");
            Add(list, "CC Switch 数据", la + @"\com.ccswitch.desktop", "review", "第三方工具数据,含配置");
            Add(list, "Clash Verge 数据", la + @"\io.github.clash-verge-rev.clash-verge-rev", "review", "代理工具配置与订阅,勿盲删");
            Add(list, "LocalLow 低权限数据", up + @"\AppData\LocalLow", "review", "低完整性应用数据(浏览器插件等),自行判断");

            // ---- 系统组件(仅报告,禁止删除) ----
            Add(list, "驱动仓库 DriverStore", @"C:\Windows\System32\DriverStore", "danger", "所有已安装驱动,禁止删除(需管理员才能读全)");
            Add(list, ".NET 运行时目录", @"C:\Windows\Microsoft.NET", "danger", "系统 .NET 运行时,禁止删除");
            Add(list, "系统字体", @"C:\Windows\Fonts", "danger", "系统字体,禁止删除");
            Add(list, "系统驱动目录", @"C:\Windows\System32\drivers", "danger", "内核驱动文件,禁止删除");
            Add(list, "驱动签名目录 (CatRoot)", @"C:\Windows\System32\CatRoot", "danger", "驱动签名目录,禁止删除");
            Add(list, "签名数据库 (catroot2)", @"C:\Windows\System32\catroot2", "danger", "签名数据库,禁止删除");
            Add(list, "WMI 库", @"C:\Windows\System32\wbem", "danger", "WMI 组件,禁止删除");
            Add(list, "组件服务 (servicing)", @"C:\Windows\servicing", "danger", "更新组件存储,禁止删除");
            Add(list, "系统应用 (SystemApps)", @"C:\Windows\SystemApps", "danger", "内置 UWP 应用,禁止删除");
            Add(list, "系统资源", @"C:\Windows\SystemResources", "danger", "系统资源文件,禁止删除");
            Add(list, "输入法 (InputMethod)", @"C:\Windows\InputMethod", "danger", "系统输入法数据,禁止删除");
            Add(list, "语音识别 (Speech)", @"C:\Windows\Speech", "danger", "语音组件,禁止删除");
            Add(list, "语音组件 (OneCore)", @"C:\Windows\Speech_OneCore", "danger", "语音识别/合成组件,禁止删除");
            Add(list, "全球化数据", @"C:\Windows\Globalization", "danger", "区域与排序数据,禁止删除");
            Add(list, "驱动安装信息 (INF)", @"C:\Windows\INF", "danger", "驱动安装配置,禁止删除");
            Add(list, "启动文件 (Boot)", @"C:\Windows\Boot", "danger", "系统启动文件,禁止删除");
            Add(list, "生物识别组件", @"C:\Windows\System32\WinBioPlugIns", "danger", "指纹/人脸识别组件,禁止删除");
            Add(list, "软件保护 (spp)", @"C:\Windows\System32\spp", "danger", "激活与许可证服务,禁止删除");

            // ---- 已安装程序本体(仅报告,勿删) ----
            Add(list, "Edge 核心", @"C:\Program Files (x86)\Microsoft\EdgeCore", "keep", "Edge 浏览器本体,勿删");
            Add(list, "Edge WebView2", @"C:\Program Files (x86)\Microsoft\EdgeWebView", "keep", "WebView2 运行时,勿删");
            Add(list, ".NET 运行时 (64)", @"C:\Program Files\dotnet", "keep", ".NET 运行时/桌面运行时,勿删");
            Add(list, ".NET 运行时 (32)", @"C:\Program Files (x86)\dotnet", "keep", ".NET 运行时(32位),勿删");
            Add(list, "HP 打印机软件", @"C:\Program Files (x86)\HP", "keep", "HP 驱动与工具本体,勿删");
            Add(list, "HP Scan", @"C:\Program Files\HP", "keep", "HP 扫描软件本体,勿删");
            Add(list, "AMD 显卡驱动", @"C:\Program Files\AMD", "keep", "AMD 驱动与控制面板,勿删");
            Add(list, "Chrome 浏览器", @"C:\Program Files\Google\Chrome", "keep", "Chrome 本体,勿删");
            Add(list, "Git", @"C:\Program Files\Git", "keep", "Git 本体,勿删");
            Add(list, "NVIDIA 组件", @"C:\Program Files (x86)\NVIDIA Corporation", "keep", "NVIDIA 驱动组件,勿删");
            Add(list, "Clash Verge", @"C:\Program Files\Clash Verge", "keep", "代理客户端本体,勿删");
            Add(list, "雷电模拟器", @"C:\Program Files\ldplayer9box", "keep", "安卓模拟器本体,勿删");
            Add(list, "Rockstar 游戏", @"C:\Program Files\Rockstar Games", "keep", "Rockstar 游戏平台,勿删");
        }

        static void Add(List<ScanItem> list, string label, string path, string cat, string advice)
        {
            var it = new ScanItem();
            it.Label = label; it.Path = path; it.Category = cat; it.Advice = advice;
            list.Add(it);
        }

        // 单个文件型目标(如 pagefile.sys / MEMORY.DMP):按文件长度统计,不走目录遍历
        static void AddFile(List<ScanItem> list, string label, string path, string cat, string advice)
        {
            var it = new ScanItem();
            it.Label = label; it.Path = path; it.Category = cat; it.Advice = advice; it.IsFile = true;
            list.Add(it);
        }

        // =============== display ===============
        void ShowDiskInfo(ScanResult r)
        {
            if (!r.HasDisk) { _lblDisk.Text = "无法读取磁盘信息"; return; }
            double used = r.TotalGB - r.FreeGB;
            _lblDisk.Text = string.Format("总容量 {0:N1} GB   已用 {1:N1} GB ({2:P0})   可用 {3:N1} GB",
                r.TotalGB, used, used / r.TotalGB, r.FreeGB);
            _bar.Fraction = used / r.TotalGB;
            _bar.Invalidate();
            _lblDiskSub.Text = "扫描不会自动删除 · 空间占用图中选中项目后可确认移入回收站";
        }

        void PopulateFilter(ScanResult r)
        {
            _suppressFilter = true;
            _filter.Items.Clear();
            _filterMain = new string[CATS.Length];
            _filterSub = new string[CATS.Length];
            for (int i = 0; i < CATS.Length; i++)
            {
                string c = CATS[i];
                long sum = r.Items.Where(x => x.Category == c).Sum(x => x.Bytes);
                int cnt = r.Items.Count(x => x.Category == c);
                _filterMain[i] = CatLabel(c);
                _filterSub[i] = string.Format("{0:N2} GB · {1} 项", sum / 1073741824.0, cnt);
                _filterChecked[i] = true;
                _filter.Items.Add(_filterMain[i]);
            }
            _suppressFilter = false;
        }

        HashSet<string> SelectedCats()
        {
            var set = new HashSet<string>();
            for (int i = 0; i < CATS.Length; i++)
                if (i < _filterChecked.Length && _filterChecked[i]) set.Add(CATS[i]);
            if (set.Count == 0) foreach (string c in CATS) set.Add(c);
            return set;
        }

        void RefreshGrid()
        {
            if (_result == null) return;
            var cats = SelectedCats();

            _grid.SuspendLayout();
            _grid.Rows.Clear();
            foreach (var it in _result.Items.OrderByDescending(x => x.Bytes))
            {
                if (!cats.Contains(it.Category)) continue;
                if (it.Bytes == 0 && !it.Exists) continue;

                int idx = _grid.Rows.Add();
                var row = _grid.Rows[idx];
                // 分类列存英文标识,由 CellFormatting 转成中文显示,便于排序稳定
                row.Cells["cat"].Value = it.Category;
                row.Cells["label"].Value = it.Label;
                row.Cells["mb"].Value = (double)it.Mb;
                row.Cells["files"].Value = (double)it.Files;
                row.Cells["path"].Value = it.Path;

                Color col = CatColor(it.Category);
                row.Cells["cat"].Style.ForeColor = col;
                row.Cells["cat"].Style.SelectionForeColor = col;
                row.Cells["cat"].Style.Font = F_BOLD9;
                row.Cells["cat"].Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
                row.Cells["path"].Style.ForeColor = C_MUTED;
                row.Cells["path"].Style.SelectionForeColor = C_MUTED;
                row.Cells["path"].Style.Font = F_CONS85;
                row.Cells["mb"].Style.Font = F_BOLD9;
                row.Cells["files"].Style.ForeColor = C_MUTED;
                row.Cells["files"].Style.SelectionForeColor = C_MUTED;
                if (it.Category == "danger")
                {
                    row.Cells["label"].Style.ForeColor = C_DANGER_MAIN;
                    row.Cells["label"].Style.SelectionForeColor = C_DANGER_MAIN;
                }
                row.Tag = it;
            }
            _grid.ResumeLayout();
        }

        // =============== export ===============
        void ExportReport()
        {
            if (_result == null) return;
            var dlg = new SaveFileDialog();
            dlg.Filter = "HTML 报告 (*.html)|*.html|CSV 表格 (*.csv)|*.csv";
            dlg.FileName = "cscan_report_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".html";
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                if (dlg.FilterIndex == 2) File.WriteAllText(dlg.FileName, BuildCsv(_result), new UTF8Encoding(true));
                else File.WriteAllText(dlg.FileName, BuildHtml(_result), new UTF8Encoding(false));
                _statusLabel.Text = "报告已导出:" + dlg.FileName;
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "导出失败", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        string _lastReport;
        void OpenReport()
        {
            if (_result == null) return;
            try
            {
                string p = Path.Combine(Path.GetTempPath(), "cscan_report.html");
                File.WriteAllText(p, BuildHtml(_result), new UTF8Encoding(false));
                _lastReport = p;
                Process.Start(p);
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "打开失败", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }

        static string H(string s)
        {
            if (s == null) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        }

        string BuildHtml(ScanResult r)
        {
            var sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html><html lang='zh-CN'><head><meta charset='utf-8'>");
            sb.AppendLine("<title>C 盘空间扫描报告</title><style>");
            sb.AppendLine("body{font-family:'Microsoft YaHei',Segoe UI,sans-serif;margin:24px;background:#f6f7f9;color:#1a1a1a}");
            sb.AppendLine("h1{font-size:22px} h2{font-size:16px;margin-top:28px;border-bottom:1px solid #ddd;padding-bottom:6px}");
            sb.AppendLine("table{border-collapse:collapse;width:100%;background:#fff;box-shadow:0 1px 3px rgba(0,0,0,.08)}");
            sb.AppendLine("th,td{padding:7px 10px;border-bottom:1px solid #eee;text-align:left;font-size:13px}");
            sb.AppendLine("th{background:#f0f2f5;font-weight:600} td.n{text-align:right}");
            sb.AppendLine(".safe{color:#1a7f37}.caution{color:#9a6700}.review{color:#0969da}.danger{color:#cf222e}.keep{color:#6e7781}");
            sb.AppendLine(".warn{background:#fff8c5;padding:12px;border-left:4px solid #d4a72c;border-radius:4px;font-size:13px}");
            sb.AppendLine("</style></head><body>");
            sb.AppendLine("<h1>C 盘空间扫描报告</h1>");
            sb.AppendLine("<p>生成时间 " + H(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")) + " | 只读扫描,未删除任何文件</p>");

            if (r.HasDisk)
            {
                double used = r.TotalGB - r.FreeGB;
                sb.AppendLine("<div class='warn'>C 盘总容量 <b>" + r.TotalGB.ToString("N1") + " GB</b>,已用 <b>" +
                    used.ToString("N1") + " GB</b> (" + (used / r.TotalGB).ToString("P0") + "),可用 <b>" +
                    r.FreeGB.ToString("N1") + " GB</b></div>");
            }

            sb.AppendLine("<h2>按分类统计</h2><table><tr><th>分类</th><th>含义</th><th class='n'>合计 (GB)</th></tr>");
            foreach (string c in CATS)
            {
                long sum = r.Items.Where(x => x.Category == c).Sum(x => x.Bytes);
                sb.AppendLine("<tr><td class='" + c + "'>" + H(c) + "</td><td>" + H(CatMeaning(c)) +
                    "</td><td class='n'>" + (sum / 1073741824.0).ToString("N2") + "</td></tr>");
            }
            sb.AppendLine("</table>");

            sb.AppendLine("<h2>各位置占用明细</h2><table><tr><th>分类</th><th>位置</th><th class='n'>大小 (MB)</th><th class='n'>文件数</th><th>建议</th><th>路径</th></tr>");
            foreach (var it in r.Items.OrderByDescending(x => x.Bytes))
            {
                if (it.Bytes == 0 && !it.Exists) continue;
                sb.AppendLine("<tr><td class='" + it.Category + "'>" + H(it.Category) + "</td><td>" + H(it.Label) +
                    "</td><td class='n'>" + it.Mb.ToString("N1") + "</td><td class='n'>" + it.Files.ToString("N0") +
                    "</td><td style='font-size:12px'>" + H(it.Advice) +
                    "</td><td style='font-size:11px;color:#666'>" + H(it.Path) + "</td></tr>");
            }
            sb.AppendLine("</table>");

            AppendKv(sb, @"C:\ 一级目录 (>=100 MB)", r.TopDirs, false);
            AppendKv(sb, "用户目录一级子目录 (>=200 MB)", r.UserDirs, false);
            AppendKv(sb, "大文件 (>=500 MB)", r.BigFiles, true);

            sb.AppendLine("<h2>清理计划</h2><pre style='background:#fff;padding:16px;font-size:12px;overflow:auto'>" +
                H(PlanText()) + "</pre>");
            sb.AppendLine("</body></html>");
            return sb.ToString();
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

        static string BuildCsv(ScanResult r)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Category,Label,SizeMB,Files,Advice,Path");
            foreach (var it in r.Items.OrderByDescending(x => x.Bytes))
            {
                sb.AppendLine(it.Category + ",\"" + it.Label.Replace("\"", "\"\"") + "\"," +
                    it.Mb.ToString("F1") + "," + it.Files + ",\"" + it.Advice.Replace("\"", "\"\"") + "\",\"" +
                    it.Path.Replace("\"", "\"\"") + "\"");
            }
            return sb.ToString();
        }

        // =============== filesystem helpers ===============
        static void SizeDir(string root, out long bytes, out long files, Func<bool> cancelled)
        {
            long b = 0, f = 0;
            bytes = files = 0;
            try { if ((new DirectoryInfo(root).Attributes & FileAttributes.ReparsePoint) != 0) return; }
            catch { return; }
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                if (cancelled()) throw new OperationCanceledException();
                string dir = stack.Pop();
                try
                {
                    foreach (string sd in Directory.GetDirectories(dir))
                    {
                        if (cancelled()) throw new OperationCanceledException();
                        try
                        {
                            if ((new DirectoryInfo(sd).Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        }
                        catch { continue; }
                        stack.Push(sd);
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { }
                try
                {
                    foreach (string file in Directory.GetFiles(dir))
                    {
                        if (cancelled()) throw new OperationCanceledException();
                        try { b += new FileInfo(file).Length; f++; }
                        catch { }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
            bytes = b; files = f;
        }

    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s2, System.Threading.ThreadExceptionEventArgs e2) { try { MessageBox.Show(e2.Exception.Message); } catch { } };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s3, UnhandledExceptionEventArgs e3) { try { MessageBox.Show(e3.ExceptionObject.ToString()); } catch { } };
            try { Application.Run(new MainForm(args)); }
            catch (Exception ex) { try { MessageBox.Show(ex.Message); } catch { } }
        }
    }
}
