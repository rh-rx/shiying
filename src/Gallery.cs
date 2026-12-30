using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;

namespace ClipSave
{
    internal enum GalleryMode { All, Images, Live }

    internal sealed partial class Downloader
    {
        internal GalleryMode Mode { get; set; }
        internal ImageChoice Format { get; set; }
        internal int ImageCount { get; private set; }
        internal int MotionCount { get; private set; }
        internal int EmbeddedCount { get; private set; }
        internal int MissingCount { get; private set; }
        internal bool MotionUnverified { get; private set; }
        internal string LiveNumbers { get; private set; }

        // The mobile share record may expose only stills. Ask for the same post's
        // public slide metadata, without fetching the post soundtrack or user data.
        VideoInfo GalleryDetail(VideoInfo info, string id)
        {
            MotionUnverified = false;
            info.IsGallery = true;
            info.Urls.Clear();
            bool needStills = info.Photos.Count == 0 || info.Photos.Any(p => p.Images.Count == 0);
            bool needMotion = Mode != GalleryMode.Images && info.Photos.Any(p => p.Motion.Count == 0);
            if (needMotion || needStills)
            {
                Update(Mode == GalleryMode.Images ? "正在检查图片…" : "正在检查实况片段…");
                var slide = new Uri("https://www.iesdouyin.com/web/api/v2/aweme/slidesinfo/?reflow_source=reflow_page&aweme_ids=%5B" + id + "%5D&request_source=200");
                VideoInfo detail = OptionalDetails(slide, id);
                MotionUnverified = Mode != GalleryMode.Images &&
                    (detail == null || !detail.IsGallery || detail.Photos.Count < Math.Max(1, info.Photos.Count));
                MergeGallery(info, detail);
            }
            if (!info.Unavailable && (info.Photos.Count == 0 || info.Photos.All(p => p.Images.Count == 0)))
                MergeGallery(info, OptionalDetails(new Uri("https://www.iesdouyin.com/share/note/" + id + "/"), id));
            // A complete set of stills does not imply that a mobile response
            // contains all Live Photo streams. Check the rendered public post.
            var desktop = network as IPublicGallery;
            if (!info.Unavailable && Mode != GalleryMode.Images && desktop != null &&
                (info.Photos.Count == 0 || info.Photos.Any(p => p.Motion.Count == 0 && !p.Restricted && !p.MotionRestricted)))
            {
                Update("正在通过公开网页核对每张照片的实况片段…");
                var page = desktop.ReadGallery(id, token);
                token.ThrowIfCancellationRequested();
                MotionUnverified = page == null || !page.IsGallery || page.Photos.Count < Math.Max(1, info.Photos.Count);
                MergeGallery(info, page);
            }
            if (Mode != GalleryMode.Images && info.Photos.Any(p => p.IsLive && p.Motion.Count == 0 && !p.Restricted && !p.MotionRestricted))
                MotionUnverified = true;
            token.ThrowIfCancellationRequested();
            return info;
        }

        VideoInfo OptionalDetails(Uri url, string id)
        {
            try
            {
                using (var r = network.Send(url, false, token))
                {
                    if (r.Status != 200) return null;
                    return PageParser.Parse(ReadPage(r), id);
                }
            }
            catch (WebException) { token.ThrowIfCancellationRequested(); return null; }
            catch (IOException) { token.ThrowIfCancellationRequested(); return null; }
            catch (UserError) { token.ThrowIfCancellationRequested(); return null; }
        }

        static void MergeGallery(VideoInfo main, VideoInfo detail)
        {
            if (detail == null) return;
            if (detail.Unavailable) { main.Unavailable = true; main.Photos.Clear(); return; }
            if (!detail.IsGallery || detail.Photos.Count == 0) return;
            if (String.IsNullOrWhiteSpace(main.Title)) main.Title = detail.Title;
            main.Photos = PhotoInfo.Merge(main.Photos, detail.Photos);
        }

        void AlbumProgress(int done, int total, string message)
        {
            token.ThrowIfCancellationRequested();
            if (progress == null) return;
            progress(new Transfer {
                Title = caption, Message = message, Bytes = done, Total = total,
                Counter = done + " / " + total + " 项"
            });
        }

        string SaveGallery(VideoInfo info, string folder, string id)
        {
            var items = info.Photos.Select((p, i) => new { Photo = p, Index = i + 1 })
                .Where(p => Mode != GalleryMode.Live || p.Photo.IsLive || p.Photo.Motion.Count != 0).ToArray();
            if (Mode == GalleryMode.Live && !items.Any(p => p.Photo.Motion.Count > 0 ||
                (PreserveSource && p.Photo.IsLive && !p.Photo.MotionRestricted && p.Photo.Images.Count > 0)))
            {
                if (items.Length > 0) throw new UserError("识别到 " + items.Length + " 张疑似实况照片，公开页未返回可用片段。可稍后重试或选择「全部」保存图片。");
                throw new UserError(MotionUnverified
                    ? "未能核实实况。建议安装或更新 Chrome 后重试，也可选择「仅图片」。"
                    : "未找到公开的实况片段。可选择「全部」或「仅图片」保存照片。");
            }
            if (items.Length == 0) throw new UserError("没有可保存的图片。");
            int total = items.Length + (Mode == GalleryMode.Images ? 0 : items.Count(x => x.Photo.IsLive || x.Photo.Motion.Count > 0));
            int done = 0;
            var missing = new List<string>();
            var confirmed = new List<int>();
            string temp = TempName(folder);
            bool own = false;
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    own = true;
                    using (var zip = new ZipArchive(file, ZipArchiveMode.Create, true, Encoding.UTF8))
                    {
                        foreach (var item in items)
                        {
                            token.ThrowIfCancellationRequested();
                            var photo = item.Photo;
                            bool live = photo.IsLive || photo.Motion.Count > 0;
                            string name = item.Index.ToString("D3");
                            bool withMotion = Mode != GalleryMode.Images && live;
                            bool checkEmbedded = PreserveSource && Mode != GalleryMode.Images &&
                                !photo.MotionRestricted && photo.Motion.Count == 0;
                            bool imageFirst = Mode != GalleryMode.Live || checkEmbedded;
                            for (int pass=0; pass<(withMotion ? 2 : 1); ++pass)
                            {
                                bool motion = imageFirst ? pass == 1 : pass == 0;
                                string kind = motion ? "实况片段" : "图片";
                                AlbumProgress(done, total, "正在打包第 " + item.Index + " 张" + (motion ? "的实况片段" : "图片"));
                                var choices = motion ? photo.Motion : photo.Images;
                                bool embedded;
                                string failure = AddMedia(zip, folder, choices, motion, name, checkEmbedded && !motion, out embedded);
                                ++done;
                                if (failure == null)
                                {
                                    if (motion) { MotionCount++; confirmed.Add(item.Index); } else ImageCount++;
                                    if (embedded)
                                    {
                                        EmbeddedCount++;
                                        confirmed.Add(item.Index);
                                        if (withMotion) ++done;
                                        break;
                                    }
                                }
                                else
                                {
                                    missing.Add(name + " " + kind + "　" + failure);
                                    // A lone still does not satisfy a live-only request.
                                    if ((motion || checkEmbedded) && Mode == GalleryMode.Live) { ++done; break; }
                                }
                            }
                        }
                        token.ThrowIfCancellationRequested();
                        MissingCount = missing.Count;
                        if (EmbeddedCount > 0 && confirmed.Count == info.Photos.Count) MotionUnverified = false;
                        LiveNumbers = confirmed.Count > 0 && confirmed.Count <= 6 ? String.Join("、", confirmed) : "";
                        if (MotionCount + ImageCount == 0)
                            throw new UserError("没有可保存的素材。" + (missing.Count > 0 ? missing[0] : "请重新复制分享链接。"));
                        if (missing.Count > 0)
                        {
                            using (var note = new StreamWriter(zip.CreateEntry("未保存的内容.txt").Open(), new UTF8Encoding(true)))
                            {
                                note.WriteLine("以下编号对应作品中的原始顺序。请检查网络，或重新复制作品链接后重试。");
                                foreach (var line in missing) note.WriteLine(line);
                            }
                        }
                        AlbumProgress(total, total, "正在完成 ZIP 打包…");
                    }
                }
                token.ThrowIfCancellationRequested();
                string result = Mp4.CommitAlbum(temp, folder, caption, id);
                own = false;
                return result;
            }
            finally { if (own) DeleteTemporary(temp); }
        }

        static string TempName(string folder)
        {
            return Path.Combine(folder, ".sy-" + Guid.NewGuid().ToString("N") + ".part");
        }

        // Validate before adding an entry: a broken CDN response can be retried
        // without leaving a second or incomplete copy inside the archive.
        string AddMedia(ZipArchive zip, string folder, IList<string> choices, bool motion, string name,
            bool checkEmbedded, out bool embedded)
        {
            embedded = false;
            string failure = "作品未提供可用的公开地址。";
            foreach (string address in choices.Distinct().Take(8))
            {
                token.ThrowIfCancellationRequested();
                Uri url;
                if (!Uri.TryCreate(address, UriKind.Absolute, out url)) continue;
                string part = TempName(folder);
                string converted = null;
                bool created = false;
                try
                {
                    string extension;
                    string selected = part;
                    try
                    {
                        using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.SequentialScan))
                        {
                            created = true;
                            DownloadAsset(Links.Safe(url, true), output, motion);
                        }
                        token.ThrowIfCancellationRequested();
                        long end = 0;
                        extension = motion ? (Mp4.InspectIsQuickTime(part) ? ".mov" : ".mp4") : PhotoFormat.Inspect(part, out end);
                        embedded = checkEmbedded && Mp4.HasEmbeddedMovie(part, end);
                        if (checkEmbedded && Mode == GalleryMode.Live && !embedded)
                            throw new InvalidDataException("未找到内嵌的实况片段。");
                        // Raw mode keeps every byte, including metadata, animation
                        // and any motion payload appended to an existing picture.
                        if (!motion && !PreserveSource)
                        {
                            converted = TempName(folder);
                            string finalFormat = ImageExport.Prepare(part, extension, converted, Format, token);
                            if (finalFormat != extension) selected = converted;
                            extension = finalFormat;
                            if (extension != ".jpg" && extension != ".png" && extension != ".gif")
                                throw new InvalidDataException("该图片无法转换为 JPEG、PNG 或 GIF。");
                        }
                    }
                    catch (UserError ex) { failure = ex.Message; continue; }
                    catch (InvalidDataException ex) { failure = ex.Message; continue; }
                    catch (WebException) { failure = "媒体连接失败或超时。"; continue; }
                    using (var source = File.OpenRead(selected))
                    using (var output = zip.CreateEntry(name + extension, CompressionLevel.NoCompression).Open())
                    {
                        var buf = new byte[131072];
                        int read;
                        while ((read = source.Read(buf, 0, buf.Length)) > 0)
                        {
                            token.ThrowIfCancellationRequested();
                            output.Write(buf, 0, read);
                        }
                    }
                    return null;
                }
                finally
                {
                    if (created) DeleteTemporary(part);
                    if (converted != null) DeleteTemporary(converted);
                }
            }
            return failure;
        }

        void DownloadAsset(Uri url, Stream output, bool motion)
        {
            for (int step=0; step<7; ++step)
            {
                token.ThrowIfCancellationRequested();
                using (var reply = network.Send(url, true, token))
                {
                    if (reply.Redirect) { url = Next(url, reply, true); continue; }
                    Status(reply.Status, true);
                    if (reply.Status == 206 && (reply.Length <= 0 || reply.Range != "bytes 0-" + (reply.Length - 1) + "/" + reply.Length))
                        throw new UserError("服务器只返回了部分文件。");
                    string mime = (reply.ContentType ?? "").ToLowerInvariant();
                    if (mime.StartsWith("text/") || mime.Contains("json") || mime.StartsWith("audio/") ||
                        (motion ? mime.StartsWith("image/") : mime.StartsWith("video/")))
                        throw new UserError("服务器未返回对应的媒体文件。");
                    long bytes = 0;
                    var buffer = new byte[131072];
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        int n;
                        try { n = reply.Body.Read(buffer, 0, buffer.Length); }
                        catch (IOException) { throw new UserError("网络连接中断。"); }
                        if (n == 0) break;
                        output.Write(buffer, 0, n);
                        bytes += n;
                    }
                    if (bytes == 0 || (reply.Length >= 0 && bytes != reply.Length))
                        throw new UserError("文件下载不完整。");
                    return;
                }
            }
            throw new UserError("媒体地址跳转次数过多。");
        }
    }
}
