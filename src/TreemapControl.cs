// Read-only disk usage treemap. Compatible with the Windows .NET Framework compiler.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace CScanUI
{
    class TreemapTile
    {
        public UsageEntry Entry;
        public RectangleF Bounds;
        public bool IsAggregate;
        public int ItemCount = 1;
        internal double Area;
    }

    // Pure layout code: no controls, handles, disk access or drawing required.
    static class TreemapLayout
    {
        const int MaxIndividualItems = 256;
        const double MinimumItemArea = 36.0;

        public static List<TreemapTile> Create(IList<UsageEntry> entries, RectangleF bounds)
        {
            var result = new List<TreemapTile>();
            if (entries == null || bounds.Width <= 0 || bounds.Height <= 0
                || float.IsNaN(bounds.Width) || float.IsNaN(bounds.Height)
                || float.IsInfinity(bounds.Width) || float.IsInfinity(bounds.Height)) return result;

            var positive = new List<UsageEntry>();
            double total = 0;
            foreach (var entry in entries)
            {
                if (entry == null || entry.Bytes <= 0) continue;
                positive.Add(entry);
                total += entry.Bytes;
            }
            if (positive.Count == 0 || total <= 0) return result;
            positive.Sort(delegate(UsageEntry a, UsageEntry b)
            {
                int order = b.Bytes.CompareTo(a.Bytes);
                return order != 0 ? order : StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path);
            });

            double canvasArea = (double)bounds.Width * bounds.Height;
            double otherArea = 0;
            long otherBytes = 0, otherFiles = 0;
            int otherCount = 0;
            bool otherComplete = true;
            foreach (var entry in positive)
            {
                double area = entry.Bytes / total * canvasArea;
                // Preserve a single tiny entry; otherwise combine items that cannot be read.
                if (positive.Count > 1 && (result.Count >= MaxIndividualItems || area < MinimumItemArea))
                {
                    otherBytes = AddSaturated(otherBytes, entry.Bytes);
                    otherFiles = AddSaturated(otherFiles, entry.Files);
                    otherArea += area;
                    otherCount++;
                    otherComplete &= entry.IsComplete;
                }
                else result.Add(new TreemapTile { Entry = entry, Area = area });
            }
            if (otherCount > 0)
            {
                result.Add(new TreemapTile
                {
                    Entry = new UsageEntry
                    {
                        Name = "其他小项 (" + otherCount.ToString("N0") + ")",
                        Path = String.Empty,
                        Bytes = otherBytes,
                        Files = otherFiles,
                        IsDirectory = false,
                        IsComplete = otherComplete
                    },
                    IsAggregate = true,
                    ItemCount = otherCount,
                    Area = otherArea
                });
            }
            result.Sort(delegate(TreemapTile a, TreemapTile b) { return b.Area.CompareTo(a.Area); });

            var remaining = bounds;
            var row = new List<TreemapTile>();
            int index = 0;
            while (index < result.Count)
            {
                double side = Math.Min(remaining.Width, remaining.Height);
                var next = result[index];
                double before = Worst(row, side);
                row.Add(next);
                if (row.Count == 1 || Worst(row, side) <= before)
                {
                    index++;
                }
                else
                {
                    row.RemoveAt(row.Count - 1);
                    PlaceRow(row, ref remaining, false);
                    row.Clear();
                }
            }
            if (row.Count > 0) PlaceRow(row, ref remaining, true);
            return result;
        }

        static long AddSaturated(long a, long b)
        {
            if (b <= 0) return a;
            return a > long.MaxValue - b ? long.MaxValue : a + b;
        }

        static double Worst(List<TreemapTile> row, double side)
        {
            if (row.Count == 0 || side <= 0) return double.PositiveInfinity;
            double sum = 0, smallest = double.MaxValue, largest = 0;
            foreach (var tile in row)
            {
                sum += tile.Area;
                smallest = Math.Min(smallest, tile.Area);
                largest = Math.Max(largest, tile.Area);
            }
            if (smallest <= 0 || sum <= 0) return double.PositiveInfinity;
            double square = side * side, sumSquare = sum * sum;
            return Math.Max(square * largest / sumSquare, sumSquare / (square * smallest));
        }

        static void PlaceRow(List<TreemapTile> row, ref RectangleF remaining, bool last)
        {
            if (remaining.Width <= 0 || remaining.Height <= 0)
            {
                foreach (var tile in row) tile.Bounds = new RectangleF(remaining.Location, SizeF.Empty);
                return;
            }
            double sum = 0;
            foreach (var tile in row) sum += tile.Area;
            bool vertical = remaining.Width >= remaining.Height;
            if (vertical)
            {
                float width = last ? remaining.Width : (float)(sum / remaining.Height);
                width = Math.Max(0, Math.Min(width, remaining.Width));
                if (width <= 0)
                {
                    foreach (var tile in row) tile.Bounds = new RectangleF(remaining.Location, SizeF.Empty);
                    return;
                }
                float y = remaining.Top;
                for (int i = 0; i < row.Count; i++)
                {
                    float height = i == row.Count - 1 ? remaining.Bottom - y : (float)(row[i].Area / width);
                    height = Math.Max(0, Math.Min(height, remaining.Bottom - y));
                    row[i].Bounds = new RectangleF(remaining.Left, y, width, height);
                    y += height;
                }
                remaining = new RectangleF(remaining.Left + width, remaining.Top,
                    Math.Max(0, remaining.Width - width), remaining.Height);
            }
            else
            {
                float height = last ? remaining.Height : (float)(sum / remaining.Width);
                height = Math.Max(0, Math.Min(height, remaining.Height));
                if (height <= 0)
                {
                    foreach (var tile in row) tile.Bounds = new RectangleF(remaining.Location, SizeF.Empty);
                    return;
                }
                float x = remaining.Left;
                for (int i = 0; i < row.Count; i++)
                {
                    float width = i == row.Count - 1 ? remaining.Right - x : (float)(row[i].Area / height);
                    width = Math.Max(0, Math.Min(width, remaining.Right - x));
                    row[i].Bounds = new RectangleF(x, remaining.Top, width, height);
                    x += width;
                }
                remaining = new RectangleF(remaining.Left, remaining.Top + height,
                    remaining.Width, Math.Max(0, remaining.Height - height));
            }
        }
    }

    class TreemapEntryEventArgs : EventArgs
    {
        public UsageEntry Entry { get; private set; }
        public bool IsAggregate { get; private set; }
        public TreemapEntryEventArgs(UsageEntry entry, bool aggregate)
        {
            Entry = entry;
            IsAggregate = aggregate;
        }
    }

    class TreemapControl : Control
    {
        static readonly Color[] Palette =
        {
            Color.FromArgb(44, 106, 171), Color.FromArgb(22, 128, 135),
            Color.FromArgb(114, 86, 166), Color.FromArgb(174, 108, 37),
            Color.FromArgb(48, 132, 93), Color.FromArgb(167, 77, 106),
            Color.FromArgb(73, 109, 151), Color.FromArgb(127, 119, 47)
        };
        readonly ToolTip _tip;
        List<TreemapTile> _tiles = new List<TreemapTile>();
        UsageView _view;
        TreemapTile _selected, _hover;
        Font _nameFont, _detailFont;
        string _emptyText = "请勾选「深度扫描」并开始扫描，查看空间占用图";
        double _displayBytes;

        public event EventHandler<TreemapEntryEventArgs> SelectionChanged;
        public event EventHandler<TreemapEntryEventArgs> EntryActivated;

        public TreemapControl()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                | ControlStyles.Selectable, true);
            BackColor = Color.FromArgb(246, 248, 251);
            ForeColor = Color.FromArgb(34, 44, 59);
            TabStop = true;
            _tip = new ToolTip { InitialDelay = 300, ReshowDelay = 100, AutoPopDelay = 20000, ShowAlways = true };
            UpdateFonts();
            AccessibleName = "文件与目录空间占用图";
            AccessibleDescription = "区块面积表示逻辑大小，双击目录逐层查看";
        }

        public UsageEntry SelectedEntry { get { return _selected == null ? null : _selected.Entry; } }
        public string EmptyText
        {
            get { return _emptyText; }
            set { _emptyText = value ?? String.Empty; Invalidate(); }
        }

        public void SetView(UsageView view)
        {
            _view = view;
            _selected = null;
            _hover = null;
            _tip.SetToolTip(this, null);
            RebuildLayout();
            var changed = SelectionChanged;
            if (changed != null) changed(this, new TreemapEntryEventArgs(null, false));
        }

        // Programmatic synchronization from the detail list does not raise SelectionChanged.
        // An item combined into "other" highlights that aggregate tile.
        public void SelectEntry(UsageEntry entry)
        {
            TreemapTile match = null, aggregate = null;
            foreach (var tile in _tiles)
            {
                if (tile.IsAggregate) { aggregate = tile; continue; }
                if (SameEntry(tile.Entry, entry)) { match = tile; break; }
            }
            if (match == null && aggregate != null && entry != null && entry.Bytes > 0 && _view != null)
                foreach (var item in _view.Entries)
                    if (SameEntry(item, entry)) { match = aggregate; break; }
            _selected = match;
            Invalidate();
        }

        public void ClearSelection() { SelectEntry(null); }

        static bool SameEntry(UsageEntry a, UsageEntry b)
        {
            return a != null && b != null && (Object.ReferenceEquals(a, b)
                || (!String.IsNullOrEmpty(a.Path) && String.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase)));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            RebuildLayout();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            UpdateFonts();
            Invalidate();
        }

        void UpdateFonts()
        {
            if (_nameFont != null) _nameFont.Dispose();
            if (_detailFont != null) _detailFont.Dispose();
            _nameFont = new Font(Font, FontStyle.Bold);
            _detailFont = new Font(Font.FontFamily, Math.Max(7.5F, Font.SizeInPoints - 0.5F), FontStyle.Regular);
        }

        void RebuildLayout()
        {
            if (_tiles == null) return;
            UsageEntry selected = SelectedEntry;
            bool wasAggregate = _selected != null && _selected.IsAggregate;
            _tiles = TreemapLayout.Create(_view == null ? null : _view.Entries,
                new RectangleF(6, 6, Math.Max(0, ClientSize.Width - 12), Math.Max(0, ClientSize.Height - 12)));
            _selected = null;
            _hover = null;
            if (_tip != null) _tip.SetToolTip(this, null);
            _displayBytes = 0;
            foreach (var tile in _tiles)
            {
                _displayBytes += tile.Entry.Bytes;
                if (selected != null && ((tile.IsAggregate && wasAggregate)
                    || (!tile.IsAggregate && SameEntry(tile.Entry, selected)))) _selected = tile;
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (_tiles.Count == 0)
            {
                string text = _view == null ? _emptyText : (_view.IsComplete
                    ? "当前目录没有非零大小的文件或子目录"
                    : "当前目录没有可显示的占用，部分内容未能读取");
                var emptyBounds = ClientRectangle;
                emptyBounds.Inflate(-18, -18);
                TextRenderer.DrawText(e.Graphics, text, Font, emptyBounds, Color.FromArgb(105, 116, 132),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }
            e.Graphics.SmoothingMode = SmoothingMode.None;
            foreach (var tile in _tiles)
            {
                if (!tile.Bounds.IntersectsWith(e.ClipRectangle)) continue;
                DrawTile(e.Graphics, tile);
            }
        }

        void DrawTile(Graphics graphics, TreemapTile tile)
        {
            var rect = tile.Bounds;
            rect.Inflate(-1, -1);
            if (rect.Width <= 0 || rect.Height <= 0) return;
            Color color = TileColor(tile);
            bool selected = tile == _selected, hover = tile == _hover;
            Color fill = ControlPaint.Light(color, selected ? 0.55F : hover ? 0.68F : 0.78F);
            using (var brush = new SolidBrush(fill)) graphics.FillRectangle(brush, rect);
            float stripe = Math.Min(4, rect.Height);
            using (var brush = new SolidBrush(color)) graphics.FillRectangle(brush, rect.X, rect.Y, rect.Width, stripe);
            using (var pen = new Pen(selected ? Color.FromArgb(17, 72, 140) : ControlPaint.Light(color, 0.3F), selected ? 2 : 1))
                graphics.DrawRectangle(pen, rect.X, rect.Y, Math.Max(0, rect.Width - 1), Math.Max(0, rect.Height - 1));

            int pad = 8;
            int lineHeight = Math.Max(Font.Height, _nameFont.Height);
            if (rect.Width < 42 || rect.Height < lineHeight + 12) return;
            var textRect = new Rectangle((int)rect.X + pad, (int)rect.Y + pad,
                Math.Max(0, (int)rect.Width - pad * 2), lineHeight + 3);
            var flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            string name = tile.Entry.Name;
            if (String.IsNullOrEmpty(name)) name = tile.Entry.Path ?? "未命名";
            TextRenderer.DrawText(graphics, name, _nameFont, textRect, ForeColor, flags);
            if (rect.Height < lineHeight * 2 + 18) return;
            textRect.Y += lineHeight + 2;
            string detail = FormatBytes(tile.Entry.Bytes);
            if (rect.Width >= 130 && _displayBytes > 0)
                detail += " · " + (tile.Entry.Bytes / _displayBytes).ToString("P1");
            TextRenderer.DrawText(graphics, detail, _detailFont, textRect, Color.FromArgb(70, 83, 100), flags);
            if (!tile.Entry.IsComplete && rect.Height >= lineHeight * 3 + 22)
            {
                textRect.Y += lineHeight + 2;
                TextRenderer.DrawText(graphics, "部分内容未能读取", _detailFont, textRect,
                    Color.FromArgb(137, 89, 20), flags);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var tile = HitTest(e.Location);
            if (tile == _hover) return;
            _hover = tile;
            Cursor = tile != null && !tile.IsAggregate && tile.Entry.IsDirectory ? Cursors.Hand : Cursors.Default;
            _tip.SetToolTip(this, tile == null ? null : TooltipText(tile));
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = null;
            _tip.SetToolTip(this, null);
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            SelectTile(HitTest(e.Location));
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left) return;
            var tile = HitTest(e.Location);
            SelectTile(tile);
            ActivateTile(tile);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down
                || key == Keys.Home || key == Keys.End || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Enter) { ActivateTile(_selected); e.Handled = true; return; }
            if (_tiles.Count == 0) return;
            int index = _selected == null ? -1 : _tiles.IndexOf(_selected);
            if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Down) index = Math.Min(index + 1, _tiles.Count - 1);
            else if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Up) index = Math.Max(0, index - 1);
            else if (e.KeyCode == Keys.Home) index = 0;
            else if (e.KeyCode == Keys.End) index = _tiles.Count - 1;
            else return;
            SelectTile(_tiles[index]);
            e.Handled = true;
        }

        void SelectTile(TreemapTile tile)
        {
            if (_selected == tile) return;
            _selected = tile;
            Invalidate();
            var changed = SelectionChanged;
            if (changed != null) changed(this, new TreemapEntryEventArgs(tile == null ? null : tile.Entry,
                tile != null && tile.IsAggregate));
        }

        void ActivateTile(TreemapTile tile)
        {
            if (tile == null || tile.IsAggregate || !tile.Entry.IsDirectory) return;
            var activated = EntryActivated;
            if (activated != null) activated(this, new TreemapEntryEventArgs(tile.Entry, false));
        }

        TreemapTile HitTest(Point point)
        {
            foreach (var tile in _tiles) if (tile.Bounds.Contains(point)) return tile;
            return null;
        }

        string TooltipText(TreemapTile tile)
        {
            string text = tile.Entry.Name + "\r\n";
            if (!tile.IsAggregate) text += tile.Entry.Path + "\r\n";
            text += "逻辑大小：" + FormatBytes(tile.Entry.Bytes) + " (" + tile.Entry.Bytes.ToString("N0") + " 字节)";
            if (_displayBytes > 0) text += "\r\n占本层：" + (tile.Entry.Bytes / _displayBytes).ToString("P2");
            if (tile.Entry.Files > 0) text += "\r\n文件数：" + tile.Entry.Files.ToString("N0");
            if (!tile.Entry.IsComplete) text += "\r\n部分内容未能读取，大小可能不完整";
            if (tile.IsAggregate) text += "\r\n零散小项已合并，合计大小保持不变";
            else if (tile.Entry.IsDirectory) text += "\r\n双击进入此目录";
            return text;
        }

        static Color TileColor(TreemapTile tile)
        {
            if (tile.IsAggregate) return Color.FromArgb(105, 116, 130);
            string key = tile.Entry.IsDirectory ? "dir:" + tile.Entry.Name : "file:" + SafeExtension(tile.Entry.Name);
            uint hash = 2166136261;
            foreach (char c in key.ToLowerInvariant()) hash = unchecked((hash ^ c) * 16777619);
            return Palette[(int)(hash % Palette.Length)];
        }

        static string SafeExtension(string name)
        {
            try { return Path.GetExtension(name ?? String.Empty); }
            catch { return String.Empty; }
        }

        public static string FormatBytes(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB", "PB", "EB" };
            double value = Math.Max(0, bytes);
            int unit = 0;
            while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
            return value.ToString(unit == 0 ? "N0" : "N2", CultureInfo.CurrentCulture) + " " + units[unit];
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_tip != null) _tip.Dispose();
                if (_nameFont != null) _nameFont.Dispose();
                if (_detailFont != null) _detailFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
