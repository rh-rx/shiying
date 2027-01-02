using System;
using System.Linq;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using System.Threading;
using ClipSave;
using Map = System.Collections.Generic.Dictionary<string,object>;

internal static class VerificationTests
{
    const string Author="test_creator";
    const string Path="https://www.douyin.com/aweme/v1/web/aweme/post/?sec_user_id="+Author;
    static string Id(int value) { return value.ToString("D19"); }
    static int checks;
    static void Check(bool b,string detail)
    {
        if (!b) throw new Exception(detail);
        ++checks;
    }

    static void MatchingResponses()
    {
        var body = new JavaScriptSerializer().Serialize(new {
            status_code=0, has_more=0, aweme_list=new object[]{
                new { aweme_id=Id(1), aweme_type=0, author=new{sec_uid="other"},
                    cooperation_info=new{co_creators=new[]{new{sec_uid="x"},new{sec_uid=Author}}} },
                new { aweme_id=Id(2), aweme_type=0, author=new{sec_uid="other"},
                    cooperation_info=new{co_creators=new[]{new{sec_uid=Author+"-other"}}} },
                new { aweme_id=Id(3), aweme_type=0, author=new{sec_uid="other"},desc=Author },
                new { aweme_id=Id(4), aweme_type=0, author=new{sec_uid="other"},
                    cooperation_info=new{co_creators=new[]{new{sec_uid=Author}}},is_private=true },
                new { aweme_id=Id(5), aweme_type=163, author=new{sec_uid=Author} }
            }
        });
        var related=ProfileData.ParseMetadata(body,Author);
        Check(related.ExplicitEnd && related.Posts.Count==2 &&
            related.Posts[0].Id==Id(1) && related.Posts[0].CoCreated &&
            related.Posts[1].Id==Id(5) && !related.Posts[1].CoCreated, "exact co-creator, direct author, explicit end");
        var preview=new ProfilePost{Id=Id(1),Kind=PostKind.Video,Confirmed=true};
        preview.MergeKind(related.Posts[0]);
        Check(preview.CoCreated, "late metadata annotates a co-created work");
        Check(!ProfileData.ParseMetadata("{\"aweme_list\":[],\"has_more\":0}",Author).ExplicitEnd,
            "no end claim on empty response");
        var track = new PublicProfile.WorksResponses(Author);
        Action<string,string,string,int> start=(key,url,type,status)=>track.Observe("Network.responseReceived",new Map {
            {"requestId",key},{"response",new Map{{"url",url},{"status",status},{"mimeType",type}}}
        });
        Action<string> finish=key=>track.Observe("Network.loadingFinished",new Map{{"requestId",key}});
        const string json="application/json";
        foreach(string url in new[]{Path.Replace("https:","http:"),Path+"-other",Path+"&sec_user_id=another",
            Path.Replace("www.douyin.com","other.invalid"),Path.Replace("/post/","/favorite/"),
            Path.Replace("www.","unrelated@www."),Path.Replace(".com/",".com:8088/")})
        {
            start("n",url,json,200);finish("n");Check(track.Next()==null,"wrong author or path");
        }
        start("a",Path,json,200);start("b",Path.Replace("www.","www-hj."),json,200);
        start("c",Path,"application/octet-stream",200);start("d",Path,json,403);
        start("e",Path,json,200);track.Observe("Network.loadingFailed",new Map{{"requestId","e"}});
        foreach(var k in new[]{"b","d","a","b","e","c"})finish(k);
        Check(track.Next()=="b" && track.Next()=="a" && track.Next()==null,"matched once in completion order");
        using(var p=new PublicProfile(Author))
        {
            var first=new ProfilePost{Id=Id(1),Kind=PostKind.Video};
            p.Merge(new ProfilePage{Posts={first},HasMore=true});
            var next=p.Merge(new ProfilePage{Posts={
                new ProfilePost{Id=Id(1),Kind=PostKind.Article,Confirmed=true},new ProfilePost{Id=Id(2)}
            }});
            Check(next.Posts.Count==1 && next.Posts[0].Id==Id(2) && first.Confirmed && first.IsArticle,"cross-page correction");
        }
    }

    sealed class Fixture : ITransport, IPublicGallery
    {
        public int requests,albums;
        public bool limited;
        readonly JavaScriptSerializer j=new JavaScriptSerializer();
        public Reply Send(Uri uri,bool media,CancellationToken token)
        {
            ++requests;
            Check(!media && uri.Host=="www.iesdouyin.com","metadata only");
            if(limited)return new Reply{Status=429};
            string id=uri.Segments.Last().TrimEnd('/');
            int i=Int32.Parse(id);
            object data;
            if(i==1)data=new {aweme_id=id,filter_reason="long_article_low_version"};
            else if(i==2)data=new {aweme_id=id,is_text_only=true};
            else if(i==3)data=new {aweme_id=id,aweme_type=0};
            else if(i==4||i==5||i==6)data=new {aweme_id=id,aweme_type=68,images=new[]{new{uri="slide"}}};
            else if(i==7)data=new {aweme_id=Id(1),aweme_type=0};
            else if(i==8)data=new {aweme_id=id,aweme_type=0,is_private=true};
            else if(i==11)data=new {aweme_id=id,aweme_type=68,is_new_text_mode=1,is_text_post=true,
                images=new[]{new {uri="slide",is_new_text_mode=1}}};
            else if(i==12)data=new {aweme_id=id,text_post_info=new {text="正文"},video=new {cover=new {}}};
            else if(i==13)data=new object[] {
                new {aweme_id=id,is_text_only=true},
                new {aweme_id=id,video=new {play_addr=new {url_list=new[]{"https://test.douyinvod.com/clip.mp4"}}}}
            };
            else if(i==14)data=new {aweme_id=id,is_text_only=true,images=new[]{new {live_photo_type=1}}};
            else data=new {aweme_id=id,aweme_type=950,desc="video"};
            return new Reply{Status=200,Body=new MemoryStream(Encoding.UTF8.GetBytes(j.Serialize(data)))};
        }
        public VideoInfo ReadGallery(string id,CancellationToken token)
        {
            ++albums;
            if(id==Id(6))return null;
            return PageParser.Parse(j.Serialize(new {awemeId=id, awemeType=68,
                images=new[]{new {uri="slide",urlList=new[]{"https://test.douyinpic.com/a.jpg"}, livePhotoType=id==Id(4)?1:0}}
            }),id);
        }
    }

    static int Main()
    {
        MatchingResponses();
        var f=new Fixture();
        var posts=Enumerable.Range(1,10).Select(i=>new ProfilePost{Id=Id(i)}).ToList();
        posts[9].ApplyKind(PostKind.Article,true);
        posts.Add(new ProfilePost{Id=Id(1)});
        posts.Add(new ProfilePost{Id="malformed"});
        int count=0;
        PostVerifier.Verify(posts,(n,total)=>Check(n==++count && total==9,"progress"),CancellationToken.None,f,0);
        Check(f.requests==9 && count==9 && f.albums==3,"deduplicate, skip verified and malformed");
        Check(posts[0].IsArticle && posts[10].IsArticle,"article share hint");
        Check(posts[1].Kind==PostKind.Text && posts[2].Kind==PostKind.Video,"other types");
        Check(posts[3].Kind==PostKind.LivePhoto && posts[4].Kind==PostKind.Gallery,"desktop live check");
        Check(posts.Take(5).All(p=>p.Confirmed),"verified results");
        Check(posts[5].Kind==PostKind.Gallery && !posts[5].Confirmed,"no confirmation from previews");
        Check(posts.Skip(6).Take(3).All(p=>p.Kind==PostKind.Other && !p.Confirmed),"unknown or unrelated");
        var textPosts=Enumerable.Range(11,4).Select(i=>new ProfilePost{Id=Id(i)}).ToList();
        PostVerifier.Verify(textPosts,null,CancellationToken.None,f,0);
        Check(textPosts.All(p=>p.Confirmed) && f.albums==4,"only the image card needs its stills checked");
        Check(textPosts.Select(p=>p.Kind).SequenceEqual(new[]{PostKind.Gallery,PostKind.Text,PostKind.Video,
            PostKind.LivePhoto}),"only independent text without media qualifies");
        var knownAlbums=new []{
            new ProfilePost{Id=Id(4),Kind=PostKind.Gallery,PreviewImages=1},
            new ProfilePost{Id=Id(5),Kind=PostKind.LivePhoto,PreviewImages=1},
            new ProfilePost{Id=Id(6),Kind=PostKind.Gallery,PreviewImages=1},
            new ProfilePost{Id=Id(7),Kind=PostKind.LivePhoto,PreviewImages=2}
        };
        int before=f.requests;
        PostVerifier.Verify(knownAlbums,null,CancellationToken.None,f,0);
        Check(f.requests==before && f.albums==8,"known albums read public slides directly");
        Check(knownAlbums[0].Confirmed && knownAlbums[0].Kind==PostKind.LivePhoto &&
            knownAlbums[1].Confirmed && knownAlbums[1].Kind==PostKind.Gallery,"replace hints with slide evidence");
        Check(!knownAlbums[2].Confirmed && !knownAlbums[3].Confirmed &&
            knownAlbums[3].Kind==PostKind.LivePhoto,"missing or short albums stay provisional");
        f=new Fixture{limited=true};
        try {PostVerifier.Verify(posts,null,CancellationToken.None,f,0);throw new Exception("rate limit");}
        catch(VerificationPaused){Check(f.requests==1,"stop on refusal");}
        using(var cts=new CancellationTokenSource())
        {
            cts.Cancel();
            try {PostVerifier.Verify(posts,null,cts.Token,f,0);throw new Exception("cancel");}
            catch(OperationCanceledException){Check(f.requests==1,"no requests after cancellation");}
        }
        Console.WriteLine("Passed: "+checks+" metadata verification checks");
        return 0;
    }
}
