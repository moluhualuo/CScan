using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows.Forms;

namespace CScanUI
{
    sealed class ProcessMemoryEntry
    {
        public int Pid { get; set; }
        public string Name { get; set; }
        public long? WorkingSet { get; set; }
        public long? PrivateBytes { get; set; }
        public string Status { get; set; }
    }

    sealed class MemorySnapshot
    {
        public DateTime CapturedAt;
        public ulong TotalPhysical, AvailablePhysical;
        public bool HasPhysicalMemory;
        public readonly List<ProcessMemoryEntry> Processes = new List<ProcessMemoryEntry>();
    }

    static class MemoryScanner
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MemoryStatus
        {
            public uint Length, Load;
            public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile;
            public ulong TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

        internal static MemorySnapshot Scan(Func<bool> cancelled)
        {
            var snapshot = new MemorySnapshot();
            var status = new MemoryStatus();
            status.Length = (uint)Marshal.SizeOf(typeof(MemoryStatus));
            snapshot.HasPhysicalMemory = GlobalMemoryStatusEx(ref status);
            snapshot.TotalPhysical = status.TotalPhysical;
            snapshot.AvailablePhysical = status.AvailablePhysical;
            Process[] processes = Process.GetProcesses();
            try
            {
                foreach (Process process in processes)
                {
                    if (cancelled != null && cancelled()) throw new OperationCanceledException();
                    var entry = new ProcessMemoryEntry { Pid = process.Id, Name = "未知进程", Status = "正常" };
                    try
                    {
                        entry.Name = process.ProcessName;
                        process.Refresh();
                        entry.WorkingSet = process.WorkingSet64;
                        entry.PrivateBytes = process.PrivateMemorySize64;
                    }
                    catch (Exception error)
                    {
                        if (!(error is Win32Exception || error is InvalidOperationException
                            || error is SecurityException || error is NotSupportedException)) throw;
                        entry.Status = "访问受限或进程已退出";
                    }
                    snapshot.Processes.Add(entry);
                }
            }
            finally { foreach (Process process in processes) process.Dispose(); }
            snapshot.Processes.Sort(delegate(ProcessMemoryEntry a, ProcessMemoryEntry b)
            {
                int order = Nullable.Compare(b.WorkingSet, a.WorkingSet);
                return order != 0 ? order : a.Pid.CompareTo(b.Pid);
            });
            snapshot.CapturedAt = DateTime.Now;
            return snapshot;
        }
    }

    partial class MainForm
    {
        TabPage _tabMemory;
        DataGridView _memoryGrid;
        Label _memorySummary;
        Button _memoryRefresh;
        BackgroundWorker _memoryWorker;
        MemorySnapshot _memorySnapshot;
        TextBox _memoryFilter;
        string _memorySort = "WorkingSet";
        bool _memoryDescending = true;

        void BuildMemoryTab()
        {
            _tabMemory = new TabPage("内存占用");
            _tabMemory.BackColor = C_BG;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), ColumnCount = 1, RowCount = 4 };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            var tools = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
            _memoryRefresh = MakeButton("扫描 / 刷新内存", C_ACCENT, Color.White);
            _memoryRefresh.Click += delegate { StartMemoryScan(); };
            tools.Controls.Add(_memoryRefresh);
            tools.Controls.Add(new Label { Text = "筛选名称 / PID：", AutoSize = true, Margin = new Padding(8, 8, 0, 0) });
            _memoryFilter = new TextBox { Width = 190, Margin = new Padding(0, 5, 0, 0) };
            _memoryFilter.TextChanged += delegate { PopulateMemoryGrid(); };
            tools.Controls.Add(_memoryFilter);
            _memorySummary = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Text = "切换到本页自动扫描，也可手动刷新。" };
            _memoryGrid = new DataGridView
            {
                Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
                AllowUserToDeleteRows = false, RowHeadersVisible = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false, BackgroundColor = Color.White, BorderStyle = BorderStyle.None
            };
            _memoryGrid.Columns.Add("Name", "进程名称");
            _memoryGrid.Columns.Add("Pid", "PID");
            _memoryGrid.Columns.Add("WorkingSet", "工作集 (MB)");
            _memoryGrid.Columns.Add("PrivateBytes", "专用内存 (MB)");
            _memoryGrid.Columns.Add("Status", "读取状态");
            foreach (DataGridViewColumn column in _memoryGrid.Columns)
                column.SortMode = DataGridViewColumnSortMode.Programmatic;
            foreach (string name in new string[] { "WorkingSet", "PrivateBytes" })
            {
                _memoryGrid.Columns[name].DefaultCellStyle.Format = "N2";
                _memoryGrid.Columns[name].DefaultCellStyle.NullValue = "—";
                _memoryGrid.Columns[name].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            }
            _memoryGrid.ColumnHeaderMouseClick += delegate(object sender, DataGridViewCellMouseEventArgs e)
            {
                string name = _memoryGrid.Columns[e.ColumnIndex].Name;
                _memoryDescending = name == _memorySort ? !_memoryDescending : name == "WorkingSet" || name == "PrivateBytes";
                _memorySort = name;
                PopulateMemoryGrid();
            };
            layout.Controls.Add(tools, 0, 0);
            layout.Controls.Add(_memorySummary, 0, 1);
            layout.Controls.Add(_memoryGrid, 0, 2);
            layout.Controls.Add(new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                Text = "工作集包含共享物理页，各进程工作集不能直接相加当作系统已用内存。\r\n专用内存是进程的 Private Bytes，包含可能换出的内存；本页仅读取占用信息。" }, 0, 3);
            _tabMemory.Controls.Add(layout);
            _tabs.TabPages.Add(_tabMemory);
            _tabs.SelectedIndexChanged += delegate
            {
                if (_tabs.SelectedTab == _tabMemory && _memorySnapshot == null) StartMemoryScan();
            };
            FormClosing += delegate { if (_memoryWorker != null && _memoryWorker.IsBusy) _memoryWorker.CancelAsync(); };
        }

        void StartMemoryScan()
        {
            if (_closing || _memoryWorker != null) return;
            var worker = new BackgroundWorker { WorkerSupportsCancellation = true };
            _memoryWorker = worker;
            _memoryRefresh.Enabled = false;
            _memorySummary.Text = "正在读取系统与各进程内存占用…";
            worker.DoWork += delegate(object sender, DoWorkEventArgs e)
            {
                try { e.Result = MemoryScanner.Scan(delegate { return _closing || worker.CancellationPending; }); }
                catch (OperationCanceledException) { e.Cancel = true; }
            };
            worker.RunWorkerCompleted += delegate(object sender, RunWorkerCompletedEventArgs e)
            {
                _memoryWorker = null;
                worker.Dispose();
                if (_closing || IsDisposed) return;
                _memoryRefresh.Enabled = true;
                if (e.Cancelled) { _memorySummary.Text = "扫描已取消。"; return; }
                if (e.Error != null) { _memorySummary.Text = "内存读取失败：" + e.Error.Message + "；当前表格保留上次结果。"; return; }
                _memorySnapshot = (MemorySnapshot)e.Result;
                PopulateMemoryGrid();
            };
            worker.RunWorkerAsync();
        }

        void PopulateMemoryGrid()
        {
            if (_memorySnapshot == null) return;
            string query = _memoryFilter.Text.Trim();
            var entries = _memorySnapshot.Processes.Where(p => p.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                || p.Pid.ToString().Contains(query)).ToList();
            entries.Sort(delegate(ProcessMemoryEntry a, ProcessMemoryEntry b)
            {
                int order;
                switch (_memorySort)
                {
                    case "Pid": order = a.Pid.CompareTo(b.Pid); break;
                    case "WorkingSet": order = Nullable.Compare(a.WorkingSet, b.WorkingSet); break;
                    case "PrivateBytes": order = Nullable.Compare(a.PrivateBytes, b.PrivateBytes); break;
                    case "Status": order = StringComparer.OrdinalIgnoreCase.Compare(a.Status, b.Status); break;
                    default: order = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name); break;
                }
                return order == 0 ? a.Pid.CompareTo(b.Pid) : _memoryDescending ? -order : order;
            });
            _memoryGrid.Rows.Clear();
            foreach (var entry in entries)
                _memoryGrid.Rows.Add(entry.Name, entry.Pid,
                    entry.WorkingSet.HasValue ? (object)(entry.WorkingSet.Value / 1048576.0) : null,
                    entry.PrivateBytes.HasValue ? (object)(entry.PrivateBytes.Value / 1048576.0) : null, entry.Status);
            foreach (DataGridViewColumn column in _memoryGrid.Columns)
                column.HeaderCell.SortGlyphDirection = column.Name == _memorySort
                    ? (_memoryDescending ? SortOrder.Descending : SortOrder.Ascending) : SortOrder.None;
            var s = _memorySnapshot;
            string physical = s.HasPhysicalMemory && s.TotalPhysical > 0
                ? string.Format("物理内存：总计 {0:N2} GB · 已用 {1:N2} GB · 可用 {2:N2} GB · 使用率 {3:P1}",
                    s.TotalPhysical / 1073741824.0, (s.TotalPhysical - s.AvailablePhysical) / 1073741824.0,
                    s.AvailablePhysical / 1073741824.0, 1.0 - (double)s.AvailablePhysical / s.TotalPhysical)
                : "系统物理内存信息读取失败";
            _memorySummary.Text = physical + string.Format("\r\n快照 {0:HH:mm:ss} · 显示 {1}/{2} 个进程 · {3} 个读取受限或已退出",
                s.CapturedAt, entries.Count, s.Processes.Count, s.Processes.Count(p => p.Status != "正常"));
        }
    }
}
