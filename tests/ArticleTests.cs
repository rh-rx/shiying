using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using ClipSave;

internal static class ArticleTests
{
    const string Id = "1234567890123456789";
    const string Wrong = "9876543210987654321";
    const string Direct = "https://www.douyin.com/article/" + Id;
    const string Share = "https://www.iesdouyin.com/share/video/" + Id + "/";
    const string Short = "https://v.douyin.com/Article_Demo/";
    const string Body = "## 标题甲\n\n第一段，**重点**。\n\n### 标题乙\n\n内容结束。";
    const string Picture = "https://test.douyinpic.com/illustration";
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static int assertions;

    static void Check(bool value, string message)
    {
        ++assertions;
        if (!value) throw new Exception("Article: " + message);
    }

    static object Post(string markdown, bool partial = false, bool blocked = false,
        string articleId = Id, string id = Id, object[] images = null)
    {
        return new {
            aweme_id = id, aweme_type = 163, desc = "正文以外的文案", author = new { nickname="示例作者" },
            video = new { play_addr = "https://test.douyinvod.com/ignore.mp4" },
            article_info = new {
                article_title = "示例:文章", article_id = articleId, has_more = partial, is_private = blocked,
                article_content = Json.Serialize(new { markdown = markdown, long_article_abstract="摘要不能代替全文" }),
                fe_data = Json.Serialize(new { head_poster_list=new { url_list = new[]{ Picture+"/cover" } }, image_list=images })
            }
        };
    }
    static string Envelope(object post, int status=0)
    {
        return Json.Serialize(new {status_code=status, aweme_detail=post});
    }
    static string Mobile(string id=Id)
    {
        var filter=new { aweme_id=id, filter_reason="long_article_low_version" };
        return "<script>window._ROUTER_DATA = "+Json.Serialize(new { videoInfoRes=new { filter_list=new[]{filter} } })+"</script>";
    }
    static class Bytes
    {
        public static readonly byte[] Png=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z5AAAANhAWDvTtEgAAAAAElFTkSuQmCC");
    }
    sealed class Local : ITransport, IPublicArticle
    {
        public string Page=Mobile(), Details=Envelope(Post(Body));
        public int Visits, Media, MobileVisits;
        public CancellationTokenSource Cancel;
        public Reply Send(Uri url, bool media, CancellationToken token)
        {
            if (url.AbsoluteUri == Short) return new Reply {Status=302, Location=Share};
            if (!media)
            {
                Check(url.AbsoluteUri==Share,"only expected public page");
                ++MobileVisits;
                return new Reply {Status=200, Body=new MemoryStream(Encoding.UTF8.GetBytes(Page))};
            }
            Check(url.AbsoluteUri==Picture || url.AbsoluteUri==Picture+"/bad", "unrelated media");
            ++Media;
            if (Cancel != null) Cancel.Cancel();
            byte[] data=url.AbsoluteUri==Picture ? Bytes.Png : Encoding.UTF8.GetBytes("<html>not a picture</html>");
            return new Reply {Status=200, Body=new MemoryStream(data), ContentType="image/png", Length=data.Length};
        }
        public VideoInfo ReadArticle(string id, CancellationToken token)
        {
            Check(id==Id,"article identity");
            ++Visits;
            return PageParser.ParseArticleResponse(Details, id);
        }
    }
    static Downloader New(Local f)
    {
        return new Downloader(f,null,f.Cancel==null?CancellationToken.None:f.Cancel.Token)
            { PreserveSource=true, CleanImages=true };
    }
    static void ResponseOrder()
    {
        var responses = new PublicProfile.ArticleResponses(Id);
        const string path="https://www.douyin.com/aweme/v1/web/aweme/detail/?aweme_id=";
        Action<string,string> start=(key,url)=>responses.Observe("Network.responseReceived",
            new Dictionary<string,object> {
                {"requestId",key}, {"response",new Dictionary<string,object> {
                    {"url",url},{"status",200},{"mimeType","application/json"}
                }}
            });
        Action<string> end=key=>responses.Observe("Network.loadingFinished",
            new Dictionary<string,object> {{"requestId",key}});
        start("other",path+Wrong);
        start("host",path.Replace("www.douyin.com","unrelated.invalid")+Id);
        start("longer",path+Id+"1");
        end("host"); end("longer"); end("other");
        Check(responses.Next()==null,"ignore unrelated responses");
        start("slow",path+Id);
        start("aborted",path+Id);
        start("fast",path+Id+"&from=article");
        responses.Observe("Network.loadingFailed",new Dictionary<string,object> {{"requestId","aborted"}});
        end("aborted"); end("fast"); end("slow"); end("fast");
        Check(responses.Next()=="fast","concurrent article response");
        Check(responses.Next()=="slow","second article response");
        Check(responses.Next()==null,"no duplicates or aborted requests");
        var failure=new Dictionary<string,object> {
            {"requestId","script"},{"type","Script"},{"errorText","net::ERR_NAME_NOT_RESOLVED"}
        };
        responses.Observe("Network.loadingFailed",failure);
        Check(!responses.TryReload("stalled"),"no reload after detail");
        responses=new PublicProfile.ArticleResponses(Id);
        Check(!responses.TryReload("stalled"),"no reload without network failure");
        responses.Observe("Network.loadingFailed",failure);
        Check(!responses.TryReload(""),"no reload when access unclear");
        Check(responses.TryReload("stalled") && !responses.TryReload("stalled"),"one retry for network error");
        responses=new PublicProfile.ArticleResponses(Id);
        responses.Observe("Network.loadingFailed",failure);
        responses.Observe("Network.responseReceived", new Dictionary<string,object> {
            {"requestId","limited"}, {"response",new Dictionary<string,object> {{"status",429}}}
        });
        Check(!responses.TryReload("stalled"),"no retry when rate limited");
        responses=new PublicProfile.ArticleResponses(Id);
        responses.Observe("Network.loadingFailed",failure);
        responses.Observe("Network.requestWillBeSent", new Dictionary<string,object> {
            {"requestId","pending"}, {"request",new Dictionary<string,object> {{"url",path+Id}}}
        });
        Check(!responses.TryReload("stalled"),"no retry when request pending");
    }
    static void Reject(string text,string dir)
    {
        var f=new Local { Details=text };
        int before=Directory.GetFiles(dir).Length;
        try {New(f).Save(Direct,dir); throw new Exception("accepted invalid article");}
        catch (UserError) { }
        Check(Directory.GetFiles(dir).Length==before && f.Media==0,"no partial files");
    }

    public static int Main()
    {
        string dir=Path.Combine(Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory),"article-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            ResponseOrder();
            Check(Links.Id(Links.Extract(Direct+"?from=copy"))==Id,"article path");
            Check(Links.LooksLikeArticle(new Uri("https://www.iesdouyin.com/share/article/"+Id+"/")),"shared article");
            Check(!Links.LooksLikeArticle(new Uri("https://unrelated.invalid/article/"+Id)),"domain");
            Check(!PageParser.Parse(Mobile(Wrong),Id).IsArticle,"unrelated filter");
            Check(PageParser.Parse(Mobile(),Id).IsArticle,"mobile fallback hint");
            var f=new Local();
            var d=New(f);
            string output=d.Save("分享的文章 "+Short+" 打开应用",dir);
            Check(Path.GetExtension(output)==".txt" && Path.GetFileName(output).Contains(Id),"TXT");
            Check(d.ArticleParagraphs==4 && d.ArticleCharacters==18 && d.ArticleImages==0 && f.Visits==1 && f.Media==0,"counts");
            string value=File.ReadAllText(output,new UTF8Encoding(false,true));
            Check(value=="示例:文章\r\n作者：示例作者\r\n\r\n标题甲\r\n\r\n第一段，重点。\r\n\r\n标题乙\r\n\r\n内容结束。\r\n","full text only");
            f.Page=Envelope(Post(Body));
            string duplicate=d.Save(Direct,dir);
            Check(f.Visits==2 && f.MobileVisits==1 && duplicate!=output &&
                File.ReadAllText(output)==File.ReadAllText(duplicate),"direct skips mobile page and handles collision");
            var fromMobile=d.Save(Share,dir);
            Check(f.Visits==2 && f.MobileVisits==2 && File.ReadAllText(output)==File.ReadAllText(fromMobile),
                "mobile page already contains full article");
            var camel=new {awemeId=Id,awemeType=163,articleInfo=new {articleId=Id,articleTitle="测试",articleContent=new {markdown=Body}}};
            Check(PageParser.Parse(Json.Serialize(camel),Id).ArticleBody==Body,"nested article object");
            var fake="<script>self.__pace_f.push("+Json.Serialize(new object[]{1,"2:"+Json.Serialize(camel)})+")</script>";
            Check(PageParser.Parse(fake,Id).ArticleBody==Body,"page data");
            Reject(Envelope(Post(Body,partial:true)),dir);
            Reject(Envelope(Post(Body,blocked:true)),dir);
            Reject(Envelope(Post(Body,id:Wrong)),dir);
            Reject(Envelope(Post(Body,articleId:Wrong)),dir);
            Reject(Envelope(Post(Body),1),dir);
            Reject(Envelope(Post(null)),dir);
            Reject(Envelope(Post(" \r\n")),dir);
            Reject(Envelope(new {aweme_id=Id,aweme_type=163,desc="摘要",article_info=new {article_content="{invalid"}}),dir);
            Reject(Envelope(new {aweme_id=Id,aweme_type=163,desc="摘要",article_info=new {article_content=new {long_article_abstract="摘要"}}}),dir);
            Reject(Envelope(new {aweme_id=Id,aweme_type=68,images=new[]{new {url_list=new[]{Picture}}}}),dir);
            Reject(Json.Serialize(new {status_code=0,aweme_detail=Post(Body,id:Wrong),related=Post(Body)}),dir);
            Reject("<html>error</html>",dir);
            var pictures=new object[]{new {url_list=new[]{Picture}},new {url_list=new[]{Picture+"/bad"}}};
            f=new Local { Details=Envelope(Post(Body+"\n\n![照片](https://unrelated.invalid/x)",images:pictures)) };
            d=New(f);
            var album=d.Save(Direct,dir);
            Check(d.ArticleImages==1 && d.MissingCount==1 && f.Media==2 && d.MotionCount==0, "illustrations only");
            using (var zip=new ZipArchive(File.OpenRead(album),ZipArchiveMode.Read))
            {
                Check(zip.Entries.Count==3 && zip.GetEntry("001.png")!=null && zip.GetEntry("未保存的内容.txt")!=null, "ZIP and failed image");
                using (var sr=new StreamReader(zip.GetEntry("文章.txt").Open()))
                {
                    string body=sr.ReadToEnd();
                    Check(body.Contains("内容结束。") && body.Contains("插图 001") && !body.Contains("https:"),"text and safe placeholder");
                }
            }
            using (var stop=new CancellationTokenSource())
            {
                f.Cancel=stop;
                int before=Directory.GetFiles(dir).Length;
                try { New(f).Save(Direct,dir); throw new Exception("did not cancel"); }
                catch (OperationCanceledException) {}
                Check(Directory.GetFiles(dir).Length==before,"cancel cleanup");
            }
            var batch=Batch.Run(new[]{new ProfilePost {Id=Id,IsArticle=true}},dir,()=>New(new Local()),null,CancellationToken.None);
            Check(batch.Saved==1 && batch.Failed==0 && batch.LastPath.EndsWith(".txt"),"batch article");
            Console.WriteLine("Passed: "+assertions+" article checks");
            return 0;
        }
        finally
        {
            foreach (string path in Directory.GetFiles(dir))File.Delete(path);
            Directory.Delete(dir);
        }
    }
}
