using System;
using System.IO;
using System.Net;
using System.Threading;

namespace ClipSave
{
    internal sealed class Reply : IDisposable
    {
        public int Status;
        public long Length = -1;
        public string Location, ContentType, Range;
        public Stream Body;
        public IDisposable RequestLifetime;
        public WebResponse Response;
        public bool Redirect
        {
            get { return Status == 301 || Status == 302 || Status == 303 || Status == 307 || Status == 308; }
        }

        public void Dispose()
        {
            try { if (Body != null) Body.Dispose(); }
            finally
            {
                if (Response != null) Response.Dispose();
                if (RequestLifetime != null) RequestLifetime.Dispose();
            }
        }
    }

    internal interface ITransport
    {
        Reply Send(Uri uri, bool media, CancellationToken token);
    }

    internal interface ISessionGallery
    {
        VideoInfo ReadSessionGallery(string id, CancellationToken token);
    }

    internal interface IPublicArticle
    {
        VideoInfo ReadArticle(string id, CancellationToken token);
    }

    // HTTP transfers always use their own fresh cookie jar. A separate
    // browser can optionally look for alternate renditions of a public post.
    internal sealed class Transport : ITransport, IPublicGallery, ISessionGallery, IPublicArticle
    {
        const string Mobile = "Mozilla/5.0 (Linux; Android 13; Pixel 7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36";
        const string Desktop = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
        readonly CookieContainer cookies = new CookieContainer();

        public VideoInfo ReadArticle(string id, CancellationToken token)
        {
            return PublicProfile.ReadPublicArticle(id, token);
        }

        public VideoInfo ReadGallery(string id, CancellationToken token)
        {
            return PublicGallery.Read(id, token);
        }

        public VideoInfo ReadSessionGallery(string id, CancellationToken token)
        {
            return PublicProfile.ReadSessionGallery(id, token);
        }

        public Reply Send(Uri uri, bool media, CancellationToken token)
        {
            return Request(uri, media, "GET", token);
        }

        internal Reply Request(Uri uri, bool media, string method, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var req = (HttpWebRequest)WebRequest.Create(Links.Safe(uri, media));
            req.Method = method;
            req.AllowAutoRedirect = false;
            req.CookieContainer = cookies;
            req.Timeout = 16000;
            req.ReadWriteTimeout = 24000;
            req.UserAgent = uri.Host == "www.douyin.com" && !media ? Desktop : Mobile;
            // Accept the selected media resource without requesting a format conversion.
            req.Accept = media ? "*/*" : "text/html,application/xhtml+xml,application/json;q=0.9,*/*;q=0.5";
            req.Headers[HttpRequestHeader.AcceptLanguage] = "zh-CN,zh;q=0.9";
            if (!media) req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            var result = new Reply();
            result.RequestLifetime = token.Register(req.Abort);
            try
            {
                HttpWebResponse response;
                try { response = (HttpWebResponse)req.GetResponse(); }
                catch (WebException ex)
                {
                    response = ex.Response as HttpWebResponse;
                    if (response == null) throw;
                }
                result.Response = response;
                result.Status = (int)response.StatusCode;
                result.Location = response.Headers[HttpResponseHeader.Location];
                result.Range = response.Headers[HttpResponseHeader.ContentRange];
                result.Length = response.ContentLength;
                result.ContentType = response.ContentType ?? "";
                result.Body = response.GetResponseStream();
                return result;
            }
            catch
            {
                result.Dispose();
                token.ThrowIfCancellationRequested();
                throw;
            }
        }
    }
}
