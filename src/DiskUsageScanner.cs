// Read-only directory snapshots for the space treemap. Compatible with .NET Framework 4.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;

namespace CScanUI
{
    class UsageEntry
    {
        public string Name = "";
        public string Path = "";
        public long Bytes;
        public bool IsDirectory;
        public bool IsComplete = true;
        public long Files;
    }

    class UsageView
    {
        public string Path = "";
        public List<UsageEntry> Entries = new List<UsageEntry>();
        public long TotalBytes;
        public bool IsComplete = true;
    }

    // Stores directories and large-file candidates, rather than an object for every file.
    // Reparse directories are deliberately excluded: following them can leave the root,
    // introduce cycles, and count the same target more than once.
    class UsageSnapshot
    {
        public const long LargeFileThreshold = 500L * 1024L * 1024L;

        sealed class DirectoryUsage
        {
            public string Path;
            public DirectoryUsage Parent;
            public List<DirectoryUsage> Children = new List<DirectoryUsage>();
            public long Bytes, Files, DirectBytes, DirectFiles;
            public bool IsComplete = true;
            public bool IsReparsePoint;
            public DateTime LastWriteTimeUtc;
        }

        readonly Dictionary<string, DirectoryUsage> _directories =
            new Dictionary<string, DirectoryUsage>(StringComparer.OrdinalIgnoreCase);
        readonly List<KeyValuePair<string, long>> _largeFiles =
            new List<KeyValuePair<string, long>>();
        readonly string _rootPath;

        UsageSnapshot(string rootPath)
        {
            _rootPath = rootPath;
        }

        public string RootPath { get { return _rootPath; } }
        public long TotalBytes { get { return _directories[_rootPath].Bytes; } }
        public bool IsComplete { get { return _directories[_rootPath].IsComplete; } }

        public static UsageSnapshot Scan(string root, Func<bool> cancelled, Action<string> progress)
        {
            CheckCancelled(cancelled);
            string rootPath = NormalizePath(root);
            var result = new UsageSnapshot(rootPath);
            var rootUsage = new DirectoryUsage { Path = rootPath };
            result._directories.Add(rootPath, rootUsage);
            var pending = new Stack<DirectoryUsage>();
            var visited = new List<DirectoryUsage>();
            var timer = Stopwatch.StartNew();
            long lastProgress = -250;
            pending.Push(rootUsage);

            while (pending.Count > 0)
            {
                CheckCancelled(cancelled);
                DirectoryUsage current = pending.Pop();
                visited.Add(current);
                if (progress != null && timer.ElapsedMilliseconds - lastProgress >= 250)
                {
                    lastProgress = timer.ElapsedMilliseconds;
                    progress(current.Path);
                }

                try
                {
                    var directory = new DirectoryInfo(current.Path);
                    FileAttributes attributes = directory.Attributes;
                    if ((attributes & FileAttributes.Directory) == 0)
                    {
                        current.IsComplete = false;
                        continue;
                    }
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        current.IsReparsePoint = true;
                        current.IsComplete = false;
                        continue;
                    }
                    current.LastWriteTimeUtc = directory.LastWriteTimeUtc;
                    foreach (FileSystemInfo item in directory.EnumerateFileSystemInfos())
                    {
                        CheckCancelled(cancelled);
                        try
                        {
                            FileAttributes itemAttributes = item.Attributes;
                            if ((itemAttributes & FileAttributes.Directory) != 0)
                            {
                                if ((itemAttributes & FileAttributes.ReparsePoint) != 0) continue;
                                string childPath = NormalizePath(item.FullName);
                                if (result._directories.ContainsKey(childPath)) continue;
                                var child = new DirectoryUsage { Path = childPath, Parent = current };
                                current.Children.Add(child);
                                result._directories.Add(childPath, child);
                                pending.Push(child);
                            }
                            else
                            {
                                long length = ((FileInfo)item).Length;
                                current.DirectBytes += length;
                                current.DirectFiles++;
                                if (length >= LargeFileThreshold)
                                    result._largeFiles.Add(new KeyValuePair<string, long>(item.FullName, length));
                            }
                        }
                        catch (Exception ex)
                        {
                            if (!IsReadFailure(ex)) throw;
                            current.IsComplete = false;
                        }
                    }
                    directory.Refresh();
                    if (!directory.Exists || directory.LastWriteTimeUtc != current.LastWriteTimeUtc)
                        current.IsComplete = false;
                }
                catch (Exception ex)
                {
                    if (!IsReadFailure(ex)) throw;
                    current.IsComplete = false;
                }
            }

            // Discovery always records a parent before its descendants. Reverse order
            // therefore aggregates arbitrarily deep trees without recursive calls.
            for (int i = visited.Count - 1; i >= 0; i--)
            {
                CheckCancelled(cancelled);
                DirectoryUsage current = visited[i];
                current.Bytes += current.DirectBytes;
                current.Files += current.DirectFiles;
                if (current.Parent != null)
                {
                    current.Parent.Bytes += current.Bytes;
                    current.Parent.Files += current.Files;
                    if (!current.IsComplete) current.Parent.IsComplete = false;
                }
            }
            if (progress != null) progress(rootPath);
            CheckCancelled(cancelled);
            return result;
        }

        public bool ContainsDirectory(string path)
        {
            DirectoryUsage ignored;
            return TryFindDirectory(path, out ignored);
        }

        public bool TryGetDirectory(string path, out long bytes, out long files, out bool complete)
        {
            DirectoryUsage directory;
            if (TryFindDirectory(path, out directory))
            {
                bytes = directory.Bytes;
                files = directory.Files;
                complete = directory.IsComplete;
                return true;
            }
            bytes = files = 0;
            complete = false;
            return false;
        }

        public List<KeyValuePair<string, long>> GetChildrenSummary(string path, long minBytes)
        {
            if (minBytes < 0) throw new ArgumentOutOfRangeException("minBytes");
            DirectoryUsage directory;
            if (!TryFindDirectory(path, out directory))
                return new List<KeyValuePair<string, long>>();
            return directory.Children.Where(d => d.Bytes >= minBytes && !d.IsReparsePoint)
                .OrderByDescending(d => d.Bytes)
                .ThenBy(d => d.Path, StringComparer.OrdinalIgnoreCase)
                .Select(d => new KeyValuePair<string, long>(d.Path, d.Bytes)).ToList();
        }

        public List<KeyValuePair<string, long>> GetLargestFiles(long minBytes, int top)
        {
            return GetLargestFiles(_rootPath, minBytes, top);
        }

        public List<KeyValuePair<string, long>> GetLargestFiles(string root, long minBytes, int top)
        {
            if (minBytes < LargeFileThreshold) throw new ArgumentOutOfRangeException("minBytes",
                "Large-file snapshots retain files of at least 500 MB.");
            if (top < 0) throw new ArgumentOutOfRangeException("top");
            string normalizedRoot = NormalizePath(root);
            return _largeFiles.Where(f => f.Value >= minBytes && IsWithin(f.Key, normalizedRoot))
                .OrderByDescending(f => f.Value)
                .ThenBy(f => f.Key, StringComparer.OrdinalIgnoreCase).Take(top).ToList();
        }

        // File metadata is read only when a directory is displayed. Directory totals
        // remain the scan snapshot; changed direct entries mark the view incomplete.
        public UsageView GetView(string path, Func<bool> cancelled)
        {
            CheckCancelled(cancelled);
            DirectoryUsage cached;
            if (!TryFindDirectory(path, out cached))
                throw new DirectoryNotFoundException("The directory is outside this scan snapshot: " + path);
            var view = new UsageView { Path = cached.Path, IsComplete = cached.IsComplete };
            if (cached.IsReparsePoint) return Incomplete(view);
            long directBytes = 0, directFiles = 0;
            var seenDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var directory = new DirectoryInfo(cached.Path);
                FileAttributes attributes = directory.Attributes;
                if ((attributes & FileAttributes.Directory) == 0 ||
                    (attributes & FileAttributes.ReparsePoint) != 0)
                    return Incomplete(view);
                if (directory.LastWriteTimeUtc != cached.LastWriteTimeUtc) view.IsComplete = false;

                foreach (FileSystemInfo item in directory.EnumerateFileSystemInfos())
                {
                    CheckCancelled(cancelled);
                    try
                    {
                        FileAttributes itemAttributes = item.Attributes;
                        if ((itemAttributes & FileAttributes.Directory) != 0)
                        {
                            if ((itemAttributes & FileAttributes.ReparsePoint) != 0) continue;
                            string childPath = NormalizePath(item.FullName);
                            seenDirectories.Add(childPath);
                            DirectoryUsage child;
                            if (_directories.TryGetValue(childPath, out child) && child.Parent == cached &&
                                !child.IsReparsePoint)
                            {
                                view.Entries.Add(new UsageEntry { Name = item.Name, Path = childPath,
                                    Bytes = child.Bytes, Files = child.Files, IsDirectory = true,
                                    IsComplete = child.IsComplete });
                                if (!child.IsComplete) view.IsComplete = false;
                            }
                            else
                            {
                                view.Entries.Add(new UsageEntry { Name = item.Name, Path = childPath,
                                    IsDirectory = true, IsComplete = false });
                                view.IsComplete = false;
                            }
                        }
                        else
                        {
                            long length = ((FileInfo)item).Length;
                            directBytes += length;
                            directFiles++;
                            view.Entries.Add(new UsageEntry { Name = item.Name, Path = item.FullName,
                                Bytes = length, Files = 1, IsDirectory = false, IsComplete = true });
                        }
                    }
                    catch (Exception ex)
                    {
                        if (!IsReadFailure(ex)) throw;
                        view.IsComplete = false;
                    }
                }
                directory.Refresh();
                if (!directory.Exists || directory.LastWriteTimeUtc != cached.LastWriteTimeUtc)
                    view.IsComplete = false;
            }
            catch (Exception ex)
            {
                if (!IsReadFailure(ex)) throw;
                view.IsComplete = false;
            }

            if (directBytes != cached.DirectBytes || directFiles != cached.DirectFiles ||
                cached.Children.Any(d => !d.IsReparsePoint && !seenDirectories.Contains(d.Path)))
                view.IsComplete = false;
            view.Entries = view.Entries.OrderByDescending(e => e.Bytes)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
            view.TotalBytes = view.Entries.Sum(e => e.Bytes);
            if (view.TotalBytes != cached.Bytes) view.IsComplete = false;
            CheckCancelled(cancelled);
            return view;
        }

        static UsageView Incomplete(UsageView view)
        {
            view.IsComplete = false;
            return view;
        }

        bool TryFindDirectory(string path, out DirectoryUsage directory)
        {
            directory = null;
            try { return _directories.TryGetValue(NormalizePath(path), out directory); }
            catch (Exception ex)
            {
                if (!IsReadFailure(ex)) throw;
                return false;
            }
        }

        static string NormalizePath(string path)
        {
            string full = System.IO.Path.GetFullPath(path);
            string root = System.IO.Path.GetPathRoot(full);
            return full.Length > root.Length ? full.TrimEnd(System.IO.Path.DirectorySeparatorChar,
                System.IO.Path.AltDirectorySeparatorChar) : full;
        }

        static bool IsWithin(string path, string root)
        {
            if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase)) return true;
            string prefix = root.EndsWith(System.IO.Path.DirectorySeparatorChar.ToString(),
                StringComparison.Ordinal) ? root : root + System.IO.Path.DirectorySeparatorChar;
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        static bool IsReadFailure(Exception error)
        {
            return error is IOException || error is UnauthorizedAccessException ||
                error is SecurityException || error is ArgumentException ||
                error is NotSupportedException;
        }

        static void CheckCancelled(Func<bool> cancelled)
        {
            if (cancelled != null && cancelled()) throw new OperationCanceledException();
        }
    }
}
