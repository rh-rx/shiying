using System;
using System.IO;
using System.Net;
using ClipSave;

internal static class ParserTests
{
    const string Id = "1234567890123456789";
    const string Other = "1234567890123456788";
    const string Prefix = "https://cdn.example/";
    const string Play = Prefix + "video.mp4?a=b+c&ratio=1080p";
    const string Save = Prefix + "download.mp4";
    const string V = "{\"aweme_id\":\"" + Id + "\",\"desc\":\"测试 } [ \\\"标题\\\"\",\"video\":{" +
        "\"play_addr\":{\"url_list\":[\"" + Play + "\",\"" + Play + "\"]},\"download_addr\":{\"url_list\":[\"" + Save + "\"]}," +
        "\"cover\":{\"url_list\":[\"https://cdn.example/poster.mp4\"]}}}";
    static int count;
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception("FAIL: " + name);
        ++count;
    }
    static void Main(string[] args)
    {
        string detail = "{\"aweme_detail\":" + V + "}";
        string list = "{\"videoInfoRes\":{\"item_list\":[" + V.Replace(Id, Other).Replace("example", "bad") + "," + V + "]}}";
        string router = "<html><script nonce=\"test\">window._ROUTER_DATA = {\"loaderData\":{\"video_(id)/page\":" +
            list.Replace("/", "\\u002F") + "}}; console.log('x')</script></html>";
        VideoInfo result = PageParser.Parse(router, Id);
        Check(result.Urls.Count == 1 && result.Urls[0] == Play, "mobile, no download copy, escaped slash, duplicate, recommendation");
        Check(result.Title == "测试 } [ \"标题\"", "title");
        Check(PageParser.Parse(detail, Id).Urls.Count == 1, "detail JSON");
        Check(PageParser.Parse(detail, Other).Urls.Count == 0, "other video");
        Check(PageParser.Parse(detail.Replace("download_addr", "unrelated").Replace(Play, Prefix + "sound.mp3"), Id).Urls.Count == 0, "audio");
        Check(PageParser.Parse(detail.Replace("\"video\":", "\"images\":[{}],\"video\":"), Id).Urls.Count == 0, "photo post");
        Check(PageParser.Parse(detail.Replace("\"video\":", "\"status\":{\"allow_download\":false},\"video\":"), Id).Urls[0] == Play, "playback without download button");
        result = PageParser.Parse(detail.Replace("\"video\":", "\"video_control\":{\"prevent_download\":true},\"video\":"), Id);
        Check(!result.Unavailable && result.Urls.Count == 1 && result.Urls[0] == Play, "public playback only");
        Check(PageParser.Parse("[{}]", Id).Urls.Count == 0 && !PageParser.Parse(V.Replace(Id, Other), Id).Unavailable, "empty");
        foreach (string f in new[] { "is_private", "is_delete", "need_login", "is_pay", "is_drm", "is_encrypted", "is_preview" })
        {
            var restricted = PageParser.Parse(detail.Replace("\"video\":", "\"status\":{\"" + f + "\":true},\"video\":"), Id);
            Check(restricted.Unavailable && restricted.Urls.Count == 0, "not publicly playable " + f);
        }
        foreach (string u in new[] { "playwm/?ratio=720p", "video?watermark=1", "api?wm=true", "video?is_water_mark=1", "video?logo_type=5", "file/%70laywm/", "v?watermark=%31" })
            Check(PageParser.Parse(detail.Replace(Play, Prefix + u), Id).Urls.Count == 0, "skip " + u);
        Check(PageParser.Parse(detail.Replace(Play, Prefix + "video?watermark=0"), Id).Urls.Count == 1, "explicit clean source");
        Check(PageParser.Parse(detail.Replace("\"url_list\"", "\"has_watermark\":true,\"url_list\""), Id).Urls.Count == 0, "metadata watermark");
        string key = "v0000000000000000000000000000001";
        string mobile = detail.Replace(Play, "https://aweme.snssdk.com/aweme/v1/playwm/?ratio=720p").Replace("\"play_addr\":{", "\"play_addr\":{\"uri\":\"" + key + "\",");
        var parent = PageParser.Parse(mobile, Id);
        Check(parent.Urls.Count == 1 && parent.Urls[0] == Playback.PublicStream(key), "normal public player with media id");
        Check(Playback.PublicStream("v0000000000000000000000000000001&x=1") == null, "invalid media id");
        string rate = "{\"width\":1920,\"height\":1080,\"bit_rate\":1000,\"play_addr\":{\"url_list\":[\"" + Play + "\"]}}";
        string rates = "{\"aweme_id\":\"" + Id + "\",\"video\":{\"bit_rate\":[" + rate + "," + rate.Replace("1000", "3000").Replace(Play, Prefix + "hi") + "]}}";
        Check(PageParser.Parse(rates, Id).Urls[0] == Prefix + "hi", "rank by bit rate at same resolution");
        Check(PageParser.Parse("<script>window._ROUTER_DATA = {\"aweme_id\":" + Id + "}}},</script>", Id).Urls.Count == 0, "malformed");
        Check(PageParser.Parse("<script>window._ROUTER_DATA = {\"aweme_id\":" + Id + ",\"test\":undefined," + list.Substring(1) + "</script>", Id).Urls.Count == 1, "invalid JS outside record");
        string pc = "{\"videoDetail\":{\"awemeId\":\"" + Id + "\",\"video\":{\"playAddr\":[{\"src\":\"" + Play + "\"}],\"bitRateList\":[{\"playAddr\":\"//cdn.example/alt\"}]}}}";
        result = PageParser.Parse("<script id='RENDER_DATA'>" + WebUtility.UrlEncode(pc) + "</script>", Id);
        Check(result.Urls.Count == 2 && result.Urls[0] == Play && result.Urls[1] == Prefix + "alt", "RENDER_DATA");
        string chunk = "<script>self.__pace_f.push([1,\"4:" + WebUtility.UrlEncode(pc) + "\"])</script>";
        Check(PageParser.Parse(chunk, Id).Urls[0] == Play, "pace");
        string jsonLd = "<script type=\"application/ld+json\">{\"@type\":\"VideoObject\",\"url\":\"https://www.douyin.com/video/" + Id + "\",\"contentUrl\":\"" + Play + "\"}</script>";
        Check(PageParser.Parse(jsonLd, Id).Urls[0] == Play, "JSON-LD");
        Check(PageParser.Parse(jsonLd.Replace(Id, Id + "9"), Id).Urls.Count == 0, "ID prefix");
        string og = "<meta property='og:url' content='https://www.douyin.com/video/" + Id + "'><meta content='" + Play.Replace("&", "&amp;") + "' property='og:video'>";
        Check(PageParser.Parse(og, Id).Urls[0] == Play, "OpenGraph");
        Check(PageParser.Parse(og, Other).Urls.Count == 0, "OpenGraph mismatch");
        Check(PageParser.Parse(og + "<script>" + detail.Replace("\"video\":", "\"videoControl\":{\"canPlay\":false},\"video\":") + "</script>", Id).Urls.Count == 0, "blocked OG");
        Check(PageParser.Parse(og + "<script>{\"aweme_id\":\"" + Id + "\",\"status\":{\"is_delete\":true}}</script>", Id).Unavailable, "removed video without media");
        if (args.Length == 2)
        {
            result = PageParser.Parse(File.ReadAllText(args[0]), args[1]);
            Console.WriteLine("Live sample: title chars {0}, links {1}, unavailable {2}", result.Title.Length, result.Urls.Count, result.Unavailable);
            foreach (string url in result.Urls)
            {
                var uri = new Uri(url);
                Console.WriteLine(uri.Host + " " + uri.AbsolutePath);
            }
            Check(result.Urls.Count > 0 && !result.Unavailable, "provided sample");
        }
        Console.WriteLine("OK: {0} parser checks", count);
    }
}
