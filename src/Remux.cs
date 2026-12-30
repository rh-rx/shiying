using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace ClipSave
{
    internal sealed class RemuxError : Exception
    {
        public RemuxError(string message) : base(message) { }
    }

    internal static class Remux
    {
        // Only absolute locations under normal application install directories.
        // Never execute anything from the current working directory or the save directory.
        internal static string FindTool()
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] bases = {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Path.Combine(profile, "AppData", "Local")
            };
            Version newest = null;
            string candidate = null;
            foreach (string dir in bases)
            {
                if (String.IsNullOrEmpty(dir) || !Path.IsPathRooted(dir)) continue;
                string ff = Path.Combine(dir, "ffmpeg", "bin", "ffmpeg.exe");
                if (File.Exists(ff)) return ff;
                string root = Path.Combine(dir, "JianyingPro", "Apps");
                if (!Directory.Exists(root)) continue;
                try
                {
                    foreach (string folder in Directory.EnumerateDirectories(root))
                    {
                        Version v;
                        if (!Version.TryParse(Path.GetFileName(folder), out v)) continue;
                        string path = Path.Combine(folder, "ffmpeg.exe");
                        if (File.Exists(path) && (newest == null || v > newest))
                        { newest = v; candidate = path; }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return candidate;
        }

        static string QuotedPath(string file)
        {
            string full = Path.GetFullPath(file);
            if (full.Contains("\"")) throw new ArgumentException("无效的文件路径。");
            return "\"" + full + "\"";
        }

        public static void CopyTracks(string source, string destination, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string ff = FindTool();
            if (ff == null) throw new RemuxError("原片为 MOV，本机未找到可用于无损转封装的 FFmpeg。");
            var info = new ProcessStartInfo {
                FileName = ff,
                WorkingDirectory = Path.GetDirectoryName(ff),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                Arguments = "-hide_banner -v error -nostdin -n -protocol_whitelist file -f mov -i " + QuotedPath(source)
                    + " -map 0:V:0 -map 0:a? -c copy -movflags +faststart -f mp4 " + QuotedPath(destination)
            };
            try
            {
                using (var process = new Process { StartInfo = info })
                {
                    if (!process.Start()) throw new RemuxError("无法启动本地转封装工具。");
                    try
                    {
                        process.ErrorDataReceived += delegate { }; // Drain diagnostic output; never retain media paths.
                        process.BeginErrorReadLine();
                        var clock = Stopwatch.StartNew();
                        while (!process.WaitForExit(100))
                        {
                            token.ThrowIfCancellationRequested();
                            if (clock.Elapsed.TotalMinutes > 10) throw new RemuxError("转封装超时，请检查磁盘空间。");
                        }
                        process.WaitForExit();
                        token.ThrowIfCancellationRequested();
                        if (process.ExitCode != 0 || !File.Exists(destination))
                            throw new RemuxError("无法把这条 MOV 原片无损封装成 MP4，请检查音视频格式和磁盘空间。");
                    }
                    finally
                    {
                        try
                        {
                            if (!process.HasExited) { process.Kill(); process.WaitForExit(5000); }
                        }
                        catch (InvalidOperationException) { }
                    }
                }
            }
            catch (Win32Exception) { throw new RemuxError("无法运行本地转封装工具，请检查 FFmpeg。"); }
            try
            {
                Mp4.Validate(destination);
                string before = Mp4.Resolution(source);
                if (before.Length > 0 && before != Mp4.Resolution(destination))
                    throw new RemuxError("转封装前后的尺寸或旋转方向不一致，已停止保存。");
            }
            catch (InvalidDataException) { throw new RemuxError("转封装后的 MP4 校验失败，已停止保存。"); }
        }
    }
}
