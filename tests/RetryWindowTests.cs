using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ClipSave;

internal static class RetryWindowTests
{
    static int checks;

    static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Retry window: " + detail);
        ++checks;
    }

    static void Click(Window window, string name)
    {
        var button = (Button)window.FindName(name);
        Check(button.IsEnabled, name + " is enabled");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    static BatchIssue Sample(int position, bool partial)
    {
        return new BatchIssue
        {
            Position = position,
            Partial = partial,
            Reason = partial ? "1 项未保存，详见 ZIP 内清单。" : "网络连接失败，请稍后重试。",
            Post = new ProfilePost
            {
                Id = "700000000000000" + position.ToString("D4"),
                Title = "海岸日记 " + position,
                Kind = partial ? PostKind.LivePhoto : PostKind.Video,
                Confirmed = true
            }
        };
    }

    static void Selection(string directory)
    {
        var result = new BatchResult { Total = 8, Saved = 5, Failed = 2, Partial = 1, Cancelled = true };
        result.Unfinished.Add(Sample(8, false).Post);
        result.Issues.Add(Sample(7, false));
        result.Issues.Add(Sample(2, false));
        result.Issues.Add(Sample(3, true));
        var form = new RetryWindow(result, directory);
        var w = form.Window;
        var list = (ListBox)w.FindName("Issues");
        var search = (TextBox)w.FindName("Search");
        var retry = (Button)w.FindName("RetrySelected");
        Check(list.Items.Count == 3 && ((TextBlock)w.FindName("Counts")).Text.Contains("已取消 1"), "unfinished excluded");
        var initial = list.Items.Cast<RetryItem>().ToArray();
        Check(initial.Select(r => r.Issue.Position).SequenceEqual(new[] { 2, 3, 7 }), "original order");
        Check(initial.Select(r => r.Chosen).SequenceEqual(new[] { true, false, true }), "default failures only");
        Check((string)retry.Content == "重试全部失败项", "retry all label");
        Check(form.LinkText() == initial[0].Issue.Post.Link + Environment.NewLine + initial[2].Issue.Post.Link,
            "copy canonical links for selected failures");
        ((RadioButton)w.FindName("Partial")).IsChecked = true;
        Check(list.Items.Count == 1 && !((RetryItem)list.Items[0]).Chosen, "filter keeps partial opt-in");
        Check(((TextBlock)w.FindName("Selected")).Text.Contains("筛选外 2"), "indicate hidden selection");
        Click(w, "ClearPicks");
        Check(!retry.IsEnabled && !((Button)w.FindName("CopyLinks")).IsEnabled &&
            !((Button)w.FindName("Export")).IsEnabled, "no actions without selection");
        initial[1].Chosen = true;
        Check(((TextBlock)w.FindName("PartialHint")).Text.Contains("新文件"), "warn about rebuilding entire post");
        Check((string)retry.Content == "重试所选", "selected only label");
        ((RadioButton)w.FindName("Failures")).IsChecked = true;
        Check(list.Items.Count == 2 && form.LinkText() == initial[1].Issue.Post.Link, "stable selection across filters");
        Click(w, "SelectFailed");
        Check(!initial[1].Chosen && initial[0].Chosen && initial[2].Chosen, "failed only shortcut");
        ((RadioButton)w.FindName("AllIssues")).IsChecked = true;
        search.Text = "网络";
        Check(list.Items.Count == 2, "reason search");
        search.Text = initial[2].Issue.Post.Id;
        Check(list.Items.Count == 1 && list.Items[0] == initial[2], "ID search");
        search.Text = "未命中的搜索词";
        Check(list.Items.Count == 0 && ((TextBlock)w.FindName("NoResults")).Visibility == Visibility.Visible, "empty search");
        Click(w, "ClearSearch");
        Check(list.Items.Count == 3, "clear search");
        initial[2].Chosen = false;
        initial[1].Chosen = true;
        var file = Path.Combine(directory, "retry.txt");
        form.ExportTo(file);
        var exported = File.ReadAllText(file);
        var links = PostList.Parse(exported).Posts.Select(p => p.Id);
        Check(links.SequenceEqual(initial.Take(2).Select(r => r.Issue.Post.Id)), "round-trip selected posts");
        Check(exported.Contains("网络连接失败") && exported.Contains("1 项未保存"), "keep reasons");
        Check(((TextBlock)w.FindName("Hint")).Text.Contains("已导出 2"), "export status");
        Click(w, "RetrySelected");
        Check(form.Selection.Select(i => i.Position).SequenceEqual(new[] { 2, 3 }), "submit explicit selection");
    }

    static void States(string directory)
    {
        var empty = new RetryWindow(new BatchResult { Total=4, Saved=4 }, directory);
        Check(!((Button)empty.Window.FindName("RetrySelected")).IsEnabled, "nothing to retry");
        Click(empty.Window, "Back");
        Check(empty.Selection == null, "close without action");

        var result = new BatchResult { Total=1, Saved=1, Partial=1 };
        result.Issues.Add(Sample(1, true));
        var partial = new RetryWindow(result, directory);
        Check(!((Button)partial.Window.FindName("RetrySelected")).IsEnabled &&
            !((Button)partial.Window.FindName("SelectFailed")).IsEnabled, "no implicit retry of partial-only batch");
        Click(partial.Window, "CancelRetry");
        Check(partial.Selection == null, "cancel without action");

        var many = new BatchResult { Total=151, Failed=151 };
        for (int i=1; i<=151; ++i) many.Issues.Add(Sample(i, false));
        var form = new RetryWindow(many, directory);
        Check(((ListBox)form.Window.FindName("Issues")).Items.Count == 151, "no displayed note limit");
        Click(form.Window, "RetrySelected");
        Check(form.Selection.Count == 151 && form.Selection.Last().Position == 151, "retry all beyond 20 items");
    }

    [STAThread] static int Main()
    {
        var app = new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "retry-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Selection(dir);
            States(dir);
            Console.WriteLine("Passed: " + checks + " retry window checks");
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
        finally
        {
            foreach (string path in Directory.GetFiles(dir, "*.txt")) File.Delete(path);
            Directory.Delete(dir);
            app.Shutdown();
        }
    }
}
