using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.IDictionary<string, object>;

namespace ClipSave
{
    // Metadata is attached to the exact URL, including when the same slide is
    // encountered on multiple pages. Do not use capture dimensions as a stream size.
    internal sealed class MediaQuality : IComparable<MediaQuality>
    {
        public bool Native;
        public string FileId;
        public int Width, Height, ImageQuality;
        public long Pixels, BitRate, Bytes;

        public int CompareTo(MediaQuality other)
        {
            if (other == null) return 1;
            int n = Native.CompareTo(other.Native);
            if (n == 0) n = Pixels.CompareTo(other.Pixels);
            if (n == 0) n = BitRate.CompareTo(other.BitRate);
            if (n == 0) n = ImageQuality.CompareTo(other.ImageQuality);
            if (n == 0) n = Bytes.CompareTo(other.Bytes);
            return n;
        }

        // Duplicate metadata can supply complementary details about the same file.
        internal static MediaQuality Combine(MediaQuality a, MediaQuality b)
        {
            if (a == null) return b;
            var size = a.Pixels >= b.Pixels ? a : b;
            return new MediaQuality {
                Native = a.Native || b.Native, Pixels = size.Pixels, Width = size.Width, Height = size.Height,
                FileId = a.FileId ?? b.FileId,
                BitRate = Math.Max(a.BitRate, b.BitRate), Bytes = Math.Max(a.Bytes, b.Bytes),
                ImageQuality = Math.Max(a.ImageQuality, b.ImageQuality)
            };
        }

        internal MediaQuality WithImageQuality(int level)
        {
            var copy = (MediaQuality)MemberwiseClone();
            copy.ImageQuality = level;
            return copy;
        }
    }

    internal sealed class PhotoInfo
    {
        public List<string> Images = new List<string>();
        public List<string> Motion = new List<string>();
        public bool IsLive;
        public bool Original;
        public bool Restricted, MotionRestricted;
        public string Key = "";
        public int Width, Height; // Still image dimensions, not the motion clip's.

        public int ImageSourceWidth, ImageSourceHeight, VideoSourceWidth, VideoSourceHeight;
        internal readonly Dictionary<string, MediaQuality> ImageRanks = new Dictionary<string, MediaQuality>(StringComparer.Ordinal);
        internal Dictionary<string, MediaQuality> MotionRanks = new Dictionary<string, MediaQuality>(StringComparer.Ordinal);

        public MediaQuality RankOf(string url, bool motion)
        {
            MediaQuality rank;
            if (url != null && (motion ? MotionRanks : ImageRanks).TryGetValue(url, out rank)) return rank;
            return motion ? new MediaQuality() : new MediaQuality { Native = Original,
                Pixels = (long)Width * Height, Width = Width, Height = Height };
        }

        internal void SortSources(bool motion)
        {
            if (motion)
            {
                Motion = Motion.OrderBy(Playback.Generated).ThenByDescending(url => MotionRanks[url]).ToList();
                return;
            }
            if (Images.Count == 0) return;
            Images = Images.OrderByDescending(url => ImageRanks[url]).ToList();
            var best = ImageRanks[Images[0]];
            Original = best.Native;
            Width = best.Width;
            Height = best.Height;
        }

        void Include(PhotoInfo source, bool motion)
        {
            var ranks = motion ? MotionRanks : ImageRanks;
            var urls = motion ? Motion : Images;
            foreach (string url in motion ? source.Motion : source.Images)
            {
                MediaQuality prior;
                if (!ranks.TryGetValue(url, out prior)) urls.Add(url);
                ranks[url] = MediaQuality.Combine(prior, source.RankOf(url, motion));
            }
        }

        internal void SourceSize(bool motion, long w, long h)
        {
            if (w <= 0 || h <= 0 || w > 32768 || h > 32768) return;
            if (motion)
            {
                if (w * h > (long)VideoSourceWidth * VideoSourceHeight)
                { VideoSourceWidth = (int)w; VideoSourceHeight = (int)h; }
            }
            else if (w * h > (long)ImageSourceWidth * ImageSourceHeight)
            { ImageSourceWidth = (int)w; ImageSourceHeight = (int)h; }
        }

        // A null value means that the key is ambiguous within this sequence.
        static Dictionary<string, PhotoInfo> Index(List<PhotoInfo> items)
        {
            var index = new Dictionary<string, PhotoInfo>(StringComparer.Ordinal);
            foreach (var photo in items)
                if (!String.IsNullOrEmpty(photo.Key))
                    index[photo.Key] = index.ContainsKey(photo.Key) ? null : photo;
            return index;
        }

        internal static List<PhotoInfo> Merge(List<PhotoInfo> main, List<PhotoInfo> detail)
        {
            var target = detail.Count > main.Count ? detail : main;
            var extra = detail.Count > main.Count ? main : detail;
            if (extra.Count == 0) return target;
            var left = Index(target);
            var right = Index(extra);
            var combined = new List<PhotoInfo>(target.Count);
            for (int i = 0; i < target.Count; ++i)
            {
                var a = target[i];
                var same = i < extra.Count ? extra[i] : null;
                PhotoInfo b = null;
                if (!String.IsNullOrEmpty(a.Key))
                {
                    // The same slot takes precedence even for repeated copies of a picture.
                    if (same != null && a.Key == same.Key) b = same;
                    else if (left[a.Key] != null) right.TryGetValue(a.Key, out b);
                }
                // A position-only match must never consume a slide identified elsewhere.
                if (b == null && target.Count == extra.Count &&
                    (String.IsNullOrEmpty(a.Key) || !right.ContainsKey(a.Key)) &&
                    (String.IsNullOrEmpty(same.Key) || !left.ContainsKey(same.Key)) &&
                    (String.IsNullOrEmpty(a.Key) || String.IsNullOrEmpty(same.Key))) b = same;
                if (b == null) { combined.Add(a); continue; }
                var p = new PhotoInfo {
                    Key = String.IsNullOrEmpty(a.Key) ? b.Key : a.Key,
                    IsLive = a.IsLive || b.IsLive,
                    Restricted = a.Restricted || b.Restricted,
                    MotionRestricted = a.MotionRestricted || b.MotionRestricted
                };
                if (!p.Restricted)
                {
                    foreach (var source in new[] { a, b })
                    {
                        p.Include(source, false);
                        p.SourceSize(false, source.ImageSourceWidth, source.ImageSourceHeight);
                        if (!p.MotionRestricted)
                        {
                            p.Include(source, true);
                            p.SourceSize(true, source.VideoSourceWidth, source.VideoSourceHeight);
                        }
                    }
                    p.SortSources(false);
                    p.SortSources(true);
                }
                combined.Add(p);
            }
            return combined;
        }
    }

    internal sealed class VideoInfo
    {
        internal Map MatchedPost;
        public string Title = "";
        public List<string> Urls = new List<string>();
        public bool IsGallery;
        public bool IsArticle;
        public string ArticleBody = "", ArticleAuthor = "";
        public List<PhotoInfo> Photos = new List<PhotoInfo>();
        public bool Unavailable, HasWatermark;
        public int Width, Height;

        public void Size(int width, int height)
        {
            if (width > 0 && height > 0 && width <= 32768 && height <= 32768 && width * height > Width * Height)
            { Width = width; Height = height; }
        }
    }

    internal static class Playback
    {
        static readonly Regex Brand = new Regex(
            @"(?:^|[/_.:~-])(?:playwm|play_wm|playwatermark|watermark|watermarked|with_logo|with_watermark|downloadwm|wm)(?:[/_.:~-]|$)|-water(?:-v[0-9]+)?:",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        static readonly Regex MarkFlag = new Regex(
            @"(?:[?&])(?:wm|water_?mark|has_?water_?mark|is_?water_?mark(?:ed)?|with_?water_?mark|with_?logo|logo_type|is_?wm|is_?download)=(?!(?:0|false|none|off)(?:&|$))[^&]+|[?&](?:format|type|source)=(?:playwm|watermark)(?:&|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

        public static bool Marked(Uri uri)
        {
            return Brand.IsMatch(Uri.UnescapeDataString(uri.AbsolutePath))
                || MarkFlag.IsMatch(Uri.UnescapeDataString(uri.Query));
        }

        public static string PublicStream(string key)
        {
            // The public player uses the media identifier of the selected item.
            // Never copy signatures, session parameters or redirects from a download URL.
            if (String.IsNullOrEmpty(key) || !Regex.IsMatch(key, @"\Av[A-Za-z0-9_-]{15,63}\z")) return null;
            return "https://aweme.snssdk.com/aweme/v1/play/?video_id=" + key + "&ratio=default&line=0";
        }

        internal static bool Generated(string url)
        {
            return url.StartsWith("https://aweme.snssdk.com/aweme/v1/play/?video_id=", StringComparison.Ordinal)
                && url.EndsWith("&ratio=default&line=0", StringComparison.Ordinal);
        }
    }

    // Only consume data, never evaluate script. A URL belongs to a video only
    // when its containing record identifies that exact work.
    internal static class PageParser
    {
        const int Limit = 8 * 1024 * 1024;
        static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(400);
        static readonly Regex Push = new Regex(@"\b__pace_f\s*\.\s*push\s*\(\s*", RegexOptions.CultureInvariant, Timeout);
        static readonly Regex Record = new Regex(@"(?:\A|[\r\n])[0-9a-fA-F]+:\s*(?=[\[{]|%7[bB]|%5[bB])", RegexOptions.CultureInvariant, Timeout);
        static readonly Regex Markers = new Regex(
            @"(?:_ROUTER_DATA|__INITIAL_STATE__|_SSR_HYDRATED_DATA|__NEXT_DATA__)\s*=\s*|""(?:videoInfoRes|noteInfoRes|slidesInfoRes|videoDetail|noteDetail|awemeDetail|aweme_detail)""\s*:\s*",
            RegexOptions.CultureInvariant, Timeout);
        static readonly Regex NotVideo = new Regex(
            @"\.(?:mp3|aac|m4a|opus|ogg|flac|wav|jpg|jpeg|png|webp|gif|avif|heic|heif|svg|m3u8|mpd|m4s|webm|flv)(?:[?#]|$)|[?&](?:(?:mime_type|mime|type|media_type|format)=(?:audio|music|image|dash|hls)|(?:is_dash|audio_only)=1\b)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
        static readonly Regex NotImage = new Regex(
            @"\.(?:mp3|aac|m4a|opus|mp4|mov|m3u8|mpd|m4s|webm|flv|html?|svg)(?:[?#]|$)|[?&](?:mime_type|mime|type|media_type|format)=(?:audio|music|video|dash|hls)|/aweme/v1/play/",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
        static readonly Regex ImageLevel = new Regex(@":q([0-9]{1,3})\.(?:webp|jpeg|jpg|png|avif)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
        static readonly Regex Meta = new Regex(@"<meta\b[^>]{1,16384}>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
        static readonly Regex Attr = new Regex(@"\s+(property|name|content)\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);

        // Use the same per-image markers as the album exporter. This is
        // metadata inspection only. No media request is made here.
        internal static bool IsLiveImage(Map image, bool acceptDimensions = true)
        {
            if (image == null) return false;
            var photo = new PhotoInfo();
            Reader.Live(image, photo, "0", acceptDimensions);
            return photo.IsLive;
        }

        // In the browser consume only the direct detail record, never any
        // related recommendations, description, abstract, cover or soundtrack.
        internal static VideoInfo ParseArticleResponse(string body, string id)
        {
            if (String.IsNullOrWhiteSpace(body) || body.Length > Limit ||
                !Regex.IsMatch(id ?? "", @"\A[0-9]{15,21}\z")) return null;
            var result = new VideoInfo();
            return new Reader(id, result).ArticleResponse(body) ? result : null;
        }

        public static VideoInfo Parse(string htmlOrJson, string id)
        {
            var result = new VideoInfo();
            if (String.IsNullOrWhiteSpace(htmlOrJson) || htmlOrJson.Length > Limit ||
                String.IsNullOrEmpty(id) || !Regex.IsMatch(id, @"\A[0-9]{1,24}\z")) return result;
            var reader = new Reader(id, result);
            string text = htmlOrJson.TrimStart('\uFEFF', ' ', '\n', '\r', '\t');
            try
            {
                if (text.StartsWith("<", StringComparison.Ordinal))
                {
                    int pos = 0, start;
                    while ((start = text.IndexOf("<script", pos, StringComparison.OrdinalIgnoreCase)) >= 0)
                    {
                        start = text.IndexOf('>', start) + 1;
                        if (start == 0) break;
                        int end = text.IndexOf("</script", start, StringComparison.OrdinalIgnoreCase);
                        if (end < 0) break;
                        reader.Script(text.Substring(start, end - start));
                        pos = end + 8;
                    }
                }
                else reader.Script(text);
                reader.FinishChunks();
                if (text.StartsWith("<", StringComparison.Ordinal) && !result.IsArticle && !result.IsGallery && !result.Unavailable && result.Urls.Count == 0)
                    reader.OpenGraph(text);
            }
            catch (RegexMatchTimeoutException) { }
            if (result.Unavailable) { result.Urls.Clear(); result.Photos.Clear(); result.ArticleBody = ""; result.MatchedPost = null; }
            else if (result.IsArticle) { result.Urls.Clear(); result.IsGallery = false; result.Width = result.Height = 0; }
            else if (result.IsGallery) { result.Urls.Clear(); result.Width = result.Height = 0; }
            else reader.Sort();
            return result;
        }

        sealed class Reader
        {
            readonly string id;
            readonly VideoInfo result;
            readonly bool isMotion;
            readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = Limit, RecursionLimit = 72 };
            readonly Regex videoUrl;
            readonly StringBuilder chunks = new StringBuilder();
            readonly Dictionary<string, MediaQuality> qualities = new Dictionary<string, MediaQuality>(StringComparer.Ordinal);

            public void Sort()
            {
                result.Urls = result.Urls.OrderByDescending(url => qualities[url].Native)
                    .ThenByDescending(url => qualities[url].Pixels)
                    .ThenByDescending(url => qualities[url].BitRate)
                    .ThenByDescending(url => qualities[url].Bytes).ToList();
                long highest = result.Urls.Count == 0 ? 0 : result.Urls.Max(url => qualities[url].Pixels);
                if (highest > 0)
                {
                    result.Urls.RemoveAll(url => !qualities[url].Native && qualities[url].Pixels < highest);
                    var top = result.Urls.Select(url => qualities[url]).First(q => q.Pixels == highest);
                    result.Size(top.Width, top.Height);
                }
            }
            int budget = 4 * Limit;
            public Reader(string id, VideoInfo result, bool motion = false)
            {
                isMotion = motion;
                this.id = id;
                this.result = result;
                videoUrl = new Regex(@"(?:/video/|[?&](?:modal_id|aweme_id|item_id)=)" + id + @"(?:[/?&#]|$)", RegexOptions.CultureInvariant, Timeout);
            }

            // Extract a single JSON value without accepting surrounding JS.
            // Braces in captions and escaped quotes cannot break the boundary.
            object ReadValue(string text, int start)
            {
                if (start >= text.Length || (text[start] != '{' && text[start] != '[')) return null;
                bool quoted = false;
                int depth = 0;
                for (int i = start; i < text.Length && --budget > 0; ++i)
                {
                    char c = text[i];
                    if (quoted && c == '\\') { ++i; continue; }
                    if (c == '"') quoted = !quoted;
                    if (quoted) continue;
                    if (c == '{' || c == '[') ++depth;
                    if ((c == '}' || c == ']') && --depth == 0)
                    {
                        try { return json.DeserializeObject(text.Substring(start, i - start + 1)); }
                        catch (ArgumentException) { }
                        catch (InvalidOperationException) { }
                        catch (FormatException) { }
                        catch (OverflowException) { }
                        return null;
                    }
                }
                return null;
            }

            public void Script(string script)
            {
                if (budget <= 0) return;
                // React may split a single JSON record at any byte boundary. Read
                // each JS string as data and join in page order before matching IDs.
                if (script.Contains("__pace_f"))
                {
                    foreach (Match m in Push.Matches(script))
                    {
                        var chunk = ReadValue(script, m.Index + m.Length) as IList;
                        if (chunk == null || chunk.Count < 2 || !(chunk[1] is string) ||
                            Convert.ToString(chunk[0], CultureInfo.InvariantCulture) != "1") continue;
                        var body = (string)chunk[1];
                        if (chunks.Length + body.Length <= Limit) chunks.Append(body);
                    }
                }
                if (script.IndexOf(id, StringComparison.Ordinal) < 0) return;
                string text = script.TrimStart();
                if (text.StartsWith("%7B", StringComparison.OrdinalIgnoreCase) || text.StartsWith("%5B", StringComparison.OrdinalIgnoreCase))
                    text = WebUtility.UrlDecode(text).TrimStart();
                object value = ReadValue(text, 0);
                if (value != null) { Walk(value); return; }
                Scan(text);
            }

            public void FinishChunks()
            {
                if (chunks.Length == 0) return;
                string text = chunks.ToString();
                if (!text.Contains(id)) return;
                Match m = Record.Match(text);
                if (!m.Success)
                {
                    if (text.Contains("%22") && !text.Contains("\""))
                        text = WebUtility.UrlDecode(text.Replace("+", "%2B"));
                    Walk(ReadValue(text.TrimStart(), 0));
                    return;
                }
                // A single stream contains several records. Read balanced values,
                // so whitespace or line breaks inside each record are harmless.
                while (m.Success && budget > 0)
                {
                    int start = m.Index + m.Length;
                    m = m.NextMatch();
                    int length = (m.Success ? m.Index : text.Length) - start;
                    if (text.IndexOf(id, start, length, StringComparison.Ordinal) < 0) continue;
                    if (text[start] == '%')
                    {
                        string decoded = WebUtility.UrlDecode(text.Substring(start, length).Replace("+", "%2B"));
                        Walk(ReadValue(decoded, 0));
                    }
                    else Walk(ReadValue(text, start));
                }
            }

            void Scan(string text)
            {
                foreach (Match m in Markers.Matches(text))
                {
                    if (budget <= 0) break;
                    Walk(ReadValue(text, m.Index + m.Length));
                }
            }

            static object Get(Map obj, params string[] keys)
            {
                if (obj == null) return null;
                object v;
                foreach (string key in keys)
                    if (obj.TryGetValue(key, out v) && v != null) return v;
                return null;
            }

            static string Str(Map obj, params string[] keys)
            {
                return Convert.ToString(Get(obj, keys), CultureInfo.InvariantCulture);
            }

            static long Num(Map obj, params string[] keys)
            {
                long value;
                return Int64.TryParse(Str(obj, keys), out value) && value > 0 ? value : 0;
            }

            static bool Flag(Map obj, params string[] names)
            {
                foreach (string name in names)
                {
                    string value = Str(obj, name);
                    if (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
                }
                return false;
            }

            static bool Blocked(Map obj)
            {
                if (obj == null) return false;
                // A disabled export button is distinct from a restriction on public playback.
                if (Flag(obj, "is_private", "is_delete", "is_prohibited", "isPrivate", "isDelete", "isProhibited",
                    "is_encrypted", "isEncrypted", "is_drm", "isDrm", "need_login", "needLogin", "is_pay", "isPay",
                    "is_preview", "isPreview", "is_paid_content", "isPaidContent", "is_friend_only", "isFriendOnly")) return true;
                if (Num(obj, "private_status", "privateStatus") > 0) return true;
                foreach (string key in new[] { "allow_play", "allowPlay", "can_play", "canPlay", "is_public", "isPublic" })
                {
                    string flag = Str(obj, key);
                    if (flag == "0" || flag.Equals("false", StringComparison.OrdinalIgnoreCase)) return true;
                }
                return false;
            }

            static bool ErrorStatus(Map obj)
            {
                string value = Str(obj, "statusCode", "status_code");
                return value.Length > 0 && value != "0" && value != "$undefined";
            }

            static bool NotVideoType(Map obj)
            {
                if (obj == null) return false;
                string mime = Str(obj, "mime_type", "mimeType", "content_type", "contentType", "type").ToLowerInvariant();
                return Flag(obj, "is_audio", "isAudio", "audio_only", "audioOnly") ||
                    mime.StartsWith("audio", StringComparison.Ordinal) || mime.StartsWith("image", StringComparison.Ordinal) ||
                    mime == "music" || mime == "mp3" || mime == "m4a";
            }

            public bool ArticleResponse(string body)
            {
                var root = ReadValue(body.TrimStart(), 0) as Map;
                var post = Get(root, "aweme_detail", "awemeDetail") as Map;
                if (Str(root, "status_code", "statusCode") != "0" || Blocked(root) ||
                    Str(post, "aweme_id", "awemeId") != id) return false;
                Walk(post);
                if (result.Unavailable) result.MatchedPost = null;
                return result.Unavailable || (result.IsArticle && result.ArticleBody.Length > 0);
            }

            Map ArticleObject(object value)
            {
                if (value is Map) return (Map)value;
                string data = value as string;
                if (String.IsNullOrWhiteSpace(data) || data.Length > 2 * 1024 * 1024) return null;
                return ReadValue(data.TrimStart(), 0) as Map;
            }

            void Article(Map post, Map article)
            {
                result.IsArticle = true;
                result.IsGallery = false;
                result.Urls.Clear();
                if (article == null) return;
                string key = Str(article, "article_id", "articleId");
                if (key.Length > 0 && key != id) return;
                if (Blocked(article) || Blocked(Get(article, "status") as Map) ||
                    ErrorStatus(article) || ErrorStatus(post) || Flag(post, "is_partial", "isPartial"))
                { result.Unavailable = true; return; }
                var content = ArticleObject(Get(article, "article_content", "articleContent"));
                if (content == null) return;
                if (Blocked(content) || Flag(article, "has_more", "hasMore", "is_partial", "isPartial")
                    || Flag(content, "has_more", "hasMore", "is_partial", "isPartial"))
                { result.Unavailable = true; return; }
                string markdown = Get(content, "markdown") as string;
                if (String.IsNullOrWhiteSpace(markdown) || markdown.Length > 1024 * 1024 ||
                    markdown.IndexOf('\0') >= 0 || markdown.Length <= result.ArticleBody.Length) return;
                result.ArticleBody = markdown;
                result.Title = (Get(article, "article_title", "articleTitle") as string ?? "").Trim();
                if (result.Title.Length == 0) result.Title = "抖音文章";
                result.ArticleAuthor = Get(Get(post, "author") as Map, "nickname", "nickName") as string ?? "";
                result.Photos.Clear();
                var meta = ArticleObject(Get(article, "fe_data", "feData"));
                var images = Get(content, "image_list", "imageList", "images") as IList ??
                    Get(meta, "image_list", "imageList") as IList;
                if (images != null && images.Count <= 512) Gallery(images, false);
            }

            void Walk(object value)
            {
                if (result.Unavailable) return;
                var array = value as IList;
                if (array != null) { foreach (var entry in array) Walk(entry); return; }
                var obj = value as Map;
                if (obj == null) return;
                var aweme = Get(obj, "aweme") as Map;
                var detail = Get(aweme, "detail") as Map;
                if (detail != null)
                {
                    string owner = Str(obj, "aweme_id", "awemeId");
                    if ((owner.Length != 0 && owner != id) || Str(detail, "aweme_id", "awemeId") != id) return;
                    if (Blocked(obj) || Blocked(aweme) || Blocked(Get(aweme, "status") as Map) ||
                        Blocked(Get(obj, "status") as Map) || ErrorStatus(aweme) || ErrorStatus(obj))
                    { result.Unavailable = true; return; }
                    Walk(detail);
                    return;
                }
                bool matchedPost = Str(obj, "aweme_id", "awemeId", "itemId", "item_id") == id;
                var direct = Get(obj, "aweme_detail", "awemeDetail") as Map;
                if (direct != null && Str(direct, "aweme_id", "awemeId") == id && (Blocked(obj) || ErrorStatus(obj)))
                { result.Unavailable = true; return; }
                if (matchedPost || (Get(obj, "aweme_id", "awemeId", "itemId", "item_id") == null && Str(obj, "id") == id))
                {
                    var video = Get(obj, "video") as Map;
                    string type = Str(obj, "aweme_type", "awemeType");
                    var images = ImageList(obj);
                    bool gallery = type == "68" || type == "150" || images != null;
                    if (gallery && !matchedPost) return;
                    if (Blocked(obj) || Blocked(video) || Blocked(Get(obj, "status") as Map) ||
                        Blocked(Get(obj, "video_control", "videoControl") as Map) ||
                        Blocked(Get(obj, "aweme_control", "awemeControl") as Map))
                    { result.Unavailable = true; return; }
                    var article = Get(obj, "article_info", "articleInfo") as Map;
                    bool longArticle = type == "163" || Str(obj, "filter_reason", "filterReason") == "long_article_low_version" ||
                        (article != null && Get(article, "article_content", "articleContent") != null);
                    // Generic nested "id" values can identify audio or thumbnails.
                    // Only a matching post identifier can supply profile metadata.
                    if (matchedPost && !ErrorStatus(obj) && !Blocked(article) && !Blocked(Get(article, "status") as Map))
                    {
                        bool known = type.Length > 0 || gallery || video != null || article != null ||
                            Flag(obj, "is_long_article", "isLongArticle", "is_text_post", "isTextPost", "is_text_only", "isTextOnly",
                                "is_live_photo", "isLivePhoto", "has_live_photo", "hasLivePhoto") ||
                            Get(obj, "text_post_info", "textPostInfo") is Map;
                        if (longArticle || (known && !result.IsArticle && (gallery || result.MatchedPost == null)))
                            result.MatchedPost = obj;
                    }
                    if (matchedPost && longArticle)
                    {
                        Article(obj, article);
                        return;
                    }
                    if (result.IsArticle) return;
                    if (result.Title.Length == 0 && (gallery || video != null))
                        result.Title = Str(obj, "desc", "caption", "title").Trim();
                    if (gallery)
                    {
                        // Top-level video can be music or an auto-generated slideshow.
                        result.IsGallery = true;
                        if (images != null) Gallery(images);
                        return;
                    }
                    if (video != null && !result.IsGallery) Video(video);
                }
                else if (Str(obj, "@type") == "VideoObject" &&
                    (Str(obj, "identifier") == id || videoUrl.IsMatch(Str(obj, "url", "@id", "mainEntityOfPage", "embedUrl"))))
                {
                    if (result.Title.Length == 0) result.Title = Str(obj, "name", "headline", "description").Trim();
                    Add(Get(obj, "contentUrl", "contentURL"));
                }
                foreach (var pair in obj) Walk(pair.Value);
            }

            void Video(Map video)
            {
                if (Blocked(video) || Flag(video, "is_dash", "isDash") || NotVideoType(video)) return;
                result.Size((int)Math.Min(32769, Num(video, "width")), (int)Math.Min(32769, Num(video, "height")));
                object play = Get(video, "play_addr", "playAddr");
                var media = play as Map;
                string streamKey = Str(media, "uri");
                if (streamKey.Length == 0) streamKey = Str(video, "video_id", "videoId");
                if (Watermark(video)) { result.HasWatermark = true; return; }
                if (Get(video, "download_addr", "downloadAddr", "downloadUrl", "download_url") != null)
                    result.HasWatermark = true;
                // Prefer an explicit original playback object if one is public.
                // Keep the same format, watermark and privacy checks as play_addr.
                foreach (string key in new[] { "original_play_addr", "originalPlayAddr", "origin_play_addr", "originPlayAddr" })
                    Add(Get(video, key), new MediaQuality { Native = true });
                if (!Watermark(media) && !Blocked(media) && !NotVideoType(media))
                {
                    string source = Playback.PublicStream(streamKey);
                    if (source != null) Add(source, new MediaQuality { Native = !isMotion });
                }
                var primary = isMotion ? Rank(video, null) : null;
                if (isMotion && primary.Bytes == 0) primary.Bytes = Num(video, "play_addr_size", "playAddrSize");
                Add(play, primary);
                var rates = Get(video, "bit_rate", "bitRateList", "bitRate") as IList;
                // Some motion records have both a numeric primary bit_rate and a ladder.
                if (isMotion && rates == null)
                    rates = Get(video, "bit_rate_list", "bitRateList") as IList;
                if (rates != null)
                    foreach (var rate in rates)
                    {
                        var r = rate as Map;
                        string f = Str(r, "format");
                        if (Watermark(r)) { result.HasWatermark = true; continue; }
                        if (Blocked(r) || Flag(r, "is_dash", "isDash") || NotVideoType(r)) continue;
                        if (f.Length == 0 || f.Equals("mp4", StringComparison.OrdinalIgnoreCase) || f.Equals("mov", StringComparison.OrdinalIgnoreCase))
                        {
                            var stream = Rank(r, null);
                            if (isMotion) stream.FileId = Str(r, "file_id", "fileId");
                            if (isMotion && stream.BitRate == 0) stream.BitRate = Num(r, "real_bitrate", "realBitrate");
                            Add(Get(r, "play_addr", "playAddr"), stream);
                        }
                    }
                Add(Get(video, "play_addr_h264", "playAddrH264"));
                Add(Get(video, "play_api", "playApi"));
                Add(Get(video, "play_addr_265", "playAddrH265"));
            }

            static IList ImageList(Map obj)
            {
                var nested = Get(obj, "image_post_info", "imagePostInfo", "image_data", "imageData") as Map;
                foreach (var group in new[] { obj, nested })
                {
                    if (group == null || (group != obj && Blocked(group))) continue;
                    foreach (string name in new[] { "images", "image_infos", "imageInfos", "image_list", "imageList", "no_watermark_image_list", "noWatermarkImageList" })
                    {
                        var list = Get(group, name) as IList;
                        if (list != null && list.Count > 0) return list;
                    }
                }
                return null;
            }

            void Gallery(IList images, bool includeMotion = true)
            {
                // Preserve holes and duplicates to keep live clips aligned with the visible slide number.
                // Reject an oversized array as a unit rather than silently truncating it.
                if (images.Count > 4096) return;
                var items = new List<PhotoInfo>();
                foreach (object image in images)
                {
                    var photo = new PhotoInfo();
                    items.Add(photo);
                    var map = image as Map;
                    if (image == null) continue;
                    Image(image, new MediaQuality(), photo, photo.ImageRanks);
                    if (photo.Restricted) { photo.Images.Clear(); photo.ImageRanks.Clear(); continue; }
                    if (photo.Images.Count > 0) photo.SortSources(false);
                    else
                    {
                        var hint = Rank(map, null);
                        photo.Original = hint.Native; photo.Width = hint.Width; photo.Height = hint.Height;
                    }
                    if (includeMotion && map != null) Live(map, photo, id);
                }
                result.Photos = PhotoInfo.Merge(result.Photos, items);
            }

            static void Image(object data, MediaQuality quality, PhotoInfo photo, Dictionary<string, MediaQuality> ranks)
            {
                if (data == null || photo.Images.Count >= 48) return;
                var array = data as IList;
                if (array != null) { foreach (var item in array) Image(item, quality, photo, ranks); return; }
                var obj = data as Map;
                if (obj != null)
                {
                    if (photo.Key.Length == 0)
                    {
                        string key = Str(obj, "uri", "image_uri", "imageUri", "image_id", "imageId", "id").Trim();
                        if (key.Length <= 1024 && !key.Contains("://") && !key.Contains("?")) photo.Key = key;
                    }
                    if (Blocked(obj) || Blocked(Get(obj, "status") as Map)) { photo.Restricted = true; return; }
                    if (Watermark(obj)) return;
                    var rank = Rank(obj, quality);
                    long imageLevel = Num(obj, "image_quality", "imageQuality", "quality");
                    rank.ImageQuality = imageLevel > 0 && imageLevel <= 100 ? (int)imageLevel : quality.ImageQuality;
                    foreach (string name in new[] { "original", "origin", "original_image", "originalImage", "origin_image", "originImage",
                        "origin_url_list", "originUrlList", "original_url_list", "originalUrlList", "original_url", "originalUrl",
                        "origin_url", "originUrl", "origin_image_url", "originImageUrl", "original_image_url", "originalImageUrl" })
                    {
                        object raw = Get(obj, name);
                        if (raw == null) continue;
                        var native = Rank(obj, rank);
                        native.Native = true;
                        native.ImageQuality = rank.ImageQuality;
                        Image(raw, native, photo, ranks);
                    }
                    foreach (string name in new[] { "url_list", "urlList", "image_url_list", "imageUrlList", "url", "src",
                        "image_url", "imageUrl", "image", "display_image", "displayImage" })
                        Image(Get(obj, name), rank, photo, ranks);
                    return;
                }
                string url = data as string;
                if (String.IsNullOrWhiteSpace(url) || url.Length > 16384) return;
                url = url.Trim();
                if (url.StartsWith("//", StringComparison.Ordinal)) url = "https:" + url;
                Uri uri;
                if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || (uri.Scheme != "https" && uri.Scheme != "http") ||
                    !String.IsNullOrEmpty(uri.UserInfo) || NotImage.IsMatch(url) || Playback.Marked(uri)) return;
                if (photo.Key.Length == 0)
                {
                    string path = uri.AbsolutePath.TrimStart('/');
                    int tpl = path.IndexOf("~tplv-", StringComparison.OrdinalIgnoreCase);
                    if (tpl > 0 && tpl <= 1024) photo.Key = path.Substring(0, tpl);
                }
                // A qNN template is a secondary hint only. Never alter the signed URL.
                var level = ImageLevel.Match(uri.AbsolutePath);
                int value;
                if (quality.ImageQuality == 0 && level.Success && Int32.TryParse(level.Groups[1].Value, out value) && value > 0 && value <= 100)
                    quality = quality.WithImageQuality(value);
                MediaQuality prior;
                if (!ranks.TryGetValue(url, out prior)) photo.Images.Add(url);
                ranks[url] = MediaQuality.Combine(prior, quality);
            }

            internal static void Live(Map image, PhotoInfo photo, string id, bool acceptDimensions = true)
            {
                object video = Get(image, "video", "motion", "live_photo_video", "livePhotoVideo", "live_video", "liveVideo");
                object meta = Get(image, "live_photo_info", "livePhotoInfo", "live_photo", "livePhoto");
                object direct = Get(image, "live_photo_video_url", "livePhotoVideoUrl", "live_video_url", "liveVideoUrl");
                string key = Str(image, "live_photo_video_id", "livePhotoVideoId", "live_video_id", "liveVideoId");
                var live = meta as Map;
                if (video == null) video = Get(live, "video", "motion", "live_photo_video", "livePhotoVideo");
                var motion = video as Map;
                var dims = Get(image, "resolution_log_param", "resolutionLogParam") as Map;
                photo.SourceSize(false, Num(dims, "image_source_width", "imageSourceWidth"), Num(dims, "image_source_height", "imageSourceHeight"));
                photo.SourceSize(true, Num(dims, "video_source_width", "videoSourceWidth"), Num(dims, "video_source_height", "videoSourceHeight"));
                photo.MotionRestricted = RestrictedClip(live) || RestrictedClip(motion) || RestrictedClip(direct as Map);
                photo.IsLive = Flag(image, "is_live_photo", "isLivePhoto", "is_live", "isLive", "live_photo", "livePhoto") ||
                    Num(image, "live_photo_type", "livePhotoType") > 0 || (key.Length > 0 && key != "0" && key != "$undefined") ||
                    (acceptDimensions && (photo.VideoSourceWidth > 0 ||
                    (Num(dims, "video_publish_width", "videoPublishWidth") > 0 && Num(dims, "video_publish_height", "videoPublishHeight") > 0))) ||
                    photo.MotionRestricted;
                if (photo.MotionRestricted || NotVideoType(motion) || NotVideoType(live) ||
                    (live == null && video == null && direct == null && key.Length == 0)) return;
                var data = new VideoInfo();
                var clip = new Reader(id, data, true);
                if (motion != null)
                {
                    clip.Video(motion);
                    clip.Add(motion);
                    if (!Watermark(motion)) clip.Add(Get(motion, "play_url", "playUrl", "video_url", "videoUrl"), Rank(motion, null));
                    if (key.Length == 0) key = Str(motion, "live_photo_video_id", "livePhotoVideoId", "uri");
                }
                else clip.Add(video);
                if (live != null)
                {
                    clip.Video(live);
                    if (key.Length == 0) key = Str(live, "live_photo_video_id", "livePhotoVideoId", "video_id", "videoId");
                    if (!Watermark(live)) clip.Add(Get(live, "video_url", "videoUrl", "play_url", "playUrl"), Rank(live, null));
                }
                clip.Add(direct);
                if (!Watermark(motion) && !Watermark(live))
                    clip.Add(Playback.PublicStream(key));
                photo.Motion = data.Urls;
                photo.MotionRanks = clip.qualities;
                photo.SortSources(true);
                photo.IsLive |= photo.Motion.Count != 0;
            }

            static bool RestrictedClip(Map obj)
            {
                return obj != null && (Blocked(obj) || Blocked(Get(obj, "status") as Map) ||
                    Blocked(Get(obj, "play_addr", "playAddr") as Map) ||
                    Blocked(Get(obj, "play_url", "playUrl", "video_url", "videoUrl") as Map) ||
                    Blocked(Get(obj, "video_control", "videoControl") as Map));
            }

            static bool Watermark(Map obj)
            {
                return obj != null && Flag(obj, "watermark", "water_mark", "is_watermark", "has_watermark",
                    "isWatermark", "hasWatermark", "has_water_mark", "is_water_mark", "with_watermark",
                    "withWatermark", "is_watermarked", "isWatermarked", "is_wm");
            }

            static MediaQuality Rank(Map map, MediaQuality parent)
            {
                var q = parent ?? new MediaQuality();
                long w = Num(map, "width"), h = Num(map, "height");
                long rate = Num(map, "bit_rate", "bitRate", "bitrate");
                long bytes = Num(map, "data_size", "dataSize", "size");
                bool valid = w > 0 && h > 0 && w <= 32768 && h <= 32768;
                return new MediaQuality {
                    Native = q.Native || Flag(map, "is_original", "isOriginal"),
                    FileId = q.FileId,
                    Width = valid ? (int)w : q.Width, Height = valid ? (int)h : q.Height,
                    Pixels = valid ? w * h : q.Pixels,
                    BitRate = rate > 0 ? rate : q.BitRate,
                    Bytes = bytes > 0 ? bytes : q.Bytes
                };
            }

            void Add(object data, MediaQuality quality = null)
            {
                if (data == null || result.Urls.Count >= 128) return;
                var array = data as IList;
                if (array != null) { foreach (var entry in array) Add(entry, quality); return; }
                var map = data as Map;
                if (map != null)
                {
                    if (Watermark(map)) { result.HasWatermark = true; return; }
                    if (Blocked(map) || Flag(map, "is_dash", "isDash") || NotVideoType(map)) return;
                    Add(Get(map, "url_list", "urlList", "src", "url"), Rank(map, quality));
                    return;
                }
                string url = data as string;
                if (String.IsNullOrWhiteSpace(url) || url.Length > 16384) return;
                url = url.Trim();
                if (url.StartsWith("//", StringComparison.Ordinal)) url = "https:" + url;
                Uri uri;
                if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || (uri.Scheme != "https" && uri.Scheme != "http")
                    || !String.IsNullOrEmpty(uri.UserInfo) || NotVideo.IsMatch(url)) return;
                if (Playback.Marked(uri)) { result.HasWatermark = true; return; }
                var q = quality ?? new MediaQuality();
                MediaQuality prior;
                if (qualities.TryGetValue(url, out prior))
                {
                    if (isMotion) { qualities[url] = MediaQuality.Combine(prior, q); return; }
                    if (prior.Native || (!q.Native && prior.Pixels >= q.Pixels && prior.BitRate >= q.BitRate)) return;
                }
                else result.Urls.Add(url);
                qualities[url] = q;
            }

            public void OpenGraph(string text)
            {
                string page = "", title = "";
                var links = new List<string>();
                foreach (Match tag in Meta.Matches(text))
                {
                    string prop = "", value = "";
                    foreach (Match match in Attr.Matches(tag.Value))
                    {
                        string v = WebUtility.HtmlDecode(match.Groups[2].Value + match.Groups[3].Value);
                        if (match.Groups[1].Value.Equals("content", StringComparison.OrdinalIgnoreCase)) value = v;
                        else prop = v.ToLowerInvariant();
                    }
                    if (prop == "og:url") page = value;
                    if (prop == "og:title") title = value.Trim();
                    if (prop == "og:video" || prop == "og:video:url" || prop == "og:video:secure_url") links.Add(value);
                }
                if (!videoUrl.IsMatch(page)) return;
                if (result.Title.Length == 0) result.Title = title;
                Add(links);
            }
        }
    }
}
