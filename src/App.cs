using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

[assembly: AssemblyTitle("拾映 · 抖音作品保存")]
[assembly: AssemblyDescription("从抖音作品或博主主页保存视频、图文、实况照片和文章")]
[assembly: AssemblyProduct("拾映")]
[assembly: AssemblyVersion("1.9.9.0")]
[assembly: AssemblyFileVersion("1.9.9.0")]

namespace ClipSave
{
    internal static class App
    {
        [STAThread]
        public static void Main()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            try
            {
                var app = new Application();
                var screen = new Screen();
                app.Run(screen.Window);
            }
            catch (Exception ex)
            {
                MessageBox.Show("无法启动拾映。\n" + ex.GetBaseException().Message, "拾映", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    internal sealed class Screen
    {
        internal readonly Window Window;
        readonly TextBox input;
        readonly TextBlock folder, placeholder, status, message, amount, saveText;
        readonly Border card;
        readonly Grid busy, qualityPage;
        readonly Button paste, clear, choose, save, cancel, qualityButton, copyQuality;
        readonly ComboBox qualityPosts;
        readonly CheckBox sessionReview;
        readonly TextBox qualityReport;
        readonly ProgressBar progress;
        readonly FrameworkElement downloadIcon, notice;
        readonly Brush border;
        readonly Func<ITransport> createTransport;
        readonly Button issuesButton;
        BatchResult lastBatch;
        string saved;
        CancellationTokenSource operation;
        bool closing;
        static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(91, 83, 222));
        static readonly Brush Error = new SolidColorBrush(Color.FromRgb(184, 52, 73));
        static readonly Brush Success = new SolidColorBrush(Color.FromRgb(17, 119, 92));
        static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(98, 104, 137));

        public Screen(string directory = null, Func<ITransport> factory = null)
        {
            createTransport = factory ?? (() => new Transport());
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
                Window = (Window)XamlReader.Load(stream);
            var area = SystemParameters.WorkArea;
            double scale = Math.Min(1, Math.Min((area.Width - 10) / 640, (area.Height - 10) / 720));
            if (scale > 0 && scale < 1) { Window.Width = 640 * scale; Window.Height = 720 * scale; }
            input = Get<TextBox>("Input");
            folder = Get<TextBlock>("Folder");
            placeholder = Get<TextBlock>("Placeholder");
            status = Get<TextBlock>("Status");
            message = Get<TextBlock>("Message");
            amount = Get<TextBlock>("Amount");
            saveText = Get<TextBlock>("SaveText");
            card = Get<Border>("InputCard");
            busy = Get<Grid>("Busy");
            progress = Get<ProgressBar>("Progress");
            paste = Get<Button>("Paste");
            clear = Get<Button>("Clear");
            choose = Get<Button>("Choose");
            save = Get<Button>("Save");
            cancel = Get<Button>("Cancel");
            qualityPage = Get<Grid>("QualityPage");
            qualityButton = Get<Button>("QualityButton");
            issuesButton = Get<Button>("BatchIssues");
            issuesButton.Click += async delegate { await ReviewIssues(); };
            qualityPosts = Get<ComboBox>("QualityPosts");
            sessionReview = Get<CheckBox>("SessionReview");
            sessionReview.Checked += delegate { Reset(); };
            sessionReview.Unchecked += delegate { Reset(); };
            qualityReport = Get<TextBox>("QualityReport");
            copyQuality = Get<Button>("CopyQuality");
            qualityButton.Click += delegate { ShowQuality(true); };
            Get<Button>("QualityBack").Click += delegate { ShowQuality(false); };
            qualityPosts.SelectionChanged += delegate { SelectQuality(); };
            copyQuality.Click += delegate
            {
                var item = qualityPosts.SelectedItem as GalleryReport;
                if (item == null) return;
                try
                {
                    Clipboard.SetText(item.Label + Environment.NewLine + item.Summary + Environment.NewLine + item.Body);
                    copyQuality.Content = "已复制";
                }
                catch (ExternalException) { copyQuality.Content = "请重试"; }
            };
            downloadIcon = Get<FrameworkElement>("DownloadIcon");
            notice = Get<FrameworkElement>("Notice");
            border = card.BorderBrush;
            SetFolder(directory ?? Folders.Initial());
            Get<Button>("Minimize").Click += delegate { Window.WindowState = WindowState.Minimized; };
            Get<Button>("Exit").Click += delegate { Window.Close(); };
            Get<Button>("ClearLogin").Click += async delegate
            {
                if(operation!=null)return;
                if(MessageBox.Show(Window,"清除本机拾映保存的抖音登录状态？\n\n这会删除拾映专用浏览器的登录资料、站点数据和缓存。下次需要登录时，请在抖音网页重新登录。\n\n已下载的作品、保存位置和日常浏览器不受影响。",
                    "清除登录",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                Window.IsEnabled=false;
                try
                {
                    bool changed=await Task.Run(()=>LoginStorage.Clear());
                    sessionReview.IsChecked=false;
                    Info(changed?"已清除本机的拾映登录资料。":"此电脑上没有拾映保存的登录资料。",Success);
                }
                catch(UserError ex){Info(ex.Message,Error);}
                catch(Exception){Info("未能清除登录资料，请关闭拾映专用浏览器后重试。",Error);}
                finally { Window.IsEnabled=true; }
            };
            Get<Button>("Import").Click += async delegate
            {
                if(operation!=null)return;
                try
                {
                    var dialog=new Microsoft.Win32.OpenFileDialog { Title="导入作品清单",Filter="作品清单 (*.txt)|*.txt",Multiselect=false,CheckFileExists=true };
                    if(dialog.ShowDialog(Window)!=true)return;
                    if(new FileInfo(dialog.FileName).Length>131072)throw new UserError("清单过大，请分批导入。");
                    string list=File.ReadAllText(dialog.FileName);
                    if(PostList.Parse(list)==null)throw new UserError("请使用作品清单，或直接粘贴单条作品链接。");
                    Reset(); input.Text=list;await Start();
                }
                catch(Exception ex){Info(ErrorText(ex),Error);}
            };
            Get<Button>("Help").Click += delegate
            {
                MessageBox.Show(Window, "复制抖音作品或博主主页链接，粘贴到拾映，点击「识别并保存」。\n\n"
                    + "文章　单条和批量保存都能自动识别文章。纯文字保存为 UTF-8 编码的 TXT，有插图时将正文和按顺序编号的插图打包成 ZIP。\n\n"
                    + "博主主页　首次最多预览 15 条，点「加载更多」可选择全部或指定范围。按标题、作品号或类型筛选，勾选后点「下载所选」。\n"
                    + "核验类型　检查已加载的待核验作品。含实况照片的整组图文归入「实况」。「文字」和「其他」可筛选，未必能保存。\n"
                    + "作品清单　可粘贴多条完整的作品网址，每行一条，也可导入 UTF-8 格式的 TXT 清单。仅下载勾选的条目。\n"
                    + "失败清单　批量保存后可查看原因、勾选重试或导出清单。重试使用主窗口当前的目录和设置。部分保存的作品需单独勾选，将整条另存。开始下一批或退出前，请导出要保留的清单。\n\n"
                    + "推荐保存　静态图优先选高分辨率，同尺寸优先 JPEG 或 PNG。选中 WebP 时，静态图转 PNG，动图转 GIF。视频和实况片段保留平台格式。\n\n"
                    + "原样保存　保留平台提供的格式，可能包含 WebP 图片和 MOV 视频。平台可能已转码，不能保证与作者上传的文件一致。\n\n"
                    + "兼容格式　可指定 JPEG 或 PNG，透明图保留 PNG，动图保留动画。普通 MOV 视频通过本机 FFmpeg 无损转封装为 MP4。\n\n"
                    + "图文　图片和实况片段分别优选高画质，按顺序打包成 ZIP。同编号的照片和片段配对，例如 002.jpg 和 002.mp4。\n"
                    + "「全部」保留所有素材，「仅图片」跳过独立片段，「仅实况」跳过普通图片。保存后点「画质详情」核对来源和保存尺寸，批量下载可切换作品。\n\n"
                    + "只处理自己创作或已获授权的公开作品。若平台仅提供静态图，将无法取得实况片段。程序不会清除画面中原有的标识。\n\n"
                    + "复查画质　默认不使用登录状态。勾选后，拾映用本机已保存的登录在后台核对公开图文和实况片段。抖音可能记录访问，画质不一定提高。登录不可用时按公开结果保存，不弹出登录窗口。\n\n"
                    + "主页加载更多　选择范围后使用本机登录状态。抖音要求登录或验证时会打开网页。共用电脑请在使用后点击右上角「清除登录」。\n"
                    + "Enter 识别　·　Esc 取消或返回", "使用帮助  ·  拾映 1.9.9", MessageBoxButton.OK, MessageBoxImage.Information);
            };
            foreach (string name in new[] { "All", "Images", "Live" })
                Get<RadioButton>(name).Checked += delegate
                {
                    var mode = SelectedMode();
                    Get<TextBlock>("ModeHelp").Text = mode == GalleryMode.Live ? "只保存实况照片和对应片段，跳过普通图"
                        : mode == GalleryMode.Images ? "保留所有图片，跳过独立动态片段" : "图片和实况片段按相同编号配对";
                    Reset();
                };
            foreach (string name in new[] { "Recommended", "Original", "Compatible", "Auto", "Jpeg", "Png" })
                Get<RadioButton>(name).Checked += delegate
                {
                    RefreshFormat();
                    Reset();
                };
            RefreshFormat();
            paste.Click += delegate { PasteClipboard(); };
            clear.Click += delegate { input.Clear(); input.Focus(); };
            input.TextChanged += delegate
            {
                placeholder.Visibility = input.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
                clear.Visibility = input.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                Reset();
            };
            input.GotKeyboardFocus += delegate { card.BorderBrush = Accent; };
            input.LostKeyboardFocus += delegate { card.BorderBrush = border; };
            choose.Click += delegate
            {
                string choice;
                try { choice = Folders.Browse(Window, folder.Text); }
                catch (Exception) { Info("无法打开目录选择器，请再试一次。", Error); return; }
                if (String.IsNullOrEmpty(choice)) return;
                Reset();
                SetFolder(choice);
                Folders.Remember(choice);
            };
            save.Click += async delegate { await Start(); };
            cancel.Click += delegate { Stop(); };
            Window.PreviewKeyDown += async (s, e) =>
            {
                if (qualityPage.Visibility == Visibility.Visible)
                {
                    if (e.Key == Key.Escape && !qualityPosts.IsDropDownOpen) { e.Handled = true; ShowQuality(false); }
                    return;
                }
                if (e.Key == Key.Escape && operation != null) { e.Handled = true; Stop(); return; }
                if (operation != null) return;
                if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && !input.IsKeyboardFocusWithin)
                { e.Handled = true; PasteClipboard(); }
                if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) &&
                    (input.IsKeyboardFocusWithin || !(Keyboard.FocusedElement is Button) || Keyboard.Modifiers == ModifierKeys.Control))
                { e.Handled = true; await Start(); }
            };
            Window.Closing += (s, e) =>
            {
                if (operation == null) return;
                e.Cancel = true;
                closing = true;
                Stop();
            };
        }

        T Get<T>(string name) where T : class { return (T)Window.FindName(name); }

        GalleryMode SelectedMode()
        {
            return Get<RadioButton>("Live").IsChecked == true ? GalleryMode.Live
                : Get<RadioButton>("Images").IsChecked == true ? GalleryMode.Images : GalleryMode.All;
        }

        bool Recommended { get { return Get<RadioButton>("Recommended").IsChecked == true; } }
        bool Compatible { get { return Get<RadioButton>("Compatible").IsChecked == true; } }

        void RefreshFormat()
        {
            Get<TextBlock>("SourceHelp").Text = Recommended ? "静态图存为 JPEG 或 PNG，视频保留平台格式" :
                Compatible ? "普通视频存为 MP4，图片按下方格式保存" : "保留平台格式，可能包含 WebP 图片和 MOV 视频";
            if (!Compatible) Get<RadioButton>("Auto").IsChecked = true;
            Get<StackPanel>("Formats").IsEnabled = Compatible && operation == null;
            var format = SelectedFormat();
            Get<TextBlock>("FormatHelp").Text = Recommended ? "优先高分辨率，同尺寸优先 JPEG 或 PNG" :
                !Compatible ? "切换到「兼容格式」后可设置" :
                format == ImageChoice.Jpeg ? "静态图高质量编码，透明图保留 PNG" :
                format == ImageChoice.Png ? "静态图无损保存，适合文字和截图" : "静态 WebP 转 PNG，动图转 GIF";
        }

        ImageChoice SelectedFormat()
        {
            return Get<RadioButton>("Jpeg").IsChecked == true ? ImageChoice.Jpeg
                : Get<RadioButton>("Png").IsChecked == true ? ImageChoice.Png : ImageChoice.Auto;
        }

        void SetFolder(string path)
        {
            folder.Text = path;
            folder.ToolTip = path;
        }

        void PasteClipboard()
        {
            try
            {
                string text = Clipboard.GetText().Trim();
                if (text.Length == 0) { Info("剪贴板里没有文字，请先复制抖音链接。", Error); return; }
                if (text.Length > 32768) { Info("内容太长，请分批粘贴。", Error); return; }
                input.Text = text;
                input.Focus();
                input.CaretIndex = input.Text.Length;
                input.ScrollToHome();
                Reset();
            }
            catch (ExternalException) { Info("剪贴板暂时不可用，请按 Ctrl+V 重试。", Error); }
        }

        void Info(string note, Brush color)
        {
            status.Foreground = color;
            status.Text = note;
            status.ToolTip = note.Length == 0 ? null : note;
            status.Visibility = note.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            notice.Visibility = note.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void SetQuality(System.Collections.Generic.IList<GalleryReport> reports, bool batch)
        {
            if (reports.Count == 0) return;
            Get<Grid>("QualityPicker").Visibility = batch ? Visibility.Visible : Visibility.Collapsed;
            qualityPosts.ItemsSource = reports;
            qualityPosts.SelectedIndex = 0;
            qualityButton.Visibility = Visibility.Visible;
        }

        void SelectQuality()
        {
            var item = qualityPosts.SelectedItem as GalleryReport;
            Get<TextBlock>("QualitySummary").Text = item == null ? "" : item.Summary;
            qualityReport.Text = item == null ? "" : item.Body;
            qualityReport.ScrollToHome();
            copyQuality.Content = "复制详情";
        }

        void ShowQuality(bool show)
        {
            Get<Grid>("Dashboard").Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            qualityPage.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            Get<Button>("ClearLogin").IsEnabled = !show && operation == null;
            issuesButton.IsEnabled = !show && operation == null;
            if (show) qualityReport.Focus();
            else qualityButton.Focus();
        }

        void Reset()
        {
            saved = null;
            qualityPosts.ItemsSource = null;
            qualityButton.Visibility = Visibility.Collapsed;
            Info("", Muted);
            saveText.Text = "识别并保存";
            save.ToolTip = "识别并保存  Enter";
            downloadIcon.Visibility = Visibility.Visible;
        }

        void SetBusy(bool active)
        {
            input.IsReadOnly = active;
            sessionReview.IsEnabled = !active;
            Get<StackPanel>("Modes").IsEnabled = !active;
            Get<StackPanel>("Sources").IsEnabled = !active;
            Get<Button>("Import").IsEnabled = !active;
            Get<Button>("ClearLogin").IsEnabled = !active;
            issuesButton.IsEnabled = !active;
            Get<StackPanel>("Formats").IsEnabled = !active && Compatible;
            paste.IsEnabled = clear.IsEnabled = choose.IsEnabled = !active;
            save.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
            busy.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            progress.Value = 0;
            progress.IsIndeterminate = active;
            amount.Text = "";
            message.Text = "正在识别链接…";
            cancel.IsEnabled = true;
        }

        void Stop()
        {
            if (operation == null) return;
            cancel.IsEnabled = false;
            message.Text = "正在取消…";
            operation.Cancel();
        }

        void Refresh(Transfer p)
        {
            message.Text = p.Message;
            progress.IsIndeterminate = p.Total <= 0;
            if (p.Total > 0)
            {
                double percent = Math.Min(100, 100.0 * p.Bytes / p.Total);
                progress.Value = percent;
                amount.Text = p.Counter ?? String.Format("{0:0}%   ·   {1:0.#} MB", percent, p.Total / 1000000.0);
            }
            else amount.Text = p.Bytes > 0 ? String.Format("{0:0.0} MB", p.Bytes / 1000000.0) : "";
            if (!String.IsNullOrEmpty(p.Title)) Info(p.Title, Muted);
        }

        static string ErrorText(Exception ex)
        {
            if (ex is InvalidDataException || ex is UserError || ex is RemuxError) return ex.Message;
            if (ex is UnauthorizedAccessException || ex is System.Security.SecurityException) return "没有写入权限，请更换保存位置。";
            if (ex is PathTooLongException) return "文件路径太长，请选择层级更浅的保存位置。";
            var web = ex as WebException;
            if (web != null)
            {
                if (web.Status == WebExceptionStatus.Timeout) return "连接超时，请检查网络后重试。";
                if (web.Status == WebExceptionStatus.TrustFailure || web.Status == WebExceptionStatus.SecureChannelFailure)
                    return "安全连接失败，请检查系统时间和网络设置。";
                return "无法连接到抖音，请检查网络后重试。";
            }
            if (ex is IOException && (ex.HResult & 0xffff) == 112) return "磁盘空间不足，请清理空间或更换保存位置。";
            if (ex is IOException) return "读写中断，请检查网络、磁盘空间和保存位置。";
            if (ex is UriFormatException) return "链接格式有误，请重新复制抖音分享链接。";
            return "未能完成保存，请重新分享作品后再试。";
        }

        internal async Task Start()
        {
            if (await StartRequest() && !closing) await ReviewIssues();
        }

        Func<Downloader> NewDownloader(CancellationTokenSource cts, Action<Transfer> report)
        {
            // Capture UI choices on the dispatcher, before the first request.
            var mode=SelectedMode();
            var format=SelectedFormat();
            bool keep=!Compatible, clean=Recommended, review=sessionReview.IsChecked==true;
            return ()=>new Downloader(createTransport(),report,cts.Token) {
                Mode=mode, Format=format, PreserveSource=keep, CleanImages=clean, ReviewWithLogin=review,
                ConfirmAlternate=question=>Window.Dispatcher.Invoke(()=>
                    !closing && !cts.IsCancellationRequested && MessageBox.Show(Window, question,
                    "原片无法无损转封装", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)==MessageBoxResult.Yes)
            };
        }

        Task<BatchResult> SaveBatch(IList<ProfilePost> selected, BatchResult previous, string directory,
            CancellationTokenSource cts)
        {
            string prefix="";
            IProgress<Transfer> updates=new Progress<Transfer>(p=>{
                if(operation==cts && !cts.IsCancellationRequested)Refresh(p);
            });
            Action<Transfer> report=p=>{p.Message=prefix+p.Message;updates.Report(p);};
            var create=NewDownloader(cts,report);
            Action<int,int,ProfilePost> begin=(n,total,post)=>{
                prefix=(previous==null?"第 ":"重试 ")+n+" / "+total+" 条　";
                report(new Transfer{Title=post.Title, Message="正在识别作品…"});
            };
            return Task.Run(()=>previous==null
                ? Batch.Run(selected,directory,create,begin,cts.Token)
                : Batch.Retry(previous,selected,directory,create,begin,cts.Token));
        }

        void ShowBatchResult(BatchResult result, bool retried)
        {
            lastBatch=result.Issues.Count==0 ? null : result;
            issuesButton.Visibility=lastBatch==null ? Visibility.Collapsed : Visibility.Visible;
            issuesButton.Content=(result.Failed>0?"失败清单":"待核对")+"  "+result.Issues.Count;
            saved=result.LastPath;
            if(!String.IsNullOrEmpty(saved))
            {
                saveText.Text="打开所在文件夹";
                save.ToolTip=Path.GetDirectoryName(saved);
                downloadIcon.Visibility=Visibility.Collapsed;
            }
            string summary=(result.Cancelled?"已取消　":retried?"重试完成　":"批量完成　")+
                "已保存 "+result.Saved+" / "+result.Total+" 条";
            if(result.Partial>0)summary+="，其中 "+result.Partial+" 条需核对";
            if(result.Failed>0)summary+="，失败 "+result.Failed+" 条";
            if(result.Unfinished.Count>0)summary+="，未完成 "+result.Unfinished.Count+" 条";
            SetQuality(result.Reports,true);
            if(result.Issues.Count>0)summary+="\n点击右上角「"+(result.Failed>0?"失败清单":"待核对")+"」查看原因、导出或重试";
            else if(result.Reports.Count>0)summary+="\n"+result.Reports.Count+" 条图文可查看画质详情";
            Info(summary,result.Cancelled?Muted:result.Saved==0?Error:result.Issues.Count>0?Brushes.DarkGoldenrod:Success);
        }

        internal async Task ReviewIssues()
        {
            if(operation!=null || closing || lastBatch==null)return;
            try
            {
                while(lastBatch!=null && !closing)
                {
                    var directory=folder.Text;
                    var retry=new RetryWindow(lastBatch,directory);
                    if(Window.IsVisible)retry.Window.Owner=Window;
                    retry.Window.ShowDialog();
                    if(retry.Selection==null || retry.Selection.Count==0 || closing)return;
                    var chosen=retry.Selection.ConvertAll(issue=>issue.Post);
                    Reset();
                    SetBusy(true);
                    var cts=operation=new CancellationTokenSource();
                    try
                    {
                        var result=await SaveBatch(chosen,lastBatch,directory,cts);
                        ShowBatchResult(result,true);
                        if(result.Cancelled)return;
                    }
                    finally
                    {
                        operation=null;
                        cts.Dispose();
                        SetBusy(false);
                        if(closing)Window.Close();
                    }
                }
            }
            catch(Exception ex){Info(ErrorText(ex), Error);}
        }

        async Task<bool> StartRequest()
        {
            if (operation != null) return false;
            if (!String.IsNullOrEmpty(saved))
            {
                if (File.Exists(saved))
                {
                    try { Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "/select,\"" + saved + "\""); }
                    catch (Win32Exception) { Info("无法打开文件夹，请直接前往保存位置。", Error); }
                    return false;
                }
                Reset();
                Info("文件已被移动或删除，可以重新保存。", Muted);
                return false;
            }
            string text = input.Text, directory = folder.Text;
            ProfilePage list;
            Uri link = null;
            try { list=PostList.Parse(text); if(list==null)link=Links.Extract(text); }
            catch (Exception ex) { input.Focus(); Info(ErrorText(ex), Error); return false; }
            Reset();
            SetBusy(true);
            var cts = operation = new CancellationTokenSource();

            var updates = new Progress<Transfer>(p =>
            {
                if (operation == cts && !cts.IsCancellationRequested) Refresh(p);
            });
            try
            {
                var downloader=NewDownloader(cts, ((IProgress<Transfer>)updates).Report)();
                Uri target=list==null?await Task.Run(()=>downloader.ResolveTarget(link)):null;
                string creator=target==null?"":Links.ProfileId(target);
                if(list!=null||creator.Length!=0)
                {
                    Picker picker;
                    using(var session=list==null?new PublicProfile(creator,link):null)
                    {
                        if(session!=null)
                        {
                            message.Text="正在读取博主主页的公开作品…";
                            list=await Task.Run(()=>session.Load("0",cts.Token));
                        }
                        cts.Token.ThrowIfCancellationRequested();
                        picker=new Picker(session,list,directory);
                        if(Window.IsVisible)picker.Window.Owner=Window;
                        picker.Window.ShowDialog();
                    }
                    if(picker.Selection==null||picker.Selection.Count==0){Info("已取消选择，未下载作品",Muted);return false;}
                    var result=await SaveBatch(picker.Selection, null, directory, cts);
                    ShowBatchResult(result, false);
                    input.SelectAll();
                    return !result.Cancelled && result.Issues.Count>0;
                }
                saved = await Task.Run(() => downloader.Save(target.AbsoluteUri, directory));
                string file = Path.GetFileName(saved);
                saveText.Text = "打开所在文件夹";
                save.ToolTip = saved;
                downloadIcon.Visibility = Visibility.Collapsed;
                string dims = String.IsNullOrEmpty(downloader.SavedSize) ? "" : downloader.SavedSize + "　";
                string mode = downloader.PreserveSource ? "原样保存　" : downloader.UsedAlternate ? "平台 MP4　" : downloader.Remuxed ? "无损转封装　" : "";
                if (downloader.ArticleCharacters > 0)
                {
                    bool partial = downloader.MissingCount > 0;
                    string format = String.Equals(Path.GetExtension(file), ".zip", StringComparison.OrdinalIgnoreCase) ? "ZIP" : "TXT";
                    string summary = "已保存文章 " + format + "　" + downloader.ArticleParagraphs + " 段 · " +
                        downloader.ArticleCharacters + " 个字符";
                    if (downloader.ArticleImages > 0) summary += " · " + downloader.ArticleImages + " 张插图";
                    if (partial) summary += "\n" + downloader.MissingCount + " 张插图未保存";
                    Info(summary, partial ? Brushes.DarkGoldenrod : Success);
                    status.ToolTip = file + "\n" + summary;
                }
                else if (downloader.ImageCount + downloader.MotionCount != 0)
                {
                    bool partial = downloader.MissingCount != 0;
                    string summary = downloader.ImageCount + " 张图片";
                    bool uncertain = downloader.MotionUnverified;
                    if (downloader.Mode != GalleryMode.Images && ((!uncertain && downloader.EmbeddedCount == 0) || downloader.MotionCount > 0))
                        summary += " · " + downloader.MotionCount + " 段实况";
                    if (downloader.EmbeddedCount > 0) summary += " · " + downloader.EmbeddedCount + " 张内嵌实况";
                    if (partial) summary += "，" + downloader.MissingCount + " 项未保存，详见包内清单";
                    else if (uncertain) summary += "，未能核实全部实况信息";
                    else if (!String.IsNullOrEmpty(downloader.LiveNumbers)) summary += "（第 " + downloader.LiveNumbers + " 张）";
                    if (!String.IsNullOrEmpty(downloader.QualityReport))
                    {
                        SetQuality(new[] { new GalleryReport("图文画质详情", downloader) }, false);
                        if (!String.IsNullOrEmpty(downloader.QualitySummary)) summary += "\n" + downloader.QualitySummary;
                    }
                    Info((partial ? "已部分打包　" : "已保存 ZIP　") + summary, partial || uncertain ? Brushes.DarkGoldenrod : Success);
                    status.ToolTip = file + (uncertain ? "\n实况信息不完整。建议确认本机已安装 Chrome，稍后重新复制链接重试。" : "");
                }
                else Info((downloader.PreserveSource ? "已" : "已保存　") + mode + dims + file, Success);
                input.SelectAll();
            }
            catch (OperationCanceledException) { Info("已取消保存", Muted); }
            catch (Exception ex) { Info(ErrorText(ex), Error); }
            finally
            {
                operation = null;
                cts.Dispose();
                SetBusy(false);
                if (closing) Window.Close();
            }
            return false;
        }
    }
}
