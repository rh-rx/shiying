using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ClipSave
{
    internal sealed class Transfer
    {
        public string Message;
        public long Bytes, Total;
        public string Title;
        public string Counter;
    }

    internal sealed partial class Downloader
    {
        readonly ITransport network;
        readonly Action<Transfer> progress;
        readonly CancellationToken token;
        string caption = "";
        internal string SavedSize { get; private set; }
        internal bool Remuxed { get; private set; }
        internal bool UsedAlternate { get; private set; }
        internal bool PreserveSource { get; set; }
        internal Func<string, bool> ConfirmAlternate { get; set; }
        const int PageLimit = 8 * 1024 * 1024;

        public Downloader(ITransport network, Action<Transfer> progress, CancellationToken token)
        {
            this.network = network;
            this.progress = progress;
            this.token = token;
            PreserveSource = true;
        }

        void Update(string msg, long bytes = 0, long total = -1)
        {
            token.ThrowIfCancellationRequested();
            if (progress != null) progress(new Transfer { Message = msg, Bytes = bytes, Total = total, Title = caption });
        }

        static Uri Next(Uri current, Reply reply, bool media)
        {
            Uri target;
            if (String.IsNullOrEmpty(reply.Location) || !Uri.TryCreate(current, reply.Location, out target))
                throw new UserError("跳转地址无效，请重新复制链接。");
            return Links.Safe(target, media);
        }

        static void Status(int status, bool media)
        {
            if (status == 200 || (media && status == 206)) return;
            if (status == 404 || status == 410) throw new UserError("作品或链接已失效，请确认作品仍可公开访问。");
            if (status == 401 || status == 403) throw new UserError("平台拒绝了访问，请确认作品可公开播放且无需登录。");
            if (status == 429) throw new UserError("访问过于频繁，请稍后再试。");
            throw new UserError("抖音暂时没有返回有效内容（HTTP " + status + "），请稍后重试。");
        }

        string ReadPage(Reply reply)
        {
            Status(reply.Status, false);
            var buf = new byte[16384];
            using (var ms = new MemoryStream())
            {
                int n;
                while ((n = reply.Body.Read(buf, 0, buf.Length)) != 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (ms.Length + n > PageLimit) throw new UserError("分享页内容过大，请更换链接。");
                    ms.Write(buf, 0, n);
                }
                return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            }
        }

        internal Uri ResolveTarget(Uri uri)
        {
            for (int i = 0; i < 6; i++)
            {
                token.ThrowIfCancellationRequested();
                if (Links.Id(uri).Length != 0 || Links.ProfileId(uri).Length != 0) return uri;
                using (var reply = network.Send(uri, false, token))
                {
                    if (reply.Redirect) { uri = Next(uri, reply, false); continue; }
                    string page = ReadPage(reply);
                    Match match = Regex.Match(page, @"(?:rel=['""]canonical['""][^>]*?href=|(?:window\.)?location(?:\.href)?\s*=\s*)['""](https?://[^'""]{1,2048})['""]",
                        RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(300));
                    Uri canonical;
                    if (match.Success && Uri.TryCreate(WebUtility.HtmlDecode(match.Groups[1].Value), UriKind.Absolute, out canonical)
                        && (Links.Id(canonical) != "" || Links.ProfileId(canonical) != "")) return Links.Safe(canonical, false);
                    break;
                }
            }
            throw new UserError("短链接无法打开，请重新复制链接，或粘贴作品或主页的完整网址。");
        }

        string GetDocument(Uri page, string id, bool checkingType = false)
        {
            for (int i = 0; i < 5; ++i)
            {
                using (var reply = network.Send(page, false, token))
                {
                    if (checkingType && (reply.Status == 401 || reply.Status == 403 || reply.Status == 429))
                        throw new VerificationPaused();
                    if (!reply.Redirect) return ReadPage(reply);
                    page = Next(page, reply, false);
                    if (Links.Id(page) != id) throw new UserError("分享页已失效或需要登录，请检查作品的公开状态。");
                }
            }
            throw new UserError("分享页跳转次数过多，请稍后重试。");
        }

        internal VideoInfo Lookup(string input, out string id)
        {
            var link = Links.Extract(input);
            Update("正在识别链接…");
            var target = ResolveTarget(link);
            id = Links.Id(target);
            if (id.Length == 0) throw new UserError("请先在主页中选择需要保存的作品。");
            bool gallery = Links.LooksLikeGallery(target);
            Update("正在识别作品类型…");
            var page = new Uri("https://www.iesdouyin.com/share/video/" + id + "/");
            // Explicit article URLs, including selections from a profile, need
            // no mobile video page to tell us which public reader to use.
            var info = Links.LooksLikeArticle(target) ? new VideoInfo { IsArticle = true } :
                PageParser.Parse(GetDocument(page, id), id);
            if (!info.Unavailable && !info.IsArticle && (gallery || info.IsGallery))
                info = GalleryDetail(info, id);
            else if (!info.Unavailable && !info.IsArticle && info.Urls.Count == 0)
            {
                page = new Uri("https://www.douyin.com/video/" + id);
                var other = PageParser.Parse(GetDocument(page, id), id);
                other.HasWatermark |= info.HasWatermark;
                if (String.IsNullOrWhiteSpace(other.Title)) other.Title = info.Title;
                other.Size(info.Width, info.Height);
                info = other;
                if (info.IsGallery && !info.Unavailable) info = GalleryDetail(info, id);
            }
            if (info.Unavailable) throw new UserError("作品未公开提供完整内容，请更换作品。");
            if (info.IsArticle)
            {
                Update("正在读取公开文章正文…");
                if (info.ArticleBody.Length == 0)
                {
                    var reader = network as IPublicArticle;
                    info = reader != null ? reader.ReadArticle(id, token) :
                        PageParser.Parse(GetDocument(new Uri("https://www.douyin.com/article/" + id), id), id);
                    token.ThrowIfCancellationRequested();
                }
                if (info == null || info.Unavailable || !info.IsArticle || info.ArticleBody.Length == 0)
                    throw new UserError("已识别为文章，暂未取得完整的公开正文。请确认文章可以公开阅读后重试。");
            }
            else if (info.IsGallery || gallery)
            {
                if (info.Photos.Count == 0) throw new UserError("未找到可保存的图文内容，请检查作品是否公开。");
            }
            else
            {
                if (info.Urls.Count == 0 && info.HasWatermark) throw new UserError("未找到无水印的公开播放源，已停止保存。");
                if (info.Urls.Count == 0) throw new UserError("没有找到可保存的作品，请确认内容公开且无需登录。");
            }
            caption = Regex.Replace(info.Title, @"\s+", " ").Trim();
            return info;
        }

        public string Save(string input, string folder)
        {
            ResetQuality();
            SavedSize = ""; Remuxed = false; UsedAlternate = false;
            ImageCount = MotionCount = EmbeddedCount = MissingCount = 0;
            ArticleCharacters = ArticleParagraphs = ArticleImages = 0;
            MotionUnverified = false;
            LiveNumbers = "";
            try
            {
                string id;
                var info = Lookup(input, out id);
                token.ThrowIfCancellationRequested();
                Directory.CreateDirectory(folder);
                if (info.IsArticle) return SaveArticle(info, folder, id);
                if (info.IsGallery) return SaveGallery(info, folder, id);
                var visited = new HashSet<string>(StringComparer.Ordinal);
                Exception last = null;
                foreach (string candidate in info.Urls)
                {
                    token.ThrowIfCancellationRequested();
                    Uri url;
                    if (!Uri.TryCreate(candidate, UriKind.Absolute, out url) || !visited.Add(url.AbsoluteUri)) continue;
                    if (visited.Count > 4) break;
                    try
                    {
                        Update(visited.Count == 1 ? "正在连接最高画质播放源…" : "正在连接备用播放源…");
                        return Fetch(Links.Safe(url, true), folder, id, info);
                    }
                    catch (RemuxError ex)
                    {
                        token.ThrowIfCancellationRequested();
                        // A platform MP4 can have the same dimensions but a lower bit rate.
                        // Only request it when the user explicitly opts in to that trade-off.
                        int edge = Math.Min(info.Width, info.Height);
                        if (ConfirmAlternate == null || edge < 360 || url.Host != "aweme.snssdk.com"
                            || url.AbsolutePath != "/aweme/v1/play/" || !url.Query.Contains("&ratio=default&")) throw;
                        if (!ConfirmAlternate(ex.Message + "\n\n是否尝试平台提供的 " + edge +
                            "p MP4？码率可能较低，程序仍会校验分辨率。")) throw;
                        Update("正在请求同分辨率的 MP4…");
                        var match = new Uri(url.AbsoluteUri.Replace("&ratio=default&", "&ratio=" + edge + "p&"));
                        string output = Fetch(Links.Safe(match, true), folder, id, info);
                        UsedAlternate = true;
                        return output;
                    }
                    catch (UserError ex) { last = ex; }
                    catch (InvalidDataException ex) { last = ex; }
                    catch (WebException ex) { last = ex; }
                }
                if (last != null) throw last;
                throw new UserError("视频地址无效，请重新复制分享链接。");
            }
            catch (Exception)
            {
                token.ThrowIfCancellationRequested();
                throw;
            }
        }

        string Fetch(Uri location, string folder, string id, VideoInfo info)
        {
            for (int i = 0; i < 7; ++i)
            {
                using (var reply = network.Send(location, true, token))
                {
                    if (reply.Redirect) { location = Next(location, reply, true); continue; }
                    Status(reply.Status, true);
                    if (reply.Status == 206 && (reply.Length <= 0 || reply.Range != "bytes 0-" + (reply.Length - 1) + "/" + reply.Length))
                        throw new UserError("服务器只返回了部分视频，请重试。");
                    string type = (reply.ContentType ?? "").ToLowerInvariant();
                    if (type.StartsWith("text/") || type.Contains("json") || type.StartsWith("image/") || type.StartsWith("audio/"))
                        throw new UserError("未收到视频文件，请确认作品可直接播放。");
                    string temp = Path.Combine(folder, ".sy-" + Guid.NewGuid().ToString("N") + ".part");
                    bool created = false;
                    string remux = null;
                    try
                    {
                        using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, FileOptions.SequentialScan))
                        {
                            created = true;
                            Copy(reply, output);
                        }
                        Update("正在检查视频格式…");
                        bool isMov = Mp4.InspectIsQuickTime(temp);
                        if (isMov && !PreserveSource)
                        {
                            Update("正在把 MOV 无损封装为 MP4…");
                            remux = Path.Combine(folder, ".sy-" + Guid.NewGuid().ToString("N") + ".part");
                            Remux.CopyTracks(temp, remux, token);
                        }
                        Update("正在校验文件和分辨率…");
                        string resolution = Mp4.Resolution(remux ?? temp);
                        if (info.Width > 0 && info.Height > 0)
                        {
                            if (resolution.Length == 0) throw new UserError("无法核实视频分辨率，已停止保存。");
                            string[] dimensions = resolution.Split('×');
                            int w = int.Parse(dimensions[0]), h = int.Parse(dimensions[1]);
                            if (Math.Min(w, h) < Math.Min(info.Width, info.Height) ||
                                Math.Max(w, h) < Math.Max(info.Width, info.Height))
                                throw new UserError("实际分辨率 " + resolution + " 低于页面标注的 " + info.Width + "×" + info.Height + "，已停止保存。");
                        }
                        token.ThrowIfCancellationRequested();
                        string path = isMov && remux == null ? Mp4.CommitMovie(temp, folder, caption, id)
                            : Mp4.Commit(remux ?? temp, folder, caption, id);
                        SavedSize = resolution;
                        Remuxed = remux != null;
                        if (Remuxed) remux = null;
                        else created = false;
                        return path;
                    }
                    finally
                    {
                        if (created) DeleteTemporary(temp);
                        if (remux != null) DeleteTemporary(remux);
                    }
                }
            }
            throw new UserError("视频地址跳转过多，请重新获取分享链接。");
        }

        static void DeleteTemporary(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        void Copy(Reply reply, Stream output)
        {
            var buffer = new byte[128 * 1024];
            var watch = Stopwatch.StartNew();
            long bytes = 0;
            Update("正在保存原始视频…", 0, reply.Length);
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int count;
                try { count = reply.Body.Read(buffer, 0, buffer.Length); }
                catch (IOException) { throw new UserError("网络连接中断，请检查网络后重试。"); }
                if (count == 0) break;
                output.Write(buffer, 0, count);
                bytes += count;
                if (watch.ElapsedMilliseconds >= 120 || bytes == reply.Length)
                {
                    Update("正在保存原始视频…", bytes, reply.Length);
                    watch.Restart();
                }
            }
            if (bytes == 0 || (reply.Length >= 0 && reply.Length != bytes))
                throw new InvalidDataException("视频下载不完整，请重试。");
        }
    }
}
