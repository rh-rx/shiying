using System;
using System.Linq;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using ClipSave;

internal static class SourceTests
{
    const string Id = "0000000000000000001";
    const string Clip = "https://test.douyinvod.com/stream.mp4";
    const string Photo = "https://test.douyinpic.com/cover.jpg";
    static readonly byte[] Webp = Convert.FromBase64String("UklGRhYAAABXRUJQVlA4TAoAAAAvA4AAAIj+R/8D");
    static readonly byte[] Animated = Convert.FromBase64String("UklGRngAAABXRUJQVlA4WAoAAAACAAAAAwAAAgAAQU5JTQYAAAAAAAAAAABBTk1GIgAAAAAAAAAAAAMAAAIAAGQAAAJWUDhMCgAAAC8DgAAAiP5H/wNBTk1GIgAAAAAAAAAAAAMAAAIAAGQAAAJWUDhMCgAAAC8DgAAAiOh//wM=");
    static int n;
    static void Check(bool ok, string what) { if (!ok) throw new Exception(what); ++n; }

    sealed class Input : ITransport
    {
        public byte[] Video, Still;
        public Reply Send(Uri url, bool media, CancellationToken token)
        {
            var video = new {play_addr=Clip};
            object data = Still == null ? (object)new {aweme_id=Id,video=video} :
                new {aweme_id=Id, images=new[]{new {originalUrl=Photo,url_list=new[]{"https://test.douyinpic.com/small.jpg"}, video=video}}};
            if (media) Check(url.AbsoluteUri == Clip || url.AbsoluteUri == Photo ||
                url.AbsoluteUri == "https://test.douyinpic.com/small.jpg", "unrequested rendition");
            var b = media ? (url.AbsoluteUri == Clip ? Video : Still) :
                Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(data));
            return new Reply { Status=200, Length=b.Length, Body=new MemoryStream(b),
                ContentType=media ? "application/octet-stream" : "application/json" };
        }
    }

    static void Entry(ZipArchive zip, string name, byte[] expected)
    {
        using(var input=zip.GetEntry(name).Open())
        using(var b=new MemoryStream()) {
            input.CopyTo(b);
            Check(b.ToArray().SequenceEqual(expected), "media changed " + name);
        }
    }

    public static int Main()
    {
        string here=AppDomain.CurrentDomain.BaseDirectory;
        string root=Path.Combine(here,"source-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (string movie in new[]{"fullhd.mov","sample.mp4"})
            {
                var input = new Input{Video=File.ReadAllBytes(Path.Combine(here,movie))};
                var app = new Downloader(input,null,CancellationToken.None);
                Check(app.PreserveSource,"wrong default");
                string ext = Path.GetExtension(movie);
                string path = app.Save("https://www.douyin.com/video/"+Id,root);
                Check(path.EndsWith(ext)&&!app.Remuxed && !app.UsedAlternate,"wrong video type");
                Check(File.ReadAllBytes(path).SequenceEqual(input.Video),"video bytes");
                foreach (var bytes in new[]{Webp,Animated})
                foreach (var mode in new[]{GalleryMode.All, GalleryMode.Live, GalleryMode.Images})
                foreach (bool clean in new[]{false,true})
                {
                    app.Format=ImageChoice.Jpeg; // inactive compatibility preference
                    app.CleanImages=clean;
                    input.Still=bytes;
                    app.Mode=mode;
                    path=app.Save("https://www.douyin.com/note/"+Id,root);
                    using (var zip=new ZipArchive(File.OpenRead(path),ZipArchiveMode.Read))
                    {
                        Check(zip.Entries.Count==(mode==GalleryMode.Images?1:2),"wrong number of entries");
                        if (!clean) Entry(zip,"001.webp",bytes);
                        else
                        {
                            bool animated=bytes==Animated;
                            string name=animated?"001.gif":"001.png";
                            Check(zip.GetEntry(name)!=null && zip.GetEntry("001.webp")==null,"unconverted WebP");
                            Check(app.QualityReport.Contains("保存 4×3") &&
                                app.QualityReport.Contains(animated?"WEBP 转为 GIF":"WEBP 转为 PNG"),"conversion report");
                        }
                        if (mode!=GalleryMode.Images) Entry(zip,"001"+ext,input.Video);
                    }
                }
            }
            Check(!Directory.EnumerateFiles(root,"*.part").Any(),"temp leak");
            Console.WriteLine("Passed: "+n+" original and recommended media checks");
            return 0;
        }
        finally
        {
            foreach (string p in Directory.GetFiles(root)) File.Delete(p);
            Directory.Delete(root);
        }
    }
}
