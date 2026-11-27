using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;

// Runs against the published executable, without opening any window.
internal static class StressValidation
{
    static Type _entryType;
    static MethodInfo _layout;
    static MethodInfo _scan;
    static Type _snapshotType;

    static int Main(string[] args)
    {
        try
        {
            if (args.Length != 1) throw new ArgumentException("Expected published executable path.");
            Assembly released = Assembly.LoadFrom(Path.GetFullPath(args[0]));
            _entryType = released.GetType("CScanUI.UsageEntry", true);
            _layout = released.GetType("CScanUI.TreemapLayout", true).GetMethod("Create");
            _snapshotType = released.GetType("CScanUI.UsageSnapshot", true);
            _scan = _snapshotType.GetMethod("Scan");
            Console.WriteLine("ARTIFACT: " + released.Location);
            RandomizedLayouts();
            DirectoryCancellation();
            Console.WriteLine("RESULT: published layout and directory cancellation stress passed");
            return 0;
        }
        catch (Exception error)
        {
            Console.WriteLine("FAIL: " + error);
            return 1;
        }
    }

    static object Entry(int index, long bytes)
    {
        object entry = Activator.CreateInstance(_entryType, true);
        _entryType.GetField("Name").SetValue(entry, "item-" + index);
        _entryType.GetField("Path").SetValue(entry, "fixture/item-" + index);
        _entryType.GetField("Bytes").SetValue(entry, bytes);
        return entry;
    }

    static void RandomizedLayouts()
    {
        var random = new Random(20261120);
        int cases = 600, maximumTiles = 0;
        double largestRelativeAreaError = 0;
        long entriesTotal = 0;
        var timer = Stopwatch.StartNew();
        for (int test = 0; test < cases; test++)
        {
            int count = test % 20 == 0 ? 3000 : random.Next(1, 850);
            float width = test % 17 == 0 ? 1 : random.Next(40, 4097);
            float height = test % 19 == 0 ? 1 : random.Next(40, 2161);
            var canvas = new RectangleF(13, 29, width, height);
            var entries = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(_entryType));
            double sum = 0;
            int positiveCount = 0;
            for (int i = 0; i < count; i++)
            {
                long bytes;
                switch (test % 6)
                {
                    case 0: bytes = random.Next(1, 100000); break;
                    case 1: bytes = i == 0 ? 9000000000000000L : random.Next(1, 100); break;
                    case 2: bytes = 1048576; break;
                    case 3: bytes = (long)Math.Pow(10, random.Next(0, 15)); break;
                    case 4: bytes = random.Next(0, 3) == 0 ? 0 : random.Next(1, 1000000); break;
                    default: bytes = random.Next(0, 2) == 0 ? 1 : 1000000000000L; break;
                }
                entries.Add(Entry(i, bytes));
                sum += bytes;
                if (bytes > 0) positiveCount++;
            }
            var tiles = (IList)_layout.Invoke(null, new object[] { entries, canvas });
            maximumTiles = Math.Max(maximumTiles, tiles.Count);
            Check(tiles.Count <= 257, "unbounded tile count");
            double totalArea = 0, reportedBytes = 0;
            int itemCount = 0;
            var rectangles = new List<RectangleF>();
            foreach (object tile in tiles)
            {
                Type tileType = tile.GetType();
                var rectangle = (RectangleF)tileType.GetField("Bounds").GetValue(tile);
                Check(!float.IsNaN(rectangle.Width) && !float.IsNaN(rectangle.Height), "NaN geometry");
                Check(rectangle.Width >= 0 && rectangle.Height >= 0, "negative tile size");
                Check(rectangle.Left >= canvas.Left - .005f && rectangle.Top >= canvas.Top - .005f &&
                    rectangle.Right <= canvas.Right + .005f && rectangle.Bottom <= canvas.Bottom + .005f,
                    "tile outside canvas in case " + test);
                double area = (double)rectangle.Width * rectangle.Height;
                double expected = (double)tileType.GetField("Area", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(tile);
                double error = Math.Abs(area - expected) / Math.Max(1, (double)width * height);
                largestRelativeAreaError = Math.Max(largestRelativeAreaError, error);
                Check(error < .00003, "area ratio drift in case " + test + ": " + error);
                foreach (RectangleF prior in rectangles)
                {
                    RectangleF overlap = RectangleF.Intersect(rectangle, prior);
                    Check(overlap.Width <= .005f || overlap.Height <= .005f,
                        "overlapping rectangles in case " + test);
                }
                rectangles.Add(rectangle);
                totalArea += area;
                reportedBytes += (long)_entryType.GetField("Bytes").GetValue(tileType.GetField("Entry").GetValue(tile));
                itemCount += (int)tileType.GetField("ItemCount").GetValue(tile);
            }
            double canvasArea = (double)width * height;
            Check(positiveCount == 0 ? tiles.Count == 0 : Math.Abs(totalArea - canvasArea) <= Math.Max(.05, canvasArea * .00003),
                "canvas area not conserved in case " + test);
            Check(Math.Abs(reportedBytes - sum) <= Math.Max(1, sum * .000000000001), "aggregate byte total changed");
            Check(itemCount == positiveCount, "aggregate count changed");
            entriesTotal += count;
        }
        Console.WriteLine("PASS: {0} seeded layout cases, {1:N0} entries, maximum {2} rendered tiles, {3} ms, max relative area error {4:E3}",
            cases, entriesTotal, maximumTiles, timer.ElapsedMilliseconds, largestRelativeAreaError);
    }

    static object Scan(string root, Func<bool> cancel)
    {
        try { return _scan.Invoke(null, new object[] { root, cancel, null }); }
        catch (TargetInvocationException error) { throw error.InnerException ?? error; }
    }

    static void DirectoryCancellation()
    {
        string fixtureRoot = Path.Combine(Path.GetTempPath(), "cscan-stress-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixtureRoot);
        try
        {
            var timer = Stopwatch.StartNew();
            for (int i = 0; i < 4000; i++)
            {
                string path = Path.Combine(fixtureRoot, "dir-" + i.ToString("D4"));
                Directory.CreateDirectory(path);
                File.WriteAllBytes(Path.Combine(path, "small.bin"), new byte[] { 1 });
            }
            Console.WriteLine("FIXTURE: 4,000 directories / 4,000 one-byte files created in {0} ms", timer.ElapsedMilliseconds);
            timer.Restart();
            object snapshot = Scan(fixtureRoot, delegate { return false; });
            long bytes = (long)_snapshotType.GetProperty("TotalBytes").GetValue(snapshot, null);
            bool complete = (bool)_snapshotType.GetProperty("IsComplete").GetValue(snapshot, null);
            Check(bytes == 4000 && complete, "stress fixture scan total/integrity mismatch");
            Console.WriteLine("PASS: full fixture scan, {0} logical bytes, {1} ms", bytes, timer.ElapsedMilliseconds);

            long maximumLatency = 0;
            for (int trial = 0; trial < 12; trial++)
            {
                int polls = 0;
                long cancelAt = 0;
                bool cancelled = false;
                timer.Restart();
                try
                {
                    Scan(fixtureRoot, delegate
                    {
                        if (++polls < 650) return false;
                        if (cancelAt == 0) cancelAt = Stopwatch.GetTimestamp();
                        return true;
                    });
                }
                catch (OperationCanceledException) { cancelled = true; }
                Check(cancelled && polls >= 650, "in-flight cancellation was ignored");
                long latency = (Stopwatch.GetTimestamp() - cancelAt) * 1000 / Stopwatch.Frequency;
                maximumLatency = Math.Max(maximumLatency, latency);
                Check(latency < 1000, "cancellation response exceeded one second");
            }
            Console.WriteLine("PASS: 12 in-flight cancellations, maximum response latency {0} ms", maximumLatency);
        }
        finally
        {
            string absoluteRoot = Path.GetFullPath(fixtureRoot);
            string temporaryRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\', '/');
            Check(string.Equals(Path.GetDirectoryName(absoluteRoot), temporaryRoot, StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(absoluteRoot).StartsWith("cscan-stress-", StringComparison.Ordinal), "unsafe cleanup path");
            if (Directory.Exists(absoluteRoot)) Directory.Delete(absoluteRoot, true);
        }
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
