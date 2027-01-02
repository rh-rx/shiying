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
        public bool Recovered;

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
            if (!Recovered && id == Post(3).Id) throw new IOException("private-test-value " + Missing);
            if (!Recovered && id == Post(7).Id) return new Reply { Status = 404 };
            object post = new { aweme_id = id, desc = "测试", video = new { play_addr = Clip } };
            if (id == Post(5).Id || id == Post(6).Id)
            {
                string[] urls = id == Post(5).Id && !Recovered ? new[] { Photo, Missing } : new[] { Photo };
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
        Check(result.Total == 4 && result.Issues.Select(i => i.Position).SequenceEqual(new[] { 2, 4 }) &&
            result.Issues.All(i => !i.Partial && !i.Reason.Contains("private-test-value")), "ordered failures");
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
            Check(result.Unfinished.Select(p=>p.Id).SequenceEqual(new[]{Post(9).Id,Post(10).Id}) &&
                result.Issues.Count == 0, "cancelled and not started are not failures");
            Check(File.Exists(result.LastPath) && result.LastPath.EndsWith(Post(8).Id + ".mp4"), "last file before cancellation");
            Check(fake.Requests.SequenceEqual(new[] { Page(8), Clip, Page(9), Clip }), "no later requests");
            result = Batch.Run(posts, root, null, (i, total, p) => ++current, stop.Token);
            Check(current == 2 && result.Cancelled && result.Saved == 0 && result.Failed == 0 &&
                result.Unfinished.Count == posts.Length, "pre-cancelled batch");
        }
    }

    static void Retry()
    {
        var posts = new[] { Post(1), Post(3), Post(5), Post(7), Post(6), Post(3) };
        posts[2].ApplyKind(PostKind.LivePhoto,true);
        posts[2].Cover = Missing;
        var first = Batch.Run(posts,root,() => new Downloader(new Fake(),null,CancellationToken.None)
            { Mode=GalleryMode.Images },null,CancellationToken.None);
        Check(first.Total==5 && first.Failed==2 && first.Saved==3 && first.Partial==1 &&
            first.Issues.Count==3 && first.Reports.Count==2,"mixed outcome");
        var album=first.Issues.Single(i=>i.Partial);
        Check(album.Position==3 && album.Post.Kind==PostKind.LivePhoto && album.Post.Confirmed &&
            album.Post.Cover=="" && album.Reason.Contains("1 项"),"preserve metadata but drop CDN URL");
        var net = new Fake { Recovered=true };
        Func<Downloader> create = () => new Downloader(net,null,CancellationToken.None) { Mode=GalleryMode.Images };
        var fixedOne = Batch.Retry(first, new[]{Post(1),Post(3),Post(3),Post(80)}, root, create,
            (n,total,post)=>Check(n==1 && total==1 && post.Id==Post(3).Id,"progress counts only eligible selection"),
            CancellationToken.None);
        Check(net.Requests.SequenceEqual(new[]{Page(3),Clip}),"retry ignores successful, duplicate and foreign IDs");
        Check(first.Issues.Count==3 && first.Saved==3 && fixedOne.Total==5 && fixedOne.Saved==4 &&
            fixedOne.Failed==1 && fixedOne.Partial==1 && fixedOne.Issues.Select(i=>i.Position).SequenceEqual(new[]{3,4}),
            "retry merges without mutating prior snapshot");
        var failedAlbum = Batch.Retry(fixedOne, new[]{Post(5)},root,
            ()=>{throw new IOException(Missing);},null,CancellationToken.None);
        Check(failedAlbum.Saved==4 && failedAlbum.Failed==1 && failedAlbum.Partial==1 &&
            failedAlbum.Issues[0].Reason.Contains("重试失败") && failedAlbum.Reports.Count==2 &&
            failedAlbum.LastPath==fixedOne.LastPath,"failed retry keeps old partial file");
        var all = Batch.Retry(failedAlbum, posts, root, create, null, CancellationToken.None);
        Check(all.Total==5 && all.Saved==5 && all.Failed==0 && all.Partial==0 && all.Notes.Count==0 &&
            all.Issues.Count==0 && all.Reports.Count==2 && all.Reports[0].Label.Contains("第 3 条") &&
            all.Reports[1].Label.Contains("第 5 条"),"partial becomes full, update original report in place");
        Check(Directory.GetFiles(root,"*_"+Post(5).Id+"*.zip").Length>=2,"partial retry preserves prior ZIP");
        net.Requests.Clear();
        var same = Batch.Retry(all, posts, root, create, null, CancellationToken.None);
        Check(same.Saved==5 && net.Requests.Count==0,"replaying finished queue makes no requests");
        using (var stop = new CancellationTokenSource())
        {
            var cancelled = Batch.Retry(first, posts,root,create,
                (n,t,p)=>{if(n==2)stop.Cancel();},stop.Token);
            Check(cancelled.Cancelled && cancelled.Saved==4 && cancelled.Failed==1 && cancelled.Partial==1 &&
                cancelled.Unfinished.Count==0 && cancelled.Issues.Select(i=>i.Position).SequenceEqual(new[]{3,4}) &&
                net.Requests.SequenceEqual(new[]{Page(3),Clip}),"cancel retry keeps unprocessed issues");
        }
        using (var stop = new CancellationTokenSource())
        {
            var a = Batch.Run(posts,root,()=>new Downloader(new Fake(),null,stop.Token),
                (n,t,p)=>{if(n==3)stop.Cancel();},stop.Token);
            var b = Batch.Retry(a,posts,root,create,null,CancellationToken.None);
            Check(b.Saved==2 && b.Failed==0 && b.Unfinished.Count==3 && b.Total==5 &&
                b.Unfinished.Select(p=>p.Id).SequenceEqual(new[]{Post(5).Id,Post(7).Id,Post(6).Id}),
                "initial cancellation is recorded separately from retry");
        }
    }

    static void Export()
    {
        string file=Path.Combine(root,"清单.txt");
        var items=new List<BatchIssue>();
        var post=Post(5);
        post.Title="春日 & 风景😀\r\n# 分享 "+Missing;
        post.Cover=Missing;
        items.Add(new BatchIssue{Post=post,Position=2,Partial=true,Reason="1 项未保存。"});
        items.Add(items[0]);
        var single=Batch.Export(items,file);
        var text=File.ReadAllText(single.Single(),new UTF8Encoding(true,true));
        Check(text.StartsWith("# 拾映作品清单\r\n") && text.Contains("春日 & 风景😀") &&
            text.Contains("部分保存") && text.Contains("1 项未保存") &&
            !text.Contains("private-test-value") && !text.Contains("sig="),"safe UTF-8 clear text");
        var one=PostList.Parse(text).Posts.Single();
        Check(one.Id==post.Id && one.IsGallery && one.Title.Contains("春日 & 风景😀"),"single-item import with title");
        var collision=Batch.Export(items,file);
        Check(collision.Single()!=file && File.ReadAllText(file)==text,"never overwrite an existing file");
        for (int i=100;i<605;i++)
        {
            var p=Post(i);
            p.Title=new string('长',180)+new[]{"示例.org","abc.net，文字","ABC:/","&#10;# 标题",
                "file:///C:/private-test-value","https：／／test.invalid/private-test-value",
                "C:\\Users\\private-test-value","签名 ?sig=private-test-value"}[i%8];
            if (i==300) p.Title=new string('测',511)+"🌊"+new string('试',500);
            if (i==400) p.IsArticle=true;
            items.Add(new BatchIssue{Post=p,Position=i,Reason="请稍后重试。"});
        }
        var parts=Batch.Export(items,file);
        Check(parts.Count>1 && parts[0].EndsWith("-001.txt"),"large list split into numbered parts");
        var returned=new List<ProfilePost>();
        foreach (string path in parts)
        {
            var str=File.ReadAllText(path,new UTF8Encoding(true,true));
            Check(str.Length<=32768 && new FileInfo(path).Length<=131072 &&
                !str.Contains("private-test-value") && !str.Contains("\ufffd"),"clean import within both limits");
            returned.AddRange(PostList.Parse(str).Posts);
        }
        Check(returned.Count==506 && returned.Select(p=>p.Id).SequenceEqual(items.Select(i=>i.Post.Id).Distinct()) &&
            returned.Single(p=>p.Id==Post(400).Id).IsArticle,"re-import all files in order");
        Check(Batch.Export(new BatchIssue[0],file).Count==0,"empty export creates nothing");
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
            Check(failures.Issues.Count == 30 && failures.Issues.Last().Position == 30, "unbounded retry list");
            Retry();
            Export();
            Console.WriteLine("Passed: offline selection, deduplication, partial results, retry, cancellation and TXT round trips");
            return 0;
        }
        finally
        {
            foreach (string path in Directory.GetFiles(root)) File.Delete(path);
            Directory.Delete(root);
        }
    }
}
