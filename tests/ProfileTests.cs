using System;
using System.Globalization;
using System.Web.Script.Serialization;
using ClipSave;

internal static class ProfileTests
{
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    const string Expected = "synthetic-author";
    const string Jpeg = "https://test.douyinpic.com/cover.JPEG?size=small";
    const string Png = "https://test.douyinpic.com/cover.png";

    static string Id(int n) { return n.ToString("D19", CultureInfo.InvariantCulture); }

    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("Profile test failed: " + label);
    }

    static ProfilePage Read(params object[] entries)
    {
        return ProfileData.Parse(Json.Serialize(new { status_code = 0, aweme_list = entries }), Expected);
    }

    static void Reject(string text)
    {
        try { ProfileData.Parse(text, Expected); }
        catch (UserError error)
        {
            Check(error.InnerException == null && !error.ToString().Contains("private-test-value"), "redacted error");
            return;
        }
        throw new Exception("Unexpectedly accepted invalid page");
    }

    static void Posts()
    {
        string body = Json.Serialize(new {
            status_code = 0, has_more = true, max_cursor = 9007199254740993L,
            aweme_list = new object[] {
                new { aweme_id = Id(1), desc = "  测试作品  ", aweme_type = 0, images = new object[0],
                    image_infos = new object[0], image_post_info = new { images = new object[0] },
                    video = new { duration = 127, cover = new { url_list = new[] { Png, Jpeg } } } },
                new { aweme_id = Id(1), desc = "重复作品", aweme_type = 68 },
                new { aweme_id = Id(2), author = new { sec_uid = Expected }, video = new { duration = "9" } },
                new { aweme_id = Id(3), author = new { secUid = Expected }, video = new { duration = -1 } }
            },
            recommendations = new[] { new { aweme_id = Id(4) } }
        });
        var page = ProfileData.Parse("\uFEFF" + body, Expected);
        Check(page.HasMore && page.Cursor == "9007199254740993", "integer cursor precision");
        Check(page.Posts.Count == 3, "only distinct works from the top-level list");
        var first = page.Posts[0];
        Check(first.Title == "测试作品" && !first.IsGallery && first.Duration == "02:07", "video metadata");
        Check(first.Link == "https://www.douyin.com/video/" + Id(1) && first.Cover == Jpeg, "canonical video and JPEG");
        Check(page.Posts[1].Id == Id(2) && page.Posts[1].Duration == "00:09", "video seconds");
        Check(page.Posts[2].Id == Id(3) && page.Posts[2].Duration == "", "invalid duration");
    }

    static void Galleries()
    {
        var page = Read(
            new { aweme_id = Id(1), aweme_type = 68, video = new { duration = 42 } },
            new { aweme_id = Id(2), aweme_type = "150", images = new object[0] },
            new { aweme_id = Id(3), images = new object[] { new { url_list = new[] { Png } }, new { } } },
            new { aweme_id = Id(4), images = new object[0], image_infos = new[] { new { display_image = new { url_list = new[] { Jpeg } } } } },
            new { aweme_id = Id(5), image_post_info = new { images = new[] { new { is_live_photo = true, url_list = new[] { Jpeg } } } } });
        Check(page.Posts.Count == 5 && !page.HasMore, "gallery count");
        foreach (ProfilePost post in page.Posts)
            Check(post.IsGallery && post.Link == "https://www.douyin.com/note/" + post.Id, "canonical note");
        Check(page.Posts[0].Duration == "图文" && page.Posts[1].Duration == "图文", "unknown image count");
        Check(page.Posts[2].Duration == "2 张" && page.Posts[2].Cover == Png, "still preview");
        Check(page.Posts[3].Duration == "1 张" && page.Posts[3].Cover == Jpeg, "nested display image");
        Check(page.Posts[4].Duration == "1 张" && page.Posts[4].Cover == Jpeg, "live photo is a note");
    }

    static void Expect(ProfilePost post, PostKind kind, bool confirmed)
    {
        Check(post.Kind == kind && post.Confirmed == confirmed, "kind and certainty " + post.Id);
    }

    static void Kinds()
    {
        var still = new { url_list = new[] { Jpeg }, is_live_photo = false };
        var clip = new { play_addr = new { url_list = new[] { "https://test.douyinvod.com/clip.mp4" } } };
        var posts = Read(
            new { aweme_id = Id(1), aweme_type = 0 },
            new { aweme_id = Id(2), is_video_hint = true },
            new { aweme_id = Id(3), aweme_type = 999, text = "文章", desc = "#视频 #图文 #实况", video = new { cover = Jpeg } },
            new { aweme_id = Id(4), is_gallery_hint = true, is_video_hint = true },
            new { aweme_id = Id(5), aweme_type = 68, video = clip, images = new[] { still, still } },
            new { aweme_id = Id(6), images = new object[] { still, new { url_list = new[] { Jpeg } } } },
            new { aweme_id = Id(7), aweme_type = 0, images = new object[] { still, new { video = clip } } },
            new { awemeId = Id(8), imageData = new { imageList = new[] { new { livePhotoType = 1 } } } },
            new { awemeId = Id(9), imagePostInfo = new { images = new[] { new { isLive = true } } } },
            new { aweme_id = Id(10), images = new[] { still }, image_infos = new[] {
                new { resolution_log_param = new { video_source_width = 1280, video_source_height = 720 } } } },
            new { aweme_id = Id(11), images = new object[] { new { livePhotoType = "$undefined", video = "$undefined" },
                new { live_photo_info = new { } }, new { video = new { is_audio = true, play_addr = clip.play_addr } } } },
            new { awemeId = Id(12), textPostInfo = new { content = "独立文字" } },
            new { aweme_id = Id(13), is_text_post = 1 },
            new { aweme_id = Id(14), text_post_info = new { }, text = "普通字段", desc = "文字" },
            new { aweme_id = Id(15), filter_reason = "long_article_low_version", is_video_hint = true },
            new { awemeId = Id(16), awemeType = 163, images = new[] { new { livePhotoType = 1 } } },
            new { aweme_id = Id(17), video = clip },
            new { aweme_id = Id(18), video = new { play_addr = new { } } },
            new { aweme_id = Id(19), aweme_type = 150, has_live_photo = false },
            new { aweme_id = Id(20), is_text_post = true, text_post_info = new { status = new { is_private = true } } },
            new { aweme_id = Id(21), image_data = new { is_pay = true, images = new[] { still } } }).Posts;
        Check(posts.Count == 19, "retain unknowns, exclude restricted text and photos");
        Expect(posts[0], PostKind.Video, true);
        Expect(posts[1], PostKind.Video, false);
        Expect(posts[2], PostKind.Other, false);
        Expect(posts[3], PostKind.Gallery, false);
        Expect(posts[4], PostKind.Gallery, true);
        Expect(posts[5], PostKind.Gallery, false);
        for (int i = 6; i < 10; ++i)
        {
            Expect(posts[i], PostKind.LivePhoto, i != 9);
            Check(posts[i].IsGallery && posts[i].Link.Contains("/note/"), "live photo routes to note");
        }
        Expect(posts[10], PostKind.Gallery, false);
        Expect(posts[11], PostKind.Text, true);
        Expect(posts[12], PostKind.Text, true);
        Expect(posts[13], PostKind.Other, false);
        Expect(posts[14], PostKind.Article, true);
        Expect(posts[15], PostKind.Article, true);
        Expect(posts[16], PostKind.Video, true);
        Expect(posts[17], PostKind.Other, false);
        Expect(posts[18], PostKind.Gallery, true);
        Check(posts[2].Link.Contains("/video/") && posts[11].Link.Contains("/video/"), "generic share fallback");
    }

    static void StandaloneText()
    {
        var card = new { is_new_text_mode = 1, url_list = new[] { Jpeg } };
        var live = new { is_new_text_mode = 1, live_photo_type = 1 };
        var clip = new { url_list = new[] { "https://test.douyinvod.com/clip.mp4" } };
        var text = new { content = "独立文字" };
        var posts = Read(
            new { aweme_id = Id(1), is_text_only = 1, images = new object[0], is_video_hint = true,
                video = new { duration = 0, cover = Jpeg, play_addr = new { url_list = new string[0] } } },
            new { awemeId = Id(2), textPostInfo = text, video = new { cover = Png, playAddr = "$undefined" } },
            new { aweme_id = Id(3), aweme_type = "text" },
            new { aweme_id = Id(4), aweme_type = 68, is_new_text_mode = 1, images = new[] { card },
                desc = "#抖音能直接发文字啦", video = new { duration = 0, play_addr = new { } } },
            new { aweme_id = Id(5), is_text_post = 1, images = new[] { card }, text_post_info = text },
            new { aweme_id = Id(6), aweme_type = "text", image_post_info = new { images = new object[] { card, live } } },
            new { awemeId = Id(7), awemeType = 163, isTextOnly = true, images = new[] { live } },
            new { aweme_id = Id(8), aweme_type = 0, text_post_info = text },
            new { awemeId = Id(9), isTextPost = true, video = new { playAddr = clip } },
            new { aweme_id = Id(10), is_text_only = true, video = new { bit_rate = new[] { new { play_addr = clip } } } },
            new { aweme_id = Id(11), is_new_text_mode = 1, desc = "纯文字", text = "文案" },
            new { aweme_id = Id(12), is_new_text_mode = 0, images = new[] { new { is_new_text_mode = 0 } } },
            new { aweme_id = Id(13), text_post_info = new { content = "带图", images = new[] { card } } },
            new { aweme_id = Id(14), text_post_info = new { content = "有视频", video = new { play_addr = clip } } },
            new { aweme_id = Id(15), aweme_type = 150, is_text_post = 1 }).Posts;
        for (int i = 0; i < 3; ++i) Expect(posts[i], PostKind.Text, true);
        Expect(posts[3], PostKind.Gallery, false);
        Check(posts[3].Link.Contains("/note/") && posts[3].Duration == "1 张", "text card stays an image");
        Expect(posts[4], PostKind.Gallery, false);
        Expect(posts[5], PostKind.LivePhoto, true);
        Expect(posts[6], PostKind.Article, true);
        for (int i = 7; i < 10; ++i) Expect(posts[i], PostKind.Video, true);
        Expect(posts[10], PostKind.Other, false);
        Expect(posts[11], PostKind.Gallery, false);
        Expect(posts[12], PostKind.Gallery, false);
        Expect(posts[13], PostKind.Video, true);
        Expect(posts[14], PostKind.Gallery, false);

        var overlap = Read(
            new { aweme_id = Id(1), is_text_post = true }, new { aweme_id = Id(1), images = new[] { card } },
            new { aweme_id = Id(2), images = new[] { card } }, new { aweme_id = Id(2), is_text_only = true },
            new { aweme_id = Id(3), is_text_only = true }, new { aweme_id = Id(3), images = new[] { live } },
            new { aweme_id = Id(4), aweme_type = 0 }, new { aweme_id = Id(4), is_text_only = true },
            new { aweme_id = Id(5), is_video_hint = true }, new { aweme_id = Id(5), is_text_only = true }).Posts;
        Expect(overlap[0], PostKind.Gallery, false);
        Expect(overlap[1], PostKind.Gallery, false);
        Expect(overlap[2], PostKind.LivePhoto, true);
        Expect(overlap[3], PostKind.Video, true);
        Expect(overlap[4], PostKind.Text, true);
    }

    static void Overlap()
    {
        var posts = Read(
            new { aweme_id = Id(1), desc = "第一条", is_video_hint = true },
            new { aweme_id = Id(2) },
            new { aweme_id = Id(1), aweme_type = 68, images = new[] { new { live_photo_type = 1 } } },
            new { aweme_id = Id(2), aweme_type = 163, author = new { sec_uid = "other" } },
            new { aweme_id = Id(1), aweme_type = 0 }).Posts;
        Check(posts.Count == 2 && posts[0].Title == "第一条", "deduplication keeps original order");
        Expect(posts[0], PostKind.LivePhoto, true);
        Expect(posts[1], PostKind.Other, false);
        Check(!posts[1].MergeKind(posts[0]), "do not reclassify another post");
        Check(posts[1].ApplyKind(PostKind.Video, false), "tentative video");
        var article = new ProfilePost { Id = Id(2), IsArticle = true };
        Check(posts[1].MergeKind(article) && !posts[1].MergeKind(article), "update once");
        Check(!posts[1].MergeKind(new ProfilePost { Id = Id(2), Kind = PostKind.Video }), "no downgrade");
        Expect(posts[1], PostKind.Article, true);
    }

    static void Metadata()
    {
        string id = Id(1);
        var body = Json.Serialize(new { awemeList = new object[] {
            new { awemeId = id, isTextOnly = true, author = new { secUid = Expected } },
            new { awemeId = Id(2), awemeType = 163, author = new { secUid = "other" } }
        } });
        var page = ProfileData.ParseMetadata(body + new string(' ', 4 * 1024 * 1024), Expected);
        Check(page.Posts.Count == 1, "large desktop metadata still checks author");
        Expect(page.Posts[0], PostKind.Text, true);
        bool confirmed;
        var detail = PageParser.Parse(body, id);
        Check(ProfileData.Classify(detail.MatchedPost, out confirmed) == PostKind.Text && confirmed,
            "explicit text from matching detail");
        var filter = PageParser.Parse(Json.Serialize(new { aweme_id = id, filter_reason = "long_article_low_version" }), id);
        Check(ProfileData.Classify(filter.MatchedPost, out confirmed) == PostKind.Article && confirmed,
            "mobile article hint");
        Check(PageParser.Parse(body, Id(3)).MatchedPost == null, "another post cannot supply metadata");
        Check(PageParser.Parse(Json.Serialize(new { id = id, video = new { duration = 2 } }), id).MatchedPost == null,
            "generic ID cannot supply metadata");
        var blocked = PageParser.Parse(Json.Serialize(new object[] {
            new { aweme_id = id, aweme_type = 0 }, new { aweme_id = id, status = new { is_private = true } }
        }), id);
        Check(blocked.Unavailable && blocked.MatchedPost == null, "discard previously matched restricted record");
        Check(ProfileData.Classify(null, out confirmed) == PostKind.Other && !confirmed, "no metadata stays unknown");
    }

    static void Articles()
    {
        var page = Read(
            new { aweme_id = Id(1), aweme_type = 163, desc = "长文", video = new { duration = 8 } },
            new { aweme_id = Id(2), desc = "简介", article_info = new { article_id = Id(2), article_title = "  文章标题  " },
                images = new[] { Png } },
            new { awemeId = Id(3), articleInfo = new { articleId = Id(3) } },
            new { awemeId = Id(4), articleInfo = new { articleTitle = "只有标题" } },
            new { aweme_id = Id(5), is_long_article = true, aweme_type = 68 },
            new { aweme_id = Id(6), article_info = new { }, desc = "文章", text = "文字标题" },
            new { aweme_id = Id(7), article_info = new { article_id = Id(8), article_title = "别的作品" }, desc = "原视频" },
            new { aweme_id = Id(8), aweme_type = 163, article_info = new { status = new { is_private = true } } },
            new { aweme_id = Id(9), article_info = new { article_id = Id(9), is_paid_content = true } });
        Check(page.Posts.Count == 7, "article access filters");
        for (int i = 0; i < 5; ++i)
        {
            var post = page.Posts[i];
            Check(post.IsArticle && !post.IsGallery && post.Link == "https://www.douyin.com/article/" + post.Id,
                "canonical article, including articles with images");
            Check(post.Duration == "", "no misleading video duration for articles");
        }
        Check(page.Posts[0].Title == "长文" && page.Posts[1].Title == "文章标题" && page.Posts[1].Cover == Png,
            "prefer article title, fall back to caption");
        Check(!page.Posts[5].IsArticle && !page.Posts[6].IsArticle && page.Posts[6].Title == "原视频",
            "ignore unrelated metadata and ordinary text fields");
    }

    static void Filter()
    {
        var page = Read(null, 0, new { }, new { aweme_id = new string('1', 14) },
            new { aweme_id = new string('1', 22) }, new { aweme_id = Id(1) + "\n" },
            new { aweme_id = new string('１', 19) }, new { aweme_id = 100000000000000L },
            new { aweme_id = Id(2), author = new { sec_uid = "other" } },
            new { aweme_id = Id(3), author = new { secUid = Expected.ToUpperInvariant() } },
            new { aweme_id = Id(4), author = new { sec_uid = Expected, secUid = "other" } },
            new { aweme_id = Id(5), status = new { is_delete = true } },
            new { aweme_id = Id(6), private_status = 2 },
            new { aweme_id = Id(7), status = new { isPrivate = "true" } },
            new { aweme_id = Id(8), is_pay = "1" },
            new { aweme_id = Id(9), isPaidContent = true },
            new { aweme_id = Id(10), video = new { is_encrypted = 1 } },
            new { aweme_id = Id(11), video = new { play_addr = new { isDrm = true } } },
            new { aweme_id = Id(12), aweme_control = new { can_play = false } },
            new { aweme_id = Id(13), videoControl = new { allowPlay = 0 } },
            new { aweme_id = Id(14), is_public = 0 },
            new { aweme_id = Id(15), is_live = true }, new { aweme_id = Id(16), aweme_type = 101 },
            new { aweme_id = Id(17), image_post_info = new { is_private = true, images = new[] { Png } } },
            new { aweme_id = Id(18), need_login = true },
            new { aweme_id = new string('1', 15), status = new { private_status = 0, is_delete = false } },
            new { aweme_id = new string('2', 21), video_control = new { allow_play = true, allow_download = false } });
        Check(page.Posts.Count == 2 && page.Posts[0].Id.Length == 15 && page.Posts[1].Id.Length == 21, "access and ID filters");
    }

    static void Covers()
    {
        string[] bad = {
            "https://example.invalid/r.jpg", "https://douyinpic.com.example.invalid/r.jpg",
            "https://127.0.0.1/r.jpg", "http://test.douyinpic.com/r.jpg", "file:///r.jpg",
            "https://name@test.douyinpic.com/r.jpg", "https://test.douyinpic.com:8080/r.jpg",
            "https://test.douyinpic.com/r.jpg?watermark=1", "https://test.douyinpic.com/r.mp4",
            "https://test.douyinpic.com/r.svg", "//test.douyinpic.com/r.jpg", null
        };
        var page = Read(
            new { aweme_id = Id(1), video = new { cover = new { url_list = bad } } },
            new { aweme_id = Id(2), video = new { cover = new { url_list = bad } }, images = new[] { Jpeg } },
            new { aweme_id = Id(3), video = new { cover = new { url_list = new[] { bad[0], Png } } } });
        Check(page.Posts.Count == 3 && page.Posts[0].Cover == "", "unsafe previews discarded");
        Check(page.Posts[1].Cover == Jpeg && page.Posts[2].Cover == Png, "safe cover fallbacks");
    }

    static void Errors()
    {
        Reject(null);
        Reject("");
        Reject("{\"private-test-value\":");
        Reject("{\"status_code\":123,\"status_msg\":\"private-test-value\",\"aweme_list\":[]}");
        Reject("[]");
        Reject("{}");
        Reject("{\"aweme_list\":{}}");
        Reject(new string('[', 100) + new string(']', 100));
        Reject("{\"aweme_list\":[],\"padding\":\"" + new string('x', 4 * 1024 * 1024) + "\"}");
        foreach (string cursor in new[] { "", "0", "00", "-1", "1&next=2", "2\n", new string('1', 22) })
        {
            var page = ProfileData.Parse(Json.Serialize(new { has_more = 1, max_cursor = cursor, aweme_list = new object[0] }), Expected);
            Check(!page.HasMore && page.Posts.Count == 0, "invalid cursor stops pagination");
        }
        var more = ProfileData.Parse("{\"aweme_list\":[],\"has_more\":1,\"max_cursor\":\"12\"}", Expected);
        Check(more.HasMore && more.Cursor == "12", "string cursor");
    }

    public static void Main()
    {
        Posts();
        Galleries();
        Articles();
        Kinds();
        StandaloneText();
        Overlap();
        Metadata();
        Filter();
        Covers();
        Errors();
        Console.WriteLine("Profile tests passed.");
    }
}
