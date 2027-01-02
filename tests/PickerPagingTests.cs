using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ClipSave;

internal static class PickerPagingTests
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception("Picker paging: " + reason);
    }

    static string Id(int n) { return "7000000000000000" + n.ToString("D3"); }

    // No covers or media URLs are supplied. The fixture only returns metadata.
    static ProfilePage Page(string next, int start, int count)
    {
        return new ProfilePage {
            Cursor = next, HasMore = next != "0",
            Posts = Enumerable.Range(start, count).Select(n => new ProfilePost {
                Id = Id(n), Kind = n % 2 == 0 ? PostKind.Gallery : PostKind.Video,
                Title = (n % 5 == 0 ? "山林" : "海岸") + n
            }).ToList()
        };
    }

    sealed class Feed : IProfile
    {
        public string Name { get { return "离线分页示例"; } }
        public int Total { get { return 149; } }
        internal readonly List<string> Calls = new List<string>();
        internal bool FailOnce, Stalled;
        public void Dispose() { }

        public ProfilePage Load(string cursor, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Calls.Add(cursor);
            if (Calls.Count > 15) throw new Exception("unexpected extra request");
            switch (cursor)
            {
                case "0": return Page("990", 1, 15);
                case "990": return Page("980", 15, 15); // overlap at post 15
                case "980":
                    if (FailOnce)
                    {
                        FailOnce = false;
                        throw new UserError("离线模拟请求失败。");
                    }
                    return Page(Stalled ? "980" : "970", 15, 15); // all duplicates
            }
            int i = (970 - Int32.Parse(cursor)) / 10;
            if (i < 0 || i > 7) throw new Exception("unexpected cursor");
            return Page(i == 7 ? "0" : (960 - i * 10).ToString(), 30 + i * 15, 15);
        }
    }

    static void Wait(Task task)
    {
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            timeout.Tick += delegate { frame.Continue = false; };
            task.ContinueWith(t => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
            timeout.Start();
            try { Dispatcher.PushFrame(frame); }
            finally { timeout.Stop(); }
            Check(task.IsCompleted, "timed out");
        }
        task.GetAwaiter().GetResult();
    }

    static void Click(Window w, string name)
    {
        var button = (Button)w.FindName(name);
        Check(button.IsEnabled, name + " should be enabled");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    static void ArticleFilter()
    {
        var page = Page("0", 1, 3);
        page.Posts[2].IsArticle = true;
        var picker = new Picker(null, page, "");
        var w = picker.Window;
        var works = (ListBox)w.FindName("Works");
        ((RadioButton)w.FindName("Articles")).IsChecked = true;
        var selected = works.Items.Cast<PickRow>().Single();
        Check(selected.Post.Id == Id(3) && selected.TypeLabel == "文章" && selected.IsArticle, "article badge and filter");
        Click(w, "PickAll");
        ((RadioButton)w.FindName("Videos")).IsChecked = true;
        Check(works.Items.Cast<PickRow>().Single().Post.Id == Id(1), "articles excluded from videos");
        ((RadioButton)w.FindName("Galleries")).IsChecked = true;
        Check(works.Items.Cast<PickRow>().Single().Post.Id == Id(2), "articles excluded from galleries");
        ((RadioButton)w.FindName("AllTypes")).IsChecked = true;
        Check(works.Items.Count == 3 && selected.Chosen, "article check retained");
        Click(w, "StartBatch");
        Check(picker.Selection.Single().Link == "https://www.douyin.com/article/" + Id(3), "article reaches batch");
    }

    static int KindCount(Window w,string key)
    {
        return Int32.Parse((string)((RadioButton)w.FindName(key)).Tag);
    }

    // A visible match can change type while a hidden row remains selected.
    // Verification operates on local fixtures and never opens a site.
    sealed class TypeFeed : IProfile, IPostVerifier
    {
        public string Name { get { return "分类示例"; } }
        public int Total { get { return 8; } }
        public bool Halt, Fail;
        public readonly ManualResetEventSlim Started=new ManualResetEventSlim(false);
        public string[] Requested;
        public void Dispose() { Started.Dispose(); }
        public ProfilePage Load(string cursor, CancellationToken token)
        {
            var page=Page("0",6,1);
            page.Posts[0].ApplyKind(PostKind.Article,true);
            return page;
        }
        public void Verify(IList<ProfilePost> posts,Action<int,int> progress,CancellationToken token)
        {
            Requested=posts.Select(p=>p.Id).ToArray();
            if(Fail)throw new UserError("核验模拟失败。");
            posts[0].ApplyKind(PostKind.LivePhoto,true);
            progress(1,posts.Count);
            Started.Set();
            if(Halt)
            {
                if(!token.WaitHandle.WaitOne(5000))throw new Exception("verification was not stopped");
                token.ThrowIfCancellationRequested();
            }
            if(posts.Count>1)posts[1].ApplyKind(PostKind.Text,true);
            progress(posts.Count,posts.Count);
        }
    }

    static ProfilePage Mix()
    {
        var page=Page("0",1,6);
        var kinds=new[]{PostKind.Video,PostKind.Gallery,PostKind.LivePhoto,PostKind.Article,PostKind.Text,PostKind.Other};
        for(int i=0;i<kinds.Length;i++)page.Posts[i].ApplyKind(kinds[i],i!=1);
        return page;
    }

    static void KindsAndCounts()
    {
        using(var feed=new TypeFeed())
        {
            var picker=new Picker(feed,Mix(),"");
            var w=picker.Window;
            var works=(ListBox)w.FindName("Works");
            Check(((TextBlock)w.FindName("Counts")).Text.Contains("已加载 6 条") &&
                ((TextBlock)w.FindName("Counts")).Text.Contains("主页 8 条"),"deduplicated and total counts");
            Check(((Border)w.FindName("Missing")).Visibility==Visibility.Visible &&
                ((TextBlock)w.FindName("MissingCount")).Text=="少 2 条","shortfall at last page");
            Check(((TextBlock)w.FindName("PendingCount")).Text.Contains("2 条待核验"),"unconfirmed count");
            var keys=new[]{"Videos","Galleries","LivePhotos","Articles","Texts","Others"};
            var names=new[]{"视频","图文","实况","文章","文字","其他"};
            for(int n=0;n<keys.Length;n++)
            {
                ((RadioButton)w.FindName(keys[n])).IsChecked=true;
                Check(KindCount(w,keys[n])==1 && KindCount(w,"AllTypes")==6,"category count "+keys[n]);
                var row=works.Items.Cast<PickRow>().Single();
                Check(row.Post.Id==Id(n+1) && row.TypeLabel==names[n],"exclusive category "+keys[n]);
            }
            Click(w,"PickAll");
            ((RadioButton)w.FindName("Galleries")).IsChecked=true;
            var query=(TextBox)w.FindName("Search");
            query.Text="海岸";
            Check(KindCount(w,"AllTypes")==5 && KindCount(w,"Texts")==0 && KindCount(w,"Videos")==1,"search counts");
            Wait(picker.LoadRange(2,4));
            Check(KindCount(w,"AllTypes")==3 && KindCount(w,"Videos")==0,"range counts");
            Click(w,"PickAll");
            Wait(picker.VerifyTypes());
            Check(feed.Requested.SequenceEqual(new[]{Id(2),Id(6)}),"all and only pending rows, including hidden choices");
            Check(works.Items.Count==0 && KindCount(w,"Galleries")==0 && KindCount(w,"LivePhotos")==2,"refilter on update");
            Check(query.Text=="海岸" && picker.Rows.Count(r=>r.Chosen)==2,"preserve search and selection");
            Check(((Border)w.FindName("Missing")).Visibility==Visibility.Visible,"persistent missing count");
            Check(!((Button)w.FindName("VerifyTypes")).IsEnabled && picker.Rows.All(r=>r.Confirmed),"completed verification");
            Click(w,"ClearRange");
            query.Clear();
            Check(KindCount(w,"AllTypes")==6 && KindCount(w,"Texts")==2 && KindCount(w,"Others")==0,"refresh counts");
            Click(w,"StartBatch");
            Check(picker.Selection.Select(p=>p.Kind).SequenceEqual(new[]{PostKind.LivePhoto,PostKind.Text}),"updated batch types");
        }
        using(var feed=new TypeFeed())
        {
            var page=Mix();
            page.Cursor="1";page.HasMore=true;
            var picker=new Picker(feed,page,"");
            var w=picker.Window;
            Check(((Border)w.FindName("Missing")).Visibility==Visibility.Collapsed,"no premature missing claim");
            picker.Rows[5].Chosen=true;
            ((RadioButton)w.FindName("Others")).IsChecked=true;
            Wait(picker.LoadAll());
            Check(picker.Rows.Count==6 && picker.Rows[5].Chosen && picker.Rows[5].IsArticle &&
                KindCount(w,"Articles")==2 && !((ListBox)w.FindName("Works")).HasItems,"stronger duplicate on last page");
            Click(w,"CancelPicker");
        }
    }

    static void StopVerification(bool close)
    {
        using(var feed=new TypeFeed{Halt=true})
        {
            var picker=new Picker(feed,Mix(),"");
            var w=picker.Window;
            picker.Rows[1].Chosen=true;
            var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(25)};
            timer.Tick+=delegate
            {
                if(!feed.Started.IsSet)return;
                timer.Stop();
                Check(!((Button)w.FindName("StartBatch")).IsEnabled && picker.Rows[1].Post.Kind==PostKind.Gallery,
                    "no partial edits or submissions while checking");
                picker.Rows[3].Chosen=true;
                Click(w,close?"CancelPicker":"LoadAll");
            };
            timer.Start();
            try { Wait(picker.VerifyTypes()); }
            finally { timer.Stop(); }
            Check(feed.Started.IsSet && picker.Selection==null && picker.Rows.Count(r=>r.Chosen)==2,"stop safely");
            Check(picker.Rows[1].Kind==PostKind.LivePhoto && !picker.Rows[5].Confirmed,"preserve partial verification");
            if(close)return;
            Check(((Button)w.FindName("StartBatch")).IsEnabled && ((Button)w.FindName("VerifyTypes")).IsEnabled,
                "resume after stopping verification");
            feed.Fail=true;
            Wait(picker.VerifyTypes());
            Check(feed.Requested.SequenceEqual(new[]{Id(6)}) && ((TextBlock)w.FindName("Hint")).Text.Contains("模拟失败") &&
                picker.Rows.Count(r=>r.Chosen)==2,"retry targets remaining posts and keeps choices on error");
            Click(w,"CancelPicker");
        }
    }

    static void AcrossPages()
    {
        using (var feed = new Feed())
        {
            var picker = new Picker(feed, feed.Load("0", CancellationToken.None), "");
            var w = picker.Window;
            var works = (ListBox)w.FindName("Works");
            var search = (TextBox)w.FindName("Search");
            var galleries = (RadioButton)w.FindName("Galleries");
            Check(works.Items.Count == 15 && !picker.Rows.Any(r => r.Chosen), "first page or defaults");
            picker.Rows[0].Chosen = true;
            galleries.IsChecked = true;
            search.Text = "海岸";
            Wait(picker.LoadMore());
            Check(feed.Calls.SequenceEqual(new[] { "0", "990" }), "load more should fetch a single new page");
            Check(picker.Rows.Count == 29 && picker.Rows[0].Chosen, "overlap or hidden first choice");
            works.Items.Cast<PickRow>().Single(r => r.Post.Id == Id(16)).Chosen = true;
            Wait(picker.LoadAll());
            Check(feed.Calls.SequenceEqual(new[] {
                "0", "990", "980", "970", "960", "950", "940", "930", "920", "910", "900"
            }), "continue past a duplicate-only page, in cursor order");
            var expected = Enumerable.Range(1, 149);
            Check(picker.Rows.Select(r => r.Post.Id).SequenceEqual(expected.Select(Id)), "149 unique posts in order");
            Check(galleries.IsChecked == true && search.Text == "海岸", "active filters preserved");
            Check(works.Items.Cast<PickRow>().Select(r => r.Post.Id).SequenceEqual(
                expected.Where(n => n % 2 == 0 && n % 5 != 0).Select(Id)), "filtered newly loaded posts");
            Check(picker.Rows.Where(r => r.Chosen).Select(r => r.Post.Id).SequenceEqual(
                new[] { Id(1), Id(16) }), "no implicit new selections");
            Wait(picker.LoadAll());
            Wait(picker.LoadMore());
            Check(feed.Calls.Count == 11, "already complete");
            search.Text = Id(149);
            Check(works.Items.Count == 0, "video hidden by gallery filter");
            ((RadioButton)w.FindName("AllTypes")).IsChecked = true;
            Check(works.Items.Count == 1 && ((PickRow)works.Items[0]).Post.Id == Id(149), "find final post by ID");
            Click(w, "PickAll");
            // The picker only returns choices. No downloader is attached.
            Click(w, "StartBatch");
            Check(picker.Selection.Select(p => p.Id).SequenceEqual(new[] { Id(1), Id(16), Id(149) }),
                "visible and hidden choices from first, middle and last pages");
        }
    }

    sealed class UnderreportedFeed : IProfile
    {
        public string Name { get { return "主页标注偏少"; } }
        public int Total { get { return 17; } }
        internal readonly List<string> Calls = new List<string>();
        public void Dispose() { }

        public ProfilePage Load(string cursor, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Calls.Add(cursor);
            // Each page repeats the last card of the preceding page.
            switch (cursor)
            {
                case "15": return Page("17", 15, 3); // exactly the reported total
                case "17": return Page("18", 17, 2); // one extra, still not the end
                case "18": return Page("0", 18, 2);
                default: throw new Exception("unexpected cursor");
            }
        }
    }

    static void BeyondReportedTotal()
    {
        using (var feed = new UnderreportedFeed())
        {
            var picker = new Picker(feed, Page("15", 1, 15), "");
            var w = picker.Window;
            Wait(picker.LoadAll());
            Check(feed.Calls.SequenceEqual(new[] { "15", "17", "18" }),
                "continue at and beyond the profile total while a next page exists");
            Check(picker.Rows.Select(r => r.Post.Id).SequenceEqual(Enumerable.Range(1, 19).Select(Id)),
                "19 unique cards in order despite the reported total of 17");
            Check(((Border)w.FindName("Missing")).Visibility == Visibility.Visible &&
                ((TextBlock)w.FindName("MissingCount")).Text == "多 2 条", "surplus at last page");
            Check(!((Button)w.FindName("More")).IsEnabled, "stop at the last page");
            Click(w, "CancelPicker");
        }
    }

    static void Recovery(bool stalled)
    {
        using (var feed = new Feed { FailOnce = !stalled, Stalled = stalled })
        {
            var picker = new Picker(feed, feed.Load("0", CancellationToken.None), "");
            picker.Rows[0].Chosen = true;
            Wait(picker.LoadAll());
            Check(picker.Rows.Count == 29 && picker.Rows[0].Chosen, "partial results and selection preserved");
            Check(feed.Calls.SequenceEqual(new[] { "0", "990", "980" }), "stop on failure or unchanged cursor");
            if (!stalled)
            {
                Wait(picker.LoadAll());
                Check(feed.Calls.Count == 12 && feed.Calls[3] == "980", "resume at failed cursor");
                Check(picker.Rows.Count == 149 && picker.Rows[0].Chosen, "resumed all pages");
            }
            Click(picker.Window, "CancelPicker");
            Check(picker.Selection == null, "cancel must not submit selected posts");
        }
    }

    static void RangeSelection()
    {
        foreach(int total in new[]{1,14,15,16,149})
        {
            var preview=PublicProfile.Preview(Page("9",1,total),total);
            Check(preview.Posts.Count==Math.Min(total,15) && preview.HasMore==(total>15),"preview boundary");
        }
        using(var feed=new Feed())
        {
            var picker=new Picker(feed,feed.Load("0",CancellationToken.None),"");
            var works=(ListBox)picker.Window.FindName("Works");
            picker.Rows[1].Chosen=true;
            Wait(picker.LoadRange(16,30));
            Check(picker.Rows.Count==30 && works.Items.Count==15 && feed.Calls.Count==4,"inclusive range");
            Check(works.Items.Cast<PickRow>().First().Position==16 && works.Items.Cast<PickRow>().Last().Position==30,"positions");
            Click(picker.Window,"PickAll");
            Check(picker.Rows.Count(r=>r.Chosen)==16 && picker.Rows[1].Chosen,"hidden picks");
            Wait(picker.LoadRange(32,37));
            Check(works.Items.Count==6 && picker.Rows.Count==37 && feed.Calls.Count==4,"page remainder used once");
            Click(picker.Window,"ClearRange");
            Check(works.Items.Count==37 && picker.Rows.Count(r=>r.Chosen)==16,"clear range");
            Wait(picker.LoadRange(149,149));
            Check(picker.Rows.Count==149 && works.Items.Count==1 && picker.Rows[148].Post.Id==Id(149),"last item");
            Check(picker.Rows.Select(r=>r.Post.Id).SequenceEqual(Enumerable.Range(1,149).Select(Id)),"no gaps");
            Click(picker.Window,"CancelPicker");
        }
    }

    static void SessionMessages()
    {
        Check(PublicProfile.StatusOf("login")==WorksState.SignIn,"explicit site sign-in");
        Check(PublicProfile.StatusOf("error")==WorksState.Unavailable,"service error is not sign-out");
        Check(PublicProfile.StatusOf("waiting")==WorksState.Waiting,"pending page is not sign-out");
        Check(PublicProfile.StatusOf("ready")==WorksState.Ready,"usable works tab");
        var view=new RangeWindow(15,149);
        Check(view.Window.FindName("BackToWeb")==null,"range choice must not depend on an open webpage");
        Check(((TextBlock)view.Window.FindName("LoginTitle")).Text.Contains("后台"),"background reading notice");
        Check(((TextBox)view.Window.FindName("From")).Text=="16" &&
            ((TextBox)view.Window.FindName("To")).Text=="149","default range without opening a browser");
        Click(view.Window,"Cancel");
    }

    // Simulate the dedicated reader and the interactive sign-in window.
    // No real browser, persistent profile, network or media is involved.
    sealed class BrowserFeed : IProfile, IProfileBrowser, IWorksStatus
    {
        public string Name { get { return "离线登录示例"; } }
        public int Total { get { return 45; } }
        public bool IsOpen { get; private set; }
        internal bool Visible, ExpireOnSecondPage, RejectNewLogin;
        internal readonly ManualResetEventSlim WaitingForUser=new ManualResetEventSlim(false);
        internal bool PauseLogin;
        internal int Starts, Logins, Checks, LoginChecks;
        internal WorksState State = WorksState.Ready;
        internal readonly List<string> Requests = new List<string>();

        public void Open(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Starts++;
            IsOpen=true;
            Visible=false;
        }
        public void OpenLogin(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(++Logins>1)throw new Exception("repeated interactive login");
            IsOpen=Visible=true;
        }
        public void Close() { IsOpen=Visible=false; }
        public void Dispose() { Close(); WaitingForUser.Dispose(); }
        public WorksState CheckWorks(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Checks++;
            if(!Visible)return State;
            LoginChecks++;
            if(PauseLogin)
            {
                WaitingForUser.Set();
                if(!token.WaitHandle.WaitOne(5000))throw new Exception("login was not stopped");
                token.ThrowIfCancellationRequested();
            }
            State=RejectNewLogin?WorksState.SignIn:WorksState.Ready;
            return WorksState.Ready;
        }
        public ProfilePage Load(string cursor,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Requests.Add(cursor);
            if(!IsOpen||Visible||State!=WorksState.Ready)throw new Exception("unexpected reader state");
            if(cursor=="15")return Page("30",16,15);
            if(cursor!="30")throw new Exception("unexpected cursor");
            if(ExpireOnSecondPage)
            {
                ExpireOnSecondPage=false;
                State=WorksState.SignIn;
                throw new SignInRequired();
            }
            return Page("0",31,15);
        }
    }

    static void BackgroundReader()
    {
        using(var feed=new BrowserFeed())
        {
            var picker=new Picker(feed,Page("15",1,15),"");
            Wait(picker.LoadRange(2,10));
            Check(feed.Starts==0 && feed.Checks==0 && feed.Logins==0,"preview alone needs no browser");
            Wait(picker.LoadRange(16,20));
            Check(feed.Starts==1 && feed.Checks>0 && feed.Logins==0,"valid session reads in background");
            Check(picker.Rows.Count==20 && feed.Requests.SequenceEqual(new[]{"15"}),"read only required page");
            feed.Close();
            int checks=feed.Checks;
            Wait(picker.LoadRange(21,30));
            Check(picker.Rows.Count==30 && feed.Starts==1 && feed.Checks==checks && feed.Logins==0 &&
                feed.Requests.Count==1,"buffered rows require no browser restart");
            Click(picker.Window,"CancelPicker");
        }
    }

    static void LoginRecovery(bool midPage)
    {
        using(var feed=new BrowserFeed{State=midPage?WorksState.Ready:WorksState.SignIn,ExpireOnSecondPage=midPage})
        {
            var picker=new Picker(feed,Page("15",1,15),"");
            picker.Rows[1].Chosen=true;
            Wait(picker.LoadRange(22,37));
            Check(feed.Logins==1 && feed.LoginChecks>0 && !feed.Visible && feed.Starts>=2,
                "one interactive login, then return to background");
            Check(feed.Requests.SequenceEqual(midPage?new[]{"15","30","30"}:new[]{"15","30"}),
                "resume at correct cursor after login");
            var works=(ListBox)picker.Window.FindName("Works");
            Check(works.Items.Cast<PickRow>().Select(r=>r.Position).SequenceEqual(Enumerable.Range(22,16)),
                "keep original range through sign-in");
            Check(picker.Rows.Count==37 && picker.Rows.Single(r=>r.Chosen).Position==2,"preserve previous choice");
            Click(picker.Window,"CancelPicker");
        }
    }

    static void StopDuringLogin()
    {
        using(var feed=new BrowserFeed{State=WorksState.SignIn,PauseLogin=true})
        {
            var picker=new Picker(feed,Page("15",1,15),"");
            picker.Rows[2].Chosen=true;
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(25)};
            timer.Tick+=delegate
            {
                if(!feed.WaitingForUser.IsSet)return;
                timer.Stop();
                Click(picker.Window,"LoadAll");
            };
            timer.Start();
            try { Wait(picker.LoadRange(16,30)); }
            finally { timer.Stop(); }
            Check(feed.WaitingForUser.IsSet && feed.Logins==1 && feed.Requests.Count==0 && !feed.Visible,
                "stop while waiting for manual sign-in");
            Check(picker.Rows.Count==15 && picker.Rows[2].Chosen && ((Button)picker.Window.FindName("More")).IsEnabled,
                "stopping login keeps selections and allows retry");
            feed.State=WorksState.Ready;
            Wait(picker.LoadRange(16,30));
            Check(picker.Rows.Count==30 && feed.Logins==1 && picker.Rows[2].Chosen,"resume after stopping login");
            Click(picker.Window,"CancelPicker");
        }
    }

    static void BrowserFailure(bool repeatedPrompt)
    {
        using(var feed=new BrowserFeed{State=repeatedPrompt?WorksState.SignIn:WorksState.Unavailable,
            RejectNewLogin=repeatedPrompt})
        {
            var picker=new Picker(feed,Page("15",1,15),"");
            picker.Rows[0].Chosen=true;
            Wait(picker.LoadRange(16,45));
            Check(feed.Logins==(repeatedPrompt?1:0) && !feed.Visible,"service error stays in-app, no sign-in loop");
            Check(feed.Requests.Count==0 && picker.Rows.Count==15 && picker.Rows[0].Chosen,
                "failed session check preserves preview");
            Check(((Button)picker.Window.FindName("More")).IsEnabled,"allow manual retry");
            feed.State=WorksState.Ready;
            Wait(picker.LoadRange(16,45));
            Check(picker.Rows.Count==45 && picker.Rows[0].Chosen && feed.Logins==(repeatedPrompt?1:0),
                "retry without another sign-in window");
            Click(picker.Window,"CancelPicker");
        }
    }

    [STAThread]
    static int Main()
    {
        try
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            ArticleFilter();
            KindsAndCounts();
            StopVerification(false);
            StopVerification(true);
            AcrossPages();
            BeyondReportedTotal();
            Recovery(false);
            Recovery(true);
            RangeSelection();
            SessionMessages();
            BackgroundReader();
            LoginRecovery(false);
            LoginRecovery(true);
            StopDuringLogin();
            BrowserFailure(false);
            BrowserFailure(true);
            app.Shutdown();
            Console.WriteLine("Passed: offline picker, 149 unique posts, seven filters, counts, type verification, cancellation, selections, duplicate pages, underreported totals, background reads, login recovery and retries");
            return 0;
        }
        catch (Exception e) { Console.WriteLine(e); return 1; }
    }
}
