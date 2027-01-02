using System;
using System.Linq;
using ClipSave;

internal static class PostListTests
{
    const string Header = "# 拾映作品清单";
    const string A = "0000000000000000001";
    const string B = "0000000000000000002";
    const string C = "0000000000000000003";
    const string D = "0000000000000000004";
    const string Video = "https://www.douyin.com/video/" + A;
    const string Note = "https://www.douyin.com/note/" + B;
    const string Slides = "https://www.iesdouyin.com/share/slides/" + C + "/";
    const string Article = "https://www.douyin.com/article/" + D;
    const string Profile = "https://www.douyin.com/user/offline_user";
    const string Modal = Profile + "?from=share&amp;modal_id=" + D;
    const string Short = "https://v.douyin.com/test_offline/";
    static int n;

    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("Post list test failed: " + message);
        ++n;
    }

    static void Reject(string text)
    {
        try { PostList.Parse(text); }
        catch (UserError ex)
        {
            Check(ex.Message.Contains("直链") || ex.Message.Contains("32768"), "helpful validation error");
            return;
        }
        throw new Exception("Mixed input must not fall through to the first link: " + text.Substring(0, Math.Min(100, text.Length)));
    }

    public static int Main()
    {
        foreach (string input in new[] { null, "", "普通文字", Video, Modal, Note, Profile, Short,
            "复制这段分享文案\n" + Video + "！\n打开抖音观看", "#标签 " + Short + "\n作者分享" })
            Check(PostList.Parse(input) == null, "pass through normal share text");

        // The share app inserts short codes before or after the real link.
        // Exercise the same list-vs-single decision as the main window.
        foreach (string input in new[] {
            "2.31 t@x.QA 06/01 ABc:/ :2pm 示例视频 #旅行 " + Short + " 复制此链接，打开Dou音搜索，直接观看视频！",
            "3.12 :6pm DEf:/ 06/02 t@X.qq 示例视频 " + Short + " 复制此链接，打开Dou音搜索，直接观看视频！",
            "8.92 c@A.gb zTy:/ :8pm 07/24 一篇旅行文章 #示例 " + Short + " 复制此链接，打开Dou音搜索，直接观看视频！",
            "7.14 复制打开抖音，看看【示例的图文作品】风景 # A... " + Short + " gHi:/ 06/03 :8pm t@x.qq",
            "6.37 作品说明🤣 #图文 🐋\r\n" + Short + " 复制此链接，打开Dou音搜索，直接观看视频！ t@X.QQ 06/04 JKl:/ :5pm",
            "ABC:/\n" + Short + " xyz:/", "FFQ：／　" + Short + "。", "AbC:/复制打开抖音 " + Short,
            Short, "v.douyin.com/test_offline/" })
        {
            Check(PostList.Parse(input) == null, "share token must not open list");
            Check(Links.Extract(input).AbsoluteUri == Short, "short URL preserved");
        }
        foreach (string target in new[] { Video, Note, Slides, Profile, Article })
        {
            string text = "AbC:/ 04/19 一段分享文案 " + target + " xYz:/";
            Check(PostList.Parse(text) == null && Links.Extract(text).AbsoluteUri == target, "single direct URL with codes");
        }
        Check(PostList.Parse(Video + " 旅行 AbC:/\n" + Note + " 日落").Posts.Count == 2,
            "allow a share token in a list caption");
        Reject("AbC:/ " + Short + " 和 " + Short + " xYz:/");
        Reject("AbC:/ " + Short + " https://example.test/ xYz:/");
        Reject("AbC:/ " + Short + " v.douyin.com/second/ xYz:/");
        Reject("AbC:/ " + Short + " ftp://example.test/ xYz:/");
        Reject("AbC:/ " + Short + " https:/example.test/ xYz:/");

        var page = PostList.Parse("  " + Video + "?from=share，　第一条 #话题\r\n\r\n" +
            "【" + Note + "】\t图文  标题\n# 注释 " + Short + "\n" + Slides + "。\r" + Modal + "\n" + Video + " 重复");
        Check(!page.HasMore && String.IsNullOrEmpty(page.Cursor), "complete page");
        Check(page.Posts.Select(p => p.Id).SequenceEqual(new[] { A, B, C, D }), "deduplicate in input order");
        Check(page.Posts.Select(p => p.IsGallery).SequenceEqual(new[] { false, true, true, false }), "post type");
        Check(page.Posts[0].Title == "第一条 #话题" && page.Posts[1].Title == "图文  标题" &&
            page.Posts[2].Title.Contains(C), "titles and fallback");
        Check(page.Posts[3].Link == "https://www.douyin.com/video/" + D, "remove user and query parameters");
        Check(PostList.Parse(Video + "\n" + Video).Posts.Count == 1, "duplicates only");
        Check(PostList.Parse("\uFEFF" + Header + "\n# 注释\n  " + Note + " 单条图集 ").Posts.Single().Title == "单条图集",
            "marked single item");
        Check(PostList.Parse("http://douyin.com/video/" + A + "\n" + Note).Posts.Count == 2, "HTTP direct link");
        var articles = PostList.Parse(Video + "\n" + Article + "?from=share 旅行笔记\n" + Note).Posts;
        Check(articles.Count == 3 && articles[1].IsArticle && !articles[1].IsGallery &&
            articles[1].Title == "旅行笔记" && articles[1].Link == Article &&
            !articles[0].IsArticle && !articles[2].IsArticle, "article list links preserve type");
        string shared = "https://www.iesdouyin.com/share/video/" + D + "/";
        var duplicate = PostList.Parse(shared + "\n" + Video + "\n" + Article + " 旅途").Posts;
        Check(duplicate.Count == 2 && duplicate[0].Link == Article && duplicate[0].Title == "旅途" &&
            duplicate[1].Link == Video, "prefer explicit article link while deduplicating in order");
        Check(PostList.Parse(Article + "\n" + shared).Posts.Single().IsArticle, "preserve explicit article");

        foreach (string mixed in new[] {
            Short, Profile, "v.douyin.com/test_offline/", "www.douyin.com", "https://www.douyin.com/video/1234",
            "https://www.douyin.com/video/" + B + "/other", "https://v.douyin.com/video/" + B,
            "https://www.douyin.com/article/1234", "https://example.test/article/" + D,
            "https://www.douyin.com.evil.test/video/" + B, "https://evil.test/douyin.com/video/" + B,
            "https://www.douyin.com@evil.test/video/" + B, Profile + "?item_id=" + B,
            Profile + "?modal_id=" + A + "&modal_id=" + B, "分享文案 " + Note,
            Note + " 标题中有 https://example.test/", Note + " 标题 v.douyin.com/other/"
        })
            Reject(Video + "\n" + mixed);
        Reject(Video + " " + Note);
        Reject(Video + "，" + Short);
        Reject(Short + "\n" + Profile);
        Reject(Header + "\n# 空清单");
        Reject(Header + "\n" + Short);
        Reject(Header + "\n" + Video + " 另见 " + Note);
        Reject(Video + "\n" + Note + "\n不完整的一行");
        Reject(new string('a', 32769));
        Check(PostList.Parse((Video + "\n" + Note).PadRight(32768)).Posts.Count == 2, "limit inclusive");
        Console.WriteLine("Passed: " + n + " offline post list checks");
        return 0;
    }
}
