using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Web.Script.Serialization;
using ClipSave;

internal static class PhotoParserTests
{
    const string Id = "0000000000000000001";
    const string Other = "0000000000000000002";
    const string Pic = "https://cdn.example/a~tplv-dy-lqen-new:1080:1440:q80.webp?sig=x+y";
    const string Second = "https://cdn.example/b.jpg";
    const string Video = "https://cdn.example/live.mp4";
    const string Key = "v0000000000000000000000000000001";
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static int count;

    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception("FAIL: " + name);
        ++count;
    }

    static VideoInfo Parse(object item) { return PageParser.Parse(Json.Serialize(item), Id); }
    static object Album(params object[] items) { return new { aweme_id = Id, images = items }; }

    static string Push(string text)
    {
        return "<script>self.__pace_f.push(" + Json.Serialize(new object[] { 1, text }) + ")</script>";
    }

    static string Note(object detail, string owner = Id, int status = 0)
    {
        return "7:[\"$\",\"$L2\",null,\n" + Json.Serialize(new {
            awemeId = owner, aweme = new { statusCode = status, detail = detail }, statusCode = 0
        }) + "]\n";
    }

    static void CheckDesktop()
    {
        string alt = Video + "?quality=low";
        string first = Video + "?q=high&sig=a+b";
        string second = Video + "?q=high&sig=second";
        var detail = new { awemeId = Id, awemeType = 68, desc = "桌面 } \\ \" 示例",
            video = new { playAddr = new[] { new { src = "https://cdn.example/slideshow.mp4" } } },
            images = new object[] {
                new { uri = "photo-a", urlList = new[] { Pic }, livePhotoType = 1, video = new {
                    uri = Key, width = 960, height = 1280, playAddr = new[] { new { src = first }, new { src = second } },
                    bitRateList = new[] { new { width = 480, height = 640, format = "mp4", playAddr = new[] { new { src = alt } } } }
                } },
                new { uri = "photo-b", urlList = new[] { Second }, livePhotoType = "$undefined", video = "$undefined" },
                new { uri = "photo-c", video = new { playAddr = new object[] {
                    new { src = Video, mimeType = "audio/mp4" }, new { src = "https://cdn.example/a.m4a" },
                    new { src = "https://cdn.example/b.heic" }, new { src = "https://cdn.example/partial.m3u8" }
                } } }
            } };
        string body = "0:[\"$\",\"$L1\",null,{}]\n" + Note(detail) + "a:[\"other\"]\n";
        int split = body.IndexOf(Id, StringComparison.Ordinal) + 8;
        int cut = body.LastIndexOf(Id, StringComparison.Ordinal) + 2;
        string html = Push(body.Substring(0, split)) + Push(body.Substring(split, cut-split)) + Push(body.Substring(cut));
        var info = PageParser.Parse(html, Id);
        Check(info.IsGallery && info.Title == detail.desc && info.Photos.Count == 3 && info.Urls.Count == 0,
            "multi-record desktop frames with split IDs and JS escapes");
        var clips = info.Photos[0].Motion;
        Check(clips.SequenceEqual(new[] { first, second, alt, Playback.PublicStream(Key) }), "all direct sources before fallback ID");
        Check(info.Photos[0].Images.Single() == Pic && info.Photos.Skip(1).All(p => !p.IsLive && p.Motion.Count == 0),
            "undefined and non-video variants ignored");
        var simpler = Parse(Album(new { uri = "photo-a", live_photo_video_id = Key }));
        Check(PhotoInfo.Merge(simpler.Photos, info.Photos)[0].Motion.SequenceEqual(clips), "CDN priority survives merge");
        Check(PageParser.Parse(Push(Note(detail, Other)), Id).Photos.Count == 0, "reject mismatched desktop envelope");
        Check(PageParser.Parse(Push(Note(new { awemeId = Other, images = detail.images })), Id).Photos.Count == 0,
            "reject mismatched nested post");
        var denied = PageParser.Parse(Push(Note(detail, Id, -1)), Id);
        Check(denied.Unavailable && denied.Photos.Count == 0, "desktop status restriction");
        info = Parse(Album(new { resolution_log_param = new { video_source_width = 1920, video_source_height = 1440 } },
            new { resolutionLogParam = new { videoPublishWidth = 1280, videoPublishHeight = 720 } },
            new { resolution_log_param = new { video_source_width = 720, video_publish_height = 1280 } },
            new { resolution_log_param = new { video_source_width = 720, video_source_height = 0 } }));
        Check(info.Photos.Select(p => p.IsLive).SequenceEqual(new[] { true, true, false, false }) &&
            info.Photos.All(p => p.Motion.Count == 0), "paired video dimensions imply a hint, not a playable clip");
    }

    static void CheckMerge()
    {
        var a = new { uri = "a", url_list = new[] { Second }, width = 480, height = 640 };
        var aFull = new { uri = "a", url_list = new[] { Pic, Second }, width = 1080, height = 1440 };
        var aLive = new { uri = "a", video = new { play_url = new { url_list = new[] { Video } } } };
        var b = new { uri = "b", url_list = new[] { Second } };
        var bLive = new { uri = "b", motion = new { playUrl = Video } };
        var c = new { uri = "c", url_list = new[] { Second } };
        var small = Album(aLive);
        var all = Album(b, aFull, c);
        foreach (var input in new[] { new[] { small, all }, new[] { all, small } })
        {
            var photos = Parse(input).Photos;
            Check(photos.Select(p => p.Key).SequenceEqual(new[] { "b", "a", "c" }) &&
                photos[1].Motion.Single() == Video && photos[1].Images.First() == Pic, "keep longer list, match unique keys");
        }
        var merged = PhotoInfo.Merge(Parse(Album(a, b)).Photos, Parse(Album(bLive, aFull)).Photos);
        Check(merged[0].Key == "a" && merged[0].Width == 1080 && merged[0].Height == 1440 &&
            merged[0].Images.SequenceEqual(new[] { Pic, Second }) && merged[1].Motion.Single() == Video,
            "keep first order, larger still and deduplicated alternates");
        var otherVideo = Video + "?alt=1";
        var duplicate = new { uri = "a", motion = new { playUrl = otherVideo } };
        merged = Parse(new[] { Album(aLive, b), Album(duplicate, c) }).Photos;
        Check(merged[0].Motion.SequenceEqual(new[] { Video, otherVideo }) && !merged[1].IsLive, "same key candidates");
        merged = Parse(new[] { Album(a, a, b), Album(bLive, aLive, c) }).Photos;
        Check(!merged[0].IsLive && merged[1].Motion.Single() == Video && merged[2].Motion.Single() == Video,
            "repeated target keys only match same index");
        merged = Parse(new[] { Album(b, a, c), Album(aLive, c, duplicate) }).Photos;
        Check(merged.All(p => !p.IsLive), "no reordered matches to ambiguous source keys");
        merged = Parse(new[] { Album(a, a, b), Album(aLive, duplicate) }).Photos;
        Check(merged[0].Motion.Single() == Video && merged[1].Motion.Single() == otherVideo, "aligned duplicates across unequal lengths");
        var noKey = new { motion = new { play_url = Video } };
        merged = Parse(new[] { Album(noKey), Album(b, a) }).Photos;
        Check(merged.All(p => !p.IsLive), "no position fallback for unequal lengths");
        merged = Parse(new[] { Album(noKey, b), Album(a, b) }).Photos;
        Check(merged[0].Key == "a" && merged[0].Motion.Single() == Video, "missing key same slot");
        merged = Parse(new[] { Album(new {}, a), Album(aLive, new {}) }).Photos;
        Check(!merged[0].IsLive && merged[1].Motion.Single() == Video, "unique match cannot be reused by empty key");
        var blocked = Album(new { uri = "b", status = new { is_private = true } },
            new { uri = "a", video = new { playUrl = new { need_login = true } } });
        var publicData = Album(new { uri = "a", url_list = new[] { Pic }, motion = new { play_url = Video } },
            new { uri = "b", url_list = new[] { Second }, live_photo_video_id = Key }, c);
        foreach (var records in new[] { new[] { blocked, publicData }, new[] { publicData, blocked } })
        {
            merged = Parse(records).Photos;
            Check(merged[0].MotionRestricted && merged[0].Images.Single() == Pic && merged[0].Motion.Count == 0 &&
                merged[1].Restricted && merged[1].Images.Count == 0 && merged[1].Motion.Count == 0 &&
                merged[2].Images.Single() == Second, "restricted post entries win both orders");
            merged = PhotoInfo.Merge(merged, Parse(publicData).Photos);
            Check(merged[0].Motion.Count == 0 && merged[1].Images.Count == 0 && merged[1].Motion.Count == 0,
                "restrictions survive third source");
        }
        merged = Parse(Album(new { motion = new { duration = 0 } }, new { video = new { play_url = "https://cdn.example/music.mp3" } },
            new { video = new { is_audio = true, playUrl = Video } }, new { livePhotoInfo = new {} })).Photos;
        Check(merged.All(p => !p.IsLive && p.Motion.Count == 0), "no motion from audio or empty metadata");
    }

    static void CheckQuality()
    {
        const string high = Video + "?quality=high", mid = Video + "?quality=mid";
        const string best = Video + "?quality=best", large = Second + "?large=1";
        var lowPage = Album(new { uri = "x", width = 360, height = 640, url_list = new[] { Second },
            resolution_log_param = new { image_source_width = 5712, image_source_height = 4284,
                video_source_width = 1920, video_source_height = 1440 },
            video = new { width = 360, height = 640, play_addr = new { url_list = new[] { Video } } } });
        var highPage = Album(new { uri = "x", width = 1200, height = 1600, urlList = new[] { large },
            video = new { uri = Key, width = 720, height = 960, playAddrSize = 230000,
                playAddr = new[] { new { src = high } },
                originalPlayAddr = new { width = 1080, height = 1920, urlList = new[] { best } },
                bitRateList = new object[] {
                    new { width = 720, height = 960, bitRate = 320000, dataSize = 123000, playAddr = mid },
                    new { width = 720, height = 960, bitRate = 800000, playAddr = high }
                } } });
        foreach (var order in new[] { new[] { lowPage, highPage }, new[] { highPage, lowPage } })
        {
            var merged = PhotoInfo.Merge(Parse(order[0]).Photos, Parse(order[1]).Photos);
            var photo = merged.Single();
            Check(photo.Images.SequenceEqual(new[] { large, Second }) &&
                photo.RankOf(Second, false).Width == 360 && photo.RankOf(large, false).Height == 1600,
                "all still candidates retain independent dimensions after merging");
            Check(photo.Motion.SequenceEqual(new[] { best, high, mid, Video, Playback.PublicStream(Key) }) &&
                photo.RankOf(best, true).Native && photo.RankOf(Video, true).Width == 360,
                "rank all motion sources across pages by original flag, pixels and bitrate");
            Check(photo.RankOf(high, true).BitRate == 800000 && photo.RankOf(high, true).Bytes == 230000,
                "same URL combines primary size and stream bitrate");
            Check(photo.ImageSourceWidth == 5712 && photo.ImageSourceHeight == 4284 &&
                photo.VideoSourceWidth == 1920 && photo.VideoSourceHeight == 1440 &&
                photo.Width == 1200 && photo.Height == 1600, "capture dimensions independent of media variants");
            var richer = Album(new { uri = "x", resolutionLogParam = new { imageSourceWidth = 4000,
                imageSourceHeight = 3000, videoSourceWidth = 3840, videoSourceHeight = 2160 },
                video = new { play_addr = new { width = 720, height = 960,
                    bit_rate = 800000, data_size = 350000, url_list = new[] { mid } } } });
            var third = PhotoInfo.Merge(merged, Parse(richer).Photos).Single();
            Check(third.Motion.SequenceEqual(new[] { best, mid, high, Video, Playback.PublicStream(Key) }) &&
                third.RankOf(mid, true).Bytes == 350000 && photo.RankOf(mid, true).Bytes == 123000,
                "third page promotes a duplicate by size without mutating earlier records");
            Check(third.ImageSourceWidth == 5712 && third.ImageSourceHeight == 4284 &&
                third.VideoSourceWidth == 3840 && third.VideoSourceHeight == 2160,
                "choose intact source dimension pairs for each media type");
        }

        var snake = Parse(Album(new { video = new { uri = Key, width = 720, height = 960,
            bit_rate = 400000, play_addr = Video, bit_rate_list = new[] {
                new { width = 1080, height = 1440, real_bitrate = 900000, play_addr = high } } } })).Photos.Single();
        Check(snake.Motion.SequenceEqual(new[] { high, Video, Playback.PublicStream(Key) }) &&
            snake.RankOf(high, true).BitRate == 900000 && !snake.RankOf(Playback.PublicStream(Key), true).Native,
            "a primary bitrate cannot hide the higher ladder or promote the generated fallback");

        var q75 = Pic.Replace(":q80.", ":q75.");
        var q80 = Pic;
        var p = Parse(new[] {
            Album(new { uri = "q", width = 1080, height = 1440, urlList = new[] { q75 } }),
            Album(new { uri = "q", width = 1080, height = 1440, urlList = new[] { q80 } }),
            Album(new { uri = "q", width = 2400, height = 3200, urlList = new[] { large } })
        }).Photos.Single();
        Check(p.Images.SequenceEqual(new[] { large, q80, q75 }) && p.RankOf(q80, false).ImageQuality == 80 &&
            p.RankOf(q75, false).ImageQuality == 75, "template quality breaks ties only after pixels");
        var original = Parse(Album(new { uri = "q", originalImage = new { urlList = new[] { q75 } } }));
        var combined = PhotoInfo.Merge(new System.Collections.Generic.List<PhotoInfo> { p }, original.Photos).Single();
        Check(combined.Images.First() == q75 && combined.RankOf(q75, false).Native && combined.Width == 1080,
            "original URL annotation augments existing dimensions");
        p = Parse(Album(new { uri = "unavailable", url_list = new[] { Pic.Replace(":q80.", ":q999.") },
            resolutionLogParam = new { imageSourceWidth = 99999999, imageSourceHeight = 1280,
                videoSourceWidth = 720, videoPublishHeight = 960 } })).Photos.Single();
        Check(p.ImageSourceWidth == 0 && p.ImageSourceHeight == 0 && p.VideoSourceWidth == 0 &&
            p.VideoSourceHeight == 0 && !p.IsLive && p.RankOf(p.Images[0], false).ImageQuality == 0,
            "bad dimensions and unrelated fields cannot supply source metadata");
    }

    static void Main(string[] args)
    {
        CheckQuality();
        CheckMerge();
        CheckDesktop();
        var first = new {
            uri = "image-key", width = 1080, height = 1440, clip_type = 2,
            url_list = new[] { Pic, Pic, Second }, download_url_list = new[] { "https://cdn.example/download.jpg" }
        };
        var live = new {
            url_list = new[] { Second }, width = 2000, height = 3000,
            video = new { width = 720, height = 1280, play_addr = new { url_list = new[] { Video } } }
        };
        var mobile = new {
            aweme_id = Id, aweme_type = 2, desc = "相册 🌳", images = new object[] { first, null, live, first, new {} },
            music = new { play_url = new { url_list = new[] { "https://cdn.example/music.mp3" } } },
            video = new { play_addr = new { uri = Key, url_list = new[] { "https://cdn.example/slideshow.mp4" } } }
        };
        var recommendation = new { aweme_id = Other, images = new[] { live } };
        string data = Json.Serialize(new { loaderData = new { note = new { videoInfoRes = new {
            item_list = new object[] { recommendation, mobile }
        } } } });
        string script = "<script>window._ROUTER_DATA = " + data.Replace("/", "\\u002F") + ";</script>";
        var info = PageParser.Parse(script + script, Id);
        Check(info.IsGallery && info.Photos.Count == 5 && info.Title == mobile.desc, "mobile, repeated script, unrelated post");
        Check(info.Urls.Count == 0 && info.Photos[0].Motion.Count == 0 && !info.Photos[0].IsLive, "ignore soundtrack and slideshow");
        Check(info.Photos[0].Images.SequenceEqual(new[] { Pic, Second }), "preserve signed URLs, no download copies");
        Check(info.Photos[0].Width == 1080 && info.Photos[0].Height == 1440 && info.Photos[0].Key == "image-key", "image metadata");
        Check(info.Photos[1].Images.Count == 0 && info.Photos[4].Images.Count == 0 && info.Photos[3].Images[0] == Pic, "holes and repeats");
        Check(info.Photos[2].IsLive && info.Photos[2].Motion.SequenceEqual(new[] { Video }), "per-photo video");
        Check(info.Photos[2].Height == 3000 && info.Photos[2].Width == 2000, "distinct still and video dimensions");
        Check(!Parse(recommendation).IsGallery, "exact ID");
        Check(!Parse(new { id = Id, images = new[] { live } }).IsGallery, "unrelated generic id");
        Check(!Parse(new { aweme_id = Other, itemId = Id, images = new[] { live } }).IsGallery, "conflicting item id");
        var details = new { aweme_details = new object[] { recommendation, new {
            aweme_id = Id, aweme_type = 0, images = new object[] {
                first, new { live_photo_video_id = Key, url_list = new[] { Pic } }, new { live_photo_type = 1 }
            }
        } } };
        info = Parse(details);
        Check(info.IsGallery && info.Photos.Count == 3 && !info.Photos[0].IsLive, "slides detail");
        Check(info.Photos[1].IsLive && info.Photos[1].Motion.SequenceEqual(new[] { Playback.PublicStream(Key) }), "live ID");
        Check(info.Photos[2].IsLive && info.Photos[2].Motion.Count == 0, "live flag without playable address");
        var desktop = new { awemeDetail = new { awemeId = Id, awemeType = 68, images = new object[0],
            imageInfos = new object[] {
                new { imageId = "a", displayImage = new { width = 200, height = 300, urlList = new[] { Second } },
                    originalImage = new { width = 1200, height = 1800, urlList = new[] { Pic } },
                    livePhotoInfo = new { video = new { playAddr = new[] { new { src = Video } } } } },
                new { livePhotoVideoId = Key, urlList = new[] { "//cdn.example/b.jpg" } }
            }
        } };
        info = PageParser.Parse("<script id='RENDER_DATA'>" + WebUtility.UrlEncode(Json.Serialize(desktop)) + "</script>", Id);
        Check(info.IsGallery && info.Photos.Count == 2, "desktop imageInfos");
        Check(info.Photos[0].Images.First() == Pic && info.Photos[0].Width == 1200 && info.Photos[0].Key == "a", "original size first");
        Check(info.Photos[0].Motion.Single() == Video && info.Photos[1].Motion.Single() == Playback.PublicStream(Key), "camel case live variants");
        Check(info.Photos[1].Images.Single() == Second, "scheme-relative still");
        Check(Parse(new { aweme_id = Id, aweme_type = 150 }).IsGallery, "explicit empty gallery");
        Check(Parse(new { aweme_id = Id, image_post_info = new { images = new[] { first } } }).Photos.Count == 1, "nested images");
        info = Parse(new { aweme_id = Id, images = new object[] {
            new { url_list = new[] { Pic.Replace("-new:", "-new-water:"), Pic.Replace("-new:", "-water-v2:"),
                Second + "?watermark=1", Video, "file:///a.jpg", "https://name@cdn.example/x.jpg", "data:text/plain,abc" } },
            new { download_url_list = new[] { Second } },
            new { is_private = true, url_list = new[] { Pic }, live_photo_video_id = Key },
            new { video = new { is_encrypted = true, play_addr = new { url_list = new[] { Video } } }, url_list = new[] { Second } },
            new { video = new { play_addr = new { url_list = new[] { Video + "?watermark=1", "https://cdn.example/music.mp3" } } } },
            new { live_photo_video_id = Key + "&other=bad" }
        } });
        Check(info.Photos[0].Images.Count == 0 && info.Photos[1].Images.Count == 0, "no marked or invalid URLs");
        Check(info.Photos[2].Images.Count == 0 && info.Photos[2].Motion.Count == 0, "private image");
        Check(info.Photos[3].Images.Single() == Second && info.Photos.All(p => p.Motion.Count == 0), "restricted or invalid motion");
        info = Parse(new { aweme_id = Id, images = new object[] {
            new { live_photo_info = new { play_addr = new { uri = Key, is_private = true }, video_id = Key } },
            new { video = new { video_control = new { allow_play = false }, play_addr = Video }, live_photo_video_id = Key }
        } });
        Check(info.Photos.All(p => p.IsLive && p.Motion.Count == 0), "no secondary public key on restricted motion");
        var reversed = new { aweme_id = Id, images = new object[] {
            new { uri = "b-key", live_photo_video_id = Key }, new { uri = "image-key" }
        } };
        var ordered = new { aweme_id = Id, images = new object[] { first, new { uri = "b-key", url_list = new[] { Second } } } };
        info = Parse(new object[] { ordered, reversed });
        Check(info.Photos.Count == 2 && !info.Photos[0].IsLive && info.Photos[1].Images.Single() == Second &&
            info.Photos[1].Motion.Single() == Playback.PublicStream(Key), "reordered secondary metadata aligned by key");
        info = Parse(new { aweme_id = Id, images = new[] { live }, status = new { is_private = true } });
        Check(info.Unavailable && info.Photos.Count == 0 && info.Urls.Count == 0, "private gallery");
        info = Parse(new { aweme_id = Id, images = new object[0], video = new { play_addr = Video } });
        Check(!info.IsGallery && info.Urls.Single() == Video, "empty image list on video");
        var preview = Parse(Album(new { uri="x", width=1920, height=1080, urlList=new[]{Pic} }));
        var source = Parse(Album(new { uri="x", originImageUrl=Second }));
        Check(PhotoInfo.Merge(preview.Photos,source.Photos).Single().Images.First()==Second,
            "honor explicit original in supplemental photo detail");
        Check(PhotoInfo.Merge(source.Photos,preview.Photos).Single().Images.First()==Second,
            "supplemental preview cannot displace original");
        Check(Parse(new { aweme_id=Id, video=new { playAddr=Video, originalPlayAddr=Video+"?original=1" } }).Urls.First()==Video+"?original=1",
            "explicit original over preview");
        Check(Parse(new { aweme_id=Id, video=new { playAddr=Video, originPlayAddr=new { is_private=true, urlList=new[]{Video+"?original=1"} } } }).Urls.Single()==Video,
            "ignore restricted original");
        if (args.Length >= 2)
        {
            info = PageParser.Parse(File.ReadAllText(args[0]), args[1]);
            Console.WriteLine("Gallery {0}, restricted {1}, count {2}, live {3}, missing images {4}, motion clips {5}, missing keys {6}",
                info.IsGallery, info.Unavailable, info.Photos.Count, info.Photos.Count(p => p.IsLive),
                info.Photos.Count(p => p.Images.Count == 0), info.Photos.Count(p => p.Motion.Count != 0),
                info.Photos.Count(p => p.Key.Length == 0));
            Check(info.IsGallery && !info.Unavailable && info.Urls.Count == 0, "sample");
            if (args.Length >= 3) Check(info.Photos.Count == int.Parse(args[2]), "sample count");
        }
        Console.WriteLine("OK: {0} photo parser checks", count);
    }
}
