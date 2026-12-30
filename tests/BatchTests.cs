using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using ClipSave;

internal static class BatchTests
{
    const string Clip = "https://test.douyinvod.com/sample.mp4";
    const string Photo = "https://test.douyinpic.com/photo.png";
    const string Missing = "https://test.douyinpic.com/missing.png?sig=private-test-value";
    static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z5AAAANhAWDvTtEgAAAAAElFTkSuQmCC");
    static byte[] sample;
    static string root;

    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception("Batch test failed: " + reason);
    }

    static ProfilePost Post(int n)
    {
        return new ProfilePost { Id = n.ToString("D19"), Title = "private-test-value", IsGallery = n == 5 || n == 6 };
    }

    static Reply Data(byte[] bytes, string type)
    {
        return new Reply { Status = 200, Body = new MemoryStream(bytes, false), Length = bytes.Length, ContentType = type };
    }

    sealed class Fake : ITransport
    {
        public readonly List<string> Requests = new List<string>();

        public Reply Send(Uri uri, bool media, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Requests.Add(uri.AbsoluteUri);
            if (media)
            {
                if (uri.AbsoluteUri == Clip) return Data(sample, "video/mp4");
                if (uri.AbsoluteUri == Photo) return Data(Png, "image/png");
                if (uri.AbsoluteUri == Missing) return new Reply { Status = 404 };
                throw new Exception("Unexpected media");
            }
            if (uri.AbsolutePath.EndsWith("/slidesinfo/")) return new Reply { Status = 403 };
            string id = uri.AbsolutePath.TrimEnd('/').Split('/').Last();
            if (id == Post(3).Id) throw new IOException("private-test-value " + Missing);
            if (id == Post(7).Id) return new Reply { Status = 404 };
            object post = new { aweme_id = id, desc = "测试", video = new { play_addr = Clip } };
            if (id == Post(5).Id || id == Post(6).Id)
            {
                string[] urls = id == Post(5).Id ? new[] { Photo, Missing } : new[] { Photo };
                post = new { aweme_id = id, desc = "相册", images = urls.Select(u => new { url_list = new[] { u } }).ToArray() };
            }
            return Data(Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(post)), "application/json");
        }
    }

    static string Page(int n) { return "https://www.iesdouyin.com/share/video/" + Post(n).Id + "/"; }

    static void SelectedOnly()
    {
        var all = new[] { Post(1), Post(2), Post(3), Post(4), Post(7) };
        var selected = new[] { all[3], all[2], Post(4), all[0], all[4] };
        var fake = new Fake();
        var started = new List<string>();
        int created = 0;
        var result = Batch.Run(selected, root,
            () => { ++created; return new Downloader(fake, null, CancellationToken.None); },
            (i, total, p) => started.Add(i + "/" + total + " " + p.Id), CancellationToken.None);
        Check(created == 4 && started.SequenceEqual(new[] { 4, 3, 1, 7 }.Select((n, i) => (i + 1) + "/4 " + Post(n).Id)),
            "deduplication, progress and selection order");
        Check(fake.Requests.SequenceEqual(new[] { Page(4), Clip, Page(3), Page(1), Clip, Page(7) }), "only selected posts");
        Check(result.Saved == 2 && result.Partial == 0 && result.Failed == 2 && !result.Cancelled, "continue after failure");
        Check(result.Notes.Count == 2 && result.Notes.All(s => !s.Contains("private-test-value")), "private diagnostics");
        Check(result.Reports.Count == 0, "ordinary video has no photo report");
        Check(result.LastPath.EndsWith(Post(1).Id + ".mp4"), "last successful file survives final failure");
        Check(Directory.GetFiles(root).Length == 2 && Directory.GetFiles(root).All(path =>
            File.ReadAllBytes(path).SequenceEqual(sample)), "exact bytes and no additional files");
    }

    static void Gallery(int n, GalleryMode mode, string expected)
    {
        var fake = new Fake();
        var result = Batch.Run(new[] { Post(n) }, root,
            () => new Downloader(fake, null, CancellationToken.None) { Mode = mode }, null, CancellationToken.None);
        Check(result.Saved == 1 && result.Partial == 1 && result.Failed == 0, "partial is a subset of saved");
        string note = result.Notes.Single();
        Check(note.Contains(expected) && !note.Contains("private-test-value"), "gallery note");
        var report = result.Reports.Single();
        Check(report.Label.Contains(Post(n).Id) && report.Body.Contains("001.png") && !String.IsNullOrEmpty(report.Summary)
            && !report.Body.Contains("private-test-value") && !report.Body.Contains("https://"), "gallery quality details");
        using (var zip = new ZipArchive(File.OpenRead(result.LastPath), ZipArchiveMode.Read))
            Check(zip.GetEntry("001.png") != null && zip.Entries.Count == (n == 5 ? 2 : 1), "gallery archive");
    }

    static void Cancel()
    {
        var fake = new Fake();
        using (var stop = new CancellationTokenSource())
        {
            var posts = new[] { Post(8), Post(9), Post(10) };
            int current = 0;
            var result = Batch.Run(posts, root, () => new Downloader(fake, p =>
            {
                if (current == 2 && p.Bytes > 0) stop.Cancel();
            }, stop.Token), (i, total, p) => current = i, stop.Token);
            Check(current == 2 && result.Cancelled && result.Saved == 1 && result.Failed == 0 && result.Notes.Count == 0,
                "cancellation keeps earlier successes");
            Check(File.Exists(result.LastPath) && result.LastPath.EndsWith(Post(8).Id + ".mp4"), "last file before cancellation");
            Check(fake.Requests.SequenceEqual(new[] { Page(8), Clip, Page(9), Clip }), "no later requests");
            result = Batch.Run(posts, root, null, (i, total, p) => ++current, stop.Token);
            Check(current == 2 && result.Cancelled && result.Saved == 0 && result.Failed == 0, "pre-cancelled batch");
        }
    }

    public static int Main()
    {
        string here = AppDomain.CurrentDomain.BaseDirectory;
        sample = File.ReadAllBytes(Path.Combine(here, "sample.mp4"));
        root = Path.Combine(here, "batch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var empty = Batch.Run(new ProfilePost[0], root, null, null, CancellationToken.None);
            Check(empty.Saved == 0 && empty.Failed == 0 && !empty.Cancelled && empty.LastPath == null, "empty selection");
            SelectedOnly();
            Gallery(5, GalleryMode.Images, "1 项未保存");
            Gallery(6, GalleryMode.All, "未能核实");
            Cancel();
            Check(Directory.GetFiles(root).Length == 5 && !Directory.GetFiles(root, "*.part").Any(), "no temp files");
            var mixed = Batch.Run(new[] { Post(6), Post(1), Post(3), Post(5) }, root,
                () => new Downloader(new Fake(), null, CancellationToken.None) { Mode = GalleryMode.Images }, null, CancellationToken.None);
            Check(mixed.Reports.Count == 2 && mixed.Reports[0].Label.Contains(Post(6).Id) &&
                mixed.Reports[1].Label.Contains(Post(5).Id), "quality picker keeps successful gallery order");
            var failures = Batch.Run(Enumerable.Range(1, 30).Select(Post).ToArray(), root,
                () => { throw new IOException(Missing); }, null, CancellationToken.None);
            Check(failures.Failed == 30 && failures.Notes.Count == 21 && failures.Notes.Last().Contains("10"), "bounded notes");
            Console.WriteLine("Passed: offline selection, deduplication, failures, partial albums and cancellation");
            return 0;
        }
        finally
        {
            foreach (string path in Directory.GetFiles(root)) File.Delete(path);
            Directory.Delete(root);
        }
    }
}
