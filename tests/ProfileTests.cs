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
        Filter();
        Covers();
        Errors();
        Console.WriteLine("Profile tests passed.");
    }
}
