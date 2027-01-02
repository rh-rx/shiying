using System;
using System.Collections.Generic;
using System.Net;
using System.Text.RegularExpressions;

namespace ClipSave
{
    internal static class PostList
    {
        const string Header = "# 拾映作品清单";
        const string Hint = "作品清单只支持完整的抖音作品直链，每行一条。请移除短链接、博主主页和其他网址。";
        const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        // Short share codes such as "AbC:/" are not URLs. Count schemes
        // with a host, bare domains, and mistyped HTTP(S) URLs with one slash.
        // A real second link must never trigger saving only the first post.
        static readonly Regex UrlStart = new Regex(
            @"[a-z]{2,12}[:：][/／\\]{2,}(?=[^\s/／\\])|https?[:：][/／\\](?=[a-z0-9\[])|" +
            @"(?<![a-z0-9_./／\\@-])(?:[a-z0-9_-]+\.)+(?:[a-z]{2,}(?=[/:?#])|(?:cn|com|net|org)\b)",
            Options, TimeSpan.FromMilliseconds(300));
        static readonly Regex Direct = new Regex(
            @"\Ahttps?://[a-z0-9.-]+/(?:share/)?(?:(?:video|note|slides|article)/[0-9]{15,21}|user/[a-z0-9_-]{1,180})/?(?:[?#][^\s\\]*)?\z",
            Options);
        static readonly Regex Modal = new Regex(@"[?&]modal_id=([0-9]{15,21})(?=&|$)", Options);
        static readonly char[] Open = "（【《「“‘([<\"'".ToCharArray();
        static readonly char[] Close = "，。！？、；：）】》」”’)]>\"'.,!:;".ToCharArray();

        static ProfilePost ReadPost(string line)
        {
            int split = 0;
            while (split < line.Length && !Char.IsWhiteSpace(line[split])) ++split;
            string raw = line.Substring(0, split).TrimStart(Open).TrimEnd(Close);
            string title = line.Substring(split).Trim();
            Uri uri;
            if (!Direct.IsMatch(raw) || !Uri.TryCreate(raw, UriKind.Absolute, out uri) || uri.Host == "v.douyin.com")
                throw new UserError(Hint);
            string id = Links.Id(uri);
            if (id.Length == 0) throw new UserError(Hint);
            if (uri.AbsolutePath.IndexOf("/user/", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var matches = Modal.Matches(uri.Query);
                if (matches.Count != 1 || matches[0].Groups[1].Value != id) throw new UserError(Hint);
            }
            // Extract normally accepts a URL embedded in share text. Here the
            // entire first token must be that URL, with an approved page host.
            if (Links.Extract(raw).AbsoluteUri != Links.Safe(uri, false).AbsoluteUri) throw new UserError(Hint);
            bool article = Links.LooksLikeArticle(uri);
            bool gallery = !article && Links.LooksLikeGallery(uri);
            bool video = uri.AbsolutePath.IndexOf("/video/", StringComparison.OrdinalIgnoreCase) >= 0;
            return new ProfilePost {
                Id = id, Kind = article ? PostKind.Article : gallery ? PostKind.Gallery :
                    video ? PostKind.Video : PostKind.Other, Confirmed = article,
                Title = title.Length == 0 ? "作品 " + id : title, Cover = "", Duration = ""
            };
        }

        internal static ProfilePage Parse(string input)
        {
            if (input == null) return null;
            if (input.Length > 32768) throw new UserError("清单过长，请分批粘贴，每次不超过 32768 个字符。");
            string text = WebUtility.HtmlDecode(input.Trim().TrimStart('\uFEFF').TrimStart());
            string[] lines = text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            bool marked = lines.Length != 0 && lines[0].Trim() == Header;
            if (!marked && !UrlStart.Match(text).NextMatch().Success) return null;

            var page = new ProfilePage { Cursor = "", HasMore = false };
            var seen = new Dictionary<string, ProfilePost>(StringComparer.Ordinal);
            int rows = 0;
            foreach (string source in lines)
            {
                string line = source.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                if (UrlStart.Match(line).NextMatch().Success) throw new UserError(Hint);
                var post = ReadPost(line);
                ProfilePost existing;
                if (!seen.TryGetValue(post.Id, out existing))
                {
                    seen.Add(post.Id, post);
                    page.Posts.Add(post);
                }
                // A shared article can also have a /share/video/ URL. Retain
                // its place in the list, but prefer the explicit article type.
                else
                {
                    existing.MergeKind(post);
                    if (existing.Title == "作品 " + post.Id) existing.Title = post.Title;
                }
                ++rows;
            }
            if (rows < (marked ? 1 : 2)) throw new UserError(Hint);
            return page;
        }
    }
}
