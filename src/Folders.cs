using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ClipSave
{
    internal static class Folders
    {
        static readonly string Settings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Shiying", "folder.txt");

        [DllImport("shell32.dll")]
        static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

        public static string Initial()
        {
            try
            {
                if (File.Exists(Settings))
                {
                    string path = File.ReadAllText(Settings).Trim();
                    if (Path.IsPathRooted(path) && Directory.Exists(path)) return path;
                }
            }
            catch (Exception) { }
            Guid id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            IntPtr raw;
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out raw) == 0)
            {
                try { return Marshal.PtrToStringUni(raw); }
                finally { Marshal.FreeCoTaskMem(raw); }
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        public static void Remember(string path)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Settings));
                File.WriteAllText(Settings, path);
            }
            catch (Exception) { } // Saving is still possible with a read-only profile.
        }

        // Use the native Windows folder picker and its editable address bar.
        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        class FileOpenDialog { }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler();
            void GetParent();
            void GetDisplayName(uint type, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        }

        [ComImport, Guid("D57C7288-D4AD-4768-BE02-9D969532D960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileOpenDialog
        {
            [PreserveSig] int Show(IntPtr hwnd);
            void SetFileTypes(); void SetFileTypeIndex(); void GetFileTypeIndex(); void Advise(); void Unadvise();
            void SetOptions(uint options); void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item); void SetFolder(IShellItem item);
            void GetFolder(); void GetCurrentSelection(); void SetFileName(); void GetFileName();
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel(); void GetResult(out IShellItem item);
        }

        [DllImport("shell32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid guid, out IShellItem item);

        public static string Browse(Window owner, string path)
        {
            var dialog = (IFileOpenDialog)new FileOpenDialog();
            IShellItem current = null, result = null;
            try
            {
                uint options;
                dialog.GetOptions(out options);
                dialog.SetOptions(options | 0x20 | 0x40 | 0x800 | 0x02000000); // folders, file system, path must exist, no recent entry
                dialog.SetTitle("选择作品保存位置");
                dialog.SetOkButtonLabel("选择此文件夹");
                Guid type = typeof(IShellItem).GUID;
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref type, out current) == 0)
                    dialog.SetFolder(current);
                int hr = dialog.Show(new WindowInteropHelper(owner).Handle);
                if (hr == unchecked((int)0x800704C7)) return null;
                Marshal.ThrowExceptionForHR(hr);
                dialog.GetResult(out result);
                string name;
                result.GetDisplayName(0x80058000, out name);
                return name;
            }
            finally
            {
                if (result != null) Marshal.ReleaseComObject(result);
                if (current != null) Marshal.ReleaseComObject(current);
                Marshal.ReleaseComObject(dialog);
            }
        }
    }
}
