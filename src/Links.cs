using System;
using System.Net;
using System.Text.RegularExpressions;

namespace ClipSave
{
    internal class UserError : Exception
    {
        public UserError(string message) : base(message) { }
    }

    internal static class Links
    {
        static readonly Regex Link = new Regex(
            @"(?<![a-z0-9_.@/=-])(?:https?://)?(?:(?:www|v|m|jingxuan)\.)?(?:douyin|iesdouyin)\.com/[a-z0-9_./%~?&=+#,:@!-]*",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(300));
        static readonly Regex PathId = new Regex(@"^/(?:share/)?(?:video|note|slides|images|article)/([0-9]{15,21})(?:/|$)", RegexOptions.IgnoreCase);
        static readonly Regex QueryId = new Regex(@"[?&](?:modal_id|aweme_id|item_id|vid)=([0-9]{15,21})(?:&|$)", RegexOptions.IgnoreCase);
        static readonly Regex ShortPath = new Regex(@"^/[a-zA-Z0-9_-]{3,90}/?$");
        static readonly Regex Creator = new Regex(@"^/(?:share/)?user/([A-Za-z0-9_-]{6,180})/?$", RegexOptions.IgnoreCase);
        static readonly string[] PageHosts = { "douyin.com", "v.douyin.com", "www.douyin.com", "m.douyin.com",
            "jingxuan.douyin.com", "iesdouyin.com", "www.iesdouyin.com", "m.iesdouyin.com" };
        static readonly string[] MediaHosts = { "douyinvod.com", "douyincdn.com", "douyinpic.com", "douyin.com",
            "iesdouyin.com", "snssdk.com", "amemv.com", "ixigua.com", "bytecdn.cn", "bytecdn.com", "bytedance.com",
            "byteimg.com", "toutiaovod.com", "bytedvod.com", "tiktokcdn.com", "ibytedtos.com", "jspcdn.cn" };

        static bool Allowed(Uri uri, bool media)
        {
            if (!uri.IsAbsoluteUri || !String.IsNullOrEmpty(uri.UserInfo)
                || (uri.Scheme != "https" && uri.Scheme != "http") || uri.HostNameType != UriHostNameType.Dns) return false;
            string host = uri.DnsSafeHost.ToLowerInvariant();
            // The playback GET can use a different edge from the HEAD response.
            // Keep the two observed CDN suffixes limited to HTTPS media traffic.
            if (media && uri.Scheme == "https")
            {
                if (host.EndsWith(".qrstuvwxyzab.com", StringComparison.Ordinal)) return uri.Port == 443;
                if (host.EndsWith(".wmzfylgdsz.com", StringComparison.Ordinal)) return uri.Port == 8889 || uri.Port == 443;
            }
            // Some regional Douyin media redirects use a dedicated HTTPS port on this CDN.
            if (!uri.IsDefaultPort && !(media && uri.Scheme == "https" && uri.Port == 20443 &&
                host.EndsWith(".jspcdn.cn", StringComparison.Ordinal))) return false;
            if (!media) return Array.IndexOf(PageHosts, host) >= 0;
            foreach (string name in MediaHosts)
                if (host == name || host.EndsWith("." + name, StringComparison.Ordinal)) return true;
            return false;
        }

        public static Uri Safe(Uri uri, bool media)
        {
            if (uri == null || !Allowed(uri, media)) throw new UserError("链接跳转到了未知站点，请重新复制抖音分享链接。");
            if (media && Playback.Marked(uri)) throw new UserError("平台返回了带水印的版本，已停止保存。");
            if (uri.Scheme != "https") uri = new UriBuilder(uri) { Scheme = "https", Port = -1 }.Uri;
            return uri;
        }

        public static string Id(Uri uri)
        {
            if (!Allowed(uri, false)) return "";
            var match = PathId.Match(uri.AbsolutePath);
            if (!match.Success && uri.Host != "v.douyin.com") match = QueryId.Match(uri.Query);
            return match.Success ? match.Groups[1].Value : "";
        }

        public static string ProfileId(Uri uri)
        {
            if (!Allowed(uri, false) || uri.Host == "v.douyin.com" || Id(uri).Length != 0) return "";
            return Creator.Match(uri.AbsolutePath).Groups[1].Value;
        }

        public static bool LooksLikeArticle(Uri uri)
        {
            return Allowed(uri, false) && Regex.IsMatch(uri.AbsolutePath, @"^/(?:share/)?article/[0-9]{15,21}(?:/|$)", RegexOptions.IgnoreCase);
        }

        public static bool LooksLikeGallery(Uri uri)
        {
            return Regex.IsMatch(uri.AbsolutePath, @"^/(?:share/)?(?:note|slides|images)/", RegexOptions.IgnoreCase)
                || Regex.IsMatch(uri.Query, @"(?:\?|&)is_slides=1(?:&|$)", RegexOptions.IgnoreCase);
        }

        public static Uri Extract(string text)
        {
            if (String.IsNullOrWhiteSpace(text)) throw new UserError("请先粘贴抖音作品或博主主页链接。");
            if (text.Length > 32768) throw new UserError("内容太长，请只粘贴一条链接。");
            bool hasSite = false;
            foreach (Match m in Link.Matches(WebUtility.HtmlDecode(text)))
            {
                string raw = m.Value.TrimEnd('.', ',', ':', '!');
                if (!raw.Contains("://")) raw = "https://" + raw;
                Uri uri;
                if (!Uri.TryCreate(raw, UriKind.Absolute, out uri) || !Allowed(uri, false)) continue;
                if (Id(uri).Length != 0 || ProfileId(uri).Length != 0 || (uri.Host == "v.douyin.com" && ShortPath.IsMatch(uri.AbsolutePath)))
                    return Safe(uri, false);
                hasSite = true;
            }
            throw new UserError(hasSite ? "请在作品或博主主页点击「分享 → 复制链接」。" : "未识别到抖音作品或主页链接，请检查粘贴的内容。");
        }
    }
}
