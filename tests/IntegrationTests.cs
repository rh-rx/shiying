using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using ClipSave;

// Entirely offline. The in-memory transport rejects any unscripted request.
internal static class IntegrationTests
{
    const string Id = "0000000000000000001";
    const string Short = "https://v.douyin.com/test_offline/";
    const string Page = "https://www.iesdouyin.com/share/video/" + Id + "/";
    const string Full = "https://www.douyin.com/video/" + Id;
    const string Modal = "https://www.douyin.com/user/test?from=offline&modal_id=" + Id;
    const string Media = "https://test.douyinvod.com/a.mp4?test=1";
    const string Alternate = "https://test.douyinvod.com/b.mp4";
    const string MarkedQuery = "https://test.douyinvod.com/c.mp4?watermark=1";
    const string MarkedPath = "https://aweme.snssdk.com/aweme/v1/playwm/";
    const string Title = "测试 样片";
    const string Primary = "\"play_addr\":{\"url_list\":[\"" + Media + "\"]}";
    const string Document = "<script>window._ROUTER_DATA = {\"videoInfoRes\":{\"item_list\":["
        + "{\"aweme_id\":\"" + Id + "\",\"desc\":\" 测试   样片 \",\"video\":"
        + "{" + Primary + "}}]}};</script>";
    static byte[] sample;
    static int count;
    static string root;

    static void Assert(bool ok, string name)
    {
        if (!ok) throw new Exception("Failed: " + name);
    }

    static Reply Data(byte[] bytes, string type = "video/mp4")
    {
        return new Reply { Status = 200, ContentType = type, Length = bytes.Length, Body = new MemoryStream(bytes, false) };
    }
    static Reply Html(string html = Document) { return Data(Encoding.UTF8.GetBytes(html), "text/html"); }
    static Reply Redirect(string url, int status = 302) { return new Reply { Status = status, Location = url }; }

    sealed class Fake : ITransport
    {
        readonly Queue<Tuple<string, bool, Reply>> steps = new Queue<Tuple<string, bool, Reply>>();
        readonly List<Stream> bodies = new List<Stream>();
        public Fake Add(string address, Reply reply, bool media = false)
        {
            steps.Enqueue(Tuple.Create(address, media, reply));
            if (reply.Body != null) bodies.Add(reply.Body);
            return this;
        }
        public Fake Video(Reply reply) { return Add(Page, Html()).Add(Media, reply, true); }
        public Reply Send(Uri uri, bool media, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Assert(steps.Count > 0, "unexpected request to " + uri);
            var next = steps.Dequeue();
            Assert(next.Item1 == uri.AbsoluteUri && next.Item2 == media, "expected " + next.Item1 + ", got " + uri);
            return next.Item3;
        }
        public void End()
        {
            Assert(steps.Count == 0, "missing request");
            Assert(bodies.All(b => !b.CanRead), "response was not disposed");
        }
    }

    sealed class InterruptedStream : MemoryStream
    {
        public InterruptedStream() : base(sample, false) { }
        public override int Read(byte[] buffer, int offset, int size)
        {
            if (Position > 0) throw new IOException("Test network interruption");
            return base.Read(buffer, offset, Math.Min(size, 1024));
        }
    }

    static void AlternateChoice(byte[] movie, bool accept)
    {
        // Simulate a MOV with an unsupported codec. Its metadata is intact but
        // there is no usable sample description to mux. The alternate MP4 must
        // never be requested unless the confirmation callback says yes.
        string dir = Path.Combine(root, (++count).ToString());
        string key = "v0000000000000000000000000000001";
        string native = Playback.PublicStream(key);
        string other = native.Replace("ratio=default", "ratio=1080p");
        string doc = Document.Replace(Primary, "\"width\":1920,\"height\":1080,\"play_addr\":{\"uri\":\"" + key + "\"}");
        byte[] broken = (byte[])movie.Clone();
        for (int k = 0; k < broken.Length-4; k++)
            if (Encoding.ASCII.GetString(broken, k, 4) == "stsd") Encoding.ASCII.GetBytes("free").CopyTo(broken, k);
        var server = new Fake().Add(Page, Html(doc)).Add(native, Data(broken, "video/quicktime"), true);
        bool asked = false;
        try
        {
            Directory.CreateDirectory(dir);
            string altFile = Path.Combine(dir, "matching.mp4");
            if (accept)
            {
                Remux.CopyTracks(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fullhd.mov"), altFile, CancellationToken.None);
                server.Add(other, Data(File.ReadAllBytes(altFile)), true);
                File.Delete(altFile);
            }
            var app = new Downloader(server, null, CancellationToken.None) { PreserveSource = false };
            app.ConfirmAlternate = message => {
                Assert(!asked && message.Contains("1080p"), "opt-in question");
                asked = true;
                return accept;
            };
            try
            {
                string path = app.Save(Full, dir);
                Assert(accept && app.UsedAlternate && !app.Remuxed && app.SavedSize == "1920×1080", "opt-in MP4");
                Mp4.Validate(path);
            }
            catch (RemuxError) { if (accept) throw; }
            server.End();
            Assert(asked && Directory.GetFiles(dir).Length == (accept ? 1 : 0), "cleanup after opt-in");
            Console.WriteLine("OK alternate confirmation "+accept);
        }
        finally
        {
            foreach (string file in Directory.GetFiles(dir)) File.Delete(file);
            Directory.Delete(dir);
        }
    }

    static void Run(string name, string input, Fake server, Type expectedError = null,
        bool collision = false, bool cancel = false, bool mov = false)
    {
        string dir = Path.Combine(root, (++count).ToString());
        string original = Path.Combine(dir, Title + "_" + Id + ".mp4");
        if (collision)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(original, "existing");
        }
        try
        {
            using (var stop = new CancellationTokenSource())
            {
                var progress = new List<Transfer>();
                var app = new Downloader(server, delegate(Transfer state)
                {
                    progress.Add(state);
                    if (cancel && state.Bytes > 0)
                    {
                        Assert(Directory.GetFiles(dir, "*.part").Length == 1, "cancel during transfer");
                        stop.Cancel();
                    }
                }, stop.Token) { PreserveSource = false };
                string saved = null;
                try { saved = app.Save(input, dir); }
                catch (Exception ex)
                {
                    if (expectedError == null || !expectedError.IsInstanceOfType(ex)) throw;
                    Assert(!String.IsNullOrWhiteSpace(ex.Message), "no error message");
                }
                server.End();
                if (expectedError == null)
                {
                    Assert(saved == (collision ? Path.ChangeExtension(original, null) + " (2).mp4" : original), "filename");
                    if (mov)
                    {
                        Assert(app.Remuxed && !app.UsedAlternate, "QuickTime input was not remuxed");
                        Mp4.Validate(saved);
                        Assert(app.SavedSize == "1920×1080", "preserve resolution");
                        Assert(progress.Any(p => p.Message.Contains("无损封装")), "remux indication");
                    }
                    else Assert(File.ReadAllBytes(saved).SequenceEqual(sample), "output bytes");
                    Assert(progress.Any(p => p.Title == Title && p.Total > 0 && p.Bytes == p.Total),
                        "progress, title and final size");
                }
                else Assert(saved == null, "expected failure");
                if (collision) Assert(File.ReadAllText(original) == "existing", "overwrote existing file");
                int files = Directory.Exists(dir) ? Directory.GetFiles(dir).Length : 0;
                Assert(files == (collision ? 1 : 0) + (expectedError == null ? 1 : 0), "leftover files");
            }
            Console.WriteLine("OK " + name);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                foreach (var file in Directory.GetFiles(dir)) File.Delete(file);
                Directory.Delete(dir);
            }
        }
    }

    public static void Main()
    {
        string here = AppDomain.CurrentDomain.BaseDirectory;
        sample = File.ReadAllBytes(Path.Combine(here, "sample.mp4"));
        Mp4.Validate(Path.Combine(here, "sample.mp4"));
        root = Path.Combine(here, "offline-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var userError = typeof(UserError);
            Run("empty", "", new Fake(), userError);
            Run("invalid domain", "https://example.org/video/" + Id, new Fake(), userError);
            Run("lookalike domain", "https://example.douyin.com/video/" + Id, new Fake(), userError);
            Run("invalid photo link", "https://www.douyin.com/note/bad", new Fake(), userError);
            Run("profile", "https://www.douyin.com/user/test", new Fake(), userError);
            Run("share text", "1.23 复制打开抖音，看看这条视频 " + Short + "。测试",
                new Fake().Add(Short, Redirect(Page + "?test")).Video(Data(sample)));
            Run("canonical", Short, new Fake().Add(Short, Html("<link rel='canonical' href='" + Full + "'>")).Video(Data(sample)));
            Run("relative redirects and HTTPS upgrade", Short.Replace("https:", "http:"), new Fake()
                .Add(Short, Redirect("/offline2/", 301)).Add("https://v.douyin.com/offline2/", Redirect(Full, 307))
                .Add(Page, Redirect("?view=1", 308)).Add(Page + "?view=1", Html())
                .Add(Media, Redirect("http://test.douyinvod.com/b.mp4", 303), true).Add(Alternate, Data(sample), true));
            Run("modal and filename collision", Modal, new Fake().Video(Data(sample)), null, true);
            Run("desktop fallback", Full, new Fake().Add(Page, Html("<html></html>")).Add(Full, Html())
                .Add(Media, Data(sample, "application/octet-stream"), true));
            Run("unknown redirect host", Short, new Fake().Add(Short, Redirect("https://example.org/")), userError);
            Run("changed id", Full, new Fake().Add(Page, Redirect(Page.Replace(Id, "0000000000000000002"))), userError);
            Run("unknown media host", Full, new Fake().Video(Redirect("https://example.org/a.mp4")), userError);
            const string edge = "https://test.jspcdn.cn:20443/stream.mp4";
            Run("regional media HTTPS redirect", Full, new Fake().Video(Redirect(edge)).Add(edge, Data(sample), true));
            Run("unknown CDN port", Full, new Fake().Video(Redirect(edge.Replace("20443", "20444"))), userError);
            Run("unrelated port", Full, new Fake().Video(Redirect(edge.Replace("jspcdn.cn", "example.com"))), userError);
            const string relay = "https://0123456789.qrstuvwxyzab.com/media";
            const string relay2 = "https://edge.wmzfylgdsz.com:8889/media";
            Run("public media GET redirects", Full, new Fake().Video(Redirect(relay))
                .Add(relay, Redirect(relay2), true).Add(relay2, Data(sample), true));
            Run("unexpected port rejected", Full, new Fake().Video(Redirect(relay2.Replace(":8889", ":8009"))), userError);
            Run("unrelated host rejected", Full, new Fake().Video(Redirect(relay2.Replace("edge.", "edge-"))), userError);
            Run("QuickTime MIME MP4 content", Full, new Fake().Video(Data(sample, "video/quicktime")));
            byte[] movie = File.ReadAllBytes(Path.Combine(here, "fullhd.mov"));
            string doc = Document.Replace(Primary, "\"width\":1920,\"height\":1080," + Primary);
            if (Remux.FindTool() != null)
            {
                AlternateChoice(movie, true);
                Run("1080p QuickTime to MP4", Full, new Fake().Add(Page, Html(doc))
                    .Add(Media, Redirect(relay2), true).Add(relay2, Data(movie, "video/quicktime"), true), mov:true);
                Run("detect MOV from ftyp", Full, new Fake().Video(Data(movie, "application/octet-stream")), mov:true);
                Run("remux collision", Full, new Fake().Video(Data(movie, "video/quicktime")), collision:true, mov:true);
                Run("cleanup if resolution lower after remux", Full, new Fake().Add(Page, Html(doc.Replace("1920", "3840")))
                    .Add(Media, Data(movie, "video/quicktime"), true), userError);
            }
            else Run("MOV conversion unavailable", Full, new Fake().Video(Data(movie, "video/quicktime")), typeof(RemuxError));
            AlternateChoice(movie, false);
            Run("truncated MOV cleanup", Full, new Fake().Video(Data(movie.Take(movie.Length-8).ToArray(), "video/quicktime")), typeof(InvalidDataException));
            Run("public playback with download control", Full, new Fake().Add(Page, Html(Document.Replace("\"video\":",
                "\"video_control\":{\"prevent_download\":true},\"video\":"))).Add(Media, Data(sample), true));
            foreach (string flag in new[] { "is_private", "is_delete" })
                Run(flag, Full, new Fake().Add(Page, Html(Document.Replace("\"video\":",
                    "\"status\":{\"" + flag + "\":true},\"video\":"))), userError);
            // Only the two page requests are scripted. No marked or download-only URL should be fetched.
            Run("download address alone", Full, new Fake().Add(Page, Html(Document.Replace("play_addr", "download_addr")))
                .Add(Full, Html("<html></html>")), userError);
            Run("marked address without video id", Full, new Fake().Add(Page, Html(Document.Replace(Media, MarkedPath)))
                .Add(Full, Html("<html></html>")), userError);
            Run("marked redirect in query", Full, new Fake().Video(Redirect(MarkedQuery)), userError);
            Run("marked redirect in path", Full, new Fake().Video(Redirect(MarkedPath)), userError);
            string h264 = "\"play_addr_h264\":{\"url_list\":[\"" + Alternate + "\"]}";
            Run("skip marked stream for regular H264", Full, new Fake().Add(Page, Html(Document.Replace(Primary,
                Primary.Replace(Media, MarkedQuery) + "," + h264))).Add(Alternate, Data(sample), true));
            Run("use only public playback", Full, new Fake().Add(Page, Html(Document.Replace(Primary,
                Primary.Replace("play_addr", "download_addr").Replace(Media, Alternate) + "," + Primary)))
                .Add(Media, Data(sample), true));
            Run("do not keep downscaled target", Full,
                new Fake().Add(Page, Html(Document.Replace(Primary, "\"width\":320,\"height\":576," + Primary)))
                .Add(Media, Data(sample), true), userError);
            Run("source dimensions with rotation", Full,
                new Fake().Add(Page, Html(Document.Replace(Primary, "\"width\":288,\"height\":160," + Primary)))
                .Add(Media, Data(sample), true));
            string low = "{\"width\":80,\"height\":144," + Primary + "}";
            string high = "{\"width\":160,\"height\":288," + Primary.Replace(Media, Alternate) + "}";
            foreach (string pair in new[] { low + "," + high, high + "," + low })
                Run("best regular bit rate " + (pair.StartsWith(low, StringComparison.Ordinal) ? "last" : "first"), Full,
                    new Fake().Add(Page, Html(Document.Replace(Primary, "\"bit_rate\":[" + pair + "]")))
                    .Add(Alternate, Data(sample), true));
            Run("forbidden", Full, new Fake().Add(Page, new Reply { Status = 403 }), userError);
            Run("HTML response", Full, new Fake().Video(Html("<html>login</html>")), userError);
            Run("HTML as fake MP4", Full, new Fake().Video(Data(Encoding.UTF8.GetBytes("<html>login</html>"))),
                typeof(InvalidDataException));
            Run("retry next URL", Full, new Fake().Add(Page, Html(Document.Replace(Media, Media + "\",\"" + Alternate)))
                .Add(Media, Data(new byte[13]), true).Add(Alternate, Data(sample), true));
            var truncated = Data(sample);
            truncated.Length++;
            Run("short response", Full, new Fake().Video(truncated), typeof(InvalidDataException));
            var partial = Data(sample);
            partial.Status = 206;
            partial.Range = "bytes 1-" + sample.Length + "/" + (sample.Length + 1);
            Run("partial range", Full, new Fake().Video(partial), userError);
            var complete = Data(sample);
            complete.Status = 206;
            complete.Range = "bytes 0-" + (sample.Length - 1) + "/" + sample.Length;
            Run("complete range", Full, new Fake().Video(complete));
            var interrupted = new Reply { Status = 200, Body = new InterruptedStream(), Length = sample.Length };
            Run("network interruption", Full, new Fake().Video(interrupted), userError);
            Run("cancel with data on disk", Full, new Fake().Video(Data(sample)), typeof(OperationCanceledException), true, true);
            Console.WriteLine("Passed: " + count + " offline scenarios");
        }
        finally { Directory.Delete(root); }
    }
}
