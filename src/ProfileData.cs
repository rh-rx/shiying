using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.IDictionary<string, object>;

namespace ClipSave
{
    internal sealed class ProfilePost
    {
        public string Id, Title, Cover, Duration;
        public bool IsGallery;
        public string Link
        {
            get { return "https://www.douyin.com/" + (IsGallery ? "note/" : "video/") + Id; }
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
            "awemeControl", "play_addr", "playAddr", "pay_info", "payInfo", "image_post_info", "imagePostInfo" };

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

        static bool Restricted(Map source)
        {
            if (source == null) return false;
            object value;
            foreach (string key in Restrict)
                if (source.TryGetValue(key, out value) && value != null)
                {
                    string flag = Text(value).Trim();
                    if (flag.Length != 0 && flag != "0" && !flag.Equals("false", StringComparison.OrdinalIgnoreCase)) return true;
                }
            foreach (string key in Permit)
                if (source.TryGetValue(key, out value) && value != null && !On(value)) return true;
            return false;
        }

        static bool Blocked(Map source)
        {
            if (source == null) return false;
            if (Restricted(source)) return true;
            object value;
            foreach (string key in Controls)
                if (source.TryGetValue(key, out value) && Restricted(value as Map)) return true;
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

        static IList Images(Map post)
        {
            foreach (var group in new[] { post, Get(post, "image_post_info", "imagePostInfo") as Map })
                if (group != null)
                    foreach (string key in new[] { "images", "image_infos", "imageInfos", "image_list", "imageList" })
                    {
                        var list = Get(group, key) as IList;
                        if (list != null && list.Count > 0) return list;
                    }
            return null;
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
                if (Blocked(map)) continue;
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
            if (String.IsNullOrWhiteSpace(json) || json.Length > Limit) throw new UserError(Invalid);
            Map root;
            try
            {
                var parser = new JavaScriptSerializer { MaxJsonLength = Limit, RecursionLimit = 64 };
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
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (object entry in list)
            {
                var post = entry as Map;
                string id = Get(post, "aweme_id", "awemeId") as string;
                if (id == null || !PostId.IsMatch(id) || !SameAuthor(Get(post, "author") as Map, expectedUser)) continue;
                var video = Get(post, "video") as Map;
                string type = Text(Get(post, "aweme_type", "awemeType"));
                if (type == "101" || type.Equals("live", StringComparison.OrdinalIgnoreCase) ||
                    Blocked(post) || Blocked(video) || !seen.Add(id)) continue;
                var images = Images(post);
                bool gallery = type == "68" || type == "150" || images != null;
                string title = (Get(post, "desc", "caption", "title") as string ?? "").Trim();
                page.Posts.Add(new ProfilePost {
                    Id = id, Title = title, IsGallery = gallery, Cover = Thumbnail(video, images),
                    Duration = gallery ? (images == null ? "图文" : images.Count + " 张") : Duration(video)
                });
            }
            return page;
        }
    }
}
