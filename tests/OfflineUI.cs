using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ClipSave;

internal static class OfflineUI
{
    const string Photo = "https://test.douyinpic.com/demo.png";
    const string Clip = "https://test.douyinvod.com/demo.mp4";
    static readonly byte[] Image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z5AAAANhAWDvTtEgAAAAAElFTkSuQmCC");
    static byte[] video;
    static bool openedPicker;

    sealed class Fixture : ITransport
    {
        internal readonly string Id, ShortUrl, Direct;
        internal readonly bool Album;
        internal int Redirects, Pages;

        public Fixture(int number)
        {
            Id = number.ToString("D19");
            Album = number == 3 || number == 4 || number == 6 || number == 8;
            ShortUrl = "https://v.douyin.com/OfflineClip_" + number + "/";
            Direct = "https://www.douyin.com/" + (Album ? "note/" : "video/") + Id;
        }

        static Reply Data(byte[] bytes, string type)
        {
            return new Reply { Status = 200, Body = new MemoryStream(bytes, false), Length = bytes.Length, ContentType = type };
        }

        public Reply Send(Uri uri, bool media, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (media && uri.AbsoluteUri == Photo && Album) return Data(Image, "image/png");
            if (media && uri.AbsoluteUri == Clip) return Data(video, "video/mp4");
            if (!media && Album && uri.AbsolutePath.EndsWith("/slidesinfo/")) return new Reply { Status = 404 };
            if (!media && uri.AbsoluteUri == ShortUrl)
            {
                ++Redirects;
                return new Reply { Status = 302, Location = "https://www.iesdouyin.com/share/" +
                    (Album ? "slides/" : "video/") + Id + "/?from=offline" };
            }
            if (!media && uri.AbsolutePath == "/share/video/" + Id + "/")
            {
                ++Pages;
                var motion = new { play_addr = new { url_list = new[] { Clip } } };
                object item = new { aweme_id = Id, desc = "样片", video = motion };
                if (Album) item = new { aweme_id = Id, desc = "图集",
                    images = new[] { new { url_list = new[] { Photo }, video = motion } } };
                return Data(Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(item)), "application/json");
            }
            throw new Exception("Unexpected fixture request " + uri.AbsolutePath);
        }
    }

    static bool Matches(ZipArchive archive, string name, byte[] bytes)
    {
        var entry = archive.GetEntry(name);
        if (entry == null) return false;
        using (var input = entry.Open())
        using (var memory = new MemoryStream())
        {
            input.CopyTo(memory);
            return memory.ToArray().SequenceEqual(bytes);
        }
    }

    static void Wait(Task run)
    {
        if (!run.IsCompleted)
        {
            var frame = new DispatcherFrame();
            run.ContinueWith(t => { frame.Continue = false; }, TaskScheduler.FromCurrentSynchronizationContext());
            Dispatcher.PushFrame(frame);
        }
        run.GetAwaiter().GetResult();
    }

    static void Test()
    {
        string root = AppDomain.CurrentDomain.BaseDirectory;
        video = File.ReadAllBytes(Path.Combine(root, "sample.mp4"));
        string output = Path.Combine(root, "offline-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        Fixture current = null;
        var screen = new Screen(output, () => current);
        var input = (TextBox)screen.Window.FindName("Input");
        var status = (TextBlock)screen.Window.FindName("Status");
        var action = (TextBlock)screen.Window.FindName("SaveText");
        var details = (Button)screen.Window.FindName("QualityButton");
        var page = (Grid)screen.Window.FindName("QualityPage");
        var body = (TextBox)screen.Window.FindName("QualityReport");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(75) };
        timer.Tick += delegate
        {
            foreach (Window w in Application.Current.Windows.OfType<Window>().ToArray())
                if (w.IsVisible && w.FindName("PickerRoot") != null)
                {
                    openedPicker = true;
                    w.Close();
                }
        };
        string[] templates = {
            "2.31 t@x.QA 06/01 ABc:/ :2pm 测试视频甲 #旅行 #海边  {0} 复制此链接，打开Dou音搜索，直接观看视频！",
            "3.12 :6pm DEf:/ 06/02 t@X.qq 第二条短片 #风景  {0} 复制此链接，打开Dou音搜索，直接观看视频！",
            "7.14 复制打开抖音，看看【示例作者的图文作品】山路 #散步 {0} gHi:/ 06/03 :8pm t@x.qq",
            "6.37 图文示例🤣 这里有 87 张图片，欢迎查看。\r\n#测试 #天际线  {0} 复制此链接，打开抖音搜索，直接观看视频！ t@X.QQ 06/04 JKl:/ :5pm",
            "{0}", "{0}", "{0}", "{0}"
        };
        timer.Start();
        int failed = 0;
        try
        {
            for (int i = 0; i < templates.Length; ++i)
            {
                current = new Fixture(i + 1);
                bool direct = i >= 6;
                string[] previous = Directory.GetFiles(output);
                openedPicker = false;
                input.Text = String.Format(templates[i], direct ? current.Direct : current.ShortUrl);
                // Refuse to launch Explorer if the previous saved state was not reset.
                if (action.Text != "识别并保存") throw new Exception("Previous save state was not reset.");
                if (details.Visibility != Visibility.Collapsed || body.Text.Length != 0)
                    throw new Exception("Previous quality report was not reset.");
                Wait(screen.Start());
                string[] added = Directory.GetFiles(output).Except(previous).ToArray();
                bool ok = !openedPicker && current.Redirects == (direct ? 0 : 1) && current.Pages == 1 &&
                    action.Text == "打开所在文件夹" && added.Length == 1 &&
                    added[0].EndsWith(current.Id + (current.Album ? ".zip" : ".mp4"), StringComparison.Ordinal);
                if (ok && current.Album)
                {
                    using (var zip = new ZipArchive(File.OpenRead(added[0]), ZipArchiveMode.Read))
                        ok = zip.Entries.Count == 2 && Matches(zip, "001.png", Image) && Matches(zip, "001.mp4", video);
                    ok &= details.Visibility == Visibility.Visible;
                    details.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    ok &= page.Visibility == Visibility.Visible && body.IsReadOnly && body.Text.Contains("001.png") &&
                        body.Text.Contains("001.mp4") && !body.Text.Contains("https://") &&
                        ((TextBlock)screen.Window.FindName("QualitySummary")).Text.Length != 0;
                    ((Button)screen.Window.FindName("QualityBack")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    ok &= page.Visibility == Visibility.Collapsed && action.Text == "打开所在文件夹";
                }
                else if (ok) ok = File.ReadAllBytes(added[0]).SequenceEqual(video) && details.Visibility == Visibility.Collapsed;
                if (!ok) ++failed;
                Console.WriteLine("{0} {1} {2} {3} picker={4} newFiles={5} {6}", ok ? "OK" : "FAIL", i + 1,
                    i < 4 ? "share" : direct ? "direct" : "short", current.Album ? "album" : "video",
                    openedPicker, added.Length, status.Text);
            }
            if (failed > 0) throw new Exception(failed + " single-post UI failures.");
        }
        finally
        {
            timer.Stop();
            screen.Window.Close();
            foreach (string path in Directory.GetFiles(output)) File.Delete(path);
            Directory.Delete(output);
        }
    }

    [STAThread]
    static int Main()
    {
        try
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            Test();
            app.Shutdown();
            return 0;
        }
        catch (Exception e) { Console.WriteLine(e); return 1; }
    }
}
