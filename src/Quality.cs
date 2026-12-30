using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace ClipSave
{
    internal sealed partial class Downloader
    {
        // Independent of PreserveSource so a compatible album never requires
        // remuxing the live clips or a standalone video.
        internal bool CleanImages { get; set; }
        internal string QualityReport { get; private set; }
        internal string QualitySummary { get; private set; }
        readonly List<string> qualityLines = new List<string>();
        int smaller, unknown, failedQuality;
        bool qualityPageMissing;
        string reviewNote;

        void ResetQuality()
        {
            qualityLines.Clear();
            smaller = unknown = failedQuality = 0;
            qualityPageMissing = false;
            reviewNote = ReviewWithLogin ? "未取得可逐张匹配的公开图文，已跳过登录复查。" : null;
            QualityReport = QualitySummary = "";
        }

        void FinishQuality()
        {
            QualitySummary = smaller > 0 ? smaller + " 项低于来源尺寸" :
                failedQuality > 0 ? "部分版本不可用" :
                unknown > 0 ? "部分尺寸无法核实" :
                qualityPageMissing ? "网页版信息不全" : "已核对保存尺寸";
            var report = new StringBuilder();
            report.AppendLine("宽 × 高（像素）　来源取自平台记录，保存值取自文件。");
            report.AppendLine("尺寸相同也可能经过平台压缩，无法据此确认作者原件。");
            if (qualityPageMissing) report.AppendLine("网页版信息不全，已在可用版本中选择。");
            if (reviewNote != null) report.AppendLine(reviewNote);
            if (MotionUnverified) report.AppendLine("未能核实所有实况片段。");
            if (CleanImages) report.AppendLine("同尺寸优先保存平台提供的 JPEG 或 PNG，动图保留动画。");
            else if (!PreserveSource) report.AppendLine("使用兼容格式，部分图片可能经过转换。");
            foreach (string line in qualityLines) report.AppendLine().AppendLine(line);
            QualityReport = report.ToString().TrimEnd();
        }

        static string Dimensions(int w, int h, string missing)
        {
            return w > 0 && h > 0 ? w + "×" + h : missing;
        }

        void RecordQuality(string name, PhotoInfo photo, bool motion, Asset item, int checkedCount, bool incomplete)
        {
            int sw = motion ? photo.VideoSourceWidth : photo.ImageSourceWidth;
            int sh = motion ? photo.VideoSourceHeight : photo.ImageSourceHeight;
            long src = (long)sw * sh;
            long saved = item.Measured;
            string status;
            if (src == 0 || saved == 0)
            {
                ++unknown;
                status = "无法核实原始尺寸。";
            }
            else if (saved < src)
            {
                ++smaller;
                status = "低于来源尺寸，未取得原尺寸版本。";
            }
            else if (Math.Min(sw, sh) == Math.Min(item.Width, item.Height) &&
                     Math.Max(sw, sh) == Math.Max(item.Width, item.Height))
                status = "与来源尺寸一致。";
            else status = "与来源尺寸不同。";
            string kind = motion ? "实况片段" : item.Embedded ? "图片（内嵌实况）" : "图片";
            if (CleanImages && !motion)
                status += item.Converted == null ? " 拾映直接保存了平台文件。" :
                    " 已从 " + item.SourceExtension.Substring(1).ToUpperInvariant() + " 转为 " +
                    item.Extension.Substring(1).ToUpperInvariant() + "。";
            if (incomplete) { ++failedQuality; status += " 部分候选不可用。"; }
            qualityLines.Add(name + item.Extension + "　" + kind + "　已核对 " + checkedCount + " 个版本" +
                Environment.NewLine + "来源 " + Dimensions(sw, sh, "未提供") + "　　保存 " +
                Dimensions(item.Width, item.Height, "无法读取") + Environment.NewLine + status);
        }

        // Only two validated candidates need to coexist on disk. Neither goes
        // into the ZIP until all distinct renditions of this slide are compared.
        sealed class Asset : IDisposable
        {
            public string Path, Converted, Extension, SourceExtension;
            public int Width, Height, ImageQuality;
            public bool Native, Embedded, Animated, DirectFormat;
            public long Declared, BitRate, Bytes;
            public long Measured { get { return (long)Width * Height; } }
            public long Pixels { get { return Measured > 0 ? Measured : Declared; } }

            public bool BetterThan(Asset previous, bool motion, bool cleanImages)
            {
                if (previous == null) return true;
                if (Embedded != previous.Embedded) return Embedded;
                if (Animated != previous.Animated) return Animated;
                if (Pixels != previous.Pixels) return Pixels > previous.Pixels;
                // An "original" label alone cannot justify converting a WebP
                // when an equally large JPEG or PNG is ready to save.
                if (cleanImages && !motion && DirectFormat != previous.DirectFormat) return DirectFormat;
                if (Native != previous.Native) return Native;
                if ((Measured > 0) != (previous.Measured > 0)) return Measured > 0;
                if (motion)
                {
                    if (BitRate != previous.BitRate && BitRate > 0 && previous.BitRate > 0)
                        return BitRate > previous.BitRate;
                }
                else
                {
                    if (DirectFormat != previous.DirectFormat) return DirectFormat;
                    // JPEG and WebP quality numbers and byte sizes aren't comparable.
                    if (SourceExtension != previous.SourceExtension) return false;
                    if (ImageQuality != previous.ImageQuality && ImageQuality > 0 && previous.ImageQuality > 0)
                        return ImageQuality > previous.ImageQuality;
                }
                return SourceExtension == previous.SourceExtension && Bytes > previous.Bytes;
            }

            public void Dispose()
            {
                if (Path != null) DeleteTemporary(Path);
                if (Converted != null) DeleteTemporary(Converted);
            }
        }

        // Mirror hosts can serve the same signed template. Deduplicate only
        // after a successful read. A broken first host must not mask its backups.
        static string VariantKey(Uri url, bool motion, string fileId)
        {
            if (motion)
            {
                // Different tracks may claim the same resolution and bitrate.
                // Only collapse mirrors with an explicit common file identifier.
                if (String.IsNullOrEmpty(fileId))
                    fileId = Regex.Match(url.Query, @"[?&]file_id=([0-9a-zA-Z_-]{16,128})(?:&|$)").Groups[1].Value;
                if (Regex.IsMatch(fileId, @"\A[0-9a-zA-Z_-]{16,128}\z")) return "file:" + fileId;
            }
            if (!motion && url.Host.EndsWith(".douyinpic.com", StringComparison.OrdinalIgnoreCase) &&
                url.AbsolutePath.Contains("~tplv-dy-"))
            {
                var query = url.Query.TrimStart('?').Split('&').Where(pair =>
                    !pair.StartsWith("l=", StringComparison.OrdinalIgnoreCase) &&
                    !pair.StartsWith("x-expires=", StringComparison.OrdinalIgnoreCase) &&
                    !pair.StartsWith("x-signature=", StringComparison.OrdinalIgnoreCase));
                return url.AbsolutePath + "?" + String.Join("&", query.OrderBy(x => x, StringComparer.Ordinal));
            }
            return url.AbsoluteUri;
        }

        bool PreferredFormat(string extension, bool animated)
        {
            if (CleanImages) return extension == ".jpg" || extension == ".png" || (animated && extension == ".gif");
            if (PreserveSource) return false;
            return (Format == ImageChoice.Jpeg && extension == ".jpg") ||
                (Format == ImageChoice.Png && extension == ".png");
        }

        string AddMedia(ZipArchive zip, string folder, PhotoInfo photo, bool motion, string name,
            bool checkEmbedded, out bool embedded)
        {
            embedded = false;
            string failure = "作品未提供可用的公开地址。";
            var checkedKeys = new HashSet<string>(StringComparer.Ordinal);
            var contents = new HashSet<string>(StringComparer.Ordinal);
            var attempted = new HashSet<string>(StringComparer.Ordinal);
            Asset best = null;
            try
            {
                foreach (string address in (motion ? photo.Motion : photo.Images).Distinct())
                {
                    token.ThrowIfCancellationRequested();
                    Uri url;
                    if (!Uri.TryCreate(address, UriKind.Absolute, out url)) continue;
                    var q = photo.RankOf(address, motion);
                    // Only the constructed fallback is skipped. Even an unlabelled
                    // direct URL may hold a larger file than a claimed original.
                    if (best != null && motion && Playback.Generated(address)) continue;
                    string key = VariantKey(url, motion, q.FileId);
                    if (checkedKeys.Contains(key)) continue;
                    attempted.Add(key);
                    var next = new Asset { Native = q.Native, Declared = q.Pixels, BitRate = q.BitRate,
                        ImageQuality = q.ImageQuality };
                    try
                    {
                        string path = TempName(folder);
                        string hash;
                        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.SequentialScan))
                        {
                            next.Path = path;
                            hash = DownloadAsset(Links.Safe(url, true), output, motion);
                            next.Bytes = output.Length;
                        }
                        token.ThrowIfCancellationRequested();
                        if (motion)
                        {
                            next.Extension = Mp4.InspectIsQuickTime(path) ? ".mov" : ".mp4";
                            Mp4.TryDimensions(path, out next.Width, out next.Height);
                        }
                        else
                        {
                            long end;
                            next.Extension = PhotoFormat.Inspect(path, out end, out next.Width, out next.Height, out next.Animated);
                            next.Embedded = checkEmbedded && Mp4.HasEmbeddedMovie(path, end);
                            if (checkEmbedded && Mode == GalleryMode.Live && !next.Embedded)
                                throw new InvalidDataException("未找到内嵌的实况片段。");
                            next.DirectFormat = PreferredFormat(next.Extension, next.Animated);
                        }
                        next.SourceExtension = next.Extension;
                        if (!next.BetterThan(best, motion, CleanImages)) { checkedKeys.Add(key); contents.Add(hash); continue; }
                        if (!motion && (CleanImages ? !next.DirectFormat : !PreserveSource))
                        {
                            if (next.Embedded)
                                throw new InvalidDataException("转换会丢失内嵌实况，请选择原样保存。");
                            string output = TempName(folder);
                            next.Converted = output;
                            next.Extension = ImageExport.Prepare(path, next.SourceExtension, output,
                                CleanImages ? ImageChoice.Auto : Format, token, CleanImages && !next.Animated);
                            if (next.Extension != ".jpg" && next.Extension != ".png" && next.Extension != ".gif")
                                throw new InvalidDataException("该图片无法转换为 JPEG、PNG 或 GIF。");
                            if (next.Extension == next.SourceExtension) next.Converted = null;
                            else PhotoFormat.TryDimensions(output, out next.Width, out next.Height);
                        }
                        checkedKeys.Add(key);
                        contents.Add(hash);
                        if (best != null) best.Dispose();
                        best = next;
                        next = null;
                    }
                    catch (UserError ex) { failure = ex.Message; }
                    catch (InvalidDataException ex) { failure = ex.Message; }
                    catch (WebException) { token.ThrowIfCancellationRequested(); failure = "媒体连接失败或超时。"; }
                    finally { if (next != null) next.Dispose(); }
                }
                token.ThrowIfCancellationRequested();
                if (best == null) return failure;
                using (var source = File.OpenRead(best.Converted ?? best.Path))
                using (var output = zip.CreateEntry(name + best.Extension, CompressionLevel.NoCompression).Open())
                {
                    var buf = new byte[131072];
                    int read;
                    while ((read = source.Read(buf, 0, buf.Length)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        output.Write(buf, 0, read);
                    }
                }
                embedded = best.Embedded;
                RecordQuality(name, photo, motion, best, contents.Count, checkedKeys.Count != attempted.Count);
                return null;
            }
            finally { if (best != null) best.Dispose(); }
        }
    }
}
