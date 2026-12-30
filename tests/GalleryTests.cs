using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using ClipSave;

// Uses only generated metadata, two 1-by-1 PNGs and the local silent test clips.
// Compile with System.IO.Compression.dll and System.Web.Extensions.dll.
internal static class GalleryTests
{
    const string Id = "0000000000000000001";
    const string Title = "相册测试";
    const string Short = "https://v.douyin.com/gallery_offline/";
    const string Note = "https://www.douyin.com/note/" + Id;
    const string Page = "https://www.iesdouyin.com/share/video/" + Id + "/";
    const string Detail = "https://www.iesdouyin.com/web/api/v2/aweme/slidesinfo/?reflow_source=reflow_page&aweme_ids=%5B" + Id + "%5D&request_source=200";
    const string One = "https://test.douyinpic.com/first.jpg";
    const string Two = "https://test.douyinpic.com/second.png";
    const string Bad = "https://test.douyinpic.com/broken.png?sig=private-test-value";
    const string Clip = "https://test.douyinvod.com/live.mp4";
    const string Movie = "https://test.douyinvod.com/live.mov";
    const string Report = "未保存的内容.txt";
    static readonly byte[] Pink = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z5AAAANhAWDvTtEgAAAAAElFTkSuQmCC");
    static readonly byte[] Orange = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP435AAAARhAeDjmluSAAAAAElFTkSuQmCC");
    static readonly byte[] ErrorPage = Encoding.UTF8.GetBytes("<html>image unavailable</html>");
    static byte[] mp4, mov;
    static string root;
    static int count;
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception("Gallery test failed: " + name);
    }

    static object Slide(string key, string url, string motion = null)
    {
        return new { uri = key, url_list = new[] { url }, video = motion == null ? null :
            new { play_addr = new { url_list = new[] { motion } } } };
    }
    static object Post(params object[] images)
    {
        return new { aweme_id = Id, aweme_type = 68, desc = Title, images = images,
            music = new { play_url = "https://test.douyinvod.com/music.mp3" },
            video = new { play_addr = "https://test.douyinvod.com/preview.mp4" } };
    }
    static Reply Bytes(byte[] content, string mime)
    {
        return new Reply { Status = 200, Body = new MemoryStream(content, false), ContentType = mime, Length = content.Length };
    }
    static Reply Text(string body, string mime = "text/html")
    {
        return Bytes(Encoding.UTF8.GetBytes(body), mime);
    }

    sealed class StopOnRead : MemoryStream
    {
        readonly CancellationTokenSource stop;
        public StopOnRead(CancellationTokenSource stop) : base(Orange, false) { this.stop = stop; }
        public override int Read(byte[] buffer, int offset, int size)
        {
            int n = base.Read(buffer, offset, Math.Min(size, 16));
            stop.Cancel();
            return n;
        }
    }

    class Fake : ITransport
    {
        readonly object post;
        public object Details;
        public bool DetailRequired, Collision, ShortInput, DetailError;
        public string CancelAt;
        public CancellationTokenSource Stop;
        readonly Dictionary<string, Func<Reply>> media = new Dictionary<string, Func<Reply>>();
        readonly HashSet<string> requested = new HashSet<string>();
        readonly List<Stream> bodies = new List<Stream>();
        bool mobile, detail, followed;
        public Fake(object post) { this.post = post; Details = post; }
        public Fake FileAt(string url, byte[] data, string mime = "image/png")
        {
            return Respond(url, delegate { return Bytes(data, mime); });
        }
        public Fake Respond(string url, Func<Reply> handler)
        {
            media.Add(url, handler);
            return this;
        }
        public Reply Send(Uri uri, bool isMedia, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string url = uri.AbsoluteUri;
            Reply answer;
            if (isMedia)
            {
                Check(mobile, "media before mobile page");
                Check(media.ContainsKey(url), "unexpected media request " + url);
                requested.Add(url);
                answer = media[url]();
                if (url == CancelAt)
                {
                    answer.Body.Dispose();
                    answer.Body = new StopOnRead(Stop);
                }
            }
            else if (url == Short && ShortInput)
            {
                followed = true;
                answer = new Reply { Status = 302, Location = Note };
            }
            else if (url == Page || url == Note || url == Page.Replace("/video/", "/note/"))
            {
                mobile |= url == Page;
                answer = Text("<script>window._ROUTER_DATA = " +
                    Json.Serialize(new { loaderData = new { note = new { videoInfoRes = new { item_list = new[] { post } } } } }) +
                    ";</script>");
            }
            else if (Uri.UnescapeDataString(url) == Uri.UnescapeDataString(Detail))
            {
                Check(mobile, "details before mobile page");
                detail = true;
                if (DetailError) throw new System.Net.WebException("Offline detail request");
                answer = Text(Json.Serialize(new { status_code = 0, aweme_details = new[] { Details } }), "application/json");
            }
            else if (url == Note.Replace("/note/", "/video/")) answer = Text("<html></html>");
            else throw new Exception("Unexpected page request " + url);
            if (answer.Body != null) bodies.Add(answer.Body);
            return answer;
        }
        public virtual void Verify(GalleryMode mode)
        {
            Check(mobile && followed == ShortInput, "mobile or short URL not requested");
            Check(!DetailRequired || detail, "missing gallery detail request");
            Check(detail, "check quality metadata for every mode");
            Check(requested.SetEquals(media.Keys), "missing expected requests: " + String.Join(", ", media.Keys.Except(requested)));
            Check(bodies.All(x => !x.CanRead), "undisposed response body");
        }
    }

    sealed class RenderFake : Fake, IPublicGallery, ISessionGallery
    {
        readonly object record;
        public object Recheck, Session;
        public int ExpectedReads = 1, ExpectedSessionReads;
        int reads, sessionReads;
        public RenderFake(object post, object detail) : base(post)
        {
            this.record = detail;
        }
        public VideoInfo ReadGallery(string id, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Check(id == Id, "wrong post sent to desktop page");
            ++reads;
            return Render(reads == 1 ? record : Recheck, id);
        }
        public VideoInfo ReadSessionGallery(string id, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Check(id == Id && reads == 1, "session must check this post after the first public page");
            ++sessionReads;
            if (Session is Exception) throw (Exception)Session;
            return Render(Session, id);
        }
        static VideoInfo Render(object page, string id)
        {
            if (page == null) return null;
            string row = "7:" + Json.Serialize(new object[] { "$", "$L9", null,
                new { awemeId=Id, aweme=new { statusCode=0, detail=page } }
            }) + "\n";
            return PageParser.Parse("<script>self.__pace_f.push(" +
                Json.Serialize(new object[] { 1, row }) + ")</script>", id);
        }
        public override void Verify(GalleryMode mode)
        {
            base.Verify(mode);
            Check(reads == ExpectedReads, "unexpected rendered page count");
            Check(sessionReads == ExpectedSessionReads, "unexpected signed-in page count");
        }
    }

    static void VerifyZip(string path, Dictionary<string, byte[]> expected, int missing)
    {
        using (var stream = File.OpenRead(path))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
        {
            Check(zip.Entries.Count == expected.Count + (missing > 0 ? 1 : 0), "unexpected ZIP entries");
            var names = new HashSet<string>();
            foreach (var entry in zip.Entries)
            {
                Check(names.Add(entry.FullName), "duplicate ZIP entry");
                using (var body = entry.Open())
                using (var bytes = new MemoryStream())
                {
                    body.CopyTo(bytes);
                    if (entry.FullName == Report && missing > 0)
                    {
                        string message = Encoding.UTF8.GetString(bytes.ToArray());
                        Check(!String.IsNullOrWhiteSpace(message) && !message.Contains("private-test-value"), "unsafe or empty report");
                    }
                    else
                    {
                        Check(expected.ContainsKey(entry.FullName), "unknown ZIP entry " + entry.FullName);
                        Check(bytes.ToArray().SequenceEqual(expected[entry.FullName]), "modified contents of " + entry.FullName);
                    }
                }
            }
            Check(expected.Keys.All(names.Contains) && (missing == 0 || names.Contains(Report)), "missing ZIP entry");
        }
    }

    // A null expected dictionary means no output should have been committed.
    static void Run(string name, GalleryMode mode, Fake server, Dictionary<string, byte[]> expected = null, int missing = 0, bool unverified = false, int embedded = 0, string[] expectedQuality = null, bool clean = false, bool review = false)
    {
        string dir = Path.Combine(root, (++count).ToString());
        string original = Path.Combine(dir, Title + "_" + Id + ".zip");
        Directory.CreateDirectory(dir);
        if (server.Collision) File.WriteAllText(original, "keep");
        try
        {
            using (var stop = new CancellationTokenSource())
            {
                server.Stop = stop;
                var app = new Downloader(server, delegate(Transfer t) { }, stop.Token) { Mode = mode, CleanImages = clean };
                if (review) app.ReviewWithLogin = true;
                string output = null;
                Exception failure = null;
                try { output = app.Save(server.ShortInput ? "复制打开抖音 " + Short + " 测试分享" : Note, dir); }
                catch (UserError ex) { failure = ex; }
                catch (InvalidDataException ex) { failure = ex; }
                catch (OperationCanceledException ex) { failure = ex; }
                server.Verify(mode);
                Check(app.MotionUnverified == unverified, "wrong motion metadata status in " + name);
                if (expected == null)
                {
                    Check(output == null && failure != null && !String.IsNullOrWhiteSpace(failure.Message), name + " must fail");
                    Check((failure is OperationCanceledException) == (server.CancelAt != null), "cancellation outcome");
                }
                else
                {
                    if (failure != null) throw new Exception(name, failure);
                    string wanted = server.Collision ? Path.ChangeExtension(original, null) + " (2).zip" : original;
                    Check(output == wanted, "archive filename " + output);
                    int images = expected.Keys.Count(k => k.EndsWith(".png", StringComparison.Ordinal) || k.EndsWith(".jpg", StringComparison.Ordinal) || k.EndsWith(".webp", StringComparison.Ordinal));
                    Check(app.EmbeddedCount == embedded, "wrong embedded count in " + name);
                    Check(app.ImageCount == images && app.MotionCount == expected.Count - images && app.MissingCount == missing,
                        "wrong counts in " + name);
                    string expectedNumbers = String.Join("、", expected.Keys.Where(k => k.EndsWith(".mp4") || k.EndsWith(".mov"))
                        .Select(k => int.Parse(Path.GetFileNameWithoutExtension(k))).OrderBy(i => i));
                    Check(app.LiveNumbers == (embedded > 0 ? "1" : expectedNumbers), "displayed live numbers for " + name);
                    VerifyZip(output, expected, missing);
                    Check(!String.IsNullOrEmpty(app.QualityReport) && !app.QualityReport.Contains("http") &&
                        !app.QualityReport.Contains("private-test-value"), "quality details missing or contain URLs");
                    if (expectedQuality != null)
                        foreach (string phrase in expectedQuality)
                            Check(app.QualityReport.Contains(phrase), name + " expected " + phrase + " in " + app.QualityReport);
                }
                if (server.Collision) Check(File.ReadAllText(original) == "keep", "existing ZIP overwritten");
                Check(Directory.GetFileSystemEntries(dir).Length == (server.Collision ? 1 : 0) + (expected == null ? 0 : 1),
                    "unexpected files after " + name);
            }
            Console.WriteLine("OK " + name);
        }
        finally
        {
            foreach (string file in Directory.GetFiles(dir)) File.Delete(file);
            Directory.Delete(dir);
        }
    }

    public static void Main()
    {
        string here = AppDomain.CurrentDomain.BaseDirectory;
        mp4 = File.ReadAllBytes(Path.Combine(here, "sample.mp4"));
        mov = File.ReadAllBytes(Path.Combine(here, "fullhd.mov"));
        root = Path.Combine(here, "gallery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var first = Slide("a", One);
            var second = Slide("b", Two);
            var normal = Post(first, second);
            var mixed = Post(first, Slide("b", Two, Clip));
            var pictures = new Dictionary<string, byte[]> { { "001.png", Pink }, { "002.png", Orange } };
            var paired = new Dictionary<string, byte[]>(pictures) { { "002.mp4", mp4 } };
            var onlyClip = new Dictionary<string, byte[]> { { "002.mp4", mp4 } };
            var livePair = new Dictionary<string, byte[]>(onlyClip) { { "002.png", Orange } };
            var hinted = Post(new { uri="a", url_list=new[]{One}, live_photo_type=1 });
            var jpeg = new byte[]{255,216,255,192,0,11,8,0,1,0,1,1,1,17,0,255,218,0,8,1,1,0,0,63,0,17,255,217};
            var embedded = jpeg.Concat(mp4).ToArray();
            var intact = new Dictionary<string,byte[]> { { "001.jpg", embedded } };
            Run("keep an existing single-file motion JPEG intact", GalleryMode.All,
                new Fake(hinted) { DetailRequired=true }.FileAt(One,embedded,"image/jpeg"), intact, embedded:1);
            Run("single-file motion JPEG without a separate clip", GalleryMode.Live,
                new Fake(hinted) { DetailRequired=true }.FileAt(One,embedded,"image/jpeg"), intact, embedded:1);
            Run("clean mode keeps an existing motion JPEG intact", GalleryMode.Live,
                new Fake(hinted).FileAt(One,embedded,"image/jpeg"), intact, embedded:1, clean:true,
                expectedQuality:new[]{"拾映直接保存了平台文件"});
            Run("truncated trailer is not an embedded video", GalleryMode.Live,
                new Fake(hinted) { DetailRequired=true }.FileAt(One,jpeg.Concat(mp4.Take(72)).ToArray(),"image/jpeg"), unverified:true);

            var desktop = new { awemeId = Id, awemeType = 68,
                images = new object[] {
                    new { uri="a", urlList = new[] { One }, clipType=2, livePhotoType="$undefined" },
                    new { uri="b", urlList = new[] { Two }, clipType=5, livePhotoType=1,
                        video = new { playAddr=new[] { new {src=Clip} }, duration=2400 } }
                } };
            Run("desktop supplies the only motion in a mixed gallery", GalleryMode.All,
                new RenderFake(normal, desktop).FileAt(One, Pink).FileAt(Two, Orange).FileAt(Clip, mp4, "video/mp4"), paired);
            Run("desktop supplies motion for a single-image note", GalleryMode.Live,
                new RenderFake(Post(second), Post(Slide("b", Two, Clip))) { Details=null }
                    .FileAt(Two, Orange).FileAt(Clip, mp4, "video/mp4"),
                new Dictionary<string, byte[]> { {"001.png",Orange}, {"001.mp4",mp4} });
            Run("live only preserves desktop slide number", GalleryMode.Live,
                new RenderFake(normal, desktop).FileAt(Two, Orange).FileAt(Clip, mp4, "video/mp4"), livePair);
            Run("pictures only checks public metadata without fetching video", GalleryMode.Images,
                new RenderFake(normal, desktop).FileAt(One, Pink).FileAt(Two, Orange), pictures);
            Run("complete mobile clips survive missing desktop page", GalleryMode.All,
                new RenderFake(Post(Slide("b", Two, Clip)), null).FileAt(Two, Orange).FileAt(Clip, mp4, "video/mp4"),
                new Dictionary<string, byte[]> { {"001.png",Orange}, {"001.mp4",mp4} });
            var morePixels = Convert.FromBase64String("UklGRhYAAABXRUJQVlA4TAoAAAAvA4AAAIj+R/8D"); // 4 x 3 WebP
            var bigSlide = Post(new {uri="a", width=4, height=3, url_list=new[]{Two},
                resolution_log_param=new {image_source_width=8,image_source_height=6,video_source_width=1920,video_source_height=1080},
                video=new { width=1920,height=1080,play_addr=Movie }});
            var preview = Post(new {uri="a", width=10, height=10, url_list=new[]{One},
                video=new {width=4096,height=2160,play_addr=Clip}});
            var hi = new Dictionary<string, byte[]> { {"001.webp",morePixels}, {"001.mov",mov} };
            foreach (GalleryMode mode in new[]{GalleryMode.All, GalleryMode.Live})
            {
                Run("measured pixels beat misleading labels and first records in " + mode, mode,
                    new RenderFake(preview, bigSlide).FileAt(One,Pink).FileAt(Two,morePixels,"image/webp")
                        .FileAt(Movie,mov,"video/quicktime").FileAt(Clip,mp4,"video/mp4"),
                    hi, expectedQuality:new[]{"来源 8×6", "保存 4×3", "低于来源尺寸", "来源 1920×1080", "保存 1920×1080", "已核对 2 个版本"});
            }
            Run("higher pixels in the detail page for picture-only mode", GalleryMode.Images,
                new Fake(preview) { Details=bigSlide }.FileAt(One,Pink).FileAt(Two,morePixels,"image/webp"),
                new Dictionary<string,byte[]> { {"001.webp",morePixels} }, expectedQuality:new[]{"已核对 2 个版本"});

            var publicPair = new Dictionary<string,byte[]> { {"001.png",Pink}, {"001.mp4",mp4} };
            Run("signed-in review is off by default", GalleryMode.All,
                new RenderFake(preview,preview) {Session=bigSlide}
                    .FileAt(One,Pink).FileAt(Clip,mp4,"video/mp4"), publicPair);
            Run("opt-in review improves both the still and the clip", GalleryMode.All,
                new RenderFake(preview,preview) {Session=bigSlide, ExpectedSessionReads=1}
                    .FileAt(One,Pink).FileAt(Clip,mp4,"video/mp4")
                    .FileAt(Two,morePixels,"image/webp").FileAt(Movie,mov,"video/quicktime"),
                hi, expectedQuality:new[]{"保存 4×3","保存 1920×1080","已用本机登录复查"}, review:true);
            Run("unavailable session keeps public files", GalleryMode.All,
                new RenderFake(preview,preview) {ExpectedSessionReads=1}
                    .FileAt(One,Pink).FileAt(Clip,mp4,"video/mp4"), publicPair,
                expectedQuality:new[]{"已使用公开版本"}, review:true);
            Run("session network error keeps public files", GalleryMode.All,
                new RenderFake(preview,preview) {Session=new System.Net.WebException(), ExpectedSessionReads=1}
                    .FileAt(One,Pink).FileAt(Clip,mp4,"video/mp4"), publicPair,
                expectedQuality:new[]{"已使用公开版本"}, review:true);
            Run("an incomplete desktop page never triggers session access", GalleryMode.All,
                new RenderFake(preview,null) {Session=bigSlide}
                    .FileAt(One,Pink).FileAt(Clip,mp4,"video/mp4"), publicPair,
                expectedQuality:new[]{"已跳过登录复查"}, review:true);
            Run("a restricted public slide prevents session access", GalleryMode.Images,
                new RenderFake(normal,Post(new {uri="a",is_private=true},second)) {Session=normal}
                    .FileAt(Two,Orange), new Dictionary<string,byte[]> { {"002.png",Orange} }, missing:1, review:true);
            var higher = Slide("b",Bad,Movie);
            Run("reordered session slides match explicit keys", GalleryMode.All,
                new RenderFake(mixed,mixed) {Session=Post(higher,first), ExpectedSessionReads=1}
                    .FileAt(One,Pink).FileAt(Two,Orange).FileAt(Clip,mp4,"video/mp4")
                    .FileAt(Bad,morePixels,"image/webp").FileAt(Movie,mov,"video/quicktime"),
                new Dictionary<string,byte[]> { {"001.png",Pink}, {"002.webp",morePixels}, {"002.mov",mov} }, review:true);
            var rejected = new Dictionary<string,object> {
                {"mismatched post",new { awemeId="0000000000000000002", images=new[]{first,higher} }},
                {"private post",new { awemeId=Id, isPrivate=true, images=new[]{first,higher} }},
                {"restricted slide",Post(new {uri="a", is_private=true},higher)},
                {"restricted clip",Post(first,new {uri="b",url_list=new[]{Bad},video=new {is_encrypted=true,play_addr=Movie}})},
                {"changed slide count",Post(higher)},
                {"one mismatched key",Post(Slide("c",One),higher)},
                {"missing key",Post(Slide("",One),higher)},
                {"duplicate key",Post(second,higher)}
            };
            foreach (var invalid in rejected)
                Run("reject session record with " + invalid.Key, GalleryMode.All,
                    new RenderFake(mixed,mixed) {Session=invalid.Value, ExpectedSessionReads=1}
                        .FileAt(One,Pink).FileAt(Two,Orange).FileAt(Clip,mp4,"video/mp4"), paired, review:true);
            Run("a bad candidate after a successful download leaves the best copy intact", GalleryMode.Images,
                new Fake(Post(new { uri="a", url_list=new[]{One,Bad} })).FileAt(One,Pink).FileAt(Bad,ErrorPage),
                new Dictionary<string,byte[]> { {"001.png",Pink} }, expectedQuality:new[]{"部分候选不可用", "保存 1×1"});
            Run("cancel while comparing alternate cleans up both temporary files", GalleryMode.Images,
                new Fake(Post(new {uri="a", url_list=new[]{One,Two}})) {CancelAt=Two}.FileAt(One,Pink).FileAt(Two,Orange));
            const string q60 = "https://test.douyinpic.com/a~tplv-dy-aweme-images:q60.png";
            const string q90 = "https://test.douyinpic.com/a~tplv-dy-aweme-images:q90.png";
            const string mirror = "https://other.douyinpic.com/a~tplv-dy-aweme-images:q90.png?x-signature=testing";
            Run("equal-size same-codec prefers quality over first URL, skips identical mirror", GalleryMode.Images,
                new Fake(Post(new {uri="a", url_list=new[]{q60,q90,mirror}})).FileAt(q60,Pink).FileAt(q90,Orange),
                new Dictionary<string,byte[]> { {"001.png",Orange} });
            Run("failure on first mirror keeps the backup eligible", GalleryMode.Images,
                new Fake(Post(new {uri="a", url_list=new[]{q90,mirror}})).FileAt(q90,ErrorPage).FileAt(mirror,Orange),
                new Dictionary<string,byte[]> { {"001.png",Orange} }, expectedQuality:new[]{"已核对 1 个版本"});
            var noSize = Post(new { uri="a", originalUrl=One, url_list=new[]{Two} });
            const string thumb = "https://test.douyinpic.com/a~tplv-dy-lqen-new:1:1:q80.webp";
            var small = Post(new {uri="a",width=1,height=1,url_list=new[]{thumb}});
            Run("preview-only desktop result gets one chance for a full-sized picture", GalleryMode.Images,
                new RenderFake(small,small){ExpectedReads=2,Recheck=bigSlide}.FileAt(thumb,Pink).FileAt(Two,morePixels,"image/webp"),
                new Dictionary<string,byte[]> { {"001.webp",morePixels} });
            Run("preview-only repeat stops after one recheck", GalleryMode.Images,
                new RenderFake(small,small){ExpectedReads=2,Recheck=small}.FileAt(thumb,Pink),
                new Dictionary<string,byte[]> { {"001.png",Pink} });
            Run("never recheck a denied page", GalleryMode.Images,
                new RenderFake(small,new { awemeId=Id, isPrivate=true, images=new[]{first} }) {Session=bigSlide}, review:true);
            Run("a failed session review still allows a public preview retry", GalleryMode.Images,
                new RenderFake(small,small) {ExpectedSessionReads=1,ExpectedReads=2,Recheck=bigSlide}
                    .FileAt(thumb,Pink).FileAt(Two,morePixels,"image/webp"),
                new Dictionary<string,byte[]> { {"001.webp",morePixels} }, review:true);
            Run("different addresses for the same content count as one version", GalleryMode.Images,
                new Fake(noSize).FileAt(One,Pink).FileAt(Two,Pink),
                new Dictionary<string,byte[]> { {"001.png",Pink} },expectedQuality:new[]{"已核对 1 个版本"});
            Run("unlabelled larger file beats a misleading original label", GalleryMode.Images,
                new Fake(noSize).FileAt(One,Pink).FileAt(Two,morePixels,"image/webp"),
                new Dictionary<string,byte[]> { {"001.webp",morePixels} });
            var ladder = Post(new { uri="a", url_list=new[]{One}, video=new {
                playAddr=new[]{new{src=Clip}}, playApi="https://www.douyin.com/play/?file_id=112233445566778899",
                bitRateList=new[]{
                    new { fileId="112233445566778899", width=160, height=288, bitRate=500, dataSize=999,
                        playAddr=new[]{new{src=Clip},new{src="https://test.douyinvod.com/backup.mp4"}} },
                    new { fileId="998877665544332211", width=160, height=288, bitRate=500, dataSize=999,
                        playAddr=new[]{new{src=Movie}} }
                }} });
            Run("separate files with matching advertised metrics compete while mirrors are skipped", GalleryMode.All,
                new Fake(ladder).FileAt(One,Pink).FileAt(Clip,mp4,"video/mp4").FileAt(Movie,mov,"video/quicktime"),
                new Dictionary<string,byte[]> { {"001.png",Pink}, {"001.mov",mov} },
                expectedQuality:new[]{"已核对 2 个版本"});
            var hdBroken = Post(new {uri="a", url_list=new[]{One}, video=new {
                originalPlayAddr=new {width=1920,height=1080, url_list=new[]{Movie}},
                play_addr=Clip }});
            Run("unavailable HD live clip falls back to a validated stream", GalleryMode.All,
                new Fake(hdBroken).FileAt(One,Pink).FileAt(Clip,mp4,"video/mp4").FileAt(Movie,ErrorPage),
                new Dictionary<string,byte[]> { {"001.png",Pink}, {"001.mp4",mp4} },
                expectedQuality:new[]{"部分候选不可用","保存 160×288"});
            Run("desktop unavailable does not claim no live photos", GalleryMode.All,
                new RenderFake(normal, null).FileAt(One, Pink).FileAt(Two, Orange), pictures, unverified:true);
            Run("desktop unavailable, videos hinted, still images retained", GalleryMode.All,
                new RenderFake(normal, null) { Details=Post(first, new { uri="b", resolution_log_param =
                    new { video_source_width = 1920, video_source_height = 1440 } }) }
                    .FileAt(One, Pink).FileAt(Two, Orange), pictures, 1, true);
            Run("desktop unavailable, no live-only archive", GalleryMode.Live, new RenderFake(normal, null), unverified:true);
            Run("desktop marks post as restricted", GalleryMode.All,
                new RenderFake(normal, new { awemeId=Id, isPrivate=true, images=desktop.images }), unverified:true);
            Run("different post cannot supply a clip", GalleryMode.All,
                new RenderFake(normal, new { awemeId="0000000000000000002", images=desktop.images })
                    .FileAt(One, Pink).FileAt(Two, Orange), pictures, unverified:true);
            Run("desktop reorder uses photo keys", GalleryMode.Live,
                new RenderFake(normal, new { awemeId=Id, images=desktop.images.Reverse().ToArray() })
                    .FileAt(Two, Orange).FileAt(Clip, mp4, "video/mp4"), livePair);

            Run("short share, pictures only, preserve duplicate name", GalleryMode.Images,
                new Fake(normal) { ShortInput = true, Collision = true }.FileAt(One, Pink).FileAt(Two, Orange), pictures);
            Run("ignore motion when saving images only", GalleryMode.Images,
                new Fake(mixed).FileAt(One, Pink).FileAt(Two, Orange), pictures);
            Run("normal photos without motion", GalleryMode.All,
                new Fake(normal) { DetailRequired = true }.FileAt(One, Pink).FileAt(Two, Orange), pictures);
            Run("missing details keep stills and signal uncertainty", GalleryMode.All,
                new Fake(normal) { DetailRequired = true, Details = null }.FileAt(One, Pink).FileAt(Two, Orange),
                pictures, unverified:true);
            Run("metadata network failure still preserves pictures", GalleryMode.All,
                new Fake(normal) { DetailRequired = true, DetailError = true }.FileAt(One, Pink).FileAt(Two, Orange),
                pictures, unverified:true);
            Run("no ZIP if motion cannot be confirmed in live-only mode", GalleryMode.Live,
                new Fake(normal) { DetailRequired = true, DetailError = true }, unverified:true);
            Run("longer matching detail restores omitted image and motion", GalleryMode.All,
                new Fake(Post(first)) { Details = mixed, DetailRequired = true }.FileAt(One, Pink).FileAt(Two, Orange)
                    .FileAt(Clip, mp4, "video/mp4"), paired);
            Run("restricted secondary motion cannot be filled from page", GalleryMode.All,
                new Fake(mixed) { Details = Post(first, new { uri = "b", url_list = new[] { Two },
                    video = new { is_encrypted = true, play_addr = Clip } }), DetailRequired = true }
                    .FileAt(One, Pink).FileAt(Two, Orange), pictures, 1);
            Run("restricted image not filled from alternate metadata", GalleryMode.All,
                new Fake(Post(new { uri = "a", is_private = true }, second)) { Details = normal, DetailRequired = true }
                    .FileAt(Two, Orange), new Dictionary<string, byte[]> { { "002.png", Orange } }, 1);
            Run("paired photos and clip from detail", GalleryMode.All,
                new Fake(normal) { Details = mixed, DetailRequired = true }.FileAt(One, Pink).FileAt(Two, Orange)
                    .FileAt(Clip, mp4, "video/mp4"), paired);
            Run("only live pair from detail with original slide number", GalleryMode.Live,
                new Fake(normal) { Details = mixed, DetailRequired = true }.FileAt(Clip, mp4, "video/mp4")
                    .FileAt(Two, Orange), livePair);
            Run("match reordered detail by slide key", GalleryMode.Live,
                new Fake(normal) { Details = Post(Slide("b", Two, Clip), first), DetailRequired = true }
                    .FileAt(Clip, mp4, "video/mp4").FileAt(Two, Orange), livePair);
            Run("mixed live MP4 and MOV keep original bytes", GalleryMode.Live,
                new Fake(Post(Slide("a", One, Movie), Slide("b", Two, Clip)))
                    .FileAt(Movie, mov, "video/quicktime").FileAt(Clip, mp4, "video/mp4")
                    .FileAt(One, Pink).FileAt(Two, Orange),
                new Dictionary<string, byte[]>(paired) { { "001.mov", mov } });
            Run("no live photos gives no archive", GalleryMode.Live, new Fake(normal) { DetailRequired = true });
            Run("HTML pretending to be an image retries", GalleryMode.Images,
                new Fake(Post(new { uri = "a", url_list = new[] { Bad, One } }, second))
                    .FileAt(Bad, ErrorPage).FileAt(One, Pink, "application/octet-stream").FileAt(Two, Orange), pictures);
            Run("clean mode rejects HTML, including a page marked as a JPEG", GalleryMode.Images,
                new Fake(normal).FileAt(One, ErrorPage, "image/jpeg").FileAt(Two, ErrorPage, "text/html"), clean:true);
            Run("clean mode retries a disguised HTML document with a real image", GalleryMode.Images,
                new Fake(Post(new { uri = "a", url_list = new[] { Bad, One } }, second))
                    .FileAt(Bad, ErrorPage, "application/octet-stream").FileAt(One, Pink).FileAt(Two, Orange), pictures,
                expectedQuality:new[]{"部分候选不可用","拾映直接保存了平台文件"}, clean:true);
            Run("photo redirect with an allowed CDN", GalleryMode.Images,
                new Fake(normal).Respond(One, delegate { return new Reply { Status = 302, Location = Bad }; })
                    .FileAt(Bad, Pink).FileAt(Two, Orange), pictures);
            Run("failed photo leaves gap and report", GalleryMode.All,
                new Fake(Post(Slide("a", Bad), Slide("b", Two, Clip))).FileAt(Bad, ErrorPage).FileAt(Two, Orange)
                    .FileAt(Clip, mp4, "video/mp4"),
                new Dictionary<string, byte[]>(onlyClip) { { "002.png", Orange } }, 1);
            Run("failed motion retains still and report", GalleryMode.All,
                new Fake(mixed).FileAt(One, Pink).FileAt(Two, Orange).FileAt(Clip, ErrorPage, "video/mp4"), pictures, 1);
            Run("failed motion skips unmatched still in live mode", GalleryMode.Live,
                new Fake(Post(Slide("a", One, Movie), Slide("b", Two, Clip)))
                    .FileAt(Movie, ErrorPage, "video/quicktime").FileAt(Clip, mp4, "video/mp4").FileAt(Two, Orange), livePair, 1);
            Run("bad image does not produce empty ZIP", GalleryMode.Images,
                new Fake(Post(first)).FileAt(One, mp4));
            Run("no motion file when all clips fail", GalleryMode.Live,
                new Fake(mixed).FileAt(Clip, ErrorPage, "video/mp4"));
            Run("unknown redirect blocked", GalleryMode.Images,
                new Fake(Post(first)).Respond(One, delegate { return new Reply { Status = 302, Location = "https://example.invalid/unit.png" }; }));
            Run("cancel after first image cleans partial ZIP", GalleryMode.Images,
                new Fake(normal) { CancelAt = Two, Collision = true }.FileAt(One, Pink).FileAt(Two, Orange));
            Console.WriteLine("Passed: " + count + " offline gallery scenarios");
        }
        finally { Directory.Delete(root); }
    }
}
