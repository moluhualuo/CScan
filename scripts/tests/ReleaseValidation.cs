using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

// Exercises the published executable, rather than recompiling its source into the tests.
// The application window stays hidden; all target access is read-only metadata scanning.
static class ReleaseValidation
{
    const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
    static Type _formType;
    static long _peakWorkingSet;
    static Exception _workerError;

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length < 3) { Console.Error.WriteLine("Expected: executable directory-to-scan report-directory [--full]"); return 2; }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        WindowsFormsSynchronizationContext.AutoInstall = false;
        Control.CheckForIllegalCrossThreadCalls = true;
        using (var context = new WindowsFormsSynchronizationContext())
        {
            SynchronizationContext.SetSynchronizationContext(context);
            Form form = null;
            try
            {
                var assembly = Assembly.LoadFrom(Path.GetFullPath(args[0]));
                _formType = assembly.GetType("CScanUI.MainForm", true);
                form = (Form)Activator.CreateInstance(_formType, new object[] { new string[0] });
                form.ClientSize = new Size(1180, 740);
                IntPtr window = form.Handle;
                var tabs = (TabControl)Field(form, "_tabs");
                IntPtr tabHandle = tabs.Handle;
                var page = (TabPage)Field(form, "_tabUsage");
                tabs.SelectedTab = page;
                CreateHandles(page);
                LayoutTree(form);

                var measurements = new List<Dictionary<string, object>>();
                var timer = Stopwatch.StartNew();
                Invoke(form, "StartUsageScan", Path.GetFullPath(args[1]));
                WaitForWorker(form, "_usageWorker", 120000, "real directory");
                var directory = VerifyView(form, "directory", timer.Elapsed.TotalSeconds);
                measurements.Add(directory);
                Console.WriteLine("PASS: published executable scanned real directory; bytes={0}, entries={1}", directory["bytes"], directory["entries"]);

                if (args.Any(arg => arg == "--full"))
                {
                    timer.Restart();
                    Invoke(form, "StartScan");
                    // Prevent a product error dialog from hiding the original stack in
                    // this unattended test; successful completion still uses product UI.
                    var scanWorker = (BackgroundWorker)Field(form, "_worker");
                    var onCompleted = (RunWorkerCompletedEventHandler)Delegate.CreateDelegate(
                        typeof(RunWorkerCompletedEventHandler), form, _formType.GetMethod("Worker_Completed", PrivateInstance));
                    scanWorker.RunWorkerCompleted -= onCompleted;
                    scanWorker.RunWorkerCompleted += delegate(object sender, RunWorkerCompletedEventArgs e)
                    {
                        if (e.Error == null) { onCompleted(sender, e); return; }
                        _workerError = e.Error;
                        _formType.GetField("_worker", PrivateInstance).SetValue(form, null);
                        scanWorker.Dispose();
                    };
                    WaitForWorker(form, "_worker", 600000, "C drive");
                    if (_workerError != null) throw new InvalidOperationException("Published deep scan failed.", _workerError);
                    var result = Field(form, "_result");
                    Check(result != null && Value(result, "UsageRoot") != null, "Deep scan did not produce a root view.");
                    var disk = VerifyView(form, "C drive", timer.Elapsed.TotalSeconds);
                    disk["targets"] = ((IList)Value(result, "Items")).Count;
                    disk["topDirectories"] = ((IList)Value(result, "TopDirs")).Count;
                    disk["userDirectories"] = ((IList)Value(result, "UserDirs")).Count;
                    disk["largeFiles"] = ((IList)Value(result, "BigFiles")).Count;
                    Check((bool)Value(result, "HasDisk"), "Deep scan did not read C drive capacity.");
                    Check(((Button)Field(form, "_btnOpen")).Enabled, "Open report remained disabled.");
                    Check(((Button)Field(form, "_btnExport")).Enabled, "Export remained disabled.");
                    measurements.Add(disk);
                    Console.WriteLine("PASS: published deep scan; seconds={0:F2}, bytes={1}, targets={2}", disk["seconds"], disk["bytes"], disk["targets"]);
                }

                // Drill into real directories, return, and redraw at both supported widths.
                string rootPath = (string)Value(Field(form, "_usageView"), "Path");
                var rootEntries = ((IEnumerable)Value(Field(form, "_usageView"), "Entries")).Cast<object>().ToList();
                int navigated = 0;
                foreach (var entry in rootEntries.Where(entry => (bool)Value(entry, "IsDirectory") && (long)Value(entry, "Bytes") > 0).Take(3))
                {
                    timer.Restart();
                    Invoke(form, "LoadUsageView", (string)Value(entry, "Path"));
                    WaitForWorker(form, "_usageWorker", 30000, "navigation");
                    measurements.Add(VerifyView(form, "navigation", timer.Elapsed.TotalSeconds));
                    navigated++;
                }
                Invoke(form, "LoadUsageView", rootPath);
                WaitForWorker(form, "_usageWorker", 30000, "return to root");
                VerifyView(form, "root", 0);
                var reportDirectory = Path.GetFullPath(args[2]);
                Directory.CreateDirectory(reportDirectory);
                tabs.SelectedTab = page;
                foreach (int width in new[] { 900, 1180 })
                {
                    form.ClientSize = new Size(width, width == 900 ? 560 : 740);
                    LayoutTree(form);
                    Check(page.Width > width - 100, "Occupancy tab did not fill the window.");
                    var map = (Control)Field(form, "_treemap");
                    Check(map.Width > 300 && map.Height > 100, "Treemap collapsed after resizing.");
                    using (var bitmap = new Bitmap(page.Width, page.Height))
                    {
                        page.DrawToBitmap(bitmap, page.ClientRectangle);
                        bitmap.Save(Path.Combine(reportDirectory, "release_treemap_" + width + ".png"), ImageFormat.Png);
                    }
                }
                Check(!form.Visible, "Validation must keep the application window hidden.");
                var summary = new Dictionary<string, object>
                {
                    { "executable", Path.GetFullPath(args[0]) },
                    { "sha256", HashFile(args[0]) },
                    { "validatedAt", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") },
                    { "fullDriveScan", args.Any(arg => arg == "--full") },
                    { "measurements", measurements },
                    { "realDirectoriesNavigated", navigated },
                    { "peakWorkingSetMB", Math.Round(_peakWorkingSet / 1048576.0, 2) },
                    { "passed", true }
                };
                File.WriteAllText(Path.Combine(reportDirectory, "release_validation.json"), new JavaScriptSerializer().Serialize(summary));
                Console.WriteLine("PASS: navigation through {0} real directories; rendering at 900 and 1180 pixels", navigated);
                Console.WriteLine("REPORT: " + Path.Combine(reportDirectory, "release_validation.json"));
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
            finally
            {
                if (form != null)
                {
                    foreach (string name in new[] { "_worker", "_usageWorker" })
                    {
                        var worker = Field(form, name) as BackgroundWorker;
                        if (worker != null && worker.IsBusy) worker.CancelAsync();
                    }
                    var cleanupTimer = Stopwatch.StartNew();
                    while ((Field(form, "_worker") != null || Field(form, "_usageWorker") != null) && cleanupTimer.ElapsedMilliseconds < 10000)
                    { Application.DoEvents(); Thread.Sleep(10); }
                    form.Dispose();
                }
                SynchronizationContext.SetSynchronizationContext(null);
            }
        }
    }

    static Dictionary<string, object> VerifyView(Form form, string stage, double seconds)
    {
        object view = Field(form, "_usageView");
        Check(view != null, stage + ": missing view");
        var entries = ((IEnumerable)Value(view, "Entries")).Cast<object>().ToList();
        long sum = entries.Sum(entry => (long)Value(entry, "Bytes"));
        Check(sum == (long)Value(view, "TotalBytes"), stage + ": entries and total differ");
        Check(((ListView)Field(form, "_usageList")).VirtualListSize == entries.Count, stage + ": list count mismatch");
        Check(((Button)Field(form, "_btnUsageChoose")).Enabled, stage + ": scan action did not recover");
        return new Dictionary<string, object>
        {
            { "stage", stage }, { "root", Value(view, "Path") },
            { "seconds", Math.Round(seconds, 3) }, { "bytes", sum },
            { "entries", entries.Count }, { "complete", Value(view, "IsComplete") }
        };
    }

    static void WaitForWorker(Form form, string field, int timeout, string stage)
    {
        var timer = Stopwatch.StartNew();
        long nextProgress = 5000;
        while (Field(form, field) != null)
        {
            Application.DoEvents();
            using (var process = Process.GetCurrentProcess())
            {
                _peakWorkingSet = Math.Max(_peakWorkingSet, process.WorkingSet64);
            }
            Check(timer.ElapsedMilliseconds < timeout, stage + ": timed out");
            if (timer.ElapsedMilliseconds >= nextProgress)
            {
                Console.WriteLine("PROGRESS: {0}; elapsed={1:F1}s; working-set={2:F1}MB", stage, timer.Elapsed.TotalSeconds, _peakWorkingSet / 1048576.0);
                nextProgress += 5000;
            }
            Thread.Sleep(15);
        }
        Application.DoEvents();
    }

    static object Field(Form form, string name) { return _formType.GetField(name, PrivateInstance).GetValue(form); }
    static string HashFile(string path)
    {
        using (var sha = SHA256.Create())
        using (var stream = File.OpenRead(path))
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
    }
    static object Value(object instance, string name) { return instance.GetType().GetField(name).GetValue(instance); }
    static void Invoke(Form form, string name, params object[] args)
    {
        try { _formType.GetMethod(name, PrivateInstance).Invoke(form, args); }
        catch (TargetInvocationException error) { throw error.InnerException ?? error; }
    }
    static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    static void CreateHandles(Control root) { IntPtr handle = root.Handle; foreach (Control child in root.Controls) CreateHandles(child); }
    static void LayoutTree(Control root) { root.PerformLayout(); foreach (Control child in root.Controls) LayoutTree(child); }
}
