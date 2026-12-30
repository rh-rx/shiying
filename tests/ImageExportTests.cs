using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClipSave;

internal class ImageExportTests
{
    // Synthetic solid-color stills and two-frame animations. No remote data.
    static readonly byte[] Red = Convert.FromBase64String("UklGRhYAAABXRUJQVlA4TAoAAAAvA4AAAIj+R/8D");
    static readonly byte[] Green = Convert.FromBase64String("UklGRhYAAABXRUJQVlA4TAoAAAAvA4AAEOh/RAED");
    static readonly byte[] Motion = Convert.FromBase64String("UklGRngAAABXRUJQVlA4WAoAAAACAAAAAwAAAgAAQU5JTQYAAAAAAAAAAABBTk1GIgAAAAAAAAAAAAMAAAIAAGQAAAJWUDhMCgAAAC8DgAAAiP5H/wNBTk1GIgAAAAAAAAAAAAMAAAIAAGQAAAJWUDhMCgAAAC8DgAAAiOh//wM=");
    static readonly byte[] Apng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAACGFjVEwAAAACAAAAAPONk3AAAAAaZmNUTAAAAAAAAAABAAAAAQAAAAAAAAAAAAEABQAAUSN37QAAAAxJREFUeJxj+M/AAAADAQEAyf6S7wAAABpmY1RMAAAAAQAAAAEAAAABAAAAAAAAAAAAAQAFAADKUJ05AAAAEGZkQVQAAAACeJxjYPjPAAACAgEAGz+uYAAAAABJRU5ErkJggg==");
    static int count;
    static string root;
    const string Id="0000000000000000001";

    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception("Export failed: " + name);
        ++count;
    }

    static byte[] ConvertPicture(byte[] bytes, ImageChoice mode, string expected)
    {
        string source = Path.Combine(root,"image.part");
        string dest = Path.Combine(root,"converted.part");
        File.WriteAllBytes(source, bytes);
        string extension = PhotoFormat.Inspect(source);
        string result = ImageExport.Prepare(source, extension, dest, mode, CancellationToken.None);
        Check(result == expected && File.Exists(dest) == (result != extension), "target format for " + mode);
        Check(File.ReadAllBytes(source).SequenceEqual(bytes), "preserve source data");
        if (extension == result) return bytes;
        Check(PhotoFormat.Inspect(dest) == expected, "file signature");
        var data = File.ReadAllBytes(dest);
        File.Delete(dest);
        return data;
    }

    static void Picture(byte[] data, int frameCount, byte red, byte green, byte alpha)
    {
        using (var s = new MemoryStream(data))
        {
            var dec = BitmapDecoder.Create(s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var image = dec.Frames[0];
            Check(dec.Frames.Count == frameCount && image.PixelWidth == 4 && image.PixelHeight == 3, "frame count and dimensions");
            var pixels = new byte[4 * 3 * 4];
            new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(pixels,16,0);
            Check(Math.Abs(pixels[1]-green)<=2 && Math.Abs(pixels[2]-red)<=2 && pixels[3]==alpha, "decoded pixel");
        }
    }

    sealed class Local : ITransport
    {
        internal byte[][] Files;
        internal bool Variants;
        public Reply Send(Uri uri, bool media, CancellationToken token)
        {
            // The URL, headers and extension deliberately disagree with the content.
            var body = media ? Files[Int32.Parse(Path.GetFileNameWithoutExtension(uri.AbsolutePath))]
                : Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(new {
                    aweme_id=Id, desc="离线图集", images=Variants
                        ? new object[] {new {originalUrl="https://test.douyinpic.com/0.jpg",
                            url_list=new[]{"https://test.douyinpic.com/1.jpg"}}}
                        : Files.Select((v,i)=>new {
                            url_list = new[]{"https://test.douyinpic.com/"+i+".jpg"}
                        }).ToArray()
                }));
            return new Reply { Body = new MemoryStream(body), Length = body.Length, Status = 200,
                ContentType = media ? "image/jpeg" : "application/json" };
        }
    }

    static void Recommended(byte[] first, byte[] second, string expectedName, byte[] expected)
    {
        var task = new Downloader(new Local {Files=new[]{first,second}, Variants=true}, null, CancellationToken.None) {
            Mode = GalleryMode.Images, CleanImages = true, PreserveSource = true, Format = ImageChoice.Jpeg
        };
        var path = task.Save("https://www.douyin.com/note/"+Id, root);
        using (var zip = new ZipArchive(File.OpenRead(path),ZipArchiveMode.Read))
        {
            Check(zip.Entries.Single().Name == expectedName, "recommended format " + expectedName);
            using (var stream=zip.Entries[0].Open())
            using (var bytes=new MemoryStream())
            {
                stream.CopyTo(bytes);
                Check(bytes.ToArray().SequenceEqual(expected), "recommended image selection " + expectedName);
            }
        }
        Check(task.QualityReport.Contains("已核对 2 个版本"),"compare both variants");
        File.Delete(path);
    }
    static void Album(ImageChoice mode, byte[][] pictures, string names, bool clean = false)
    {
        var task = new Downloader(new Local {Files=pictures}, null, CancellationToken.None) {
            Mode = GalleryMode.Images, Format = mode, PreserveSource = clean, CleanImages = clean
        };
        var path = task.Save("https://www.douyin.com/note/"+Id, root);
        Check(task.ImageCount == pictures.Length && task.MissingCount==0, "all files converted");
        using(var zip = new ZipArchive(File.OpenRead(path),ZipArchiveMode.Read))
        {
            Check(String.Join(" ", zip.Entries.Select(e=>e.Name))==names,"archive names for "+mode);
            foreach (var entry in zip.Entries)
            using (var stream = entry.Open())
            using (var b = new MemoryStream())
            {
                stream.CopyTo(b);
                Check(BitConverter.ToString(b.GetBuffer(),0,4)!="52-49-46-46", "no WebP under another name");
                b.Position=0;
                var d=BitmapDecoder.Create(b,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                Check(d.Frames.Count==(entry.Name.EndsWith(".gif")?2:1), "animation not flattened");
            }
        }
        Check(Directory.GetFiles(root,"*.part").Length==0,"album temporary files removed");
        File.Delete(path);
    }

    public static void Main()
    {
        root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"pictures-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var png = ConvertPicture(Red,ImageChoice.Auto,".png");
            var jpg = ConvertPicture(Red,ImageChoice.Jpeg,".jpg");
            var transparent = ConvertPicture(Green,ImageChoice.Jpeg,".png");
            Check(png.SequenceEqual(ConvertPicture(Red,ImageChoice.Png,".png")),"default = PNG for WebP");
            Picture(png,1,255,0,255);
            Picture(jpg,1,255,0,255);
            Picture(transparent,1,0,255,128);
            Picture(ConvertPicture(png,ImageChoice.Jpeg,".jpg"),1,255,0,255);
            Picture(ConvertPicture(jpg,ImageChoice.Png,".png"),1,255,0,255);
            Check(ConvertPicture(transparent,ImageChoice.Jpeg,".png").SequenceEqual(transparent),"keep alpha");
            Check(ConvertPicture(jpg,ImageChoice.Jpeg,".jpg").SequenceEqual(jpg),"no second JPEG encoding");
            foreach (ImageChoice mode in Enum.GetValues(typeof(ImageChoice)))
            {
                var gif=ConvertPicture(Motion,mode,".gif");
                Picture(gif,2,255,0,255);
                Check(ConvertPicture(gif,mode,".gif").SequenceEqual(gif),"animated GIF unchanged");
                Check(ConvertPicture(Apng,mode,".png").SequenceEqual(Apng),"APNG unchanged");
            }
            string source=Path.Combine(root,"image.part"), dest=Path.Combine(root,"converted.part");
            var stop = new CancellationToken(true);
            bool cancelled=false;
            try { ImageExport.Prepare(source,".png",dest,ImageChoice.Auto,stop); }
            catch (OperationCanceledException) { cancelled=true; }
            Check(cancelled && !File.Exists(dest),"cancelled before conversion");
            File.Delete(source);
            var small = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z5AAAANhAWDvTtEgAAAAAElFTkSuQmCC");
            Recommended(Red,jpg,"001.jpg",jpg); // same size, WebP labelled original
            Recommended(Red,png,"001.png",png);
            Recommended(jpg,Red,"001.jpg",jpg);
            Recommended(small,Red,"001.png",png); // larger WebP beats a small native PNG
            Recommended(Red,small,"001.png",png);
            var stillGif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw==");
            var animatedGif = ConvertPicture(Motion,ImageChoice.Auto,".gif");
            File.Delete(source);
            Album(ImageChoice.Jpeg,new[]{stillGif,animatedGif,Apng,Green},"001.png 002.gif 003.png 004.png",true);
            byte[][] images={Red,Green,jpg,png,Motion,Apng};
            Album(ImageChoice.Auto,images,"001.png 002.png 003.jpg 004.png 005.gif 006.png");
            Album(ImageChoice.Jpeg,images,"001.jpg 002.png 003.jpg 004.jpg 005.gif 006.png");
            Album(ImageChoice.Png,images,"001.png 002.png 003.png 004.png 005.gif 006.png");
            string ff = Remux.FindTool();
            if (ff!=null)
            {
                File.WriteAllBytes(source,Red);
                foreach (ImageChoice mode in new[] {ImageChoice.Png,ImageChoice.Jpeg})
                {
                    string expected=mode==ImageChoice.Png?".png":".jpg";
                    Check(ImageExport.DecodeWithFFmpeg(ff,source,dest,mode,CancellationToken.None)==expected &&
                        PhotoFormat.Inspect(dest)==expected,"WebP decoder fallback");
                    Picture(File.ReadAllBytes(dest),1,255,0,255);
                    File.Delete(dest);
                }
            }
            Console.WriteLine("Passed: "+count+" image export checks");
        }
        finally
        {
            foreach(var file in Directory.GetFiles(root)) File.Delete(file);
            Directory.Delete(root);
        }
    }
}
