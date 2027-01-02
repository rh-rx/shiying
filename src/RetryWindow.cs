using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace ClipSave
{
    internal sealed class RetryItem : INotifyPropertyChanged
    {
        internal readonly BatchIssue Issue;
        readonly Action changed;
        bool chosen;
        public string Title { get; private set; }
        public string Reason { get; private set; }
        public string Detail { get; private set; }
        public bool Partial { get { return Issue.Partial; } }
        public string Status { get { return Partial ? "部分保存" : "失败"; } }
        public string Hint { get { return Title + "\n" + Issue.Post.Link + "\n" + Reason; } }
        public bool Chosen
        {
            get { return chosen; }
            set
            {
                if (chosen == value) return;
                chosen = value;
                var notify = PropertyChanged;
                if (notify != null) notify(this, new PropertyChangedEventArgs("Chosen"));
                changed();
            }
        }
        public event PropertyChangedEventHandler PropertyChanged;

        internal RetryItem(BatchIssue issue, Action refresh)
        {
            Issue = issue;
            changed = refresh;
            chosen = !issue.Partial;
            var post = issue.Post;
            Title = String.IsNullOrWhiteSpace(post.Title) ? "作品 " + post.Id :
                Regex.Replace(post.Title, @"\s+", " ").Trim();
            Reason = String.IsNullOrWhiteSpace(issue.Reason) ? "未返回具体原因。" : issue.Reason;
            string type;
            switch (post.Kind)
            {
                case PostKind.Video: type = "视频"; break;
                case PostKind.Gallery: type = "图文"; break;
                case PostKind.LivePhoto: type = "实况"; break;
                case PostKind.Article: type = "文章"; break;
                case PostKind.Text: type = "文字"; break;
                default: type = "其他"; break;
            }
            Detail = "第 " + issue.Position + " 条    ·    " + type + (post.Confirmed ? "" : "（待核验）") +
                "    ·    作品号 " + post.Id;
        }
    }

    internal sealed class RetryWindow
    {
        internal readonly Window Window;
        internal List<BatchIssue> Selection;
        readonly List<RetryItem> rows;
        readonly ListBox issues;
        readonly TextBox search;
        readonly TextBlock hint;
        readonly string directory;
        readonly int failed;
        bool bulk;

        T Get<T>(string name) where T : class { return (T)Window.FindName(name); }

        internal RetryWindow(BatchResult result, string directory)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("RetryWindow.xaml"))
                Window = (Window)XamlReader.Load(stream);
            var area = SystemParameters.WorkArea;
            var scale = Math.Min((area.Width - 10) / Window.Width, (area.Height - 10) / Window.Height);
            if (scale > 0 && scale < 1)
            {
                Window.Width *= scale;
                Window.Height *= scale;
            }

            this.directory = directory;
            var location = Get<TextBlock>("Location");
            location.Text = directory;
            location.ToolTip = directory;
            rows = result.Issues.OrderBy(r => r.Position).Select(r => new RetryItem(r, Summary)).ToList();
            failed = rows.Count(r => !r.Partial);
            issues = Get<ListBox>("Issues");
            search = Get<TextBox>("Search");
            hint = Get<TextBlock>("Hint");
            issues.ItemsSource = rows;
            var unfinished = result.Unfinished.Count;
            Get<TextBlock>("Counts").Text = "本批共 " + result.Total + " 条    ·    完整保存 " +
                Math.Max(0, result.Saved - result.Partial) + " 条" +
                (unfinished > 0 ? "    ·    已取消 " + unfinished + " 条" : "");
            Get<TextBlock>("PartialHint").Visibility = rows.Count > failed ? Visibility.Visible : Visibility.Collapsed;
            Get<RadioButton>("AllIssues").Tag = rows.Count.ToString();
            Get<RadioButton>("Failures").Tag = failed.ToString();
            Get<RadioButton>("Partial").Tag = (rows.Count - failed).ToString();
            foreach (string tab in new[] { "AllIssues", "Failures", "Partial" })
                Get<RadioButton>(tab).Checked += delegate { Filter(); };
            search.TextChanged += delegate { Filter(); };
            Get<Button>("ClearSearch").Click += delegate { search.Clear(); search.Focus(); };
            Get<Button>("Back").Click += delegate { Window.Close(); };
            Get<Button>("CancelRetry").Click += delegate { Window.Close(); };
            Get<Button>("ClearPicks").Click += delegate { SetSelection(false); };
            Get<Button>("SelectFailed").Click += delegate { SetSelection(true); };
            Get<Button>("CopyLinks").Click += delegate { CopyLinks(); };
            Get<Button>("Export").Click += delegate { Export(); };
            Get<Button>("RetrySelected").Click += delegate
            {
                var selected = SelectedIssues();
                if (selected.Count == 0) return;
                Selection = selected;
                Window.Close();
            };
            Window.PreviewKeyDown += (sender, e) =>
            {
                if (e.Key == Key.Escape) { e.Handled = true; Window.Close(); }
                if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
                { e.Handled = true; search.Focus(); search.SelectAll(); }
            };
            Filter();
        }

        // Filtering changes visibility only. All actions target the same selection,
        // including checked items outside the current filter or search results.
        void Filter()
        {
            bool failures = Get<RadioButton>("Failures").IsChecked == true;
            bool partial = Get<RadioButton>("Partial").IsChecked == true;
            string term = search.Text.Trim();
            Get<TextBlock>("SearchHint").Visibility = search.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
            Get<Button>("ClearSearch").Visibility = search.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            issues.Items.Filter = value =>
            {
                var row = (RetryItem)value;
                return (!failures || !row.Partial) && (!partial || row.Partial) &&
                    (term.Length == 0 || row.Title.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0 ||
                     row.Detail.Contains(term) || row.Reason.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0);
            };
            Summary();
        }

        void SetSelection(bool allFailures)
        {
            bulk = true;
            foreach (var row in rows) row.Chosen = allFailures && !row.Partial;
            bulk = false;
            Summary();
        }

        void Summary()
        {
            if (bulk) return;
            int n = rows.Count(r => r.Chosen);
            int part = rows.Count(r => r.Chosen && r.Partial);
            int hidden = n - issues.Items.Cast<RetryItem>().Count(r => r.Chosen);
            bool allFailures = n > 0 && n == failed && part == 0;
            var empty = Get<TextBlock>("NoResults");
            empty.Text = rows.Count == 0 ? "没有失败或部分保存的作品" : "没有匹配的作品，请更换筛选条件";
            empty.Visibility = issues.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Get<TextBlock>("VisibleCount").Text = "当前显示 " + issues.Items.Count + " 条";
            Get<TextBlock>("Selected").Text = "已选 " + n + " 条" + (hidden > 0 ? "（含筛选外 " + hidden + " 条）" : "");
            Get<Button>("SelectFailed").IsEnabled = failed > 0 && !allFailures;
            Get<Button>("ClearPicks").IsEnabled = n > 0;
            Get<Button>("Export").IsEnabled = n > 0;
            Get<Button>("CopyLinks").IsEnabled = n > 0;
            var retry = Get<Button>("RetrySelected");
            retry.Content = allFailures ? "重试全部失败项" : "重试所选";
            retry.IsEnabled = n > 0;
            Get<TextBlock>("PartialHint").Text = part > 0 ?
                "已勾选 " + part + " 条部分保存项。重试会将整条作品另存为新文件，保留原文件。" :
                "部分保存项需手动勾选。重试会将整条作品另存为新文件，保留原文件。";
            Notice(rows.Count == 0 ? "可以关闭清单，返回主窗口。" :
                n == 0 ? "勾选作品后，可复制链接、导出清单或重试。" :
                hidden > 0 ? "重试、复制和导出均包含筛选外的 " + hidden + " 条已选作品。" :
                "可将所选作品和失败原因导出为 TXT，稍后在主窗口导入。", false);
        }

        List<BatchIssue> SelectedIssues()
        {
            return rows.Where(r => r.Chosen).Select(r => r.Issue).ToList();
        }

        void Notice(string message, bool error)
        {
            hint.Text = message;
            hint.Foreground = error ? Brushes.Firebrick : new SolidColorBrush(Color.FromRgb(93, 98, 133));
        }

        internal string LinkText()
        {
            return String.Join(Environment.NewLine, SelectedIssues().Select(i => i.Post.Link));
        }

        void CopyLinks()
        {
            var links = LinkText();
            if (links.Length == 0) return;
            try
            {
                Clipboard.SetText(links);
                Notice("已复制所选作品的链接，每行一条。", false);
            }
            catch (ExternalException) { Notice("剪贴板正忙，请稍后重试。", true); }
        }

        void Export()
        {
            if (!rows.Any(r => r.Chosen)) return;
            try
            {
                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "导出所选作品的失败清单",
                    Filter = "拾映作品清单 (*.txt)|*.txt",
                    FileName = "拾映-失败清单-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt",
                    DefaultExt = ".txt",
                    AddExtension = true,
                    OverwritePrompt = false
                };
                if (Directory.Exists(directory)) dialog.InitialDirectory = directory;
                if (dialog.ShowDialog(Window) == true) ExportTo(dialog.FileName);
            }
            catch (Exception e)
            {
                if (e is OutOfMemoryException || e is AccessViolationException) throw;
                Notice("无法打开导出窗口，请检查保存目录后重试。", true);
            }
        }

        internal void ExportTo(string filePath)
        {
            var chosen = SelectedIssues();
            if (chosen.Count == 0) return;
            try
            {
                var paths = Batch.Export(chosen, filePath);
                if (paths.Count == 0) { Notice("没有可导出的条目。", true); return; }
                Notice("已导出 " + chosen.Count + " 条作品" +
                    (paths.Count == 1 ? "，文件为 " + paths[0] :
                        "，共 " + paths.Count + " 份 TXT，首份为 " + paths[0]), false);
            }
            catch (UserError e) { Notice(e.Message, true); }
            catch (UnauthorizedAccessException) { Notice("无法写入所选位置，请更换目录。", true); }
            catch (IOException) { Notice("导出失败，请确认目录可写且磁盘空间充足。", true); }
        }
    }
}
