using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.IDictionary<string, object>;

namespace ClipSave
{
    internal enum PostKind { Other, Video, Gallery, LivePhoto, Article, Text }

    internal sealed class ProfilePost
    {
        public string Id, Title, Cover, Duration;
        public PostKind Kind;
        public bool Confirmed;

        // Motion photos still use the normal album page for downloads.
        public bool IsGallery
        {
            get { return Kind == PostKind.Gallery || Kind == PostKind.LivePhoto; }
            set
            {
                if (value && !IsGallery) ApplyKind(PostKind.Gallery, false);
                else if (!value && IsGallery) ApplyKind(PostKind.Other, false);
            }
        }
        public bool IsArticle
        {
            get { return Kind == PostKind.Article; }
            set
            {
                if (value) ApplyKind(PostKind.Article, true);
                else if (IsArticle) ApplyKind(PostKind.Other, false);
            }
        }
        public bool ApplyKind(PostKind kind, bool confirmed)
        {
            confirmed = confirmed && kind != PostKind.Other;
            if (Kind == kind && Confirmed == confirmed) return false;
            Kind = kind;
            Confirmed = confirmed;
            return true;
        }

        // A slideshow can include a generated video. Prefer the more
        // specific record when the same work appears on overlapping pages.
        static int Specificity(PostKind kind)
        {
            switch (kind)
            {
                case PostKind.Article: return 5;
                case PostKind.Text: return 4;
                case PostKind.LivePhoto: return 3;
                case PostKind.Gallery: return 2;
                case PostKind.Video: return 1;
                default: return 0;
            }
        }
        public bool MergeKind(ProfilePost other)
        {
            if (other == null || String.IsNullOrEmpty(Id) || Id != other.Id || other.Kind == PostKind.Other)
                return false;
            if (Confirmed && !other.Confirmed) return false;
            if (Confirmed == other.Confirmed && Specificity(other.Kind) <= Specificity(Kind)) return false;
            return ApplyKind(other.Kind, other.Confirmed);
        }
        public string Link
        {
            get { return "https://www.douyin.com/" + (IsArticle ? "article/" : IsGallery ? "note/" : "video/") + Id; }
        }
    }

    internal sealed class ProfilePage
    {
        public string Cursor;
        public bool HasMore;
        public List<ProfilePost> Posts = new List<ProfilePost>();
    }

    internal static class ProfileData
    {
        const int Limit = 4 * 1024 * 1024;
        const int MetadataLimit = 16 * 1024 * 1024;
        const string Invalid = "未能读取主页作品列表，请稍后重试。";
        static readonly Regex PostId = new Regex(@"\A[0-9]{15,21}\z");
        static readonly Regex CursorId = new Regex(@"\A[0-9]{1,21}\z");
        static readonly string[] Restrict = {
            "is_delete", "is_deleted", "is_private", "is_prohibited", "is_friend_only", "is_restricted",
            "is_pay", "is_paid", "need_pay", "is_paid_content", "is_preview", "need_login", "is_encrypted",
            "is_encrypt", "is_drm", "is_live", "is_live_stream", "private_status", "is_play_restricted",
            "isDelete", "isDeleted", "isPrivate", "isProhibited", "isFriendOnly", "isRestricted",
            "isPay", "isPaid", "needPay", "isPaidContent", "isPreview", "needLogin", "isEncrypted",
            "isEncrypt", "isDrm", "isLive", "isLiveStream", "privateStatus", "isPlayRestricted"
        };
        static readonly string[] Permit = { "allow_play", "allowPlay", "can_play", "canPlay", "is_public", "isPublic" };
        static readonly string[] Controls = { "status", "video_control", "videoControl", "aweme_control",
            "awemeControl", "play_addr", "playAddr", "pay_info", "payInfo", "image_post_info", "imagePostInfo",
            "image_data", "imageData", "text_post_info", "textPostInfo" };

        static object Get(Map source, params string[] names)
        {
            object value;
            if (source != null)
                foreach (string name in names)
                    if (source.TryGetValue(name, out value) && value != null) return value;
            return null;
        }

        static string Text(object value)
        {
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        static bool On(object value)
        {
            string s = Text(value);
            return s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        static bool Off(object value)
        {
            string s = Text(value);
            return s == "0" || s.Equals("false", StringComparison.OrdinalIgnoreCase);
        }

        static bool Restricted(Map source, bool image = false)
        {
            if (source == null) return false;
            object value;
            foreach (string key in Restrict)
                if (source.TryGetValue(key, out value) && value != null)
                {
                    // Top-level is_live means a stream. On a slide it is a motion photo.
                    if (image && (key == "is_live" || key == "isLive")) continue;
                    string flag = Text(value).Trim();
                    if (flag.Length != 0 && flag != "0" && !flag.Equals("false", StringComparison.OrdinalIgnoreCase)) return true;
                }
            foreach (string key in Permit)
                if (source.TryGetValue(key, out value) && value != null && !On(value)) return true;
            return false;
        }

        static bool Blocked(Map source, bool image = false)
        {
            if (source == null) return false;
            if (Restricted(source, image)) return true;
            object value;
            foreach (string key in Controls)
                if (source.TryGetValue(key, out value) && Restricted(value as Map, key.StartsWith("image", StringComparison.Ordinal))) return true;
            return false;
        }

        static bool SameAuthor(Map author, string expected)
        {
            // The public mobile list normally omits the author entirely.
            if (author == null) return true;
            object value;
            foreach (string key in new[] { "sec_uid", "secUid" })
                if (author.TryGetValue(key, out value) &&
                    (String.IsNullOrEmpty(expected) || (value as string) != expected)) return false;
            return true;
        }

        static IEnumerable<IList> ImageLists(Map post)
        {
            foreach (var group in new[] { post, Get(post, "image_post_info", "imagePostInfo") as Map,
                Get(post, "image_data", "imageData") as Map })
                if (group != null)
                    foreach (string key in new[] { "images", "image_infos", "imageInfos", "image_list", "imageList",
                        "no_watermark_image_list", "noWatermarkImageList" })
                    {
                        var list = Get(group, key) as IList;
                        if (list != null && list.Count > 0) yield return list;
                    }
        }

        static Map ArticleInfo(Map post)
        {
            var info = Get(post, "article_info", "articleInfo") as Map;
            string articleId = Text(Get(info, "article_id", "articleId"));
            if (articleId.Length != 0 && articleId != Text(Get(post, "aweme_id", "awemeId", "item_id", "itemId"))) return null;
            return info;
        }

        static bool Excluded(Map post, Map article)
        {
            string type = Text(Get(post, "aweme_type", "awemeType"));
            return post == null || type == "101" || type.Equals("live", StringComparison.OrdinalIgnoreCase) ||
                Blocked(post) || Blocked(Get(post, "video") as Map) || Blocked(article) ||
                Blocked(Get(post, "text_post_info", "textPostInfo") as Map);
        }

        internal static PostKind Classify(Map post, out bool confirmed)
        {
            var article = ArticleInfo(post);
            confirmed = false;
            if (Excluded(post, article)) return PostKind.Other;
            IList images;
            return Classify(post, article, out confirmed, out images);
        }

        static bool VideoSource(Map video)
        {
            if (video == null || On(Get(video, "is_audio", "isAudio")) || On(Get(video, "audio_only", "audioOnly")))
                return false;
            var play = Get(video, "play_addr", "playAddr") as Map;
            if (Playback.PublicStream(Get(video, "video_id", "videoId") as string) != null ||
                Playback.PublicStream(Get(play, "uri") as string) != null) return true;
            var urls = Get(play, "url_list", "urlList") as IList;
            return urls != null && urls.Count > 0 && !String.IsNullOrWhiteSpace(urls[0] as string);
        }

        // No guessing from the caption, thumbnail, a generic text field, or
        // the absence of a video. A /video/ link may point at a long article.
        static PostKind Classify(Map post, Map article, out bool confirmed, out IList images)
        {
            string type = Text(Get(post, "aweme_type", "awemeType")).ToLowerInvariant();
            bool isArticle = type == "163" || type == "article" || On(Get(post, "is_long_article", "isLongArticle")) ||
                Text(Get(post, "filter_reason", "filterReason")) == "long_article_low_version" ||
                Text(Get(article, "article_id", "articleId")).Length > 0 ||
                !String.IsNullOrWhiteSpace(Get(article, "article_title", "articleTitle") as string) ||
                Get(article, "article_content", "articleContent") != null;
            var text = Get(post, "text_post_info", "textPostInfo") as Map;
            bool isText = type == "text" || On(Get(post, "is_text_post", "isTextPost")) ||
                On(Get(post, "is_text_only", "isTextOnly")) ||
                !String.IsNullOrWhiteSpace(Get(text, "text", "content") as string);

            images = null;
            bool stills = true;
            var album = Get(post, "image_post_info", "imagePostInfo", "image_data", "imageData") as Map;
            bool live = On(Get(post, "is_live_photo", "isLivePhoto")) || On(Get(post, "has_live_photo", "hasLivePhoto")) ||
                On(Get(album, "is_live_photo", "isLivePhoto", "is_live", "isLive")) || On(Get(album, "has_live_photo", "hasLivePhoto"));
            foreach (var list in ImageLists(post))
            {
                if (images == null) images = list;
                if (isArticle || isText || live) break;
                foreach (object item in list)
                {
                    var photo = item as Map;
                    if (photo == null || Blocked(photo, true)) { stills = false; continue; }
                    if (PageParser.IsLiveImage(photo)) { live = true; break; }
                    if (!Off(Get(photo, "is_live_photo", "isLivePhoto", "is_live", "isLive", "live_photo_type", "livePhotoType")))
                        stills = false;
                }
            }
            confirmed = true;
            if (isArticle) return PostKind.Article;
            if (isText) return PostKind.Text;
            if (live) return PostKind.LivePhoto;
            if (type == "68" || type == "150" || images != null || On(Get(post, "is_gallery_hint")))
            {
                // A list of still previews alone cannot rule out motion.
                confirmed = (images != null && stills) || Off(Get(post, "has_live_photo", "hasLivePhoto")) ||
                    Off(Get(album, "has_live_photo", "hasLivePhoto"));
                return PostKind.Gallery;
            }
            var video = Get(post, "video") as Map;
            if (type == "0" || type == "video" || VideoSource(video)) return PostKind.Video;

            confirmed = false;
            if (On(Get(post, "is_video_hint")) || (type.Length == 0 && Duration(video).Length > 0)) return PostKind.Video;
            return PostKind.Other;
        }

        static string Cover(object item)
        {
            if (item == null) return "";
            var map = item as Map;
            if (Blocked(map)) return "";
            if (map != null) item = Get(map, "url_list", "urlList", "url");
            IList urls = item as IList;
            if (urls == null) urls = new object[] { item };
            string png = "", fallback = "";
            foreach (object entry in urls)
            {
                string url = entry as string;
                Uri uri;
                if (String.IsNullOrEmpty(url) || url.Length > 16384 ||
                    !Uri.TryCreate(url, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps) continue;
                try { uri = Links.Safe(uri, true); }
                catch (UserError) { continue; }
                string path = uri.AbsolutePath.ToLowerInvariant();
                if (path.EndsWith(".jpeg") || path.EndsWith(".jpg")) return uri.AbsoluteUri;
                if (png.Length == 0 && path.EndsWith(".png")) png = uri.AbsoluteUri;
                if (fallback.Length == 0 && (path.EndsWith(".webp") || path.EndsWith(".avif"))) fallback = uri.AbsoluteUri;
            }
            return png.Length != 0 ? png : fallback;
        }

        static string Thumbnail(Map video, IList images)
        {
            string url = Cover(Get(video, "cover"));
            if (url.Length != 0 || images == null) return url;
            foreach (object image in images)
            {
                var map = image as Map;
                if (Blocked(map, true)) continue;
                url = Cover(Get(map, "thumbnail", "thumb_image", "thumbImage", "display_image", "displayImage"));
                if (url.Length == 0) url = Cover(image);
                if (url.Length != 0) return url;
            }
            return "";
        }

        static string Duration(Map video)
        {
            int seconds;
            if (!Int32.TryParse(Text(Get(video, "duration")), NumberStyles.None,
                CultureInfo.InvariantCulture, out seconds) || seconds <= 0) return "";
            return String.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", seconds / 60, seconds % 60);
        }

        internal static ProfilePage Parse(string json, string expectedUser)
        {
            return Parse(json, expectedUser, Limit);
        }

        internal static ProfilePage ParseMetadata(string json, string expectedUser)
        {
            return Parse(json, expectedUser, MetadataLimit);
        }

        static ProfilePage Parse(string json, string expectedUser, int limit)
        {
            if (String.IsNullOrWhiteSpace(json) || json.Length > limit) throw new UserError(Invalid);
            Map root;
            try
            {
                var parser = new JavaScriptSerializer { MaxJsonLength = limit, RecursionLimit = 64 };
                root = parser.DeserializeObject(json.TrimStart('\uFEFF')) as Map;
            }
            // Serializer errors may contain signed URLs or parts of the response.
            catch (ArgumentException) { throw new UserError(Invalid); }
            catch (InvalidOperationException) { throw new UserError(Invalid); }
            catch (FormatException) { throw new UserError(Invalid); }
            catch (OverflowException) { throw new UserError(Invalid); }

            string status = Text(Get(root, "status_code", "statusCode"));
            if (status.Length > 0 && status != "0") throw new UserError("暂时无法查看该主页的公开作品，请稍后重试。");
            var list = Get(root, "aweme_list", "awemeList") as IList;
            if (list == null || list.Count > 1024 || Blocked(root)) throw new UserError(Invalid);
            string cursor = Text(Get(root, "max_cursor", "maxCursor"));
            var page = new ProfilePage { Cursor = CursorId.IsMatch(cursor) ? cursor : "" };
            page.HasMore = On(Get(root, "has_more", "hasMore")) && page.Cursor.TrimStart('0').Length != 0;
            var seen = new Dictionary<string, ProfilePost>(StringComparer.Ordinal);
            foreach (object entry in list)
            {
                var post = entry as Map;
                string id = Get(post, "aweme_id", "awemeId") as string;
                if (id == null || !PostId.IsMatch(id) || !SameAuthor(Get(post, "author") as Map, expectedUser)) continue;
                var video = Get(post, "video") as Map;
                var articleInfo = ArticleInfo(post);
                if (Excluded(post, articleInfo)) continue;
                string articleTitle = (Get(articleInfo, "article_title", "articleTitle") as string ?? "").Trim();
                IList images;
                bool confirmed;
                var kind = Classify(post, articleInfo, out confirmed, out images);
                bool gallery = kind == PostKind.Gallery || kind == PostKind.LivePhoto;
                string title = articleTitle.Length != 0 ? articleTitle :
                    (Get(post, "desc", "caption", "title") as string ?? "").Trim();
                var item = new ProfilePost {
                    Id = id, Title = title, Kind = kind, Confirmed = confirmed, Cover = Thumbnail(video, images),
                    Duration = kind == PostKind.Video ? Duration(video) : !gallery ? "" :
                        images != null ? images.Count + " 张" : kind == PostKind.LivePhoto ? "实况" : "图文"
                };
                ProfilePost prior;
                if (seen.TryGetValue(id, out prior))
                {
                    if (prior.MergeKind(item)) prior.Duration = item.Duration;
                    continue;
                }
                seen.Add(id, item);
                page.Posts.Add(item);
            }
            return page;
        }
    }
}
