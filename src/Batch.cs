using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;

namespace ClipSave
{
    // Only keep what the quality view displays. A completed job can then
    // release its transport, cookies and temporary media addresses.
    internal sealed class GalleryReport
    {
        public string Label { get; private set; }
        public string Summary { get; private set; }
        public string Body { get; private set; }

        public GalleryReport(string label, Downloader downloader)
        {
            Label = label;
            Summary = downloader.QualitySummary;
            Body = downloader.QualityReport;
        }
    }

    internal sealed class BatchResult
    {
        public int Saved, Partial, Failed;
        public bool Cancelled;
        public string LastPath;
        public List<string> Notes = new List<string>();
        public List<GalleryReport> Reports = new List<GalleryReport>();
    }

    internal static class Batch
    {
        const int MaxNotes = 20;

        // Keep diagnostics local and brief. System errors may contain paths,
        // signed media URLs or other request details.
        static string Failure(Exception ex)
        {
            if (ex is UserError || ex is RemuxError)
            {
                string message = ex.Message;
                if (message.Length <= 100 && !Regex.IsMatch(message, @"[\\/=&?@\r\n]"))
                    return message;
            }
            if (ex is WebException) return "网络连接失败，请稍后重试。";
            if (ex is UnauthorizedAccessException) return "没有写入权限，请更换保存位置。";
            if (ex is PathTooLongException) return "路径太长，请更换保存位置。";
            if (ex is InvalidDataException) return "媒体文件不完整或格式无效。";
            if (ex is IOException) return "读写中断，请检查磁盘空间和保存位置。";
            return "保存失败，请稍后重试。";
        }

        internal static BatchResult Run(IList<ProfilePost> posts, string directory, Func<Downloader> create,
            Action<int, int, ProfilePost> begin, CancellationToken token)
        {
            var result = new BatchResult();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var queue = new List<ProfilePost>();
            foreach (var post in posts)
                if (post != null && seen.Add(post.Id)) queue.Add(post);

            for (int i = 0; i < queue.Count; ++i)
            {
                var post = queue[i];
                string label = "第 " + (i + 1) + " 条";
                string note;
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (begin != null) begin(i + 1, queue.Count, post);
                    token.ThrowIfCancellationRequested();
                    if (!Regex.IsMatch(post.Id ?? "", @"\A[0-9]{15,21}\z"))
                        throw new UserError("作品编号无效。");
                    label += "（" + post.Id + "）";
                    var downloader = create();
                    result.LastPath = downloader.Save(post.Link, directory);
                    ++result.Saved;
                    if (!String.IsNullOrEmpty(downloader.QualityReport))
                        result.Reports.Add(new GalleryReport(label, downloader));
                    if (downloader.MissingCount == 0 && !downloader.MotionUnverified) continue;
                    ++result.Partial;
                    note = downloader.MissingCount > 0
                        ? downloader.MissingCount + " 项未保存，详见 ZIP 内清单。" : "";
                    if (downloader.MotionUnverified) note += "未能核实全部实况信息。";
                }
                catch (OperationCanceledException) { result.Cancelled = true; break; }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested) { result.Cancelled = true; break; }
                    ++result.Failed;
                    note = Failure(ex);
                }
                if (result.Notes.Count < MaxNotes) result.Notes.Add(label + "　" + note);
            }
            result.Cancelled |= token.IsCancellationRequested;
            int omitted = result.Failed + result.Partial - result.Notes.Count;
            if (omitted > 0) result.Notes.Add("另有 " + omitted + " 条提示未显示。");
            return result;
        }
    }
}
