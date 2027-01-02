using System;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Linq;
using System.Text;
using System.Threading;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Collections.Generic;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace ClipSave
{
    internal interface IProfile : IDisposable
    {
        string Name { get; }
        int Total { get; }
        ProfilePage Load(string cursor, CancellationToken token);
    }

    internal interface IPostVerifier
    {
        void Verify(IList<ProfilePost> posts, Action<int,int> progress, CancellationToken token);
    }

    internal interface IProfileBrowser
    {
        bool IsOpen { get; }
        void Open(CancellationToken token);
        void OpenLogin(CancellationToken token);
        void Close();
    }

    internal enum WorksState { Waiting, Ready, SignIn, Unavailable }

    internal interface IWorksStatus
    {
        WorksState CheckWorks(CancellationToken token);
    }

    internal sealed class SignInRequired : UserError
    {
        public SignInRequired() : base("抖音要求登录或验证。请点击「加载更多」重试。") { }
    }

    // Previews and public article pages use a temporary profile. The background
    // reader and interactive sign-in window take turns using the same store.
    internal sealed class PublicProfile : IProfile, IProfileBrowser, IWorksStatus, IPostVerifier
    {
        public void Verify(IList<ProfilePost> posts, Action<int,int> progress, CancellationToken token)
        {
            PostVerifier.Verify(posts, progress, token);
        }

        readonly string user, share;
        public string Name { get; private set; }
        public int Total { get; private set; }
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength=16*1024*1024, RecursionLimit=64 };
        Process browser;
        IntPtr job;
        ClientWebSocket socket;
        string temp;
        LoginStorage stored;
        int seq;
        string requestId;
        bool listFinished;
        bool desktop, startAtTop;
        ArticleResponses articleResponses;
        bool article { get { return articleResponses != null; } }
        readonly Dictionary<string,ProfilePost> listed = new Dictionary<string,ProfilePost>();
        readonly Dictionary<string,ProfilePost> evidence = new Dictionary<string,ProfilePost>();
        WorksResponses worksResponses;
        bool lastWorksResponse;
        public PublicProfile(string id, Uri original = null)
        {
            if (!Regex.IsMatch(id ?? "", @"\A[A-Za-z0-9_-]{6,180}\z")) throw new UserError("博主主页链接无效。");
            user=id;
            if(original!=null && original.Host=="v.douyin.com" &&
                Regex.IsMatch(original.AbsolutePath,@"\A/[A-Za-z0-9_-]{3,90}/?\z"))
                share="https://v.douyin.com"+original.AbsolutePath;
            Name="博主主页";
        }

        static object Get(Map map,string key)
        {
            object value;
            return map!=null && map.TryGetValue(key,out value) ? value : null;
        }

        static string Str(Map map,string key) { return Convert.ToString(Get(map,key)) ?? ""; }

        static void Pause(int milliseconds,CancellationToken token)
        {
            if (token.WaitHandle.WaitOne(milliseconds)) token.ThrowIfCancellationRequested();
        }

        // Ask the dedicated browser about exactly one already-public album.
        // Only matching slide data leaves the page. Missing login, consent
        // prompts, timeouts and profile contention all leave public data intact.
        internal static VideoInfo ReadSessionGallery(string id, CancellationToken token)
        {
            return InspectSlides(id, token, true);
        }

        internal static VideoInfo InspectSlides(string id, CancellationToken token, bool signedIn)
        {
            token.ThrowIfCancellationRequested();
            if (!Regex.IsMatch(id ?? "", @"\A[0-9]{15,21}\z")) return null;
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (var reader = new PublicProfile(id) { desktop=true })
            {
                limit.CancelAfter(18000);
                try
                {
                    string path=signedIn ? null : PublicGallery.Browsers().FirstOrDefault();
                    if(!signedIn && path==null)return null;
                    reader.Launch(path, limit.Token, review:true, guest:!signedIn);
                    if (!reader.IsOpen) return null;
                    string expression = SessionSlides.Replace("POST_ID", id).Replace("REQUIRE_LOGIN",signedIn?"true":"false");
                    for (int i = 0; i < 32; ++i)
                    {
                        Pause(270, limit.Token);
                        string data = reader.Evaluate(expression, limit.Token);
                        if (data == "skip") return null;
                        if (!String.IsNullOrEmpty(data)) return PageParser.Parse(data, id);
                    }
                }
                catch (Exception e)
                {
                    token.ThrowIfCancellationRequested();
                    if (e is OutOfMemoryException || e is AccessViolationException) throw;
                }
                return null;
            }
        }

        const string SessionSlides = @"(()=>{
 const id='POST_ID';
 if(location.origin!=='https://www.douyin.com' || location.pathname!=='/note/'+id)return '';
 if(document.querySelector('#captcha_container,#captcha-verify-container,#douyin_login_comp_flat_panel_header'))return 'skip';
 let signedIn=false, item=null;
 for(const script of document.scripts){
   const text=script.textContent, marker='self.__pace_f.push(';
   const start=text.indexOf(marker);
   if(start===-1 || (!text.includes('isLogin') && !text.includes(id)))continue;
   try{
     const chunk=JSON.parse(text.slice(start+marker.length,text.lastIndexOf(')')))[1];
     if(typeof chunk!=='string')continue;
     const body=chunk.slice(chunk.indexOf(':')+1);
     if(!body.startsWith('['))continue;
     const row=JSON.parse(body);
     const active=row?.[0]?.[3]?.user?.isLogin;
     if(REQUIRE_LOGIN && active===false)return 'skip';
     if(active===true)signedIn=true;
     const record=row?.[3]?.aweme;
     if(String(record?.detail?.awemeId)===id && Array.isArray(record.detail.images)){
       if(record.statusCode && record.statusCode!=='$undefined' && Number(record.statusCode)!==0)return 'skip';
       item=record.detail;
     }
   }catch{}
 }
 if((REQUIRE_LOGIN && !signedIn) || !item)return '';
 const value={};
 for(const field of ['awemeId','awemeType','images','status','awemeControl','videoControl',
   'isPrivate','isDelete','isProhibited','isEncrypted','isDrm','needLogin','isPay','isPreview',
   'isPaidContent','isFriendOnly','privateStatus','allowPlay','canPlay','isPublic','statusCode']){
   if(Object.hasOwn(item,field))value[field]=item[field];
 }
 const result=JSON.stringify(value);
 return result.length<=2097152?result:'skip';
})()";

        // Different page components can load the same detail concurrently.
        // Track each response until completion, even when another request fails.
        internal sealed class ArticleResponses
        {
            readonly string id;
            readonly HashSet<string> pending = new HashSet<string>();
            readonly Queue<string> ready = new Queue<string>();
            bool requested, denied, scriptFailed, reloaded;
            public ArticleResponses(string id) { this.id = id; }

            bool IsDetail(Map request)
            {
                Uri u;
                return Uri.TryCreate(Str(request, "url"), UriKind.Absolute, out u)
                    && u.Scheme == "https" && u.IsDefaultPort && u.UserInfo.Length == 0
                    && u.Host == "www.douyin.com" && u.AbsolutePath == "/aweme/v1/web/aweme/detail/"
                    && Regex.IsMatch(u.Query, @"(?:\?|&)aweme_id="+Regex.Escape(id)+@"(?:&|$)");
            }

            // A failed script can leave a blank article page indefinitely.
            // Retry that page once, never a detail request, denial or challenge.
            public bool NeedsReload
            {
                get { return scriptFailed && !denied && !requested && !reloaded; }
            }
            public bool TryReload(string state)
            {
                if (!NeedsReload || state != "stalled") return false;
                reloaded = true;
                return true;
            }

            public void Observe(string method, Map data)
            {
                string key = Str(data, "requestId");
                if (key.Length == 0) return;
                if (method == "Network.requestWillBeSent")
                {
                    if (!requested && IsDetail(Get(data, "request") as Map)) requested = true;
                    return;
                }
                if (method == "Network.loadingFailed")
                {
                    pending.Remove(key);
                    if (Str(data,"type") == "Script" &&
                        Regex.IsMatch(Str(data,"errorText"), @"^net::ERR_(?:NAME_NOT_RESOLVED|CONNECTION_RESET|CONNECTION_CLOSED|CONNECTION_TIMED_OUT|TIMED_OUT|INTERNET_DISCONNECTED|NETWORK_CHANGED)$"))
                        scriptFailed = true;
                    return;
                }
                if (method == "Network.loadingFinished")
                {
                    if (pending.Remove(key)) ready.Enqueue(key);
                    return;
                }
                if (method != "Network.responseReceived" || pending.Count + ready.Count >= 16) return;
                var response = Get(data, "response") as Map;
                string status = Str(response, "status");
                if (status == "401" || status == "403" || status == "429") denied = true;
                if (!IsDetail(response)) return;
                requested = true;
                if (status == "200" && Str(response, "mimeType") == "application/json")
                    pending.Add(key);
            }

            public string Next() { return ready.Count > 0 ? ready.Dequeue() : null; }
        }

        // Use the public article view for both shared video links and direct
        // article links. Never use the saved login or the ordinary profile.
        internal static VideoInfo ReadPublicArticle(string id, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!Regex.IsMatch(id ?? "", @"\A[0-9]{15,21}\z")) return null;
            var path = PublicGallery.Browsers().FirstOrDefault();
            if (path == null) throw new UserError("读取公开文章需要 Chrome 或 Edge，请安装后重试。");
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (var reader = new PublicProfile(id) { articleResponses=new ArticleResponses(id), desktop=true })
            {
                limit.CancelAfter(52000);
                try
                {
                    reader.Launch(path, limit.Token);
                    bool checkedPage = false;
                    var elapsed = Stopwatch.StartNew();
                    for (int i = 0; i < 178; ++i)
                    {
                        string request = reader.articleResponses.Next();
                        if (request == null)
                        {
                            Pause(225, limit.Token);
                            reader.Call("Page.getFrameTree", new {}, limit.Token);
                            request = reader.articleResponses.Next();
                            if (request == null && !checkedPage && elapsed.ElapsedMilliseconds >= 16500 &&
                                reader.articleResponses.NeedsReload)
                            {
                                checkedPage = true;
                                var state = reader.Evaluate(@"(()=>{
                                    if(location.origin!=='https://www.douyin.com'||location.pathname!=='/article/"+id+@"')return '';
                                    const text=document.body?.innerText||'';
                                    if(/登录后|请登录|验证|访问频繁|访问受限|私密|不可见|已删除/.test(text))return '';
                                    if(document.querySelector('dialog[open],[role=dialog],input[type=password]'))return '';
                                    return !document.title && text.length<180 ? 'stalled':'';
                                })()", limit.Token);
                                if (reader.articleResponses.TryReload(state))
                                    reader.Call("Page.reload", new {}, limit.Token);
                            }
                            if (request == null) continue;
                        }
                        var data = reader.Call("Network.getResponseBody", new { requestId=request }, limit.Token);
                        var body = Str(data, "body");
                        if (Get(data, "base64Encoded") as bool? == true)
                            body = Encoding.UTF8.GetString(Convert.FromBase64String(body));
                        if (String.IsNullOrWhiteSpace(body)) continue;
                        var post = PageParser.ParseArticleResponse(body, id);
                        if (post != null) return post;
                    }
                }
                catch (Exception e)
                {
                    token.ThrowIfCancellationRequested();
                    if (e is UserError || e is OutOfMemoryException || e is AccessViolationException) throw;
                    throw new UserError("无法读取公开文章，请确认浏览器和网络正常后重试。");
                }
                token.ThrowIfCancellationRequested();
                return null;
            }
        }

        void Launch(string path, CancellationToken token, bool interactive=false, bool review=false, bool guest=false)
        {
            token.ThrowIfCancellationRequested();
            string dir;
            if(desktop && !article && !guest)
            {
                // Login stays in a browser-managed profile. Never inspect or
                // copy cookies, passwords, or the user's usual browser data.
                stored=review ? LoginStorage.OpenExisting(PublicGallery.Browsers()) :
                    LoginStorage.Acquire(PublicGallery.Browsers());
                if (stored==null) return;
                dir=stored.Folder;
                path=stored.BrowserPath;
            }
            else
            {
                dir=Path.Combine(Path.GetFullPath(Path.GetTempPath()),"sy-home-"+Guid.NewGuid().ToString("N"));
                if (Directory.Exists(dir) || dir.Contains("\"")) throw new IOException();
                Directory.CreateDirectory(dir);
                temp=dir;
            }
            if(dir.Contains("\""))throw new IOException();
            string portFile=Path.Combine(dir,"DevToolsActivePort");
            // A persistent profile may have a port file from a previous run.
            // Only use a new file written after starting this exact browser.
            if(File.Exists(portFile))
            {
                if((File.GetAttributes(portFile)&FileAttributes.ReparsePoint)!=0)throw new IOException();
                File.Delete(portFile);
            }
            var info=new ProcessStartInfo {
                FileName=path,WorkingDirectory=Path.GetDirectoryName(path),UseShellExecute=false,CreateNoWindow=true,
                WindowStyle=interactive?ProcessWindowStyle.Normal:ProcessWindowStyle.Hidden,
                Arguments=(interactive?"--new-window ":"--headless ")+
                    (review||article?"--blink-settings=imagesEnabled=false ":"")+
                    (desktop?"--window-size=1152,840 ":"--blink-settings=imagesEnabled=false ")+
                    "--no-first-run --no-default-browser-check --disable-extensions --disable-sync --disable-background-mode "+
                    "--disable-background-networking --disable-notifications --mute-audio --autoplay-policy=user-gesture-required "+
                    "--remote-debugging-address=127.0.0.1 --remote-debugging-port=0 "+
                    "\"--host-resolver-rules=MAP *music*.douyinstatic.com ~NOTFOUND, MAP *cdn-tos.douyinstatic.com ~NOTFOUND, MAP *.douyinvod.com ~NOTFOUND\" "+
                    "\"--user-data-dir="+dir+"\" about:blank"
            };
            browser=Process.Start(info);
            job=PublicGallery.Track(browser);
            int port=0;
            string ws=null;
            for(int t=0;t<120 && !browser.HasExited;t++)
            {
                Pause(90,token);
                try
                {
                    if (!File.Exists(portFile) || (File.GetAttributes(portFile)&FileAttributes.ReparsePoint)!=0 ||
                        !Int32.TryParse(File.ReadLines(portFile).FirstOrDefault(),out port) || port<1024 || port>65535) continue;
                    string local="127.0.0.1:"+port;
                    var http=(HttpWebRequest)WebRequest.Create("http://"+local+"/json/list");
                    http.Proxy=null; http.Timeout=1800; http.ReadWriteTimeout=1800; http.AllowAutoRedirect=false;
                    using(var stop=token.Register(http.Abort))
                    using(var reply=http.GetResponse())
                    using(var sr=new StreamReader(reply.GetResponseStream()))
                    {
                        var list=json.DeserializeObject(sr.ReadToEnd()) as object[];
                        if(list==null)continue;
                        foreach(var value in list)
                        {
                            var tab=value as Map;
                            string key=Str(tab,"id");
                            if(Str(tab,"type")=="page" && Str(tab,"url")=="about:blank" && Regex.IsMatch(key,@"\A[A-Fa-f0-9]{16,64}\z"))
                            { ws="ws://"+local+"/devtools/page/"+key;break; }
                        }
                    }
                    if(ws!=null)break;
                }
                catch(WebException){token.ThrowIfCancellationRequested();}
                catch(IOException){}
            }
            if(ws==null)throw new IOException();
            socket=new ClientWebSocket();
            socket.Options.Proxy=null;
            socket.ConnectAsync(new Uri(ws),token).GetAwaiter().GetResult();
            if (article)
                Call("Network.enable", new {maxResourceBufferSize=4194304,maxTotalBufferSize=12582912,enableDurableMessages=true}, token);
            else if (desktop && !interactive && !review)
            {
                worksResponses = new WorksResponses(user);
                lastWorksResponse = false;
                Call("Network.enable",new {maxResourceBufferSize=8388608,maxTotalBufferSize=25165824},token);
            }
            else if (!desktop)
            {
                Call("Network.enable",new {maxResourceBufferSize=4194304,maxTotalBufferSize=12582912},token);
                Call("Emulation.setDeviceMetricsOverride",new {width=412,height=915,mobile=true,deviceScaleFactor=2},token);
                Call("Emulation.setUserAgentOverride",new {userAgent="Mozilla/5.0 (Linux; Android 13; Pixel 7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36",platform="Linux armv8l"},token);
            }
            string page=article?"https://www.douyin.com/article/"+user:
                review?"https://www.douyin.com/note/"+user:
                desktop?"https://www.douyin.com/user/"+user:share??"https://www.iesdouyin.com/share/user/"+user+"/";
            Call("Page.navigate",new {url=page},token);
        }

        public bool IsOpen
        {
            get
            {
                try {return desktop && browser!=null && !browser.HasExited &&
                    socket!=null && socket.State==WebSocketState.Open;}
                catch(InvalidOperationException){return false;}
            }
        }
        public void Open(CancellationToken token)
        {
            if(!IsOpen)OpenDesktop(false,token);
        }
        public void OpenLogin(CancellationToken token)
        {
            OpenDesktop(true,token);
        }
        void OpenDesktop(bool interactive,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            StopBrowser();
            desktop=true;
            startAtTop=true;
            var path=PublicGallery.Browsers().FirstOrDefault();
            if(path==null)throw new UserError("请先安装 Chrome 或 Edge。");
            using(var wait=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                wait.CancelAfter(22000);
                try{Launch(path,wait.Token,interactive);}
                catch(UserError){StopBrowser();throw;}
                catch(Exception)
                {
                    StopBrowser();
                    token.ThrowIfCancellationRequested();
                    throw new UserError(interactive?"无法打开抖音登录窗口，请重新点击「加载更多」。":
                        "无法启动后台读取，请关闭其他拾映作品窗口后重试。");
                }
            }
        }
        public void Close(){StopBrowser();}

        readonly byte[] buffer=new byte[65536];
        Map Receive(CancellationToken token)
        {
            using(var ms=new MemoryStream())
            {
                WebSocketReceiveResult part;
                do
                {
                    part=socket.ReceiveAsync(new ArraySegment<byte>(buffer),token).GetAwaiter().GetResult();
                    if(part.MessageType != WebSocketMessageType.Text || ms.Length+part.Count>12*1024*1024)throw new IOException();
                    ms.Write(buffer,0,part.Count);
                }while(!part.EndOfMessage);
                return json.DeserializeObject(Encoding.UTF8.GetString(ms.GetBuffer(),0,(int)ms.Length)) as Map;
            }
        }

        Map Call(string method,object args,CancellationToken token)
        {
            int id=++seq;
            byte[] payload=Encoding.UTF8.GetBytes(json.Serialize(new {id=id,method=method,@params=args}));
            socket.SendAsync(new ArraySegment<byte>(payload),WebSocketMessageType.Text,true,token).GetAwaiter().GetResult();
            while(true)
            {
                token.ThrowIfCancellationRequested();
                Map obj=Receive(token);
                if(Convert.ToInt32(Get(obj,"id"))==id)return Get(obj,"result") as Map;
                var data=Get(obj,"params") as Map;
                if(data==null)continue;
                if(worksResponses!=null)
                {
                    worksResponses.Observe(Str(obj,"method"),data);
                    continue;
                }
                if(desktop && !article)continue;
                if(article)
                {
                    articleResponses.Observe(Str(obj,"method"), data);
                    continue;
                }
                if(Str(obj,"method")=="Network.responseReceived")
                {
                    var response=Get(data,"response") as Map;
                    Uri u;
                    if(Uri.TryCreate(Str(response,"url"),UriKind.Absolute,out u) && u.Scheme=="https" &&
                        u.Host=="www.iesdouyin.com" && u.AbsolutePath=="/web/api/v2/aweme/post/" &&
                        Regex.IsMatch(u.Query,@"(?:\?|&)sec_uid="+user+@"(?:&|$)") &&
                        Regex.IsMatch(u.Query,@"(?:\?|&)max_cursor=0(?:&|$)"))
                    {
                        requestId=Str(data,"requestId");
                        listFinished=false;
                    }
                }
                else if(Str(obj,"method")=="Network.loadingFinished" && requestId!=null && requestId==Str(data,"requestId"))
                    listFinished=true;
            }
        }

        string Evaluate(string expression,CancellationToken token)
        {
            var result=Call("Runtime.evaluate",new {expression=expression,awaitPromise=true,returnByValue=true},token);
            return Str(Get(result,"result") as Map,"value");
        }

        void ReadName(CancellationToken token)
        {
            string result=Evaluate(@"(()=>{const p=window._ROUTER_DATA?.loaderData?.['user_(id)/page'],u=p?.userInfoRes?.user_info;
                if(!u || p.secUid!=='"+user+@"' || (u.sec_uid&&u.sec_uid!==p.secUid)) return '';
                return JSON.stringify({name:u.nickname,total:u.aweme_count})})()",token);
            if(String.IsNullOrWhiteSpace(result))return;
            var meta=json.DeserializeObject(result) as Map;
            SetName(meta);
        }

        void SetName(Map meta)
        {
            string nick=Regex.Replace(Str(meta,"name"),@"[\s\p{Cf}]+"," ").Trim();
            if(nick.Length>0 && nick.Length<=120)Name=nick;
            int total;
            if(Int32.TryParse(Str(meta,"total"),out total) && total>0)Total=total;
        }

        ProfilePage FirstPage(CancellationToken token)
        {
            for(int i=0;i<40 && !listFinished;i++)
            {
                Pause(300,token);
                ReadName(token);
            }
            if(!listFinished)return null;
            if(Total==0)ReadName(token);
            var data=Call("Network.getResponseBody",new {requestId=requestId},token);
            string response=Str(data,"body");
            if(Get(data,"base64Encoded") as bool? == true)response=Encoding.UTF8.GetString(Convert.FromBase64String(response));
            if(!response.TrimStart().StartsWith("{"))return null;
            return ProfileData.Parse(response,user);
        }

        // An opaque position in the merged list. Douyin mobile cursors and
        // desktop item counts are not interchangeable.
        int sequence;
        internal static ProfilePage Preview(ProfilePage page,int total)
        {
            if(page==null)page=new ProfilePage();
            int limit=total>0?Math.Min(total,15):15;
            bool more=total>0?page.Posts.Count<total || total>limit:page.HasMore||page.Posts.Count>=limit;
            if(page.Posts.Count>limit)page.Posts.RemoveRange(limit,page.Posts.Count-limit);
            page.HasMore=more;
            return page;
        }
        // Only collect the public Works response that this profile view
        // already requested. No account, recommendation or sign-in responses.
        internal sealed class WorksResponses
        {
            readonly string creator;
            readonly HashSet<string> pending = new HashSet<string>();
            readonly Queue<string> ready = new Queue<string>();
            internal WorksResponses(string creator) { this.creator=creator; }
            internal void Observe(string method,Map data)
            {
                string id=Str(data,"requestId");
                if(id.Length==0)return;
                if(method=="Network.loadingFinished")
                {
                    if(pending.Remove(id))ready.Enqueue(id);
                    return;
                }
                if(method=="Network.loadingFailed"){pending.Remove(id);return;}
                if(method!="Network.responseReceived" || pending.Count+ready.Count>=16)return;
                var response=Get(data,"response") as Map;
                Uri uri;
                if(Str(response,"status")!="200" || Str(response,"mimeType")!="application/json" ||
                    !Uri.TryCreate(Str(response,"url"),UriKind.Absolute,out uri) ||
                    uri.Scheme!="https" || !uri.IsDefaultPort || uri.UserInfo.Length!=0 ||
                    (uri.Host!="www.douyin.com" && uri.Host!="www-hj.douyin.com") ||
                    uri.AbsolutePath!="/aweme/v1/web/aweme/post/")return;
                var author=Regex.Matches(uri.Query,@"(?:\?|&)sec_user_id=([^&]*)");
                if(author.Count==1 && author[0].Groups[1].Value==creator)pending.Add(id);
            }
            internal string Next(){return ready.Count==0?null:ready.Dequeue();}
        }

        void ReadWorksTypes(CancellationToken token)
        {
            if(worksResponses==null)return;
            string request;
            while((request=worksResponses.Next())!=null)
            {
                var response=Call("Network.getResponseBody",new {requestId=request},token);
                string body=Str(response,"body");
                if(String.IsNullOrWhiteSpace(body))continue;
                try
                {
                    if(Get(response,"base64Encoded") as bool?==true)
                        body=Encoding.UTF8.GetString(Convert.FromBase64String(body));
                    var types=ProfileData.ParseMetadata(body,user);
                    if(types.Posts.Count>0)lastWorksResponse=types.ExplicitEnd;
                    foreach(var post in types.Posts)
                    {
                        // Keep only the type evidence, never the raw response
                        // or any addresses that accompanied it.
                        ProfilePost previous;
                        if(evidence.TryGetValue(post.Id,out previous))previous.MergeKind(post);
                        else evidence[post.Id]=new ProfilePost{Id=post.Id,Kind=post.Kind,
                            Confirmed=post.Confirmed,HasImages=post.HasImages,CoCreated=post.CoCreated,
                            PreviewImages=post.PreviewImages};
                        if(listed.TryGetValue(post.Id,out previous))previous.MergeKind(post);
                    }
                }
                catch(UserError){} // The visible cards are still usable.
                catch(FormatException){}
            }
        }

        internal ProfilePage Merge(ProfilePage page)
        {
            page.Posts.RemoveAll(post=>{
                ProfilePost found;
                if(evidence.TryGetValue(post.Id,out found))post.MergeKind(found);
                if(listed.TryGetValue(post.Id,out found)){found.MergeKind(post);return true;}
                listed.Add(post.Id,post);
                return false;
            });
            // The count on the profile can omit collaborative posts. The
            // preview already sets HasMore, and the desktop list has its own end.
            page.Cursor=page.HasMore?(++sequence).ToString(System.Globalization.CultureInfo.InvariantCulture):"";
            return page;
        }

        internal const string ReadWorks = @"(
// Run only in the matching profile's public Works tab.
(user,advance,loaded=[])=>{
 const report=(state,more=false,items=[],name='',total='',rendered=false)=>JSON.stringify({
   state,status_code:0,name,total,aweme_list:items,has_more:more,max_cursor:items.length,rendered
 });
 if(location.origin!=='https://www.douyin.com'||location.pathname.replace(/\/$/,'')!=='/user/'+user)return report('away');
 if(new URL(location.href).searchParams.has('modal_id'))return report('away');
 const visible=n=>n.getBoundingClientRect().width>0&&n.getBoundingClientRect().height>0&&
   !n.closest('[hidden],[aria-hidden=""true""]')&&getComputedStyle(n).visibility==='visible'&&
   (!n.checkVisibility||n.checkVisibility({checkOpacity:true,checkVisibilityCSS:true}));
 const prompts='#douyin_login_comp_flat_panel_header,#douyin_login_comp_flat_panel,#captcha_container,#captcha-verify-container';
 if([...document.querySelectorAll(prompts)].some(visible))return report('login');
 if([...document.querySelectorAll('[role=dialog],[aria-modal=""true""]')].some(n=>visible(n)&&
    /请先登录|扫码登录|请完成安全验证|请完成下方验证|拖动滑块完成验证/.test(n.innerText)))return report('login');
 const root=document.querySelector('[data-e2e=""user-post-list""]');
 const tab=document.querySelector('[role=tab][aria-selected=true]');
 if(tab&&!/作品/.test(tab.innerText))return report('away');
 if(!root||!root.getClientRects().length)return report('waiting');
 const name=(document.querySelector('[data-e2e=""user-info""] h1')?.innerText||'').trim();
 const total=(document.querySelector('[data-e2e=""user-tab-count""]')?.textContent||'').trim();
 let s=root;
 while(s&&!(s.clientHeight>0&&s.scrollHeight>s.clientHeight+5&&/auto|scroll/.test(getComputedStyle(s).overflowY)))s=s.parentElement;
 s=s||document.scrollingElement;
 if(advance==='top'){
   if(s)s.scrollTo({top:0,behavior:'instant'});
   return report('reset',false,[],name,total);
 }
 // A desktop list can retain thousands of cards. Only send new cards in
 // bounded chunks, even if navigating back restores the whole page at once.
 const items=[],seen=new Map(),known=new Set(loaded);
 let last,overflow=false;
 const zone=root.querySelector('[data-e2e=""scroll-list""]')||root;
 const cards=zone.querySelectorAll('a[href],li[data-aweme-id],[data-e2e=""user-post-item""][data-aweme-id]');
 // Read the site's list messages, never the text of a video caption.
 const lines=root.innerText.trim().split('\n').map(s=>s.trim()).filter(Boolean);
 const tail=lines.slice(-2).join('');
 if(/登录后查看|请先登录|登录查看更多|登录后可查看更多/.test(tail)){
   const prompt=[...root.querySelectorAll('div,p,span,button,a')].some(n=>
     !n.closest('li[data-aweme-id],[data-e2e=""user-post-item""],a[href*=""/video/""],a[href*=""/note/""],a[href*=""/slides/""],a[href*=""/article/""],a[href*=""modal_id=""]')&&
     !n.querySelector('li,a[href*=""/video/""],a[href*=""/note/""],a[href*=""/slides/""],a[href*=""/article/""],a[href*=""modal_id=""]')&&
     /^(请先登录|登录后查看|登录查看更多|登录后可查看更多)/.test(n.innerText?.trim()||'')&&visible(n));
   if(prompt)return report('login');
 }
 const state=/服务异常|重新刷新拉取数据|网络异常|请稍后重试|请求失败/.test(tail)?'error':
    /^(暂时没有更多|暂无作品|还没有作品|没有更多了?|已经到底了|已展示全部作品|暂时没有作品|暂时没有更多了)[~～。！!]*$/.test(lines.at(-1)||'')?'end':'ready';
 if(advance==='status'&&state==='error')return report('error');
 for(const a of cards){
   if(!a.getClientRects().length||a.closest('footer,aside,[hidden],[aria-hidden=""true""]'))continue;
   const card=a.closest('li,[data-e2e=""user-post-item""]')||a;
   if(card.querySelector('a[href*=""/user/""]')&&[...card.querySelectorAll('a[href*=""/user/""]')].some(x=>x.pathname?.replace(/\/$/,'')!=='/user/'+user))continue;
   let id='',gallery=false,article=false,video=false;
   if(a.matches('a[href]')){
     let u;try{u=new URL(a.href)}catch{continue}
     if(u.origin!=='https://www.douyin.com')continue;
     const m=u.pathname.match(/^\/(video|note|slides|article)\/([0-9]{15,21})\/?$/);
     if(m){id=m[2];article=m[1]==='article';gallery=m[1]==='note'||m[1]==='slides';video=m[1]==='video'}
     else if(u.pathname.replace(/\/$/,'')==='/user/'+user)id=u.searchParams.get('modal_id')||'';
   }else id=a.getAttribute('data-aweme-id')||'';
   if(!/^[0-9]{15,21}$/.test(id))continue;
   if(card.querySelector('[data-e2e=""private""],[data-e2e=""paid""]'))continue;
   if(advance==='status')return report('ready');
   const im=card.querySelector('img[alt]')||card.querySelector('img');
   const cover=im?.currentSrc||im?.src||im?.getAttribute('data-src')||'';
   const caption=im?.alt||card.querySelector('[data-e2e=""video-desc""]')?.innerText||a.title||card.title||a.innerText||'';
   const type=a.getAttribute('data-aweme-type')||card.getAttribute('data-aweme-type')||'';
   if(type==='101'||type==='live')continue;
   last=card;
   if(known.has(id))continue;
   if(items.length>=128&&!seen.has(id)){overflow=true;continue}
   gallery=gallery||!!card.querySelector('[data-e2e=""images-icon""]')||type==='68'||type==='150';
   article=article||!!card.querySelector('[data-e2e=""article-icon""]')||type==='163';
   let item=seen.get(id);
   if(!item){
     item={aweme_id:id,desc:caption.replace(/\s+/g,' ').trim().slice(0,512),
       video:{cover:{url_list:[cover.startsWith('https:')&&cover.length<8192?cover:'']}}};
     seen.set(id,item);items.push(item);
   }
   if(type)item.aweme_type=type;
   if(video)item.is_video_hint=true;
   if(gallery)item.is_gallery_hint=true;
   if(article)item.is_long_article=true;
   if(card.querySelector('[data-e2e=""live-photo-icon""]'))item.is_live_photo=true;
   if(card.querySelector('[data-e2e=""text-post-icon""]'))item.is_text_post=true;
 }
 if(advance==='status')return report('waiting');
 if(advance&&last&&state==='ready'&&!overflow){
   last.scrollIntoView({block:'end',inline:'nearest',behavior:'instant'});
   if(s)s.scrollTo({top:Math.min(s.scrollHeight,s.scrollTop+Math.max(480,s.clientHeight)),behavior:'instant'});
 }
 return report(state,state!=='end'||overflow,items,name,total,!!last);
}
)";

        internal static WorksState StatusOf(string state)
        {
            if(state=="login")return WorksState.SignIn;
            if(state=="ready"||state=="end")return WorksState.Ready;
            if(state=="error")return WorksState.Unavailable;
            return WorksState.Waiting;
        }

        // Only a prompt from the site means sign-in is needed. An empty list,
        // redirect or transient service failure must not erase browser data.
        public WorksState CheckWorks(CancellationToken token)
        {
            var state=WorksState.Waiting;
            using(var wait=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                wait.CancelAfter(14000);
                try
                {
                    int stable=0;
                    for(int i=0;i<22;i++)
                    {
                        if(!IsOpen)throw new IOException();
                        string data=Evaluate(ReadWorks+"('"+user+"','status')",wait.Token);
                        var current=String.IsNullOrEmpty(data)?WorksState.Waiting:
                            StatusOf(Str(json.DeserializeObject(data) as Map,"state"));
                        stable=state==current?stable+1:1;
                        state=current;
                        if(((state==WorksState.SignIn || state==WorksState.Ready) && stable>=3) ||
                            (state==WorksState.Unavailable && stable>=6))return state;
                        Pause(340,wait.Token);
                    }
                    return stable>=3?state:WorksState.Waiting;
                }
                catch(Exception)
                {
                    StopBrowser();
                    token.ThrowIfCancellationRequested();
                    throw new UserError("抖音网页已关闭或暂时无法连接，请重新点击「加载更多」。");
                }
            }
        }

        ProfilePage DesktopPage(CancellationToken token, bool previewOnly=false)
        {
            string state="";
            bool scroll=false;
            int lastScroll=-10, signInCount=0;
            // Still read overlapping preview cards on the first desktop
            // pages, which can contain stronger evidence than mobile hints.
            string known=listed.Count<96?"[]":json.Serialize(listed.Keys.ToArray());
            for(int i=0;i<34;i++)
            {
                Pause(i==0?160:415,token);
                if(browser==null||browser.HasExited)throw new IOException();
                string move=startAtTop?"'top'":scroll?"true":"false";
                string data=Evaluate(ReadWorks+"('"+user+"',"+move+","+known+")",token);
                if(scroll)lastScroll=i;
                scroll=false;
                if(String.IsNullOrEmpty(data)){signInCount=0;continue;}
                var meta=json.DeserializeObject(data) as Map;
                state=Str(meta,"state");
                if(state=="login")
                {
                    if(++signInCount>=3)throw new SignInRequired();
                    continue;
                }
                signInCount=0;
                if(state=="reset"){startAtTop=false;Pause(460,token);continue;}
                if(state=="away"&&i>4)break;
                if(state=="waiting"||state=="away")continue;
                SetName(meta);
                ReadWorksTypes(token);
                var page=ProfileData.Parse(data,user);
                if(previewOnly && (page.Posts.Count>0 || state=="end"))return page;
                if(page.Posts.Any(post=>!listed.ContainsKey(post.Id)))return Merge(page);
                // A mid-list failure must not look like an end-of-list marker.
                if(state=="end" && listed.Count>0)return Merge(page);
                // Give the site time to render the last response and drain
                // all chunks before ending a list without a visible footer.
                if(state=="ready" && lastWorksResponse && i>=5 && listed.Count>0 &&
                    evidence.Keys.All(id=>listed.ContainsKey(id)))
                {
                    page.HasMore=false;
                    return Merge(page);
                }
                if(state=="error" && i>=4)break;
                if((page.Posts.Count>0 || Get(meta,"rendered") as bool?==true) && i-lastScroll>=5)scroll=true;
            }
            throw new UserError(state=="away"?"未能打开该博主的作品列表，请重新点击「加载更多」。":
                state=="error"?"抖音暂时未返回作品，已保留勾选，请稍后重试。":
                "暂未读取到更多作品，已保留勾选，可稍后重试。");
        }

        // Some share pages report a total but supply no mobile cards.
        // Try the public desktop Works tab in a fresh, signed-out browser.
        // Never acquire the saved profile just to display the preview.
        ProfilePage PreviewFromWeb(string path, CancellationToken token)
        {
            using(var wait=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                wait.CancelAfter(15500);
                try
                {
                    desktop=true;
                    Launch(path,wait.Token,guest:true);
                    return DesktopPage(wait.Token,true);
                }
                catch(Exception ex)
                {
                    token.ThrowIfCancellationRequested();
                    if(ex is OutOfMemoryException || ex is AccessViolationException)throw;
                    return null;
                }
                finally
                {
                    StopBrowser();
                    desktop=false;
                }
            }
        }

        public ProfilePage Load(string cursor,CancellationToken token)
        {
            if(cursor!=sequence.ToString(System.Globalization.CultureInfo.InvariantCulture))
                throw new UserError("分页位置已变化，请重新打开主页。");
            var path=PublicGallery.Browsers().FirstOrDefault();
            if(path==null)throw new UserError("读取主页需要电脑上的 Chrome 或 Edge，请安装浏览器后重试。");
            using(var wait=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                wait.CancelAfter(47000);
                try
                {
                    if(sequence==0 && !desktop)
                    {
                        if(socket==null)Launch(path,wait.Token);
                        ProfilePage page;
                        try{page=FirstPage(wait.Token);}
                        catch(UserError){if(Total<=0)throw;page=new ProfilePage();}
                        if(page==null && listFinished && Total>0)
                        {
                            Pause(850,wait.Token);
                            listFinished=false;
                            requestId=null;
                            Call("Page.reload",new { },wait.Token);
                            try{page=FirstPage(wait.Token);}
                            catch(UserError){page=new ProfilePage();}
                        }
                        StopBrowser();
                        if(page==null || page.Posts.Count==0)
                            page=PreviewFromWeb(path,wait.Token)??page;
                        if((page==null||page.Posts.Count==0) && Total<=0)
                            throw new UserError("未读取到公开作品，请稍后重试。");
                        return Merge(Preview(page,Total));
                    }
                    if(!IsOpen)throw new UserError("后台读取已停止，请重新点击「加载更多」。");
                    return DesktopPage(wait.Token);
                }
                catch(UserError){throw;}
                catch(Exception)
                {
                    StopBrowser();
                    token.ThrowIfCancellationRequested();
                    if(wait.IsCancellationRequested)throw new UserError("读取主页超时，请稍后重试。");
                    throw new UserError("暂时无法读取作品页，请重试。");
                }
            }
        }

        void StopBrowser()
        {
            worksResponses=null;
            try
            {
                // Let the dedicated browser commit its own session before the
                // job handle or the exclusive directory lock is released.
                if(stored!=null && browser!=null && !browser.HasExited)
                {
                    try
                    {
                        if(socket!=null && socket.State==WebSocketState.Open)
                        {
                            using(var limit=new CancellationTokenSource(1800))
                                Call("Browser.close",new {},limit.Token);
                        }
                        else browser.CloseMainWindow();
                    }
                    catch(Exception){}
                    try
                    {
                        if(!browser.WaitForExit(3000)){browser.CloseMainWindow();browser.WaitForExit(1500);}
                    }
                    catch(InvalidOperationException){}
                }
            }
            finally
            {
                if(socket!=null){socket.Dispose();socket=null;}
                if(job!=IntPtr.Zero){PublicGallery.Release(job);job=IntPtr.Zero;}
                if(browser!=null)
                {
                    try{if(!browser.WaitForExit(350)){browser.Kill();browser.WaitForExit(1500);}}catch(Exception){}
                    browser.Dispose();browser=null;
                }
                if(stored!=null){stored.Dispose();stored=null;}
            }
            if(temp!=null)
            {
                var dir=temp;
                temp=null;
                if(!Regex.IsMatch(Path.GetFileName(dir),@"\Asy-home-[0-9a-f]{32}\z")||Path.GetDirectoryName(dir)!=Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\'))return;
                for(int i=0;i<6;i++)
                {
                    try
                    {
                        if(!Directory.Exists(dir)||(File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)break;
                        Directory.Delete(dir,true);break;
                    }
                    catch(IOException){}
                    catch(UnauthorizedAccessException){}
                    Thread.Sleep(120);
                }
            }
        }
        public void Dispose() { StopBrowser(); }
    }
}
