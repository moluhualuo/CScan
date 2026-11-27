using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace CScanUI.Tests
{
    // This executable uses isolated temporary fixtures; it never scans the system drive.
    internal static class TreemapTests
    {
        const long MiB = 1048576L;
        static int _passed, _failed, _skipped;
        static string _screenshotPath;

        [STAThread]
        static int Main(string[] args)
        {
            int screenshotOption = Array.IndexOf(args, "--screenshot");
            if (screenshotOption >= 0 && screenshotOption + 1 < args.Length)
                _screenshotPath = args[screenshotOption + 1];
            Run("directory totals, root files and zero-byte entries", ScanHierarchy);
            Run("empty Windows user folder falls back to an absolute USERPROFILE", UserProfileFallback);
            Run("directory summaries apply thresholds without counting parent twice", SummaryThresholds);
            Run("scan and directory loading support cancellation", Cancellation);
            Run("changed and removed files mark a view incomplete", ChangedFiles);
            Run("missing directories are incomplete", MissingDirectory);
            Run("directory links are skipped", DirectoryLinks);
            Run("access denied is incomplete rather than an empty complete directory", AccessDenied);
            Run("sparse large files preserve logical sizes and scoped top results", SparseLargeFiles);
            Run("layout preserves byte ratios and has no overlapping rectangles", LayoutRatios);
            Run("layout handles empty, zero, invalid bounds and one item", LayoutEdges);
            Run("layout accepts large 64-bit sizes", LayoutLargeValues);
            Run("small-item aggregation preserves total bytes and item count", LayoutAggregation);
            Run("recycle boundary accepts selected files and folders and rejects unsafe paths", RecycleBoundary);
            Run("memory snapshot reads physical totals, current process and cancellation", MemorySnapshotTest);
            if (args.Any(a => a == "--recycle"))
                Run("recycle removes only generated fixture items and refreshes directory totals", RecycleFixture);

            if (args.Any(a => string.Equals(a, "--ui", StringComparison.OrdinalIgnoreCase)))
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                SynchronizationContext previousContext = SynchronizationContext.Current;
                bool previousAutoInstall = WindowsFormsSynchronizationContext.AutoInstall;
                bool previousCrossThreadCheck = Control.CheckForIllegalCrossThreadCalls;
                WindowsFormsSynchronizationContext.AutoInstall = false;
                Control.CheckForIllegalCrossThreadCalls = true;
                using (var uiContext = new WindowsFormsSynchronizationContext())
                {
                    SynchronizationContext.SetSynchronizationContext(uiContext);
                    try
                    {
                        Run("treemap paints, resizes and raises selection/navigation events", ControlSmoke);
                        Run("main window exposes the space usage tab", MainFormSmoke);
                        Run("memory tab scans in background, filters and refreshes", MemoryTabTest);
                        if (args.Any(a => a == "--recycle"))
                            Run("delete in a nested view preserves parent and root navigation", RecycleNavigationTest);
                        Run("folder worker, navigation, selection and cancel/restart integrate with the window", MainFormBackgroundFlow);
                    }
                    finally
                    {
                        SynchronizationContext.SetSynchronizationContext(previousContext);
                        WindowsFormsSynchronizationContext.AutoInstall = previousAutoInstall;
                        Control.CheckForIllegalCrossThreadCalls = previousCrossThreadCheck;
                    }
                }
            }
            Console.WriteLine("RESULT: {0} passed, {1} failed, {2} skipped", _passed, _failed, _skipped);
            return _failed == 0 ? 0 : 1;
        }

        static void MemorySnapshotTest()
        {
            MemorySnapshot snapshot = MemoryScanner.Scan(delegate { return false; });
            Check(snapshot.HasPhysicalMemory && snapshot.TotalPhysical > 0, "physical totals unavailable");
            Check(snapshot.AvailablePhysical <= snapshot.TotalPhysical, "invalid available physical memory");
            using (Process current = Process.GetCurrentProcess())
            {
                ProcessMemoryEntry entry = snapshot.Processes.Single(p => p.Pid == current.Id);
                Check(entry.WorkingSet > 0 && entry.PrivateBytes > 0, "current process memory missing");
                Check(entry.Status == "正常", "current process incorrectly restricted");
            }
            try
            {
                MemoryScanner.Scan(delegate { return true; });
                throw new InvalidOperationException("memory cancellation was ignored");
            }
            catch (OperationCanceledException) { }
        }

        static void FinishMemoryWorker(MainForm form)
        {
            Stopwatch timer = Stopwatch.StartNew();
            while (PrivateField<BackgroundWorker>(form, "_memoryWorker") != null && timer.ElapsedMilliseconds < 20000)
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(10);
            }
            Check(PrivateField<BackgroundWorker>(form, "_memoryWorker") == null, "memory worker timed out");
            Check(PrivateField<MemorySnapshot>(form, "_memorySnapshot") != null,
                PrivateField<Label>(form, "_memorySummary").Text);
        }

        static void MemoryTabTest()
        {
            using (var form = new MainForm(new string[0]))
            {
                CreateHandles(form);
                var tabs = PrivateField<TabControl>(form, "_tabs");
                tabs.SelectedTab = PrivateField<TabPage>(form, "_tabMemory");
                FinishMemoryWorker(form);
                var grid = PrivateField<DataGridView>(form, "_memoryGrid");
                var filter = PrivateField<TextBox>(form, "_memoryFilter");
                Check(grid.Rows.Count > 0, "memory table is empty");
                double previous = double.MaxValue;
                foreach (DataGridViewRow row in grid.Rows)
                    if (row.Cells["WorkingSet"].Value != null)
                    {
                        double value = (double)row.Cells["WorkingSet"].Value;
                        Check(value <= previous, "memory table not sorted numerically");
                        previous = value;
                    }
                filter.Text = "__cscan_nonexistent_process_" + Guid.NewGuid().ToString("N");
                Equal(0, grid.Rows.Count, "name filter");
                using (Process current = Process.GetCurrentProcess())
                {
                    filter.Text = current.Id.ToString();
                    Check(grid.Rows.Cast<DataGridViewRow>().Any(r => (int)r.Cells["Pid"].Value == current.Id), "PID filter missing current process");
                }
                filter.Text = "";
                ClickButton(PrivateField<Button>(form, "_memoryRefresh"));
                Check(!PrivateField<Button>(form, "_memoryRefresh").Enabled, "refresh allowed concurrent scan");
                FinishMemoryWorker(form);
                Check(PrivateField<Button>(form, "_memoryRefresh").Enabled, "refresh remained disabled");
            }
        }

        static void RecycleNavigationTest()
        {
            using (var fixture = new Fixture())
            using (var form = new MainForm(new string[0]))
            {
                fixture.Baseline();
                CreateHandles(form);
                PrivateField<TabControl>(form, "_tabs").SelectedTab = PrivateField<TabPage>(form, "_tabUsage");
                InvokeForm(form, "StartUsageScan", fixture.Root);
                FinishUsageWorker(form);
                InvokeForm(form, "LoadUsageView", fixture.At("alpha\\nested"));
                FinishUsageWorker(form);
                InvokeForm(form, "BeginUsageWork", new UsageRequest {
                    Path = fixture.At("alpha\\nested"), Scan = true, RecyclePath = fixture.At("alpha\\nested\\two.bin") });
                FinishUsageWorker(form);
                Check(!System.IO.File.Exists(fixture.At("alpha\\nested\\two.bin")), "fixture file was not recycled");
                UsageSnapshot snapshot = PrivateField<UsageSnapshot>(form, "_usageSnapshot");
                Check(snapshot != null && SamePath(snapshot.RootPath, fixture.Root), "delete replaced original scan root");
                Check(SamePath(PrivateField<UsageView>(form, "_usageView").Path, fixture.At("alpha\\nested")), "delete changed current view");
                Equal(14336, snapshot.TotalBytes, "original tree totals after delete");
                Check(PrivateField<Button>(form, "_btnUsageUp").Enabled, "parent button disabled after delete");
                ClickButton(PrivateField<Button>(form, "_btnUsageUp"));
                FinishUsageWorker(form);
                Check(SamePath(PrivateField<UsageView>(form, "_usageView").Path, fixture.At("alpha")), "return to parent failed after delete");
                Equal(8192, PrivateField<UsageView>(form, "_usageView").TotalBytes, "parent totals after delete");
                ClickButton(PrivateField<Button>(form, "_btnUsageRoot"));
                FinishUsageWorker(form);
                Check(SamePath(PrivateField<UsageView>(form, "_usageView").Path, fixture.Root), "return to original root failed after delete");
            }
        }

        static void RecycleBoundary()
        {
            using (var fixture = new Fixture())
            {
                fixture.Baseline();
                string reason;
                Check(RecycleBinAction.CanMove(fixture.At("root.bin"), fixture.Root, out reason), reason);
                Check(RecycleBinAction.CanMove(fixture.At("alpha"), fixture.Root, out reason), reason);
                Check(RecycleBinAction.CanMove(fixture.At("empty"), fixture.Root, out reason), reason);
                Check(!RecycleBinAction.CanMove(fixture.Root, fixture.Root, out reason), "current root accepted");
                Check(!RecycleBinAction.CanMove(fixture.At("alpha\\one.bin"), fixture.Root, out reason), "non-direct child accepted");
                Check(!RecycleBinAction.CanMove(fixture.At("missing"), fixture.Root, out reason), "missing target accepted");
                Check(!RecycleBinAction.CanMove("root.bin", fixture.Root, out reason), "relative path accepted");
                Check(!RecycleBinAction.CanMove(fixture.At("root.bin") + ":stream", fixture.Root, out reason), "ADS accepted");
                Check(!RecycleBinAction.CanMove(@"C:\Windows", @"C:\", out reason), "Windows accepted");
                Check(!RecycleBinAction.CanMove(@"C:\pagefile.sys", @"C:\", out reason), "pagefile accepted");
                Check(!RecycleBinAction.CanMove(@"C:\", @"C:\", out reason), "drive root accepted");
                Check(!RecycleBinAction.CanMove(@"\\server\share\file", fixture.Root, out reason), "UNC accepted");
                try
                {
                    string error;
                    RecycleBinAction.TryMove(fixture.At("root.bin"), fixture.Root, delegate { return true; }, out error);
                    throw new InvalidOperationException("cancelled delete was accepted");
                }
                catch (OperationCanceledException) { }
                Check(System.IO.File.Exists(fixture.At("root.bin")), "cancelled delete changed fixture");
            }
        }

        static void RecycleFixture()
        {
            using (var fixture = new Fixture())
            {
                fixture.Baseline();
                string error;
                Check(RecycleBinAction.TryMove(fixture.At("root.bin"), fixture.Root, delegate { return false; }, out error), error);
                Check(!System.IO.File.Exists(fixture.At("root.bin")), "file remains after recycle");
                Check(RecycleBinAction.TryMove(fixture.At("alpha"), fixture.Root, delegate { return false; }, out error), error);
                Check(!Directory.Exists(fixture.At("alpha")), "nonempty folder remains after recycle");
                Check(System.IO.File.Exists(fixture.At("beta\\small.bin")), "unselected sibling changed");
                Equal(2048, Scan(fixture.Root).TotalBytes, "rescanned totals after recycle");
                Check(RecycleBinAction.TryMove(fixture.At("empty"), fixture.Root, delegate { return false; }, out error), error);
                Check(!Directory.Exists(fixture.At("empty")), "empty folder remains after recycle");
            }
        }

        static void Run(string name, Action test)
        {
            try { test(); _passed++; Console.WriteLine("PASS: " + name); }
            catch (SkipException ex) { _skipped++; Console.WriteLine("SKIP: " + name + " (" + ex.Message + ")"); }
            catch (Exception ex) { _failed++; Console.WriteLine("FAIL: " + name + "\n" + ex); }
        }

        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        static void Equal(long expected, long actual, string message)
        {
            Check(expected == actual, message + ": expected " + expected + ", actual " + actual);
        }

        static UsageSnapshot Scan(string root)
        {
            return UsageSnapshot.Scan(root, delegate { return false; }, null);
        }

        static UsageView View(UsageSnapshot snapshot, string path)
        {
            return snapshot.GetView(path, delegate { return false; });
        }

        static string Full(string path)
        {
            return System.IO.Path.GetFullPath(path).TrimEnd('\\', '/');
        }

        static bool SamePath(string a, string b)
        {
            return string.Equals(Full(a), Full(b), StringComparison.OrdinalIgnoreCase);
        }

        static UsageEntry Entry(UsageView view, string name)
        {
            UsageEntry entry = view.Entries.FirstOrDefault(e => e.Name == name);
            Check(entry != null, "missing entry " + name);
            return entry;
        }

        static void ScanHierarchy()
        {
            using (var fixture = new Fixture())
            {
                fixture.Baseline();
                string rootFile = fixture.At("root.bin");
                DateTime modified = File.GetLastWriteTimeUtc(rootFile);
                UsageSnapshot snapshot = Scan(fixture.Root);
                Equal(30720, snapshot.TotalBytes, "snapshot total");
                Check(snapshot.IsComplete, "baseline snapshot should be complete");
                Check(SamePath(snapshot.RootPath, fixture.Root), "root path normalization");
                Check(snapshot.ContainsDirectory(fixture.At("alpha") + "\\"), "cached directory lookup");
                long bytes, files; bool complete;
                Check(snapshot.TryGetDirectory(fixture.Root, out bytes, out files, out complete), "root summary missing");
                Equal(30720, bytes, "root cached size");
                Equal(5, files, "root recursive file count includes zero-byte file");
                Check(complete, "cached root should be complete");

                UsageView root = View(snapshot, fixture.Root);
                Equal(30720, root.TotalBytes, "root view total");
                Equal(root.TotalBytes, root.Entries.Sum(e => e.Bytes), "root view conservation");
                Check(root.IsComplete, "unchanged root should be complete");
                Equal(4096, Entry(root, "root.bin").Bytes, "root file included");
                Check(!Entry(root, "root.bin").IsDirectory, "file type");
                Equal(0, Entry(root, "zero.dat").Bytes, "zero-byte file retained");
                Equal(24576, Entry(root, "alpha").Bytes, "nested directory aggregate");
                Equal(0, Entry(root, "empty").Bytes, "empty directory retained");
                Check(Entry(root, "empty").IsDirectory, "empty directory type");

                UsageView alpha = View(snapshot, fixture.At("alpha"));
                Equal(24576, alpha.TotalBytes, "nested view total");
                Equal(2, alpha.Entries.Count, "only direct children belong to a level");
                Equal(8192, Entry(alpha, "one.bin").Bytes, "direct child file");
                Equal(16384, Entry(alpha, "nested").Bytes, "nested aggregate");
                Equal(4096, new FileInfo(rootFile).Length, "scan must not alter fixture files");
                Check(modified == File.GetLastWriteTimeUtc(rootFile), "scan must not write fixture files");
            }
        }

        static void UserProfileFallback()
        {
            using (var fixture = new Fixture())
            {
                Check(SamePath(MainForm.ResolveUserProfilePath("", fixture.Root), fixture.Root),
                    "empty Known Folder should use USERPROFILE");
                Check(SamePath(MainForm.ResolveUserProfilePath(fixture.Root, ""), fixture.Root),
                    "a valid Known Folder must take precedence");
                Check(SamePath(MainForm.ResolveUserProfilePath("relative", fixture.Root), fixture.Root),
                    "relative Known Folder should not become a drive-relative target");
                Check(SamePath(MainForm.ResolveUserProfilePath("C:relative", fixture.Root), fixture.Root),
                    "drive-relative Known Folder should use the absolute fallback");
                try { MainForm.ResolveUserProfilePath("", "relative"); }
                catch (InvalidOperationException) { return; }
                throw new InvalidOperationException("missing absolute profile path must produce a clear error");
            }
        }

        static void SummaryThresholds()
        {
            using (var fixture = new Fixture())
            {
                fixture.Baseline();
                UsageSnapshot snapshot = Scan(fixture.Root);
                var children = snapshot.GetChildrenSummary(fixture.Root, 3000);
                Equal(1, children.Count, "threshold directory count");
                Check(SamePath(children[0].Key, fixture.At("alpha")), "threshold returns alpha");
                Equal(24576, children[0].Value, "summary aggregate");
                var nested = snapshot.GetChildrenSummary(fixture.At("alpha"), 1);
                Equal(1, nested.Count, "summary contains only child directories");
                Equal(16384, nested[0].Value, "summary does not add parent or direct files");
            }
        }

        static void Cancellation()
        {
            using (var fixture = new Fixture())
            {
                fixture.Baseline();
                ExpectCancelled(delegate { UsageSnapshot.Scan(fixture.Root, delegate { return true; }, null); });
                int checks = 0;
                ExpectCancelled(delegate { UsageSnapshot.Scan(fixture.Root, delegate { return ++checks > 4; }, null); });
                UsageSnapshot snapshot = Scan(fixture.Root);
                ExpectCancelled(delegate { snapshot.GetView(fixture.Root, delegate { return true; }); });
            }
        }

        static void ExpectCancelled(Action action)
        {
            try { action(); }
            catch (OperationCanceledException) { return; }
            throw new InvalidOperationException("operation ignored cancellation");
        }

        static void ChangedFiles()
        {
            using (var fixture = new Fixture())
            {
                fixture.Baseline();
                UsageSnapshot snapshot = Scan(fixture.Root);
                fixture.File("added.bin", 128);
                UsageView added = View(snapshot, fixture.Root);
                Check(!added.IsComplete, "new file should mark cached view incomplete");
                Equal(128, Entry(added, "added.bin").Bytes, "new file size");
                Equal(30848, added.TotalBytes, "view sum reflects direct-file changes");
                Equal(added.TotalBytes, added.Entries.Sum(e => e.Bytes), "changed view conservation");
                File.Delete(fixture.At("root.bin"));
                UsageView removed = View(snapshot, fixture.Root);
                Check(!removed.IsComplete, "removed file should mark view incomplete");
                Check(!removed.Entries.Any(e => e.Name == "root.bin"), "removed file should not remain visible");
                Equal(removed.TotalBytes, removed.Entries.Sum(e => e.Bytes), "removed view conservation");
            }
        }

        static void MissingDirectory()
        {
            using (var fixture = new Fixture())
            {
                fixture.Baseline();
                UsageSnapshot snapshot = Scan(fixture.Root);
                Directory.Delete(fixture.At("empty"));
                UsageView missing = View(snapshot, fixture.At("empty"));
                Check(!missing.IsComplete, "removed directory cannot be complete zero usage");
                Equal(0, missing.TotalBytes, "missing directory has no accessible entries");
            }
        }

        static void DirectoryLinks()
        {
            using (var fixture = new Fixture())
            {
                fixture.File("real\\payload.bin", 2048);
                string link = fixture.At("linked");
                if (!CreateSymbolicLink(link, fixture.At("real"), 3))
                    throw new SkipException("directory symbolic links unavailable; Win32 error " + Marshal.GetLastWin32Error());
                fixture.Link(link);
                UsageSnapshot snapshot = Scan(fixture.Root);
                Equal(2048, snapshot.TotalBytes, "directory link must not duplicate target bytes");
                UsageView view = View(snapshot, fixture.Root);
                Check(!view.Entries.Any(e => SamePath(e.Path, link)), "link should not be a navigable directory entry");
                UsageSnapshot linkedRoot = Scan(link);
                Check(!linkedRoot.IsComplete, "reparse root must not be presented as a complete empty scan");
            }
        }

        static void AccessDenied()
        {
            using (var fixture = new Fixture())
            {
                fixture.File("blocked\\secret.bin", 4096);
                string blocked = fixture.At("blocked");
                DirectorySecurity original;
                try { original = Directory.GetAccessControl(blocked); }
                catch (Exception ex) { throw new SkipException("ACL fixture unavailable: " + ex.GetType().Name); }
                var denied = new DirectorySecurity();
                denied.SetSecurityDescriptorBinaryForm(original.GetSecurityDescriptorBinaryForm());
                var identity = WindowsIdentity.GetCurrent();
                try
                {
                    denied.AddAccessRule(new FileSystemAccessRule(identity.User,
                        FileSystemRights.ListDirectory | FileSystemRights.ReadAttributes,
                        InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny));
                    try { Directory.SetAccessControl(blocked, denied); }
                    catch (UnauthorizedAccessException) { throw new SkipException("cannot set ACL on temporary fixture"); }
                    UsageSnapshot snapshot = Scan(fixture.Root);
                    Check(!snapshot.IsComplete, "access denied must mark whole scan incomplete");
                    UsageView view = View(snapshot, fixture.Root);
                    Check(!view.IsComplete, "access denied must mark view incomplete");
                }
                finally
                {
                    Directory.SetAccessControl(blocked, original);
                    identity.Dispose();
                }
            }
        }

        static void SparseLargeFiles()
        {
            using (var fixture = new Fixture())
            {
                fixture.Sparse("big-root.bin", 600 * MiB);
                fixture.Sparse("scope\\larger.bin", 700 * MiB);
                fixture.Sparse("other\\largest.bin", 800 * MiB);
                UsageSnapshot snapshot = Scan(fixture.Root);
                Equal(2100 * MiB, snapshot.TotalBytes, "logical sparse lengths must be counted");
                var largest = snapshot.GetLargestFiles(500 * MiB, 2);
                Equal(2, largest.Count, "top count");
                Equal(800 * MiB, largest[0].Value, "descending largest");
                Equal(700 * MiB, largest[1].Value, "descending second largest");
                var scoped = snapshot.GetLargestFiles(fixture.At("scope"), 500 * MiB, 40);
                Equal(1, scoped.Count, "scoped file count");
                Check(SamePath(scoped[0].Key, fixture.At("scope\\larger.bin")), "scope boundary");
            }
        }

        static UsageEntry Item(string name, long bytes, bool directory)
        {
            return new UsageEntry { Name = name, Path = "C:\\fixture\\" + name,
                Bytes = bytes, Files = directory ? 2 : 1, IsDirectory = directory, IsComplete = true };
        }

        static List<UsageEntry> SampleEntries()
        {
            return new List<UsageEntry> { Item("大目录", 40 * MiB, true), Item("视频.mp4", 30 * MiB, false),
                Item("project", 20 * MiB, true), Item("archive.zip", 10 * MiB, false) };
        }

        static void LayoutRatios()
        {
            var entries = SampleEntries();
            foreach (RectangleF bounds in new[] { new RectangleF(10, 20, 1200, 800),
                new RectangleF(0, 0, 400, 1000), new RectangleF(5, 5, 1400, 200) })
            {
                var tiles = TreemapLayout.Create(entries, bounds);
                Equal(entries.Count, tiles.Count, "large entries need individual rectangles");
                ValidateLayout(tiles, bounds, entries.Sum(e => e.Bytes));
                foreach (var tile in tiles)
                {
                    double expected = tile.Entry.Bytes / (double)entries.Sum(e => e.Bytes);
                    double actual = tile.Bounds.Width * (double)tile.Bounds.Height / (bounds.Width * (double)bounds.Height);
                    Check(Math.Abs(expected - actual) < 0.00002, "area does not express byte ratio for " + tile.Entry.Name);
                }
            }
        }

        static void ValidateLayout(List<TreemapTile> tiles, RectangleF bounds, long expectedBytes)
        {
            Equal(expectedBytes, tiles.Sum(t => t.Entry.Bytes), "layout byte conservation");
            double sum = 0;
            for (int i = 0; i < tiles.Count; i++)
            {
                RectangleF rect = tiles[i].Bounds;
                Check(rect.Width > 0 && rect.Height > 0, "positive bytes require positive rectangle area");
                Check(rect.Left >= bounds.Left - 0.02 && rect.Top >= bounds.Top - 0.02 &&
                    rect.Right <= bounds.Right + 0.02 && rect.Bottom <= bounds.Bottom + 0.02, "rectangle outside canvas");
                sum += rect.Width * (double)rect.Height;
                for (int j = i + 1; j < tiles.Count; j++)
                {
                    RectangleF intersection = RectangleF.Intersect(rect, tiles[j].Bounds);
                    Check(intersection.Width <= 0.02 || intersection.Height <= 0.02, "overlapping rectangles");
                }
            }
            double canvasArea = bounds.Width * (double)bounds.Height;
            Check(Math.Abs(sum - canvasArea) <= Math.Max(0.1, canvasArea * 0.00002), "rectangles do not cover canvas");
        }

        static void LayoutEdges()
        {
            var bounds = new RectangleF(0, 0, 640, 480);
            Equal(0, TreemapLayout.Create(new List<UsageEntry>(), bounds).Count, "empty input");
            Equal(0, TreemapLayout.Create(new List<UsageEntry> { Item("zero", 0, false) }, bounds).Count, "zero-byte input");
            Equal(0, TreemapLayout.Create(SampleEntries(), new RectangleF(0, 0, 0, 480)).Count, "zero-width canvas");
            Equal(0, TreemapLayout.Create(SampleEntries(), new RectangleF(0, 0, 640, 0)).Count, "zero-height canvas");
            var tiles = TreemapLayout.Create(new List<UsageEntry> { Item("only", 1, false) }, bounds);
            Equal(1, tiles.Count, "single item");
            ValidateLayout(tiles, bounds, 1);
        }

        static void LayoutLargeValues()
        {
            var entries = new List<UsageEntry> { Item("first", long.MaxValue / 2, true),
                Item("second", long.MaxValue / 3, true), Item("third", long.MaxValue / 8, false) };
            var bounds = new RectangleF(0, 0, 1200, 900);
            ValidateLayout(TreemapLayout.Create(entries, bounds), bounds, entries.Sum(e => e.Bytes));

            // A one-byte tail is below float precision at this scale. It may have zero
            // visible area, but must not corrupt the rest of the layout.
            var extreme = TreemapLayout.Create(new List<UsageEntry> {
                Item("enormous", long.MaxValue - 1000, true), Item("tiny", 1, false) }, bounds);
            double totalArea = 0;
            foreach (var tile in extreme)
            {
                RectangleF rectangle = tile.Bounds;
                Check(!float.IsNaN(rectangle.Width) && !float.IsNaN(rectangle.Height) &&
                    !float.IsInfinity(rectangle.Width) && !float.IsInfinity(rectangle.Height), "invalid extreme rectangle");
                Check(rectangle.Width >= 0 && rectangle.Height >= 0 && rectangle.Left >= bounds.Left - 0.02 &&
                    rectangle.Top >= bounds.Top - 0.02 && rectangle.Right <= bounds.Right + 0.02 &&
                    rectangle.Bottom <= bounds.Bottom + 0.02, "extreme rectangle outside canvas");
                totalArea += rectangle.Width * (double)rectangle.Height;
            }
            Check(Math.Abs(totalArea - bounds.Width * (double)bounds.Height) < 0.1, "extreme layout loses canvas area");
        }

        static void LayoutAggregation()
        {
            var entries = new List<UsageEntry> { Item("large", 100000000, true) };
            for (int i = 0; i < 10000; i++) entries.Add(Item("small-" + i, 1, false));
            var bounds = new RectangleF(0, 0, 1000, 700);
            var tiles = TreemapLayout.Create(entries, bounds);
            Check(tiles.Any(t => t.IsAggregate), "tiny items should be aggregated");
            Equal(10001, tiles.Sum(t => t.IsAggregate ? t.ItemCount : 1), "aggregated entry count");
            ValidateLayout(tiles, bounds, 100010000);

            var many = Enumerable.Range(0, 2000).Select(i => Item("equal-" + i, 1000, false)).ToList();
            var boundedTiles = TreemapLayout.Create(many, bounds);
            Check(boundedTiles.Count <= 257, "huge directory should have a bounded tile count");
            Equal(2000, boundedTiles.Sum(t => t.IsAggregate ? t.ItemCount : 1), "bounded aggregation entry count");
            ValidateLayout(boundedTiles, bounds, 2000000);
        }

        sealed class ProbeControl : TreemapControl
        {
            public void ClickAt(Point point)
            {
                OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0));
                OnMouseClick(new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0));
            }
            public void ActivateAt(Point point)
            {
                OnMouseDoubleClick(new MouseEventArgs(MouseButtons.Left, 2, point.X, point.Y, 0));
            }
        }

        static void ControlSmoke()
        {
            using (var control = new ProbeControl())
            {
                control.Size = new Size(1000, 700);
                var view = new UsageView { Path = "C:\\fixture", Entries = SampleEntries(),
                    TotalBytes = 100 * MiB, IsComplete = true };
                int selected = 0, activated = 0;
                control.SelectionChanged += delegate { selected++; };
                control.EntryActivated += delegate { activated++; };
                control.SetView(view);
                control.CreateControl();
                using (var bitmap = new Bitmap(control.Width, control.Height))
                {
                    control.DrawToBitmap(bitmap, control.ClientRectangle);
                    var colors = new HashSet<int>();
                    for (int y = 20; y < bitmap.Height; y += 50)
                        for (int x = 20; x < bitmap.Width; x += 50) colors.Add(bitmap.GetPixel(x, y).ToArgb());
                    Check(colors.Count >= 3, "painting did not produce multiple blocks");
                }
                var point = new Point(control.Width / 4, control.Height / 4);
                control.ClickAt(point);
                Check(control.SelectedEntry != null && selected > 0, "block selection event");
                control.ActivateAt(point);
                Check(activated > 0, "block activation event");
                control.Size = new Size(640, 400);
                using (var bitmap = new Bitmap(640, 400)) control.DrawToBitmap(bitmap, control.ClientRectangle);
                control.SetView(new UsageView { Path = "C:\\empty", IsComplete = true });
                using (var bitmap = new Bitmap(640, 400)) control.DrawToBitmap(bitmap, control.ClientRectangle);
                control.SetView(null);
            }
        }

        static IEnumerable<Control> Descendants(Control root)
        {
            foreach (Control child in root.Controls)
            {
                yield return child;
                foreach (Control descendant in Descendants(child)) yield return descendant;
            }
        }

        static void MainFormSmoke()
        {
            using (var form = new MainForm(new string[0]))
            {
                Check(Descendants(form).OfType<TabPage>().Any(tab => tab.Text == "空间占用图"), "space usage tab missing");
                form.Size = new Size(900, 560);
                form.CreateControl();
            }
        }

        static T PrivateField<T>(MainForm form, string name)
        {
            FieldInfo field = typeof(MainForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Check(field != null, "missing window field " + name);
            return (T)field.GetValue(form);
        }

        static void InvokeForm(MainForm form, string methodName, params object[] arguments)
        {
            MethodInfo method = typeof(MainForm).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            Check(method != null, "missing window action " + methodName);
            try { method.Invoke(form, arguments); }
            catch (TargetInvocationException ex) { throw ex.InnerException ?? ex; }
        }

        static void ClickButton(Button button)
        {
            // PerformClick ignores an invisible parent. Invoke the actual click handler
            // without showing a window or starting a desktop application.
            MethodInfo click = typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
            click.Invoke(button, new object[] { EventArgs.Empty });
        }

        static void FinishUsageWorker(MainForm form)
        {
            var timer = Stopwatch.StartNew();
            while (PrivateField<BackgroundWorker>(form, "_usageWorker") != null)
            {
                Application.DoEvents();
                Check(timer.ElapsedMilliseconds < 10000, "folder worker did not finish within ten seconds");
                Thread.Sleep(5);
            }
            Application.DoEvents();
        }

        static void CreateHandles(Control root)
        {
            IntPtr handle = root.Handle;
            foreach (Control child in root.Controls) CreateHandles(child);
        }

        static void LayoutTree(Control root)
        {
            root.PerformLayout();
            foreach (Control child in root.Controls) LayoutTree(child);
        }

        static void MainFormBackgroundFlow()
        {
            using (var fixture = new Fixture())
            using (var cancellationFixture = new Fixture())
            using (var form = new MainForm(new string[0]))
            {
                try
                {
                fixture.Baseline();
                // Enough directories ensure the immediate cancellation arrives while
                // work is in progress, even on a fast local filesystem.
                for (int i = 0; i < 512; i++)
                {
                    cancellationFixture.File("dir-" + i + "\\first.bin", 1);
                    cancellationFixture.File("dir-" + i + "\\second.bin", 1);
                }
                form.ClientSize = new Size(1180, 740);
                form.CreateControl();
                IntPtr windowHandle = form.Handle;
                TabPage usagePage = PrivateField<TabPage>(form, "_tabUsage");
                TabControl tabs = PrivateField<TabControl>(form, "_tabs");
                IntPtr tabsHandle = tabs.Handle;
                tabs.SelectedTab = usagePage;
                CreateHandles(usagePage);
                LayoutTree(form);
                InvokeForm(form, "StartUsageScan", fixture.Root);
                Check(PrivateField<BackgroundWorker>(form, "_usageWorker") != null, "folder action did not start a worker");
                Check(!PrivateField<Button>(form, "_btnUsageChoose").Enabled, "folder scan should disable competing scans");
                FinishUsageWorker(form);

                UsageView rootView = PrivateField<UsageView>(form, "_usageView");
                Check(rootView != null && SamePath(rootView.Path, fixture.Root), "folder worker did not apply its root view");
                Equal(30720, rootView.TotalBytes, "window root total");
                ListView list = PrivateField<ListView>(form, "_usageList");
                Equal(rootView.Entries.Count, list.VirtualListSize, "virtual list and view entry count");
                Check(!PrivateField<Button>(form, "_btnUsageUp").Enabled &&
                    !PrivateField<Button>(form, "_btnUsageRoot").Enabled, "root navigation should be disabled at root");
                Check(PrivateField<Button>(form, "_btnUsageChoose").Enabled, "folder action did not recover after completion");

                var map = PrivateField<TreemapControl>(form, "_treemap");
                UsageEntry file = Entry(rootView, "root.bin");
                int fileIndex = rootView.Entries.IndexOf(file);
                list.SelectedIndices.Add(fileIndex);
                Application.DoEvents();
                Check(Object.ReferenceEquals(file, PrivateField<UsageEntry>(form, "_usageSelected")), "list selection did not update detail selection");
                Check(Object.ReferenceEquals(file, map.SelectedEntry), "list selection did not highlight the map");
                Check(PrivateField<Button>(form, "_btnUsageLocate").Enabled, "selected file should enable locate");
                list.SelectedIndices.Clear();
                Application.DoEvents();
                Check(PrivateField<UsageEntry>(form, "_usageSelected") == null && map.SelectedEntry == null,
                    "clearing list selection left stale details or map selection");
                Check(!PrivateField<Button>(form, "_btnUsageLocate").Enabled, "clear selection should disable locate");
                map.SelectEntry(file);
                InvokeForm(form, "SelectUsageEntry", file, true);
                Check(list.SelectedIndices.Contains(fileIndex), "map selection did not synchronize the list");
                InvokeForm(form, "SelectUsageEntry", new object[] { null, false });

                InvokeForm(form, "LoadUsageView", fixture.At("alpha\\nested"));
                FinishUsageWorker(form);
                Equal(16384, PrivateField<UsageView>(form, "_usageView").TotalBytes, "drilled-down view total");
                Check(PrivateField<Button>(form, "_btnUsageUp").Enabled &&
                    PrivateField<Button>(form, "_btnUsageRoot").Enabled, "nested view should enable navigation");
                ClickButton(PrivateField<Button>(form, "_btnUsageUp"));
                FinishUsageWorker(form);
                Check(SamePath(PrivateField<UsageView>(form, "_usageView").Path, fixture.At("alpha")), "up button did not open parent");
                Equal(24576, PrivateField<UsageView>(form, "_usageView").TotalBytes, "parent view total");
                ClickButton(PrivateField<Button>(form, "_btnUsageRoot"));
                FinishUsageWorker(form);
                Check(SamePath(PrivateField<UsageView>(form, "_usageView").Path, fixture.Root), "root button did not restore scan root");

                InvokeForm(form, "StartUsageScan", cancellationFixture.Root);
                ClickButton(PrivateField<Button>(form, "_btnCancel"));
                FinishUsageWorker(form);
                Check(PrivateField<ToolStripStatusLabel>(form, "_statusLabel").Text == "已取消", "immediate cancellation was not reported");
                Check(SamePath(PrivateField<UsageView>(form, "_usageView").Path, fixture.Root), "cancel discarded the previous successful view");
                Check(PrivateField<Button>(form, "_btnUsageChoose").Enabled, "cancel did not restore folder scan action");
                InvokeForm(form, "StartUsageScan", fixture.Root);
                FinishUsageWorker(form);
                UsageView restored = PrivateField<UsageView>(form, "_usageView");
                Equal(30720, restored.TotalBytes, "restart after cancellation");
                Equal(restored.Entries.Count, list.VirtualListSize, "restarted list count");
                Check(PrivateField<BackgroundWorker>(form, "_usageWorker") == null, "worker reference should clear after restart");

                if (!String.IsNullOrEmpty(_screenshotPath))
                {
                    // Keep the captured page useful to share: hide the machine-specific
                    // temporary location, while showing the real tested fixture layout.
                    PrivateField<TextBox>(form, "_usagePath").Text = "C:\\示例目录";
                    TabPage page = PrivateField<TabPage>(form, "_tabUsage");
                    LayoutTree(form);
                    if (page.Width < 900 || page.Height < 450)
                    {
                        // Hidden TabControls can retain their default page size. Give
                        // the captured tab its normal client area without showing it.
                        page.Size = new Size(1160, 550);
                        foreach (Control child in page.Controls) child.Bounds = page.ClientRectangle;
                        LayoutTree(page);
                    }
                    CreateHandles(page);
                    Check(page.Width > 900 && map.Width > 300 && map.Height > 200,
                        "capture page did not lay out at a usable size: page=" + page.Size + ", map=" + map.Size);
                    string output = System.IO.Path.GetFullPath(_screenshotPath);
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(output));
                    using (var bitmap = new Bitmap(page.Width, page.Height))
                    {
                        page.DrawToBitmap(bitmap, page.ClientRectangle);
                        bitmap.Save(output, ImageFormat.Png);
                    }
                    Console.WriteLine("SCREENSHOT: " + output);
                }
                Check(!form.Visible, "headless smoke must not show a window");
                }
                catch (Exception ex)
                {
                    Console.WriteLine("BACKGROUND ORIGINAL: " + ex);
                    throw;
                }
            }
        }

        sealed class SkipException : Exception
        {
            public SkipException(string message) : base(message) { }
        }

        sealed class Fixture : IDisposable
        {
            readonly List<string> _links = new List<string>();
            public readonly string Root;
            public Fixture()
            {
                Root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cscan-treemap-tests-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Root);
            }
            public string At(string relative) { return System.IO.Path.Combine(Root, relative); }
            public void File(string relative, long length)
            {
                string path = At(relative);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None)) stream.SetLength(length);
            }
            public void Sparse(string relative, long length)
            {
                string path = At(relative);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    int returned;
                    if (!DeviceIoControl(stream.SafeFileHandle, 0x900c4, IntPtr.Zero, 0, IntPtr.Zero, 0, out returned, IntPtr.Zero))
                        throw new SkipException("sparse files unavailable; Win32 error " + Marshal.GetLastWin32Error());
                    stream.SetLength(length);
                }
            }
            public void Link(string path) { _links.Add(path); }
            public void Baseline()
            {
                File("root.bin", 4096);
                File("zero.dat", 0);
                File("alpha\\one.bin", 8192);
                File("alpha\\nested\\two.bin", 16384);
                File("beta\\small.bin", 2048);
                Directory.CreateDirectory(At("empty"));
            }
            public void Dispose()
            {
                string absoluteRoot = System.IO.Path.GetFullPath(Root);
                string temp = System.IO.Path.GetFullPath(System.IO.Path.GetTempPath()).TrimEnd('\\', '/');
                Check(string.Equals(System.IO.Path.GetDirectoryName(absoluteRoot), temp, StringComparison.OrdinalIgnoreCase)
                    && System.IO.Path.GetFileName(absoluteRoot).StartsWith("cscan-treemap-tests-", StringComparison.Ordinal),
                    "refusing cleanup outside generated temporary fixture");
                foreach (string link in _links)
                    if (Directory.Exists(link)) Directory.Delete(link, false);
                if (Directory.Exists(absoluteRoot)) Directory.Delete(absoluteRoot, true);
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        static extern bool CreateSymbolicLink(string link, string target, int flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr input, int inputSize,
            IntPtr output, int outputSize, out int returned, IntPtr overlapped);
    }
}
