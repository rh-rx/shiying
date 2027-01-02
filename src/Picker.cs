using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ClipSave
{
    internal sealed class PickRow : INotifyPropertyChanged
    {
        internal readonly ProfilePost Post;
        readonly Action notify;
        bool selected;
        bool coCreated;
        BitmapSource thumb;
        public string Title { get; private set; }
        public string Hint { get { return Title+"\n"+Post.Link; } }
        public PostKind Kind { get; private set; }
        public bool Confirmed { get; private set; }
        public string TypeLabel
        {
            get
            {
                switch(Kind)
                {
                    case PostKind.Video:return "视频";
                    case PostKind.Gallery:return "图文";
                    case PostKind.LivePhoto:return "实况";
                    case PostKind.Article:return "文章";
                    case PostKind.Text:return "文字";
                    default:return "其他";
                }
            }
        }
        public bool IsGallery { get { return Kind==PostKind.Gallery || Kind==PostKind.LivePhoto; } }
        public bool IsArticle { get { return Kind==PostKind.Article; } }
        public string Number { get; private set; }
        public int Position { get; private set; }
        internal bool Requested;
        public string Detail
        {
            get
            {
                bool showDuration=!String.IsNullOrWhiteSpace(Post.Duration) &&
                    ((Kind==PostKind.Video && Post.Duration.Contains(":")) || (IsGallery && Post.Duration.Contains("张")));
                return "第 "+Position+" 条    ·    "+(coCreated?"共同发布    ·    ":"")+
                    (showDuration?Post.Duration+"    ·    ":"")+"作品号 "+Post.Id;
            }
        }
        public bool Chosen
        {
            get { return selected; }
            set { if(selected==value)return;selected=value;Changed("Chosen");notify(); }
        }
        public BitmapSource Thumb { get {return thumb;} set { thumb=value; Changed("Thumb"); } }
        public event PropertyChangedEventHandler PropertyChanged;
        void Changed(string key){var f=PropertyChanged;if(f!=null)f(this,new PropertyChangedEventArgs(key));}
        internal bool RefreshKind()
        {
            if(Kind==Post.Kind && Confirmed==Post.Confirmed && coCreated==Post.CoCreated)return false;
            coCreated=Post.CoCreated;
            Kind=Post.Kind;
            Confirmed=Post.Confirmed;
            Changed("Kind");Changed("TypeLabel");Changed("Confirmed");Changed("Detail");Changed("Hint");
            Changed("IsGallery");Changed("IsArticle");
            return true;
        }
        internal PickRow(ProfilePost p,int position,Action refresh)
        {
            Post=p;Position=position;Number=position.ToString("D2");notify=refresh;
            Kind=p.Kind;Confirmed=p.Confirmed;coCreated=p.CoCreated;
            Title=String.IsNullOrWhiteSpace(p.Title)?"作品 "+p.Id:
                System.Text.RegularExpressions.Regex.Replace(p.Title,@"\s+"," ").Trim();
        }
    }

    internal sealed class Picker
    {
        internal readonly Window Window;
        internal readonly ObservableCollection<PickRow> Rows=new ObservableCollection<PickRow>();
        internal List<ProfilePost> Selection;
        readonly Dictionary<string,PickRow> ids=new Dictionary<string,PickRow>();
        readonly HashSet<string> cursors=new HashSet<string>();
        readonly IProfile session;
        readonly CancellationTokenSource stop=new CancellationTokenSource();
        readonly SemaphoreSlim imageSlots=new SemaphoreSlim(3);
        readonly ListBox works;
        readonly TextBox search;
        readonly TextBlock hint;
        readonly Button more, loadAll, verify;
        readonly Dictionary<PostKind,RadioButton> types=new Dictionary<PostKind,RadioButton>();
        readonly RadioButton allTypes;
        int from=1, through=Int32.MaxValue;
        int pending, missing;
        ProfilePage tail;
        string cursor;
        bool hasMore, loading, bulk, closeRequested, stopAfterPage;
        CancellationTokenSource pendingLogin, verification;
        T Get<T>(string name) where T:class {return (T)Window.FindName(name);}

        internal Picker(IProfile profile,ProfilePage first,string directory)
        {
            session=profile;
            using(var s=Assembly.GetExecutingAssembly().GetManifestResourceStream("Picker.xaml"))
                Window=(Window)XamlReader.Load(s);
            var area=SystemParameters.WorkArea;
            double scale=Math.Min(1,Math.Min((area.Width-10)/720,(area.Height-10)/720));
            if(scale>0 && scale<1)Window.Width=Window.Height=720*scale;
            Get<TextBlock>("Creator").Text=profile==null?"作品清单":profile.Name;
            Get<TextBlock>("Location").Text=directory;
            Get<TextBlock>("Location").ToolTip=directory;
            works=Get<ListBox>("Works");search=Get<TextBox>("Search");hint=Get<TextBlock>("Hint");more=Get<Button>("More");
            loadAll=Get<Button>("LoadAll");
            verify=Get<Button>("VerifyTypes");
            verify.Click+=async delegate{await VerifyTypes();};
            // Keep the view and its viewport alive when new pages are appended.
            works.ItemsSource=Rows;
            search.TextChanged+=delegate{Filter();};
            allTypes=Get<RadioButton>("AllTypes");
            types[PostKind.Video]=Get<RadioButton>("Videos");
            types[PostKind.Gallery]=Get<RadioButton>("Galleries");
            types[PostKind.LivePhoto]=Get<RadioButton>("LivePhotos");
            types[PostKind.Article]=Get<RadioButton>("Articles");
            types[PostKind.Text]=Get<RadioButton>("Texts");
            types[PostKind.Other]=Get<RadioButton>("Others");
            foreach(var tab in types.Values.Concat(new[]{allTypes}))
                tab.Checked+=delegate{Filter();};
            Get<Button>("ClearSearch").Click+=delegate{search.Clear(); search.Focus();};
            Get<Button>("PickAll").Click+=delegate{Select(true);};
            Get<Button>("ClearPicks").Click+=delegate{Select(false);};
            Get<Button>("CancelPicker").Click+=delegate{Window.Close();};
            Get<Button>("Back").Click+=delegate{Window.Close();};
            Get<Button>("StartBatch").Click+=delegate
            {
                if(loading)return;
                var chosen=Rows.Where(r=>r.Chosen).Select(r=>r.Post).ToList();
                if(chosen.Count==0)return;
                Selection=chosen;
                Window.Close();
            };
            more.Click+=async delegate{await ChooseRange();};
            Get<Button>("ClearRange").Click+=delegate{SetRange(1,Int32.MaxValue);};
            loadAll.Click+=delegate
            {
                if(!loading)return;
                if(verification!=null)
                {
                    verification.Cancel();
                    hint.Text="正在停止核验…";
                    Summary();
                    return;
                }
                // Finish the in-flight page so that we can resume its cursor
                // in the same browser without discarding a partial response.
                stopAfterPage=true;
                if(pendingLogin!=null)pendingLogin.Cancel();
                hint.Text=pendingLogin==null?"正在完成当前页，随后停止加载…":"正在停止等待登录…";
                Summary();
            };
            Window.PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Escape){e.Handled=true;Window.Close();}
                if(e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;search.Focus();search.SelectAll();}
            };
            Window.Closing+=(s,e)=>{
                if(loading){e.Cancel=true;closeRequested=true;hint.Text=verification==null?"正在取消加载…":"正在停止核验…";}
                stop.Cancel();
            };
            Append(first);
        }

        bool Matches(PickRow row,string query)
        {
            return InRange(row) && (query.Length==0 || row.Title.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0 ||
                row.Post.Id.Contains(query));
        }

        // Count across the current search and range, before applying the type
        // filter. A mixed album counts once under Live Photos.
        void CountTypes()
        {
            string q=search.Text.Trim();
            pending=Rows.Count(row=>!row.Confirmed);
            var counts=Rows.Where(row=>Matches(row,q)).GroupBy(row=>row.Kind).ToDictionary(g=>g.Key,g=>g.Count());
            allTypes.Tag=counts.Values.Sum().ToString();
            foreach(var pair in types)
            {
                int count;
                counts.TryGetValue(pair.Key,out count);
                pair.Value.Tag=count.ToString();
            }
        }

        void Filter()
        {
            string q=search.Text.Trim();
            PostKind? selected=null;
            foreach(var pair in types)
                if(pair.Value.IsChecked==true){selected=pair.Key;break;}
            Get<TextBlock>("SearchHint").Visibility=search.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
            Get<Button>("ClearSearch").Visibility=search.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
            works.Items.Filter=item=>{
                var r=(PickRow)item;
                return (!selected.HasValue||r.Kind==selected.Value) && Matches(r,q);
            };
            CountTypes();
            Summary();
        }

        void Select(bool value)
        {
            bulk=true;
            foreach(PickRow row in value?works.Items.Cast<PickRow>():Rows.AsEnumerable())row.Chosen=value;
            bulk=false; Summary();
        }

        void Summary()
        {
            if(bulk)return;
            int chosen=Rows.Count(r=>r.Chosen), visible=works.Items.Count;
            int filtered=works.Items.Cast<PickRow>().Count(r=>r.Chosen);
            var empty=Get<TextBlock>("NoResults");
            empty.Visibility=visible==0?Visibility.Visible:Visibility.Collapsed;
            empty.Text=loading && pendingLogin!=null?"请在抖音窗口完成登录或验证":
                loading && Rows.Count<from?"正在读取第 "+from+" 条及之后的作品…":
                Rows.Count<from && hasMore?"所选范围尚未加载，请点击「加载更多」":
                "没有匹配的作品，请更换关键词或筛选条件";
            string count="已加载 "+Rows.Count+" 条";
            if(session!=null && session.Total>0)count+="  /  主页 "+session.Total+" 条";
            Get<TextBlock>("Counts").Text=count;
            Get<Border>("Missing").Visibility=missing!=0?Visibility.Visible:Visibility.Collapsed;
            Get<TextBlock>("MissingCount").Text=(missing<0?"多 ":"少 ")+Math.Abs(missing)+" 条";
            Get<TextBlock>("VisibleCount").Text="当前显示 "+visible+" 条";
            Get<TextBlock>("PendingCount").Text=(pending==0 && Rows.Count>0)?"已加载作品的类型均已确认":"共 "+pending+" 条待核验";
            Get<TextBlock>("Selected").Text="已选 "+chosen+" 条"+(chosen>filtered?"（含筛选外 "+(chosen-filtered)+" 条）":"");
            Get<Button>("PickAll").IsEnabled=visible>filtered;
            Get<Button>("ClearPicks").IsEnabled=chosen!=0;
            Get<Button>("StartBatch").IsEnabled=chosen!=0&&!loading;
            more.IsEnabled=hasMore&&!loading;
            more.Visibility=hasMore&&!loading?Visibility.Visible:Visibility.Collapsed;
            verify.IsEnabled=!loading && pending>0 && (session==null || session is IPostVerifier);
            verify.Visibility=loading?Visibility.Collapsed:Visibility.Visible;
            loadAll.Visibility=loading?Visibility.Visible:Visibility.Collapsed;
            bool stopping=verification!=null?verification.IsCancellationRequested:stopAfterPage;
            loadAll.IsEnabled=loading&&!stopping&&!closeRequested;
            loadAll.Content=stopping?"正在停止…":verification!=null?"停止核验":"停止加载";
            loadAll.ToolTip=verification!=null?"保留已核验的结果和勾选":
                pendingLogin==null?"读完当前页后停止，保留已加载的作品和勾选":"停止等待登录，保留已加载的作品和勾选";
            Get<Button>("ClearRange").IsEnabled=!loading;
        }

        // Apply new evidence on the UI thread without replacing rows. A row
        // that moved to another category keeps its position and check mark.
        void RefreshTypes()
        {
            bool changed=false;
            foreach(var row in Rows)changed|=row.RefreshKind();
            if(changed && works.Items.Filter!=null){Filter();return;}
            CountTypes();
            Summary();
        }

        internal async Task VerifyTypes()
        {
            var verifier=session as IPostVerifier;
            if(loading||pending==0||stop.IsCancellationRequested||(session!=null&&verifier==null))return;
            var input=Rows.Where(r=>!r.Confirmed).Select(r=>new ProfilePost {
                Id=r.Post.Id,Title=r.Post.Title,Cover=r.Post.Cover,Duration=r.Post.Duration,Kind=r.Kind,
                Confirmed=false,HasImages=r.Post.HasImages,PreviewImages=r.Post.PreviewImages
            }).ToList();
            int before=input.Count;
            using(var current=CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
            {
                verification=current;
                loading=true;
                Summary();
                hint.Text="正在读取 "+before+" 条待核验作品的详情。可以继续勾选。";
                string result=null;
                Action<int,int> progress=(done,total)=>Window.Dispatcher.BeginInvoke(new Action(()=>{
                    if(verification==current&&!current.IsCancellationRequested)
                        hint.Text="正在核验作品类型  "+done+" / "+total+"，可以继续勾选。";
                }));
                try
                {
                    await Task.Run(()=>{
                        if(verifier!=null)verifier.Verify(input,progress,current.Token);
                        else PostVerifier.Verify(input,progress,current.Token);
                    });
                    current.Token.ThrowIfCancellationRequested();
                }
                catch(OperationCanceledException){result="已停止核验。";}
                catch(UserError e){result=e.Message;}
                catch(Exception){result="暂时无法核验类型，已有勾选会保留。";}
                finally
                {
                    foreach(var post in input)
                    {
                        PickRow row;
                        if(post.Id!=null&&ids.TryGetValue(post.Id,out row))row.Post.MergeKind(post);
                    }
                    verification=null;
                    loading=false;
                    RefreshTypes();
                    hint.Text=result??(pending==0?"核验完成，已确认 "+before+" 条作品的类型。":
                        "已确认 "+(before-pending)+" 条，仍有 "+pending+" 条缺少类型信息，可稍后重试。");
                    if(closeRequested)Window.Close();
                }
            }
        }

        bool InRange(PickRow row) {return row.Position>=from && row.Position<=through;}

        void Preview(PickRow row)
        {
            if(row.Requested||!InRange(row)||String.IsNullOrWhiteSpace(row.Post.Cover))return;
            row.Requested=true;
            LoadCover(row,stop.Token);
        }
        void SetRange(int start,int end)
        {
            from=start;through=end;
            var button=Get<Button>("ClearRange");
            button.Visibility=from==1&&through==Int32.MaxValue?Visibility.Collapsed:Visibility.Visible;
            button.Content="第 "+from+"–"+through+" 条   ×";
            Filter();
            foreach(var row in Rows)Preview(row);
            if(works.Items.Count>0)works.ScrollIntoView(works.Items[0]);
            if(button.Visibility==Visibility.Collapsed)hint.Text="显示全部已读取的作品。已有勾选会保留。";
        }

        async Task ChooseRange()
        {
            if(loading||!hasMore)return;
            var range=new RangeWindow(Rows.Count,session.Total);
            if(Window.IsVisible)range.Window.Owner=Window;
            if(range.Window.ShowDialog()!=true)
            {
                hint.Text="已取消加载，已有勾选会保留。";
                return;
            }
            await LoadRange(range.Start,range.End);
        }

        internal async Task LoadRange(int start,int end)
        {
            if(loading||start<1||end<start||stop.IsCancellationRequested)return;
            SetRange(start,end);
            if(Rows.Count<end && hasMore)await LoadPages(true);
            if(stop.IsCancellationRequested)return;
            if(end!=Int32.MaxValue && Rows.Count>=end)
                hint.Text="已读取至第 "+end+" 条。点击上方序号范围可显示全部已读作品。";
        }

        bool Append(ProfilePage page,int limit=Int32.MaxValue)
        {
            for(int i=0;i<page.Posts.Count;i++)
            {
                var post=page.Posts[i];
                PickRow existing;
                if(ids.TryGetValue(post.Id,out existing))
                {
                    existing.Post.MergeKind(post);
                    continue;
                }
                // Keep any excess of the final page for the next range, without
                // showing its items or starting their thumbnail requests.
                if(Rows.Count>=limit)
                {
                    tail=new ProfilePage{Cursor=page.Cursor,HasMore=page.HasMore,Posts=page.Posts.Skip(i).ToList()};
                    hasMore=true;
                    RefreshTypes();
                    return false;
                }
                var row=new PickRow(post,Rows.Count+1,Summary);
                ids.Add(post.Id,row);
                Rows.Add(row);
                Preview(row);
            }
            bool complete=session!=null && !page.HasMore && session.Total>0 && Rows.Count==session.Total;
            missing=(session!=null && session.Total>0 && !page.HasMore)?session.Total-Rows.Count:0;
            hasMore=session!=null && page.HasMore;
            bool canAdvance=hasMore && !String.IsNullOrEmpty(page.Cursor) && page.Cursor!="0" && cursors.Add(page.Cursor);
            if(canAdvance)cursor=page.Cursor;
            else if(hasMore)hasMore=!String.IsNullOrEmpty(cursor);
            if(session!=null)Get<TextBlock>("Creator").Text=session.Name;
            hint.Text=session==null?"仅下载勾选的作品。清单中的重复链接已合并。"
                :complete?"已加载全部 "+Rows.Count+" 条作品。勾选后点击「下载所选」。"
                :missing>0?"公开列表已到末页，比主页标注少 "+missing+" 条。"
                :missing<0?"公开列表已到末页，比主页标注多 "+(-missing)+" 条。已按作品号去重。"
                :!page.HasMore?"当前公开列表已加载完毕。"
                :!canAdvance?"平台未返回新的分页信息，已暂停加载。"
                :Rows.Count==0?"预览暂不可用，点击「加载更多」选择读取范围。"
                :"点击「加载更多」选择范围，自动沿用本机登录状态。";
            RefreshTypes();
            return canAdvance;
        }

        internal Task LoadMore() { return LoadPages(false); }
        internal Task LoadAll() { return LoadPages(true); }

        // Called only after confirmation and after exhausting buffered rows.
        // A service error or a slow page is never a reason to request sign-in.
        ProfilePage ReadPage(IProfileBrowser browser,bool check,CancellationToken token)
        {
            if(browser!=null && (check||!browser.IsOpen))
            {
                if(!browser.IsOpen)browser.Open(token);
                var status=browser as IWorksStatus;
                if(status!=null)
                {
                    var state=status.CheckWorks(token);
                    if(state==WorksState.SignIn)throw new SignInRequired();
                    if(state==WorksState.Unavailable)
                        throw new UserError("抖音暂时未返回作品，已保留勾选，请稍后重试。");
                }
            }
            return session.Load(cursor,token);
        }

        static void WaitForLogin(IProfileBrowser browser,CancellationToken token)
        {
            var status=browser as IWorksStatus;
            if(status==null)throw new SignInRequired();
            token.ThrowIfCancellationRequested();
            try
            {
                browser.OpenLogin(token);
                var elapsed=System.Diagnostics.Stopwatch.StartNew();
                while(browser.IsOpen)
                {
                    token.ThrowIfCancellationRequested();
                    var state=status.CheckWorks(token);
                    if(state==WorksState.Ready)return;
                    if(state==WorksState.Unavailable)
                        throw new UserError("抖音暂时未返回作品，已保留勾选，请稍后重试。");
                    if(elapsed.Elapsed.TotalMinutes>=5)
                        throw new UserError("等待登录超时，点击「加载更多」可重试。");
                    if(token.WaitHandle.WaitOne(800))token.ThrowIfCancellationRequested();
                }
                throw new UserError("登录窗口已关闭。已保留勾选，点击「加载更多」可重试。");
            }
            finally
            {
                // Finish saving the site session before restarting in the background.
                browser.Close();
            }
        }

        async Task Login(IProfileBrowser browser)
        {
            hint.Text="请在抖音窗口登录或完成验证。作品列表显示后会自动继续。";
            using(var wait=CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
            {
                pendingLogin=wait;
                Summary();
                try { await Task.Run(()=>WaitForLogin(browser,wait.Token)); }
                finally { pendingLogin=null; }
            }
            hint.Text="正在后台继续读取所选范围…";
            Summary();
        }

        async Task LoadPages(bool all)
        {
            if(loading||!hasMore||stop.IsCancellationRequested)return;
            loading=true;
            stopAfterPage=false;
            var browser=session as IProfileBrowser;
            bool check=true, loginShown=false, failed=true;
            Summary();
            try
            {
                int unchanged=0;
                for(int pages=1;hasMore && Rows.Count<through && !stop.IsCancellationRequested;pages++)
                {
                    if(stopAfterPage){hint.Text="已停止加载，已有勾选会保留。";break;}
                    hint.Text=all?"正在后台读取作品，可以继续勾选。":"正在读取更多公开作品…";
                    int before=Rows.Count;
                    var page=tail;
                    while(page==null)
                    {
                        try
                        {
                            page=await Task.Run(()=>ReadPage(browser,check,stop.Token));
                            check=false;
                            if(page==null)throw new UserError("未读取到作品列表，请稍后重试。");
                            break;
                        }
                        catch(SignInRequired)
                        {
                            if(loginShown || browser==null)
                                throw new UserError("抖音仍要求登录或验证。已保留勾选，请稍后重新点击「加载更多」。");
                        }
                        // A second prompt in one request must not reopen a window in a loop.
                        if(stopAfterPage || stop.IsCancellationRequested)throw new OperationCanceledException();
                        loginShown=true;
                        await Login(browser);
                        if(stopAfterPage || stop.IsCancellationRequested)throw new OperationCanceledException();
                        check=true;
                    }
                    tail=null;
                    if(stop.IsCancellationRequested||!Append(page,through))break;
                    if(stopAfterPage){hint.Text="已停止加载，已有勾选会保留。";break;}
                    if(Rows.Count>before)
                    {
                        if(!all)break;
                        unchanged=0;
                    }
                    else ++unchanged;

                    // Pinned posts or filtered posts can leave a page with no
                    // new IDs. Continue while its cursor advances, but bound
                    // runaway pagination and let the user resume explicitly.
                    if(unchanged>=8 || pages>=500)
                    {
                        hint.Text=unchanged>=8?"连续多页没有新作品，点击「加载更多」可继续。"
                            :"已连续读取 500 页，点击「加载更多」可继续。";
                        break;
                    }
                    await Dispatcher.Yield(DispatcherPriority.Background);
                }
                failed=false;
            }
            catch(OperationCanceledException){hint.Text="已停止加载。";}
            catch(UserError e){hint.Text=e.Message;}
            catch(Exception){hint.Text="暂时无法读取更多作品，之前的勾选已保留。";}
            // Keep a healthy reader at the last scroll position for a later range.
            // On failure, a retry starts a fresh tab with the same stored sign-in.
            if(browser!=null && (failed||!hasMore||closeRequested))
            {
                try { await Task.Run(()=>browser.Close()); }
                catch(Exception){hint.Text="读取已停止，请关闭作品列表后重试。";}
            }
            loading=false;RefreshTypes();
            if(closeRequested)Window.Close();
        }

        // Covers are optional. Limit concurrent downloads, decoded size and
        // memory use. A failed cover never changes a selection or triggers saving.
        async void LoadCover(PickRow row,CancellationToken token)
        {
            try
            {
                await imageSlots.WaitAsync(token);
                try
                {
                    var image=await Task.Run(()=>ReadCover(row.Post.Cover,token),token);
                    if(!token.IsCancellationRequested)row.Thumb=image;
                }
                finally{imageSlots.Release();}
            }
            catch(Exception){ /* Number remains visible when a preview cannot load. */ }
        }

        static BitmapSource ReadCover(string address,CancellationToken token)
        {
            var transport=new Transport();
            var url=Links.Safe(new Uri(address),true);
            for(int i=0;i<3;i++)
            using(var r=transport.Send(url,true,token))
            {
                if(r.Redirect){url=Links.Safe(new Uri(url,r.Location),true);continue;}
                if(r.Status!=200||r.Length>2500000||!(r.ContentType??"").StartsWith("image/",StringComparison.OrdinalIgnoreCase))return null;
                using(var body=new MemoryStream())
                {
                    byte[] block=new byte[32768];int count;
                    while((count=r.Body.Read(block,0,block.Length))>0)
                    {
                        token.ThrowIfCancellationRequested();
                        if(body.Length+count>2500000)return null;
                        body.Write(block,0,count);
                    }
                    body.Position=0;
                    var img=new BitmapImage();
                    img.BeginInit();
                    img.CacheOption=BitmapCacheOption.OnLoad;
                    img.DecodePixelWidth=108;
                    img.DecodePixelHeight=130;
                    img.StreamSource=body;
                    img.EndInit();img.Freeze();return img;
                }
            }
            return null;
        }
    }
}
