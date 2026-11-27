// Explicit, read-only-by-default recycle-bin boundary for selected file-system items.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;

namespace CScanUI
{
    static class RecycleBinAction
    {
        static readonly string[] ProtectedRoots =
        {
            @"C:\Windows", @"C:\Program Files", @"C:\Program Files (x86)",
            @"C:\ProgramData", @"C:\System Volume Information", @"C:\$Recycle.Bin"
        };

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ShellFileOperation
        {
            public IntPtr hwnd;
            public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)] public string pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHFileOperation(ref ShellFileOperation operation);
        internal static bool CanMove(string path, string currentDirectory, out string reason)
        {
            reason = string.Empty;
            if (string.IsNullOrWhiteSpace(path)) { reason = "缺少目标路径。"; return false; }
            try
            {
                if (path.Length < 3 || !char.IsLetter(path[0]) || path[1] != ':'
                    || (path[2] != '\\' && path[2] != '/') || path.IndexOf(':', 2) >= 0
                    || path.IndexOfAny(new char[] { '*', '?', '\0' }) >= 0)
                { reason = "只允许本地磁盘上的绝对路径。"; return false; }
                string full = NormalizeRoot(path);
                string root = NormalizeRoot(currentDirectory);
                if (root == null) { reason = "当前目录无效，无法安全判断所选项目。"; return false; }
                if (full == null || !string.Equals(Path.GetDirectoryName(full), root, StringComparison.OrdinalIgnoreCase))
                { reason = "只能删除当前目录中直接选中的项目，不能删除当前目录、磁盘根目录或外部路径。"; return false; }
                string drive = Path.GetPathRoot(full);
                if (new DriveInfo(drive).DriveType != DriveType.Fixed)
                { reason = "只允许操作本地固定磁盘上的项目。"; return false; }
                foreach (string name in new string[] { "$Recycle.Bin", "System Volume Information", "Recovery", "Boot", "Windows", "Program Files", "Program Files (x86)", "ProgramData", "MSOCache" })
                    if (IsSameOrWithin(full, Path.Combine(drive, name)))
                    { reason = "系统、安装或回收站目录不能从本工具删除。"; return false; }
                foreach (string protectedRoot in ProtectedRoots)
                    if (IsSameOrWithin(full, protectedRoot))
                    { reason = "为保护系统和软件安装文件，该路径及其子项目禁止从本工具移入回收站。"; return false; }
                foreach (string protectedRoot in new string[] {
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) })
                    if (!string.IsNullOrEmpty(protectedRoot) && IsSameOrWithin(full, protectedRoot))
                    { reason = "系统或软件安装目录不能从本工具删除。"; return false; }
                string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if ((!string.IsNullOrEmpty(profile) && IsSameOrWithin(profile, full))
                    || IsSameOrWithin(AppDomain.CurrentDomain.BaseDirectory, full)
                    || IsSameOrWithin(full, AppDomain.CurrentDomain.BaseDirectory))
                { reason = "不能删除用户配置根目录或正在运行的程序目录及其上级。"; return false; }
                for (string ancestor = full; ancestor != null; ancestor = Path.GetDirectoryName(ancestor))
                    if ((File.GetAttributes(ancestor) & FileAttributes.ReparsePoint) != 0)
                    { reason = "不允许操作链接对象或经过链接目录的路径。"; return false; }
                FileAttributes attributes = File.GetAttributes(full);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                { reason = "不允许操作符号链接、junction 或其它链接对象。"; return false; }
                string lower = full.ToLowerInvariant();
                if (lower.EndsWith("\\pagefile.sys", StringComparison.Ordinal)
                    || lower.EndsWith("\\swapfile.sys", StringComparison.Ordinal)
                    || lower.EndsWith("\\hiberfil.sys", StringComparison.Ordinal)
                    || lower.EndsWith("\\$mft", StringComparison.Ordinal)
                    || lower.EndsWith("\\$mftmirr", StringComparison.Ordinal)
                    || lower.EndsWith("\\$logfile", StringComparison.Ordinal)
                    || lower.EndsWith("\\$volume", StringComparison.Ordinal))
                { reason = "不能操作 Windows 虚拟内存、休眠或文件系统元数据文件。"; return false; }
                return true;
            }
            catch (Exception error)
            {
                reason = "无法可靠验证所选项目，未执行操作：" + error.Message;
                return false;
            }
        }

        internal static bool TryMove(string path, string currentDirectory, Func<bool> cancelled, out string error)
        {
            error = string.Empty;
            CheckCancelled(cancelled);
            string reason;
            if (!CanMove(path, currentDirectory, out reason)) { error = reason; return false; }
            if (ContainsReparsePoint(path, cancelled, out reason)) { error = reason; return false; }
            CheckCancelled(cancelled);
            string target = Path.GetFullPath(path);
            Exception workerError = null;
            bool aborted = false;
            int result = -1;
            using (var done = new ManualResetEventSlim(false))
            {
                Thread sta = new Thread(delegate()
                {
                    try
                    {
                        CheckCancelled(cancelled);
                        if (!CanMove(target, currentDirectory, out reason)) throw new IOException(reason);
                        var operation = new ShellFileOperation
                        {
                            wFunc = 3,
                            pFrom = target + '\0' + '\0',
                            // ALLOWUNDO | NOCONFIRMATION | WANTNUKEWARNING | NO_CONNECTED_ELEMENTS.
                            // Windows must ask before falling back to permanent deletion.
                            fFlags = 0x0040 | 0x0010 | 0x4000 | 0x2000,
                            lpszProgressTitle = "移入回收站"
                        };
                        result = SHFileOperation(ref operation);
                        aborted = operation.fAnyOperationsAborted;
                    }
                    catch (Exception failure) { workerError = failure; }
                    finally { done.Set(); }                });
                sta.Name = "CScan-RecycleBin";
                sta.IsBackground = true;
                try { sta.SetApartmentState(ApartmentState.STA); sta.Start(); }
                catch (Exception failure) { error = "无法启动系统回收站操作：" + failure.Message; return false; }
                while (!done.Wait(100))
                {
                    if (cancelled != null && cancelled())
                    {
                        // The native shell request cannot be interrupted safely. Wait for
                        // it to finish before allowing the caller to refresh or retry.
                        error = "已请求取消；正在等待系统完成当前回收站操作。";
                    }
                }
                sta.Join();
            }
            if (workerError != null) { error = "系统回收站操作失败：" + workerError.GetType().Name + " (0x" + Marshal.GetHRForException(workerError).ToString("X8") + ")"; return false; }
            if (result != 0 || aborted)
            {
                error = "操作已取消或未完全完成；请检查目标和回收站。";
                return false;
            }
            if (File.Exists(target) || Directory.Exists(target))
            { error = "系统回收站操作已返回，但原项目仍存在；为避免误报，请手动检查回收站和目标路径。"; return false; }
            return true;
        }

        static bool ContainsReparsePoint(string path, Func<bool> cancelled, out string reason)
        {
            reason = string.Empty;
            if (!Directory.Exists(path)) return false;
            var stack = new System.Collections.Generic.Stack<string>();
            stack.Push(path);
            while (stack.Count > 0)
            {
                CheckCancelled(cancelled);
                string directory = stack.Pop();
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                { reason = "所选文件夹包含链接对象，本次禁止操作。"; return true; }
                foreach (string child in Directory.EnumerateFileSystemEntries(directory))
                {
                    CheckCancelled(cancelled);
                    FileAttributes attributes = File.GetAttributes(child);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    { reason = "所选文件夹内部包含链接对象；为防止将目标目录一起移动，本次禁止操作。"; return true; }
                    if ((attributes & FileAttributes.Directory) != 0) stack.Push(child);
                }
            }
            return false;
        }

        static string NormalizeRoot(string path)
        {
            try
            {
                string full = Path.GetFullPath(path);
                string driveRoot = Path.GetPathRoot(full);
                return full.Length > driveRoot.Length
                    ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : full;
            }
            catch { return null; }
        }

        static bool IsSameOrWithin(string path, string root)
        {
            string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                fullRoot, StringComparison.OrdinalIgnoreCase)) return true;
            return path.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        static void CheckCancelled(Func<bool> cancelled)
        {
            if (cancelled != null && cancelled()) throw new OperationCanceledException();
        }
    }
}
