using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ClipSave
{
    // Only keep what the quality view displays. A completed job can then
    // release its transport, cookies and temporary media addresses.
    internal sealed class GalleryReport
    {
        internal int Position;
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

    internal sealed class BatchIssue
    {
        public ProfilePost Post;
        public int Position;
        public bool Partial;
        public string Reason;
    }

    internal sealed class BatchResult
    {
        public int Total, Saved, Partial, Failed;
        public bool Cancelled;
        public string LastPath;
        public List<string> Notes = new List<string>();
        public List<GalleryReport> Reports = new List<GalleryReport>();
        public List<BatchIssue> Issues = new List<BatchIssue>();
        public List<ProfilePost> Unfinished = new List<ProfilePost>();
    }

    internal static class Batch
    {
        const int MaxNotes = 20;
        static readonly Regex ValidId = new Regex(@"\A[0-9]{15,21}\z");
        static readonly Regex External = new Regex(
            @"(?:[a-z]{1,12}[:：][/／\\]|\\\\|(?:[a-z0-9_-]+\.)+[a-z]{2,}(?=[/:?#]|\b)|" +
            @"(?:[?&]|\b)(?:sig(?:nature)?|token|cookie|authorization|x-expires|x-signature)\s*[:=]).*",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(300));

        // Keep diagnostics local and brief. System errors may contain paths,
        // signed media URLs or other request details.
        static string Failure(Exception ex)
        {
            if (ex is UserError || ex is RemuxError)
            {
                string message = ex.Message;
                if (message.Length <= 100 && !Regex.IsMatch(message, @"[\\/=&?@\r\n]") && !External.IsMatch(message))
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
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var queue = new List<BatchIssue>();
            foreach (var post in posts)
                if (post != null && seen.Add(post.Id))
                    queue.Add(new BatchIssue { Post=post, Position=queue.Count+1 });
            return Process(queue, null, directory, create, begin, token);
        }

        // Always resolve the selection against the outstanding items. A stale
        // selection cannot re-download a completed file or enqueue a new URL.
        internal static BatchResult Retry(BatchResult previous, IList<ProfilePost> selected, string directory,
            Func<Downloader> create, Action<int, int, ProfilePost> begin, CancellationToken token)
        {
            var requested = new HashSet<string>(StringComparer.Ordinal);
            foreach (var post in selected)
                if (post != null) requested.Add(post.Id);
            var queue = previous.Issues.FindAll(issue => requested.Remove(issue.Post.Id));
            return Process(queue, previous, directory, create, begin, token);
        }

        // Retain the original post type and ID for the next attempt, but
        // discard temporary CDN thumbnail addresses and external links.
        static ProfilePost Snapshot(ProfilePost post)
        {
            return new ProfilePost { Id=post.Id, Kind=post.Kind, Confirmed=post.Confirmed,
                Title=SafeLine(post.Title), Duration=post.Duration, HasImages=post.HasImages, Cover="" };
        }

        static string SafeLine(string value)
        {
            string line = WebUtility.HtmlDecode(value ?? "");
            if (line.Length > 512)
                line = line.Substring(0, Char.IsHighSurrogate(line[511]) ? 511 : 512) + "…";
            line = Regex.Replace(line, @"[\s\p{Cc}\u202a-\u202e\u2066-\u2069]+", " ").Trim();
            try { return External.Replace(line, "…"); }
            catch (RegexMatchTimeoutException) { return ""; }
        }

        static string ExportLine(string value)
        {
            string line = SafeLine(value);
            // Plain ampersands are readable in a text editor. Escape only
            // remaining HTML entities that the importer would decode again.
            return WebUtility.HtmlDecode(line) == line ? line : line.Replace("&", "&amp;");
        }

        static string Label(BatchIssue issue)
        {
            var id = issue.Post.Id;
            return "第 " + issue.Position + " 条" + (ValidId.IsMatch(id ?? "") ? "（" + id + "）" : "");
        }

        static BatchResult Process(List<BatchIssue> queue, BatchResult previous, string directory,
            Func<Downloader> create, Action<int, int, ProfilePost> begin, CancellationToken token)
        {
            var result = new BatchResult { Total=queue.Count };
            var issues = new SortedDictionary<int,BatchIssue>();
            var reports = new SortedDictionary<int,GalleryReport>();
            if (previous != null)
            {
                result.Total = previous.Total;
                result.Saved = previous.Saved;
                result.LastPath = previous.LastPath;
                result.Unfinished.AddRange(previous.Unfinished);
                foreach (var item in previous.Issues) issues[item.Position] = item;
                foreach (var report in previous.Reports) reports[report.Position] = report;
            }

            int i = 0;
            for (; i < queue.Count; ++i)
            {
                var item = queue[i];
                var post = item.Post;
                bool partial = item.Partial;
                string note;
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (begin != null) begin(i + 1, queue.Count, post);
                    token.ThrowIfCancellationRequested();
                    if (!ValidId.IsMatch(post.Id ?? ""))
                        throw new UserError("作品编号无效。");
                    var downloader = create();
                    result.LastPath = downloader.Save(post.Link, directory);
                    if (!partial) ++result.Saved;
                    reports.Remove(item.Position);
                    if (!String.IsNullOrEmpty(downloader.QualityReport))
                        reports[item.Position] = new GalleryReport(Label(item), downloader) { Position=item.Position };
                    issues.Remove(item.Position);
                    if (downloader.MissingCount == 0 && !downloader.MotionUnverified) continue;
                    partial = true;
                    note = downloader.MissingCount > 0
                        ? downloader.MissingCount + " 项未保存，详见 ZIP 内清单。" : "";
                    if (downloader.MotionUnverified) note += "未能核实全部实况信息。";
                }
                catch (OperationCanceledException) { result.Cancelled = true; break; }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested) { result.Cancelled = true; break; }
                    note = (partial ? "原文件已部分保存，本次重试失败。" : "") + Failure(ex);
                }
                issues[item.Position] = new BatchIssue { Post=Snapshot(post), Position=item.Position,
                    Reason=note, Partial=partial };
            }
            result.Cancelled |= token.IsCancellationRequested;
            // A cancelled retry leaves every unprocessed issue unchanged.
            if (previous == null)
                for (; i < queue.Count; ++i) result.Unfinished.Add(Snapshot(queue[i].Post));
            result.Reports.AddRange(reports.Values);
            foreach (var issue in issues.Values)
            {
                result.Issues.Add(issue);
                if (issue.Partial) ++result.Partial; else ++result.Failed;
                if (result.Notes.Count < MaxNotes) result.Notes.Add(Label(issue) + "　" + issue.Reason);
            }
            int omitted = result.Failed + result.Partial - result.Notes.Count;
            if (omitted > 0) result.Notes.Add("另有 " + omitted + " 条提示未显示。");
            return result;
        }

        // Reasons are comments understood by PostList.Parse. One record
        // per canonical link keeps the title available after re-import.
        internal static List<string> Export(IList<BatchIssue> issues, string filePath)
        {
            const string header = "# 拾映作品清单\r\n";
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var parts = new List<string>();
            var text = new StringBuilder(header);
            foreach (var issue in issues)
            {
                if (issue == null || issue.Post == null || !seen.Add(issue.Post.Id)) continue;
                if (!ValidId.IsMatch(issue.Post.Id ?? ""))
                    throw new UserError("清单中有无效作品编号，请取消勾选后再导出。");
                string title = ExportLine(issue.Post.Title);
                string reason = ExportLine(issue.Reason);
                string line = "# 第 " + issue.Position + " 条　" + (issue.Partial ? "部分保存" : "失败") +
                    "　" + reason + "\r\n" + issue.Post.Link + " " + title + "\r\n";
                if (text.Length + line.Length > 32767)
                {
                    parts.Add(text.ToString());
                    text = new StringBuilder(header);
                }
                text.Append(line);
            }
            if (text.Length > header.Length) parts.Add(text.ToString());
            var paths = new List<string>();
            if (parts.Count == 0) return paths;
            if (!filePath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) filePath += ".txt";
            var stem = Path.GetFullPath(filePath);
            stem = stem.Substring(0, stem.Length - 4);
            foreach (var part in parts)
            {
                string number = parts.Count == 1 ? "" : "-" + (paths.Count+1).ToString("D3");
                paths.Add(WriteNew(stem + number, part));
            }
            return paths;
        }

        static string WriteNew(string stem, string content)
        {
            for (int n = 1; n <= 9999; ++n)
            {
                string path = stem + (n == 1 ? "" : " (" + n + ")") + ".txt";
                FileStream output;
                try { output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
                catch (IOException)
                {
                    if (File.Exists(path) || Directory.Exists(path)) continue;
                    throw;
                }
                try
                {
                    using (output)
                    using (var writer = new StreamWriter(output, new UTF8Encoding(true)))
                        writer.Write(content);
                    return path;
                }
                catch
                {
                    try { File.Delete(path); } catch (IOException) {} catch (UnauthorizedAccessException) {}
                    throw;
                }
            }
            throw new UserError("同名清单过多，请换一个文件名。");
        }
    }
}
