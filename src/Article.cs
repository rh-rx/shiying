using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace ClipSave
{
    internal sealed partial class Downloader
    {
        internal int ArticleCharacters { get; private set; }
        internal int ArticleParagraphs { get; private set; }
        internal int ArticleImages { get; private set; }

        static readonly Regex Heading = new Regex(@"^ {0,3}#{1,6}[ \t]+");
        static readonly Regex Bold = new Regex(@"\*\*([^*\r\n]+)\*\*", RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(500));
        static readonly Regex InlineImage = new Regex(@"!\[([^\]\r\n]{0,512})\]\(([^)\r\n]{1,16384})\)",
            RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(500));

        // Output is inert UTF-8 text. Never follow links embedded by the author.
        // Only the platform's separate image list is eligible for media downloads.
        string ArticleText(VideoInfo post)
        {
            var paragraphs = new List<string>();
            var lines = new List<string>();
            string fence = null;
            int image = 0;
            foreach (string raw in post.ArticleBody.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                token.ThrowIfCancellationRequested();
                var line = raw.TrimEnd();
                var trimmed = line.TrimStart();
                if (fence == null && (trimmed.StartsWith("~~~") || trimmed.StartsWith("```")))
                {
                    fence = trimmed.Substring(0, 3);
                }
                else if (fence != null)
                {
                    if (trimmed.StartsWith(fence, StringComparison.Ordinal)) fence = null;
                }
                else
                {
                    line = Heading.Replace(line, "");
                    line = Bold.Replace(line, "$1");
                    line = InlineImage.Replace(line, m => {
                        ++image;
                        string alt = m.Groups[1].Value.Trim();
                        string label = image <= post.Photos.Count ? "插图 " + image.ToString("D3") : "插图";
                        return "【" + label + (alt.Length == 0 ? "" : "　" + alt) + "】";
                    });
                }
                if (String.IsNullOrWhiteSpace(line) && fence == null)
                {
                    if (lines.Count == 0) continue;
                    paragraphs.Add(String.Join("\r\n", lines));
                    lines.Clear();
                }
                else
                {
                    lines.Add(line);
                    ArticleCharacters += line.Length;
                }
            }
            if (lines.Count > 0) paragraphs.Add(String.Join("\r\n", lines));
            if (paragraphs.Count == 0 || ArticleCharacters == 0) throw new UserError("文章正文为空，已停止保存。");
            ArticleParagraphs = paragraphs.Count;
            var title = caption.Length == 0 ? "抖音文章" : caption;
            string author = Regex.Replace(post.ArticleAuthor, @"[\s\p{Cc}]+", " ").Trim();
            var output = new StringBuilder();
            if (paragraphs[0] == title) paragraphs.RemoveAt(0);
            output.AppendLine(title);
            if (author.Length > 0 && author.Length <= 160) output.Append("作者：").AppendLine(author);
            output.AppendLine().AppendLine(String.Join("\r\n\r\n", paragraphs));
            return output.ToString();
        }

        string SaveArticle(VideoInfo info, string folder, string id)
        {
            Update("正在整理文章段落…");
            string body;
            try { body = ArticleText(info); }
            catch (RegexMatchTimeoutException) { throw new UserError("文章排版过于复杂，未能保存全文。"); }
            string temp = TempName(folder);
            bool own = false;
            bool illustrated = info.Photos.Count != 0;
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    own = true;
                    if (!illustrated)
                    {
                        using (var writer = new StreamWriter(file, new UTF8Encoding(true, true)))
                            writer.Write(body);
                    }
                    else
                    {
                        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, true, Encoding.UTF8))
                        {
                            using (var writer = new StreamWriter(zip.CreateEntry("文章.txt").Open(), new UTF8Encoding(true, true)))
                                writer.Write(body);
                            var missing = new List<string>();
                            for (int i = 0; i < info.Photos.Count; ++i)
                            {
                                token.ThrowIfCancellationRequested();
                                string name = (i + 1).ToString("D3");
                                AlbumProgress(i, info.Photos.Count, "正在保存文章插图 " + (i + 1) + "…");
                                bool embedded;
                                string error = AddMedia(zip, folder, info.Photos[i], false, name, false, out embedded);
                                if (error == null) ++ArticleImages;
                                else missing.Add(name + "　" + error);
                            }
                            MissingCount = missing.Count;
                            if (missing.Count != 0)
                                using (var writer = new StreamWriter(zip.CreateEntry("未保存的内容.txt").Open(), new UTF8Encoding(true)))
                                    writer.WriteLine(String.Join("\r\n", missing));
                        }
                    }
                }
                token.ThrowIfCancellationRequested();
                string result = illustrated ? Mp4.CommitAlbum(temp, folder, caption, id) :
                    Mp4.CommitArticle(temp, folder, caption, id);
                own = false;
                return result;
            }
            finally { if (own) DeleteTemporary(temp); }
        }
    }
}
