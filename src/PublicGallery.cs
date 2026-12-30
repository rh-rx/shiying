using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ClipSave
{
    // Only the real transport renders the public post. Tests can supply the same
    // page data locally without launching a browser or making any network calls.
    internal interface IPublicGallery
    {
        VideoInfo ReadGallery(string id, CancellationToken token);
    }

    internal static class PublicGallery
    {
        // A job is private to this run. Closing it stops only new processes in
        // this temporary browser session, including child renderers on cancel.
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode)]
        static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll")]
        static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")]
        static extern bool SetInformationJobObject(IntPtr job, int kind, ref JobLimits limits, int size);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        [StructLayout(LayoutKind.Sequential)]
        struct JobLimits
        {
            public long ProcessTime, JobTime;
            public uint Flags;
            public UIntPtr MinSet, MaxSet;
            public uint ProcessCount;
            public UIntPtr Affinity;
            public uint Priority, Scheduling;
            public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
            public UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob;
        }

        internal static IntPtr Track(Process browser)
        {
            IntPtr job = CreateJobObject(IntPtr.Zero, null);
            if (job == IntPtr.Zero) return job;
            var limits = new JobLimits { Flags = 0x2000 }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            try
            {
                if (SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(limits)) &&
                    AssignProcessToJobObject(job, browser.Handle)) return job;
            }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            CloseHandle(job);
            return IntPtr.Zero;
        }

        internal static void Observe(Task t)
        {
            t.ContinueWith(failed => { var ignored = failed.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        internal static void Release(IntPtr job) { if (job != IntPtr.Zero) CloseHandle(job); }

        internal static IEnumerable<string> Browsers()
        {
            var roots = new[] {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            };
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var relative in new[] { @"Google\Chrome\Application\chrome.exe", @"Microsoft\Edge\Application\msedge.exe" })
            foreach (string root in roots)
            {
                if (String.IsNullOrEmpty(root) || !Path.IsPathRooted(root)) continue;
                string path = Path.Combine(root, relative);
                if (visited.Add(path) && File.Exists(path)) yield return path;
            }
        }

        internal static VideoInfo Read(string id, CancellationToken token)
        {
            if (String.IsNullOrEmpty(id) || !Regex.IsMatch(id, @"\A[0-9]{15,21}\z")) return null;
            foreach (var browser in Browsers())
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    bool timedOut;
                    var info = Render(browser, id, token, out timedOut);
                    // A slow page can time out before Chrome writes any HTML.
                    // Retry once on timeout only, never on an access restriction.
                    if (timedOut && Path.GetFileName(browser).Equals("chrome.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        if (token.WaitHandle.WaitOne(500)) token.ThrowIfCancellationRequested();
                        info = Render(browser, id, token, out timedOut);
                    }
                    if (info != null && (info.Unavailable || (info.IsGallery && info.Photos.Count > 0))) return info;
                }
                catch (Win32Exception) { }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (InvalidOperationException) { }
                catch (System.Security.SecurityException) { }
            }
            token.ThrowIfCancellationRequested();
            return null;
        }

        static async Task<string> ReadDocument(StreamReader reader)
        {
            const int limit = 8 * 1024 * 1024;
            char[] buffer = new char[32768];
            var text = new StringBuilder();
            int n;
            while ((n = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
            {
                if (text.Length + n > limit) return null;
                text.Append(buffer, 0, n);
            }
            return text.ToString();
        }

        // The public desktop page loads its per-picture video list during normal
        // rendering. Use an empty profile and read the rendered document only.
        // Never attach to an existing browser, accept arguments from the link,
        // sign requests, or collect cookies or account information.
        static VideoInfo Render(string browser, string id, CancellationToken token, out bool timedOut)
        {
            timedOut = false;
            if (String.IsNullOrEmpty(id) || !Regex.IsMatch(id, @"\A[0-9]{15,21}\z")) return null;
            token.ThrowIfCancellationRequested();
            string root = Path.GetFullPath(Path.GetTempPath());
            string name = "sy-page-" + Guid.NewGuid().ToString("N");
            string profile = Path.Combine(root, name);
            if (Directory.Exists(profile) || profile.Contains("\"")) return null;
            Directory.CreateDirectory(profile);
            try
            {
                var settings = new ProcessStartInfo {
                    FileName = browser, WorkingDirectory = Path.GetDirectoryName(browser),
                    UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                    RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8,
                    RedirectStandardError = true,
                    Arguments = "--headless --no-first-run --no-default-browser-check --disable-sync --disable-background-networking " +
                        "--disable-extensions --disable-notifications --mute-audio --autoplay-policy=user-gesture-required " +
                        "--blink-settings=imagesEnabled=false " +
                        "\"--host-resolver-rules=MAP *music*.douyinstatic.com ~NOTFOUND, MAP *cdn-tos.douyinstatic.com ~NOTFOUND, MAP *.douyinvod.com ~NOTFOUND, MAP *.douyinpic.com ~NOTFOUND\" " +
                        "\"--user-data-dir=" + profile + "\" --virtual-time-budget=8000 --dump-dom https://www.douyin.com/note/" + id
                };
                using (var process = new Process { StartInfo = settings })
                {
                    if (!process.Start()) return null;
                    IntPtr job = Track(process);
                    try
                    {
                        Observe(process.StandardError.BaseStream.CopyToAsync(Stream.Null));
                        var timer = Stopwatch.StartNew();
                        var document = ReadDocument(process.StandardOutput);
                        Observe(document);
                        while (!document.IsCompleted)
                        {
                            if (token.WaitHandle.WaitOne(80)) token.ThrowIfCancellationRequested();
                            if (timer.Elapsed.TotalSeconds > 32) { timedOut = true; return null; }
                        }
                        string html = document.GetAwaiter().GetResult();
                        token.ThrowIfCancellationRequested();
                        if (String.IsNullOrWhiteSpace(html)) return null;
                        if (!process.WaitForExit(3000) || process.ExitCode != 0) return null;
                        token.ThrowIfCancellationRequested();
                        return PageParser.Parse(html, id);
                    }
                    finally
                    {
                        if (job != IntPtr.Zero) CloseHandle(job);
                        try { if (!process.WaitForExit(350)) { process.Kill(); process.WaitForExit(2000); } }
                        catch (InvalidOperationException) { }
                        catch (Win32Exception) { }
                    }
                }
            }
            finally
            {
                // Remove only this invocation's randomly named temporary profile.
                if (Path.GetFullPath(profile) == Path.Combine(root, name) && Path.GetFileName(profile) == name)
                {
                    for (int retry = 0; retry < 6; ++retry)
                    {
                        try
                        {
                            if (!Directory.Exists(profile) ||
                                (File.GetAttributes(profile) & FileAttributes.ReparsePoint) != 0) break;
                            Directory.Delete(profile, true);
                            break;
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                        Thread.Sleep(120);
                    }
                }
            }
        }
    }
}
