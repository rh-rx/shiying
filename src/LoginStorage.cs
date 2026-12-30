using System;
using System.Collections.Generic;
using System.IO;
using System.Security;

namespace ClipSave
{
    // Only the dedicated browser owns login state. The app manages a dedicated
    // directory and a lease, never reads or exports browser session data.
    internal sealed class LoginStorage : IDisposable
    {
        readonly FileStream lease;
        internal string Folder { get; private set; }
        internal string BrowserPath { get; private set; }

        LoginStorage(string folder, string browser, FileStream hold)
        {
            Folder = folder;
            BrowserPath = browser;
            lease = hold;
        }

        public void Dispose() { lease.Dispose(); }

        static Store Current()
        {
            return new Store(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        }

        internal static LoginStorage Acquire(IEnumerable<string> browsers) { return Current().Acquire(browsers); }
        internal static LoginStorage OpenExisting(IEnumerable<string> browsers) { return Current().Acquire(browsers, true); }
        internal static bool Clear() { return Current().Clear(); }

        // A separate instance lets tests use an empty sandbox instead of the
        // current user's AppData. All leaf names are fixed, including on clear.
        internal sealed class Store
        {
            const string Marker = ".shiying-profile-v1";
            const string Busy = "拾映的专用浏览器正在使用中，请先关闭其他作品选择窗口再试。";
            const string Unsafe = "无法确认登录目录属于拾映。请检查目录权限和链接后重试。";
            const string Unavailable = "无法访问本机的拾映登录目录，请检查权限和可用空间。";
            static readonly string[] Names = { "Chrome", "Edge" };
            readonly string local, app, root;

            internal Store(string localAppData)
            {
                if (String.IsNullOrWhiteSpace(localAppData) || !Path.IsPathRooted(localAppData) ||
                    localAppData.StartsWith(@"\\", StringComparison.Ordinal) || localAppData.Contains("\""))
                    throw new UserError(Unsafe);
                local = Path.GetFullPath(localAppData);
                app = Path.Combine(local, "Shiying");
                root = Path.Combine(app, "DouyinBrowser");
            }

            // Check attributes directly so that broken junctions and access
            // failures cannot be mistaken for nonexistent paths.
            static bool Present(string path, bool directory)
            {
                FileAttributes a;
                try { a = File.GetAttributes(path); }
                catch (FileNotFoundException) { return false; }
                catch (DirectoryNotFoundException) { return false; }
                if ((a & FileAttributes.ReparsePoint) != 0 ||
                    ((a & FileAttributes.Directory) != 0) != directory) throw new UserError(Unsafe);
                return true;
            }

            static void Ensure(string path)
            {
                if (!Present(path, true)) Directory.CreateDirectory(path);
                if (!Present(path, true)) throw new UserError(Unsafe);
            }

            FileStream Lock()
            {
                if (!Present(local, true)) throw new UserError(Unavailable);
                Ensure(app);
                string path = Path.Combine(app, ".douyin-browser.lock");
                Present(path, false);
                try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException ex)
                {
                    int code = ex.HResult & 65535;
                    if (code == 32 || code == 33) throw new UserError(Busy);
                    throw;
                }
            }

            static string Name(string path)
            {
                if (String.IsNullOrEmpty(path) || !Path.IsPathRooted(path)) return null;
                string exe = Path.GetFileName(path);
                if (String.Equals(exe, "chrome.exe", StringComparison.OrdinalIgnoreCase)) return Names[0];
                if (String.Equals(exe, "msedge.exe", StringComparison.OrdinalIgnoreCase)) return Names[1];
                return null;
            }

            static void Owned(string path)
            {
                string mark = Path.Combine(path, Marker);
                string expected = "Shiying/DouyinBrowser/" + Path.GetFileName(path);
                if (!Present(path, true) || !Present(mark, false) ||
                    new FileInfo(mark).Length != expected.Length || File.ReadAllText(mark) != expected)
                    throw new UserError(Unsafe);
            }

            internal LoginStorage Acquire(IEnumerable<string> browsers, bool existingOnly = false)
            {
                FileStream hold = null;
                try
                {
                    if (existingOnly && (!Present(app, true) || !Present(root, true))) return null;
                    hold = Lock();
                    if (existingOnly && !Present(root, true)) return null;
                    Ensure(root);
                    string choice = null;
                    foreach (string path in browsers)
                    {
                        string key = Name(path);
                        if (key == null) continue;
                        if (choice == null) choice = path;
                        if (Present(Path.Combine(root, key), true)) { choice = path; break; }
                    }
                    if (choice == null) throw new UserError("请先安装 Chrome 或 Edge。");
                    string name = Name(choice);
                    string folder = Path.Combine(root, name);
                    if (!Present(folder, true))
                    {
                        if (existingOnly) return null;
                        Ensure(folder);
                        using (var f = new FileStream(Path.Combine(folder, Marker), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        using (var writer = new StreamWriter(f)) writer.Write("Shiying/DouyinBrowser/" + name);
                    }
                    Owned(folder);
                    var result = new LoginStorage(folder, choice, hold);
                    hold = null;
                    return result;
                }
                catch (IOException) { throw new UserError(Unavailable); }
                catch (UnauthorizedAccessException) { throw new UserError(Unavailable); }
                catch (SecurityException) { throw new UserError(Unavailable); }
                finally { if (hold != null) hold.Dispose(); }
            }

            // Validate every candidate before removing anything. Never follow
            // links, never remove the parent, and keep the ownership marker
            // until the last step so an interrupted cleanup can be retried.
            static void CheckTree(string dir, string prefix)
            {
                foreach (string entry in Directory.EnumerateFileSystemEntries(dir))
                {
                    if (!Path.GetFullPath(entry).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        throw new UserError(Unsafe);
                    var a = File.GetAttributes(entry);
                    if ((a & FileAttributes.ReparsePoint) != 0) throw new UserError(Unsafe);
                    if ((a & FileAttributes.Directory) != 0) CheckTree(entry, prefix);
                }
            }

            internal bool Clear()
            {
                try
                {
                    using (Lock())
                    {
                        if (!Present(root, true)) return false;
                        var targets = new List<string>();
                        foreach (string name in Names)
                        {
                            string folder = Path.Combine(root, name);
                            if (!Present(folder, true)) continue;
                            Owned(folder);
                            CheckTree(folder, folder + Path.DirectorySeparatorChar);
                            targets.Add(folder);
                        }
                        foreach (string folder in targets)
                        {
                            if (!Present(app, true) || !Present(root, true)) throw new UserError(Unsafe);
                            Owned(folder);
                            string mark = Path.Combine(folder, Marker);
                            foreach (string entry in Directory.GetFileSystemEntries(folder))
                            {
                                if (String.Equals(entry, mark, StringComparison.OrdinalIgnoreCase)) continue;
                                if (!Path.GetFullPath(entry).StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                                    throw new UserError(Unsafe);
                                var a = File.GetAttributes(entry);
                                if ((a & FileAttributes.ReparsePoint) != 0) throw new UserError(Unsafe);
                                if ((a & FileAttributes.Directory) != 0) Directory.Delete(entry, true);
                                else File.Delete(entry);
                            }
                            File.Delete(mark);
                            Directory.Delete(folder);
                        }
                        return targets.Count != 0;
                    }
                }
                catch (IOException) { throw new UserError("登录资料未完全清除，请关闭拾映的独立浏览器窗口后重试。"); }
                catch (UnauthorizedAccessException) { throw new UserError(Unavailable); }
                catch (SecurityException) { throw new UserError(Unavailable); }
            }
        }
    }
}
